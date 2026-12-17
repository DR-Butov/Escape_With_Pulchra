using System.Collections.Generic;
using System.Linq;
using System.Text;
using Comfort.Common;
using EFT;
using EFT.Hideout;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Her in the hideout. There are no bots here, so she is her original ZZZ model on its own skeleton, without the
    /// mask (<see cref="HideoutModel"/>). She wanders, walking and standing with her own loops, and uses the spots her
    /// clips were made at (<see cref="HideoutWander"/>). Her face greets the player and answers his looks
    /// (<see cref="HideoutFace"/>).
    /// Logs what the hideout offers: areas, voice. Builds a navmesh for her, see <see cref="HideoutNavMesh"/>.
    /// </summary>
    internal class HideoutCompanion : MonoBehaviour
    {
        private const float SpawnDistance = 2f;
        private const float GroundProbeHeight = 1.5f;
        private const float GroundProbeDepth = 4f;
        private const float GreetingDelaySeconds = 2f;
        private const string GreetingGroup = "hideout_greeting";

        private GameWorld _world;
        private GameObject _her;
        private HideoutFace _face;
        private HideoutProps _props;
        private HideoutEyewear _eyewear;
        private HideoutRange _range;
        private float _greetAt = -1f;
        private readonly HideoutNavMesh _navMesh = new HideoutNavMesh();

        private void Update()
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            if (world != _world)
            {
                Remove();
                _world = world;
            }
            if (!(world is HideoutGameWorld) || world.MainPlayer == null)
            {
                return;
            }
            Player player = world.MainPlayer;
            // In the overview the game moves the player 500 m under the floor: wait until he walks in first person.
            if (player.GetComponent<HideoutPlayerOwner>()?.FirstPersonMode != true)
            {
                return;
            }
            if (_her == null)
            {
                Spawn(player);
                return;
            }
            if (_greetAt >= 0f && Time.time >= _greetAt)
            {
                _greetAt = -1f;
                if (_face != null)
                {
                    _face.Greet();
                }
                else
                {
                    CompanionVoice.PlayAt(GreetingGroup, HideoutModel.HeadPosition(_her));
                }
            }
            else if (_face != null && _greetAt < 0f)
            {
                _face.Watch(player.Position, Camera.main);
            }
            if (Input.GetKeyDown(Plugin.HideoutSpotKey.Value))
            {
                LogSpot(player);
            }
            _navMesh.Tick(player.Position);
            if (Input.GetKeyDown(Plugin.HideoutNavMeshKey.Value))
            {
                _navMesh.ToggleView(_her.transform.position);
            }
            _navMesh.UpdatePath(_her.transform.position);
        }

        private void OnDestroy()
        {
            _navMesh.Remove();
        }

        private void Spawn(Player player)
        {
            Vector3 forward = Flat(player.Transform.forward);
            Vector3 position = Ground(player.Position + forward * SpawnDistance, player.Position.y);
            // Her things, placed by the user per area level; shown even when her model fails.
            _props = HideoutProps.Create(Plugin.ModelFolder);
            // Her original ZZZ model, without the mask; the raid model is not used here.
            _her = HideoutModel.Create(Plugin.ModelFolder, out Dictionary<string, Transform> skeleton);
            if (_her == null)
            {
                // Logged by the model. Stay away until the next hideout visit rather than retry every frame.
                _her = new GameObject("PulchraHideoutFailed");
                return;
            }
            // Her ZZZ clips carry her hair, tail and coat bones; the raid physics is built for the raid skeleton.
            HideoutAnimation.Reload();
            IReadOnlyList<HideoutAnimation.Clip> clips = HideoutAnimation.Clips(Plugin.ModelFolder);
            HideoutAnimation.Clip walk = clips.FirstOrDefault(c => c.Name == HideoutAnimation.WalkClip);
            HideoutAnimation.Clip idle = clips.FirstOrDefault(c => c.Name == HideoutAnimation.IdleClip);
            // Spot sets: clips made at a place. Clips played in place (petting) and the range's own clips are not.
            List<HideoutAnimation.Clip> activities = clips
                .Where(c => !c.Loop && c.Anchored && !c.Name.StartsWith(HideoutRange.ClipPrefix, System.StringComparison.Ordinal))
                .ToList();
            var clipPlayer = _her.AddComponent<HideoutClipPlayer>();
            clipPlayer.Init(skeleton);
            _range = HideoutRange.Attach(_her, clipPlayer, skeleton, clips, Plugin.ModelFolder);
            bool range = _range != null && _range.Anchor(out _, out _);
            List<Vector3> anchors = activities.Select(c => c.AnchorPosition).ToList();
            if (range)
            {
                _range.Anchor(out Vector3 stand, out _);
                anchors.Add(stand);
            }
            _navMesh.Build(player, anchors.Distinct().ToList());
            Place(position, -forward);
            // She wanders over the navmesh and goes to the spots her clip sets were made at, if there are any.
            List<List<HideoutAnimation.Clip>> sets = HideoutAnimation.Sets(Plugin.ModelFolder, activities);
            var wander = _her.AddComponent<HideoutWander>();
            wander.Begin(_navMesh, clipPlayer, sets, walk, idle);
            if (range)
            {
                _range.Anchor(out Vector3 stand, out float yaw);
                wander.AddActivity("range", stand, yaw, _range.CanUse, _range.Run);
            }
            Transform head = skeleton.FirstOrDefault(p => p.Key.EndsWith("/" + HideoutModel.HeadBone)).Value;
            _face = HideoutFace.Attach(_her, head);
            if (_range != null)
            {
                _range.Face = _face;
            }
            wander.SetStarted += set => SetSounds(set, head);
            _eyewear = HideoutEyewear.Attach(_her, head);
            HideoutPet.Attach(_her, wander, _face, clips.FirstOrDefault(c => c.Name == HideoutAnimation.PetClip));
            Plugin.Log.LogInfo($"Hideout: walk {(walk != null ? "yes" : "none")}, idle {(idle != null ? "yes" : "none")}, {sets.Count} clip sets; she appears {SpawnDistance} m in front of the player");
            _greetAt = Time.time + GreetingDelaySeconds;
            SkinnedMeshRenderer renderer = _her.GetComponentInChildren<SkinnedMeshRenderer>();
            if (renderer != null && HideoutModel.UsesToon(renderer))
            {
                // Her toon shader takes its lights from the mod, see HideoutLights.
                HideoutLights.Attach(_her, renderer);
            }
            LogAreas();
        }

        private void Remove()
        {
            // First and on its own: the navmesh must never reach a raid.
            _navMesh.Remove();

            if (_eyewear != null)
            {
                // Back to the game's pool before her model, which holds it, is destroyed.
                _eyewear.Remove();
            }
            _eyewear = null;
            if (_range != null)
            {
                // Her gun, as her glasses, goes back to the pool before her model.
                _range.Remove();
            }
            _range = null;
            if (_her != null)
            {
                Destroy(_her);
                Plugin.Log.LogInfo("Hideout: left, her model removed");
            }
            if (_props != null)
            {
                Destroy(_props.gameObject);
            }
            _props = null;
            _her = null;
            _face = null;
            _greetAt = -1f;
        }

        private void Place(Vector3 position, Vector3 facing)
        {
            _her.transform.SetPositionAndRotation(position, Quaternion.LookRotation(Flat(facing), Vector3.up));
        }

        /// <summary>
        /// Sounds of a clip set: eating ("hideout_eat") for a clip named with the word Eat (Pulchra_Kitchen_Eat; words
        /// between underscores, so Heating is not one).
        /// </summary>
        private static void SetSounds(List<HideoutAnimation.Clip> set, Transform head)
        {
            bool eating = set.Any(c => c.Name.Split('_').Any(w => string.Equals(w, "Eat", System.StringComparison.OrdinalIgnoreCase)));
            if (eating && head != null)
            {
                CompanionVoice.PlayAt("hideout_eat", head.position);
            }
        }

        /// <summary>The player stands where she should be and faces where she should face. Logged against the nearest built area.</summary>
        private void LogSpot(Player player)
        {
            Vector3 position = player.Position;
            Vector3 forward = Flat(player.Transform.forward);
            float yaw = Quaternion.LookRotation(forward).eulerAngles.y;
            var text = new StringBuilder($"Hideout spot: position {Format(position)}, yaw {yaw:F0}");
            AreaData nearest = NearestArea(position);
            if (nearest != null)
            {
                Transform area = nearest._hideoutArea.transform;
                Vector3 local = area.InverseTransformPoint(position);
                float localYaw = Mathf.DeltaAngle(area.eulerAngles.y, yaw);
                text.Append($"; nearest area {nearest.Template.Type} level {nearest.CurrentLevel}, offset {Format(local)}, yaw {localYaw:F0}");
            }
            Plugin.Log.LogInfo(text.ToString());
            if (_her.GetComponentInChildren<SkinnedMeshRenderer>() != null)
            {
                Place(position, forward);
            }
        }

        private static AreaData NearestArea(Vector3 position)
        {
            if (!Singleton<HideoutRepresentation>.Instantiated)
            {
                return null;
            }
            AreaData nearest = null;
            float best = float.MaxValue;
            foreach (AreaData area in Singleton<HideoutRepresentation>.Instance.AreaDatas)
            {
                if (area?._hideoutArea == null || area.CurrentLevel <= 0)
                {
                    continue;
                }
                float distance = Vector3.Distance(area._hideoutArea.transform.position, position);
                if (distance < best)
                {
                    best = distance;
                    nearest = area;
                }
            }
            return nearest;
        }

        private static void LogAreas()
        {
            if (!Singleton<HideoutRepresentation>.Instantiated)
            {
                Plugin.Log.LogWarning("Hideout: no HideoutRepresentation");
                return;
            }
            var text = new StringBuilder("Hideout areas:");
            foreach (AreaData area in Singleton<HideoutRepresentation>.Instance.AreaDatas)
            {
                if (area == null)
                {
                    continue;
                }
                string where = area._hideoutArea != null ? Format(area._hideoutArea.transform.position) : "no object";
                text.Append($"\n  {area.Template.Type} level {area.CurrentLevel} at {where}");
            }
            Plugin.Log.LogInfo(text.ToString());
        }

        private static Vector3 Ground(Vector3 point, float fallbackY)
        {
            if (Physics.Raycast(point + Vector3.up * GroundProbeHeight, Vector3.down, out RaycastHit hit, GroundProbeDepth, LayersMaskController.HighPolyWithTerrainMask))
            {
                return hit.point;
            }
            point.y = fallbackY;
            return point;
        }

        private static Vector3 Flat(Vector3 direction)
        {
            direction.y = 0f;
            return direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.forward;
        }

        private static string Format(Vector3 v) => $"({v.x:F2}, {v.y:F2}, {v.z:F2})";
    }
}
