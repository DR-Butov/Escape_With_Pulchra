using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.AssetsManager;
using EFT.Ballistics;
using EFT.CameraControl;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;
using SPT.Reflection.Utils;
using Systems.Effects;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Her turn at the shooting range, an activity of <see cref="HideoutWander"/>. She takes the gun of her first primary
    /// slot, else the second, else her holster (none: she leaves the range alone), as a model in her right hand placed by
    /// the user's reference (the real gun's own weapon_R_hand_marker where the reference's sat, hideout_range.json from
    /// tools/export_hideout_activities.py), and for 15 to 40 seconds turns to one target after another and fires short
    /// strings at it: the gun's own muzzle flash and sound, and the hit effect of what is at the target. Nothing is
    /// spent: there are no rounds, only the show. Her pose is the user's loop, Range_Rifle_Aim or Range_Pistol_Aim, with
    /// Range_..._Raise before and Range_..._Lower after when they exist.
    /// </summary>
    // After the clip player has posed her (LateUpdate, order 0), before SecondaryMotion (10001): the recoil goes on
    // top of the aim clip, and her hair and tail answer it.
    [DefaultExecutionOrder(5000)]
    internal class HideoutRange : MonoBehaviour
    {
        public const string FileName = "hideout_range.json";
        public const string ClipPrefix = "Range_";
        private const float MinSeconds = 15f;
        private const float MaxSeconds = 40f;
        private const float TurnDegreesPerSecond = 150f;
        private const float AimedDegrees = 2f;
        private const float SettleSeconds = 0.3f;
        private const float Spread = 0.04f;      // metres at the target
        private const float ShotReach = 60f;
        private const int LoopRounds = 16;   // rounds in a firing loop clip (WeaponSoundPlayer.BeatLn)
        private const string HandMarker = "weapon_R_hand_marker";
        private const string Fireport = "fireport";
        private const string WeaponFrame = "weapon";
        // Recoil: each round throws her chest (and with it her arms and the gun) up by the gun's own recoil, and a spring
        // brings it back. Degrees per unit of EFT's vertical recoil, its share of the horizontal one, and the limits.
        private const string ChestBone = "Bip001 Spine2";
        private const float KickPerRecoilUp = 1f / 70f;
        private const float KickPerRecoilBack = 1f / 250f;
        private const float MinKickDegrees = 0.8f;
        private const float MaxKickDegrees = 7f;
        private const float MaxPiledKick = 12f;   // full-auto rounds pile up to this
        private const float KickSpring = 16f;     // the spring's angular frequency, per second (critically damped)
        private const string BlockedVoice = "hideout_range_blocked";
        private const string BlockedExpression = "doubt";
        private const float BlockedLineCooldownSeconds = 15f;
        private const float TriggerHoldSeconds = 0.12f;   // a round holds the trigger this long; full-auto rounds keep it held
        private const float BoltMinSeconds = 1.2f;   // working the bolt between rounds
        private const float BoltMaxSeconds = 1.8f;
        private const float PlayerClearance = 0.6f;   // metres between the line of fire and the player's body

        private class Hold
        {
            public string Bone;
            public Matrix4x4 Hand;
            public Matrix4x4? Weapon;   // the reference gun's "weapon" transform in the hand bone's space
        }

        private enum State { Idle, Loading, Raising, Aiming, Lowering }

        private readonly List<Vector3> _targets = new List<Vector3>();
        private readonly Dictionary<string, Hold> _holds = new Dictionary<string, Hold>();
        private bool _hasStand;
        private Vector3 _stand;
        private float _standYaw;
        private IReadOnlyDictionary<string, Transform> _skeleton;
        private IReadOnlyList<HideoutAnimation.Clip> _clips;
        private HideoutClipPlayer _player;

        private State _state;
        private Action _done;
        private string _kind;
        private Weapon _weapon;
        private GameObject _model;
        private Transform _fireport;
        private Transform _marker;
        private Transform _frame;
        private MuzzleManager _muzzle;
        private Transform _chest;
        private bool _blockedByPlayer;
        private float _nextBlockedLineAt;

        /// <summary>Her face, which says her lines (with her mouth moving) when the player blocks her shots.</summary>
        public HideoutFace Face;
        private Hold _hold;
        // The gun's own animator, as the game runs it for a gun no player holds (WeaponPrefab.Parent(null)): its fire
        // and bolt-action states move the bolt, slide and hammer. It also moves the whole gun, as in first person;
        // that is undone each frame by holding the gun by its "weapon" frame again.
        private FirearmsAnimator _gunAnimator;
        private bool _triggerHeld;
        private float _triggerUntil;
        private float _boltReloadUntil = -1f;
        private float _kickPerRound;
        private float _kick;        // degrees her chest is thrown up now
        private float _kickSpeed;   // and how fast that changes
        private Material _jetMaterial;   // the pooled gun's own, before Init copied it
        private FirearmsEffects _effects;
        private FirearmsEffects _added;   // what this put on the pooled gun, removed again whatever happens
        private SoundBank _sound;
        // A full-auto gun's body sound is the game's firing loop: one clip of 16 rounds, which the game cuts with the
        // tail when the trigger is let go. Played whole for each round it went on without a break.
        private SoundBank _tail;
        private bool _autoSound;
        private float _beat;
        private BetterSource _loop;
        private float _loopEndsAt = -1f;
        private readonly List<Collider> _disabled = new List<Collider>();
        private readonly Dictionary<GameObject, int> _layers = new Dictionary<GameObject, int>();
        private float _until;
        private int _target = -1;
        private int _shotsLeft;
        private float _nextShotAt;
        private float _aimedSince = -1f;
        private float _pauseUntil;
        private int _shots;

        public static HideoutRange Attach(GameObject her, HideoutClipPlayer player, IReadOnlyDictionary<string, Transform> skeleton,
            IReadOnlyList<HideoutAnimation.Clip> clips, string folder)
        {
            string path = Path.Combine(folder, FileName);
            if (!File.Exists(path))
            {
                Plugin.Log.LogInfo($"Hideout range: no {path}");
                return null;
            }
            var range = her.AddComponent<HideoutRange>();
            range._player = player;
            range._skeleton = skeleton;
            range._clips = clips;
            try
            {
                range.Read(path);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Hideout range: {path} could not be read: {ex.Message}");
                Destroy(range);
                return null;
            }
            Plugin.Log.LogInfo($"Hideout range: {range._targets.Count} targets, references {string.Join(", ", range._holds.Keys)}, "
                + $"clips {string.Join(", ", clips.Where(c => c.Name.StartsWith(ClipPrefix, StringComparison.Ordinal)).Select(c => c.Name))}");
            return range;
        }

        private void Read(string path)
        {
            JObject root = JObject.Parse(File.ReadAllText(path));
            foreach (JToken target in root["targets"] ?? new JArray())
            {
                _targets.Add(new Vector3((float)target[0], (float)target[1], (float)target[2]));
            }
            if (root["weapons"] is JObject weapons)
            {
                foreach (JProperty weapon in weapons.Properties())
                {
                    _holds[weapon.Name] = new Hold
                    {
                        Bone = (string)weapon.Value["bone"],
                        Hand = ReadMatrix(weapon.Value["hand"]),
                        Weapon = weapon.Value["weapon"] != null ? ReadMatrix(weapon.Value["weapon"]) : (Matrix4x4?)null,
                    };
                }
            }
            if (root["stand"] is JObject stand)
            {
                _hasStand = true;
                _stand = new Vector3((float)stand["position"][0], (float)stand["position"][1], (float)stand["position"][2]);
                _standYaw = (float)stand["yaw"];
            }
        }

        private static Matrix4x4 ReadMatrix(JToken values)
        {
            float[] m = values.Values<float>().ToArray();
            var matrix = new Matrix4x4();
            for (int i = 0; i < 16; i++)
            {
                matrix[i / 4, i % 4] = m[i];
            }
            return matrix;
        }

        /// <summary>Where she stands to shoot: the aim clip's own anchor, else the scene's spot_range.</summary>
        public bool Anchor(out Vector3 position, out float yaw)
        {
            HideoutAnimation.Clip aim = Clip("Rifle", "Aim") ?? Clip("Pistol", "Aim");
            if (aim != null && aim.Anchored)
            {
                position = aim.AnchorPosition;
                yaw = aim.AnchorYaw;
                return true;
            }
            position = _stand;
            yaw = _standYaw;
            return _hasStand;
        }

        /// <summary>She has a gun, its pose, its reference and something to shoot at.</summary>
        public bool CanUse()
        {
            if (_state != State.Idle || _targets.Count == 0 || !RangeBuilt())
            {
                return false;
            }
            Choose(out Weapon weapon, out string kind);
            return weapon != null && Clip(kind, "Aim") != null && _holds.ContainsKey(kind.ToLowerInvariant());
        }

        /// <summary>The range must be built: without it there is nothing to shoot at.</summary>
        private static bool RangeBuilt()
        {
            if (!Singleton<EFT.Hideout.HideoutRepresentation>.Instantiated)
            {
                return false;
            }
            return Singleton<EFT.Hideout.HideoutRepresentation>.Instance.AreaDatas
                .Any(a => a?.Template != null && a.Template.Type == EAreaType.ShootingRange && a.CurrentLevel > 0);
        }

        private HideoutAnimation.Clip Clip(string kind, string part) =>
            _clips.FirstOrDefault(c => c.Name == ClipPrefix + kind + "_" + part);

        /// <summary>The first primary slot's gun, else the second's (a rifle's pose), else the holster's (a pistol's).</summary>
        private static void Choose(out Weapon weapon, out string kind)
        {
            InventoryEquipment gear = GearProbe.Find(ClientAppUtils.GetMainApp()?.Session?.Profile?.Inventory);
            weapon = null;
            kind = null;
            if (gear == null)
            {
                return;
            }
            foreach ((EquipmentSlot slot, string what) in new[] { (EquipmentSlot.FirstPrimaryWeapon, "Rifle"), (EquipmentSlot.SecondPrimaryWeapon, "Rifle"), (EquipmentSlot.Holster, "Pistol") })
            {
                if (gear.GetSlot(slot).ContainedItem is Weapon found)
                {
                    weapon = found;
                    kind = what;
                    return;
                }
            }
        }

        public async void Run(Action done)
        {
            _done = done;
            _shots = 0;
            Choose(out _weapon, out _kind);
            if (_weapon == null || !_holds.TryGetValue(_kind.ToLowerInvariant(), out Hold hold))
            {
                Finish("no gun");
                return;
            }
            _state = State.Loading;
            GameObject model = null;
            try
            {
                ObjectsFactory factory = Singleton<ObjectsFactory>.Instance;
                ResourceKey[] resources = _weapon.GetAllItems().SelectMany(i => i.Template.AllResources).Distinct().ToArray();
                await factory.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Local,
                    resources, JobYieldPriority.General, null, ObjectsFactory.DefaultCancellationToken);
                model = await factory.CreateItemAsync(_weapon, ECameraType.Default, null, false, JobYieldPriority.General, CancellationToken.None);
                // Left the hideout meanwhile.
                if (this == null || _state != State.Loading || model == null)
                {
                    if (model != null)
                    {
                        AssetPoolObject.ReturnToPool(model);
                    }
                    return;
                }
                Take(model, hold);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Hideout range: her {_weapon.ShortName.Localized()} could not be made: {ex.Message}");
                if (model != null && model != _model)
                {
                    AssetPoolObject.ReturnToPool(model);
                }
                Finish("no model");
                return;
            }
            Plugin.Log.LogInfo($"Hideout range: she shoots her {_weapon.ShortName.Localized()} ({_kind}), sound {(_sound != null ? "yes" : "none")}, flash {(_effects != null ? "yes" : "none")}");
            HideoutAnimation.Clip raise = Clip(_kind, "Raise");
            if (raise != null)
            {
                _state = State.Raising;
                _player.Play(new List<HideoutAnimation.Clip> { raise }, StartAiming);
            }
            else
            {
                StartAiming();
            }
        }

        /// <summary>
        /// The gun into her right hand: its "weapon" transform where the reference's sat in that bone's space, as the
        /// game holds every gun by it (the hand marker is a stock one off the grip in some guns: an ADAR's and an M9A3's
        /// lie alike, 10 cm from the pistol's grip). Without that frame in the file, its hand marker on the reference's.
        /// </summary>
        private void Take(GameObject model, Hold hold)
        {
            if (!_skeleton.TryGetValue(hold.Bone, out Transform bone))
            {
                throw new InvalidOperationException($"no bone {hold.Bone}");
            }
            _model = model;
            Transform root = model.transform;
            StartGunAnimator(model);
            _marker = FindDeep(root, HandMarker);
            _fireport = FindDeep(root, Fireport);
            _frame = FindDeep(root, WeaponFrame);
            _hold = hold;
            Matrix4x4 local;
            if (hold.Weapon.HasValue && _frame != null)
            {
                local = hold.Weapon.Value * (root.worldToLocalMatrix * _frame.localToWorldMatrix).inverse;
            }
            else
            {
                Matrix4x4 markerInModel = _marker != null ? root.worldToLocalMatrix * _marker.localToWorldMatrix : Matrix4x4.identity;
                if (_marker == null)
                {
                    Plugin.Log.LogWarning($"Hideout range: {model.name} has no {HandMarker}; held by its root");
                }
                local = hold.Hand * markerInModel.inverse;
            }
            root.SetParent(bone, false);
            root.localPosition = local.GetColumn(3);
            root.localRotation = local.rotation;
            root.localScale = local.lossyScale;
            int layer = GetComponentInChildren<SkinnedMeshRenderer>()?.gameObject.layer ?? gameObject.layer;
            foreach (Collider collider in model.GetComponentsInChildren<Collider>(true).Where(c => c.enabled))
            {
                collider.enabled = false;
                _disabled.Add(collider);
            }
            foreach (Transform t in model.GetComponentsInChildren<Transform>(true))
            {
                _layers[t.gameObject] = t.gameObject.layer;
                t.gameObject.layer = layer;
            }
            _chest = _skeleton.FirstOrDefault(p => p.Key == ChestBone || p.Key.EndsWith("/" + ChestBone, StringComparison.Ordinal)).Value;
            float recoil = 1f + _weapon.RecoilDelta;
            _kickPerRound = Mathf.Clamp((_weapon.Template.RecoilForceUp * KickPerRecoilUp + _weapon.Template.RecoilForceBack * KickPerRecoilBack) * recoil,
                MinKickDegrees, MaxKickDegrees);
            _kick = _kickSpeed = 0f;
            WeaponSoundPlayer sounds = model.GetComponentInChildren<WeaponSoundPlayer>(true);
            bool silenced = _weapon.GetAllItems().Any(i => i is Silencer || i.GetItemComponent<SilencerComponent>() != null);
            _sound = sounds == null ? null : silenced ? sounds.BodySilenced ?? sounds.Body : sounds.Body ?? sounds.BodySilenced;
            _tail = sounds == null ? null : silenced ? sounds.TailSilenced ?? sounds.Tail : sounds.Tail ?? sounds.TailSilenced;
            // The loop only for a gun she fires in strings: a semi-auto one with an automatic's sounds plays single rounds.
            bool fullAuto = _weapon.WeapFireType != null && _weapon.WeapFireType.Contains(Weapon.EFireMode.fullauto);
            _autoSound = fullAuto && sounds != null && !sounds.Non_auto && _sound != null && _sound.ClipLength > 0f;
            _beat = _autoSound ? _sound.ClipLength / LoopRounds : 0f;
            model.SetActive(true);
            // The game adds its muzzle effects to a gun when a player takes it; one lying about has none, and one from
            // the pool may have them unset. Set up once the gun is active: they look for its muzzle among active parts.
            _effects = model.GetComponent<FirearmsEffects>();
            if (_effects == null)
            {
                _effects = _added = model.AddComponent<FirearmsEffects>();
            }
            // Init copies the muzzle's jet material each time: the copy is destroyed and the pooled gun's own put back.
            _muzzle = model.GetComponentInChildren<MuzzleManager>();
            _jetMaterial = _muzzle != null ? _muzzle.JetMaterial : null;
            _effects.Init(FindDeep(root, "Weapon_root") ?? root);
            if (_muzzle == null)
            {
                Plugin.Log.LogWarning($"Hideout range: {model.name} has no muzzle manager, so no flash");
                _effects = null;
            }
        }

        private void StartAiming()
        {
            if (this == null || _model == null)
            {
                return;
            }
            HideoutAnimation.Clip aim = Clip(_kind, "Aim");
            _player.Loop(aim, 1f);
            _state = State.Aiming;
            _until = Time.time + UnityEngine.Random.Range(MinSeconds, MaxSeconds);
            NextTarget();
        }

        private void NextTarget()
        {
            int next = UnityEngine.Random.Range(0, _targets.Count);
            if (_targets.Count > 1 && next == _target)
            {
                next = (next + 1) % _targets.Count;
            }
            _target = next;
            _aimedSince = -1f;
            bool auto = _weapon.WeapFireType != null && _weapon.WeapFireType.Contains(Weapon.EFireMode.fullauto);
            // A bolt-action (or pump) gun: a round or two, worked by hand between them.
            _shotsLeft = auto ? UnityEngine.Random.Range(3, 7) : _weapon.BoltAction ? UnityEngine.Random.Range(1, 3) : UnityEngine.Random.Range(1, 4);
        }

        private void Update()
        {
            if (_loopEndsAt >= 0f && Time.time >= _loopEndsAt)
            {
                EndLoop(true);
            }
            if (_state != State.Aiming)
            {
                return;
            }
            if (Time.time >= _until)
            {
                StopAiming();
                return;
            }
            Vector3 target = _targets[_target];
            // Her gun's own line, from the hand marker to the muzzle, turned onto the target by turning her.
            Vector3 muzzle = _fireport != null ? _fireport.position : transform.position + transform.forward;
            // A gun's barrel runs along its "weapon" frame's -y; the hand marker cannot be trusted to lie behind it.
            Vector3 barrel = _frame != null ? -_frame.up
                : _fireport != null && _marker != null ? _fireport.position - _marker.position : transform.forward;
            barrel.y = 0f;
            Vector3 wanted = target - muzzle;
            wanted.y = 0f;
            float error = barrel.sqrMagnitude > 1e-6f && wanted.sqrMagnitude > 1e-6f ? Vector3.SignedAngle(barrel, wanted, Vector3.up) : 0f;
            float step = Mathf.Clamp(error, -TurnDegreesPerSecond * Time.deltaTime, TurnDegreesPerSecond * Time.deltaTime);
            transform.rotation = Quaternion.Euler(0f, step, 0f) * transform.rotation;
            // A breath between strings: she keeps turning onto the next target meanwhile.
            if (Time.time < _pauseUntil || Mathf.Abs(error) > AimedDegrees)
            {
                _aimedSince = -1f;
                // Off the target mid-string: the trigger let go, the loop runs out.
                if (_loop != null && _loopEndsAt < 0f)
                {
                    _loopEndsAt = Time.time + _beat;
                }
                return;
            }
            if (_aimedSince < 0f)
            {
                _aimedSince = Time.time;
                _nextShotAt = Time.time + SettleSeconds;
            }
            if (Time.time < _nextShotAt)
            {
                return;
            }
            // The player in the line of fire: she holds fire (the loop runs out) until he is out of it.
            bool blocked = PlayerInTheWay(muzzle, target);
            if (blocked && !_blockedByPlayer && Time.time >= _nextBlockedLineAt)
            {
                // The player stepped in front of her: she tells him off, not again for a while.
                _nextBlockedLineAt = Time.time + BlockedLineCooldownSeconds;
                Face?.React(BlockedExpression, BlockedVoice, true);
            }
            _blockedByPlayer = blocked;
            if (blocked)
            {
                if (_loop != null && _loopEndsAt < 0f)
                {
                    _loopEndsAt = Time.time + _beat;
                }
                _nextShotAt = Time.time + SettleSeconds;
                return;
            }
            Fire(target);
            _shotsLeft--;
            bool auto = _weapon.WeapFireType != null && _weapon.WeapFireType.Contains(Weapon.EFireMode.fullauto);
            if (_shotsLeft > 0)
            {
                // With the firing loop, its own beat: the flashes keep time with the rounds heard.
                float interval = auto && _autoSound ? _beat : 60f / Mathf.Max(_weapon.FireRate, 300);
                _nextShotAt = Time.time + (auto ? interval
                    // Past the bolt's working (the trigger held, then the bolt-action state), so the next round does not cut it.
                    : _weapon.BoltAction ? TriggerHoldSeconds + UnityEngine.Random.Range(BoltMinSeconds, BoltMaxSeconds) + 0.1f
                    : UnityEngine.Random.Range(0.3f, 0.6f));
                return;
            }
            if (_loop != null)
            {
                // The trigger let go: the loop runs out its last round, then the tail.
                _loopEndsAt = Time.time + _beat;
            }
            // A breath, then the next target.
            _pauseUntil = Time.time + (_weapon.BoltAction ? UnityEngine.Random.Range(BoltMinSeconds, BoltMaxSeconds) : 0f)
                + UnityEngine.Random.Range(0.6f, 1.5f);
            NextTarget();
        }

        /// <summary>The player's body (feet to head) within PlayerClearance of the line from the muzzle to the target.</summary>
        private static bool PlayerInTheWay(Vector3 from, Vector3 to)
        {
            Player player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null)
            {
                return false;
            }
            Vector3 line = to - from;
            float length = line.magnitude;
            if (length < 1e-3f)
            {
                return false;
            }
            Vector3 direction = line / length;
            for (float height = 0.3f; height <= 1.8f; height += 0.5f)
            {
                Vector3 point = player.Position + Vector3.up * height;
                float along = Vector3.Dot(point - from, direction);
                if (along > 0f && along < length
                    && Vector3.Distance(from + direction * along, point) < PlayerClearance)
                {
                    return true;
                }
            }
            return false;
        }

        private void Fire(Vector3 target)
        {
            _shots++;
            _kick = Mathf.Min(_kick + _kickPerRound, MaxPiledKick);
            GunAnimator(a => a.SetFire(true));
            _triggerHeld = true;
            _triggerUntil = Time.time + TriggerHoldSeconds;
            Vector3 muzzle = _fireport != null ? _fireport.position : HideoutModel.HeadPosition(gameObject);
            Camera camera = Camera.main;
            float sqrDistance = camera != null ? (camera.transform.position - muzzle).sqrMagnitude : 0f;
            try
            {
                _effects?.StartFireEffects(true, sqrDistance);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Hideout range: no muzzle flash: {ex.Message}");
                _effects = null;
            }
            if (_sound != null && Singleton<BetterAudio>.Instantiated)
            {
                if (!_autoSound)
                {
                    Singleton<BetterAudio>.Instance.PlayAtPoint(muzzle, _sound, ListenerDistance(muzzle), 1f, -1f, EnvironmentType.Indoor);
                }
                else if (_loop == null)
                {
                    // A string's first round starts the loop; the next rounds are in it.
                    _loop = Singleton<BetterAudio>.Instance.PlayAtPoint(muzzle, _sound, ListenerDistance(muzzle), 1f, -1f, EnvironmentType.Indoor);
                    _loopEndsAt = -1f;
                }
            }
            Vector3 aimed = target + UnityEngine.Random.insideUnitSphere * Spread;
            Vector3 direction = aimed - muzzle;
            if (Physics.Raycast(muzzle, direction.normalized, out RaycastHit hit, Mathf.Max(direction.magnitude + 1f, ShotReach), LayersMaskController.HighPolyWithTerrainMask)
                && Singleton<Effects>.Instantiated)
            {
                BallisticCollider ballistic = hit.collider.GetComponent<BallisticCollider>();
                MaterialType material = ballistic != null ? ballistic.TypeOfMaterial : MaterialType.MetalThin;
                Singleton<Effects>.Instance.Emit(material, ballistic, hit.point, hit.normal);
            }
        }

        /// <summary>
        /// Sets the gun's animator up as the game does for a gun without a player, in its ready state with a round in
        /// the chamber and a full magazine. Without it the gun simply has no moving parts.
        /// </summary>
        private void StartGunAnimator(GameObject model)
        {
            _gunAnimator = null;
            WeaponPrefab prefab = model.GetComponent<WeaponPrefab>();
            if (prefab == null)
            {
                Plugin.Log.LogInfo($"Hideout range: {model.name} has no WeaponPrefab, so no moving parts");
                return;
            }
            try
            {
                prefab.Parent(null);
                _gunAnimator = prefab.FirearmsAnimator;
                _gunAnimator.SetActiveParam(true);
                _gunAnimator.SetMagInWeapon(true);
                _gunAnimator.SetAmmoInChamber(1f);
                _gunAnimator.SetAmmoOnMag(30);
                _gunAnimator.SetFireMode(_weapon.SelectedFireMode, true);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Hideout range: the gun's animator could not be set up: {ex.Message}");
                _gunAnimator = null;
            }
        }

        private void GunAnimator(Action<FirearmsAnimator> call)
        {
            if (_gunAnimator == null)
            {
                return;
            }
            try
            {
                call(_gunAnimator);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Hideout range: the gun's animator failed: {ex.Message}");
                _gunAnimator = null;
            }
        }

        /// <summary>
        /// After the clip player and the gun's animator: the trigger let go (and a bolt-action gun worked), the gun held
        /// by its frame again, and the recoil on top of her pose: her chest turned up about the gun's own right, eased
        /// back by a spring.
        /// </summary>
        private void LateUpdate()
        {
            if (_triggerHeld && Time.time >= _triggerUntil)
            {
                _triggerHeld = false;
                GunAnimator(a => a.SetFire(false));
                if (_weapon != null && _weapon.BoltAction)
                {
                    GunAnimator(a => a.SetBoltActionReload(true));
                    _boltReloadUntil = Time.time + BoltMinSeconds;
                }
            }
            if (_boltReloadUntil >= 0f && Time.time >= _boltReloadUntil)
            {
                _boltReloadUntil = -1f;
                GunAnimator(a => a.SetBoltActionReload(false));
            }
            if (_model != null && _frame != null && _hold != null && _hold.Weapon.HasValue)
            {
                Transform root = _model.transform;
                Matrix4x4 local = _hold.Weapon.Value * (root.worldToLocalMatrix * _frame.localToWorldMatrix).inverse;
                root.localPosition = local.GetColumn(3);
                root.localRotation = local.rotation;
            }
            if (_chest == null || (Mathf.Abs(_kick) < 0.01f && Mathf.Abs(_kickSpeed) < 0.01f))
            {
                _kick = _kickSpeed = 0f;
                return;
            }
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            _kickSpeed += (-KickSpring * KickSpring * _kick - 2f * KickSpring * _kickSpeed) * dt;
            _kick += _kickSpeed * dt;
            Vector3 barrel = _frame != null ? -_frame.up : transform.forward;
            barrel.y = 0f;
            if (barrel.sqrMagnitude < 1e-6f)
            {
                return;
            }
            Vector3 right = Vector3.Cross(Vector3.up, barrel.normalized);
            _chest.rotation = Quaternion.AngleAxis(-_kick, right) * _chest.rotation;
        }

        /// <summary>
        /// How far the listener is from a sound: what BetterAudio.PlayAtPoint takes (it picks the bank's near or far
        /// clips by it and plays nothing past the bank's rolloff), as the game gives it the camera's distance.
        /// </summary>
        private static float ListenerDistance(Vector3 position)
        {
            Camera camera = Camera.main;
            return camera != null ? Vector3.Distance(camera.transform.position, position) : 0f;
        }

        /// <summary>Cuts the firing loop, and with tail plays the shots' echo after it as the game does.</summary>
        private void EndLoop(bool tail)
        {
            _loopEndsAt = -1f;
            if (_loop == null)
            {
                return;
            }
            _loop.Stop(0.02f);
            _loop = null;
            if (tail && _tail != null && _fireport != null && Singleton<BetterAudio>.Instantiated)
            {
                Singleton<BetterAudio>.Instance.PlayAtPoint(_fireport.position, _tail, ListenerDistance(_fireport.position), 1f, -1f, EnvironmentType.Indoor);
            }
        }

        private void StopAiming()
        {
            EndLoop(true);
            HideoutAnimation.Clip lower = Clip(_kind, "Lower");
            if (lower == null)
            {
                Finish("time is up");
                return;
            }
            // An anchored clip starts at its anchor: back to the stand's facing first, so the gun does not jump.
            _state = State.Lowering;
            if (Anchor(out _, out float yaw))
            {
                transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            }
            _player.Play(new List<HideoutAnimation.Clip> { lower }, () => Finish("time is up"));
        }

        private void Finish(string why)
        {
            if (_model != null || _state != State.Idle)
            {
                Plugin.Log.LogInfo($"Hideout range: done ({why}), {_shots} shots");
            }
            PutAway();
            _state = State.Idle;
            Action done = _done;
            _done = null;
            done?.Invoke();
        }

        /// <summary>
        /// Leaving the hideout: the gun goes back to the game's pool before her model, which holds it, is destroyed;
        /// the wandering is not called back.
        /// </summary>
        public void Remove()
        {
            _done = null;
            _state = State.Idle;
            PutAway();
        }

        /// <summary>The gun goes back to the game's pool as it came.</summary>
        private void PutAway()
        {
            foreach (Collider collider in _disabled.Where(c => c != null))
            {
                collider.enabled = true;
            }
            foreach (KeyValuePair<GameObject, int> pair in _layers.Where(p => p.Key != null))
            {
                pair.Key.layer = pair.Value;
            }
            _disabled.Clear();
            _layers.Clear();
            EndLoop(false);
            if (_muzzle != null && _muzzle.JetMaterial != _jetMaterial)
            {
                if (_muzzle.JetMaterial != null)
                {
                    Destroy(_muzzle.JetMaterial);
                }
                _muzzle.JetMaterial = _jetMaterial;
            }
            _muzzle = null;
            _jetMaterial = null;
            _chest = null;
            _kick = _kickSpeed = 0f;
            _hold = null;
            _blockedByPlayer = false;
            _gunAnimator = null;   // the pool resets the gun's animator (WeaponPrefab.ReturnToPool)
            _triggerHeld = false;
            _boltReloadUntil = -1f;
            if (_added != null)
            {
                Destroy(_added);
            }
            _added = null;
            _effects = null;
            _sound = null;
            _tail = null;
            _autoSound = false;
            _fireport = null;
            _marker = null;
            _frame = null;
            if (_model != null)
            {
                AssetPoolObject.ReturnToPool(_model);
            }
            _model = null;
        }

        private void OnDestroy()
        {
            // A load still running sees this and gives its model back.
            _state = State.Idle;
            PutAway();
        }

        private static Transform FindDeep(Transform root, string name)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                {
                    return t;
                }
            }
            return null;
        }
    }
}
