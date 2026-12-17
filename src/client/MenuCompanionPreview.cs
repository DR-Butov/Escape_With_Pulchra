using System.Collections.Generic;
using System.Threading;
using System.IO;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using SPT.Reflection.Utils;
using EFT.UI;
using EFT.UI.Matchmaker;
using EFT.UI.UI.Matchmaker;
using HarmonyLib;
using JsonType;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PulchraCompanion
{
    /// <summary>
    /// Her in the menus before a PMC raid. On the confirmation screen after the map is chosen she stands beside the
    /// player's model, in the standing pose her hideout clip sets end with. On the loading screen a row like the
    /// player's, with her name, her picture (ui/pulchra_avatar.png beside the plugin) and her rank mark
    /// (ui/pulchra_rank.png, optional), sits under his; its eye shows her gear.
    /// </summary>
    [HarmonyPatch]
    internal static class MenuCompanionPreview
    {
        public const string AvatarFile = "ui/pulchra_avatar.png";
        // Her own rank mark beside the level; without the file the player's stays.
        public const string RankFile = "ui/pulchra_rank.png";
        private static string HerName => Loc.Name;
        private const string RowName = "PulchraPartyRow";
        private const string HerAccountId = "pulchra_companion";
        private static PlayerEquipmentWindowContext _herWindow;
        private static DefaultUiButtonNewStyle _herEye;
        private static bool _opening;
        private static readonly Dictionary<string, (System.DateTime Written, Sprite Sprite)> Sprites =
            new Dictionary<string, (System.DateTime Written, Sprite Sprite)>();
        // The loading screen's panel is given the PMC profile even on a scav raid, so the side comes from the raid.
        private static bool _scavRaid;

        [HarmonyPatch(typeof(MatchmakerTimeHasCome), nameof(MatchmakerTimeHasCome.Show), typeof(IEftSession), typeof(RaidSettings), typeof(MatchmakerPlayersController))]
        [HarmonyPrefix]
        private static void LoadingShowing(RaidSettings raidSettings)
        {
            _scavRaid = raidSettings != null && raidSettings.Side == ESideType.Savage;
        }

        [HarmonyPatch(typeof(MatchMakerAcceptScreen), nameof(MatchMakerAcceptScreen.Show), typeof(IEftSession), typeof(RaidSettings), typeof(RaidSettings))]
        [HarmonyPostfix]
        private static void AcceptShown(MatchMakerAcceptScreen __instance, RaidSettings raidSettings)
        {
            // Shown only for a raid started from the menu, never on a transit.
            CompanionGear.NewRaidFromMenu();
            MatchMakerPlayerPreview preview = __instance._playerModelView;
            if (preview == null)
            {
                return;
            }
            PreviewKeeper keeper = preview.GetComponent<PreviewKeeper>() ?? preview.gameObject.AddComponent<PreviewKeeper>();
            keeper.View = preview._playerModelView;
            keeper.NamePanel = preview._namePanel;
            keeper.Screen = __instance.transform;
            keeper.GroupPreview = __instance._groupPreview;
            // She does not go on scav raids.
            keeper.enabled = raidSettings == null || raidSettings.Side != ESideType.Savage;
        }

        [HarmonyPatch(typeof(PartyInfoPanel), nameof(PartyInfoPanel.Show))]
        [HarmonyPostfix]
        private static void PartyShown(PartyInfoPanel __instance, Profile profile)
        {
            try
            {
                Transform container = __instance._playersContainer;
                if (container == null)
                {
                    return;
                }
                foreach (Transform old in container.Cast<Transform>().Where(t => t.name == RowName).ToList())
                {
                    Object.Destroy(old.gameObject);
                }
                if (_scavRaid || !Plugin.TakeAlong.Value)
                {
                    return;
                }
                PartyPlayerItem row = container.GetComponentsInChildren<PartyPlayerItem>(false)
                    .FirstOrDefault(r => r != __instance._playerItemTemplate && r.name != RowName);
                if (row == null)
                {
                    Plugin.Log.LogInfo("Menu: no player row on the loading screen to copy");
                    return;
                }
                MakeRow(row, container);
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"Menu: her row failed: {ex}");
            }
        }

        private static void MakeRow(PartyPlayerItem source, Transform container)
        {
            GameObject copy = Object.Instantiate(source.gameObject, container, false);
            copy.name = RowName;
            copy.transform.SetSiblingIndex(source.transform.GetSiblingIndex() + 1);
            var item = copy.GetComponent<PartyPlayerItem>();
            // Everything stays where it is in the player's row, so her picture and name sit right under his. What is
            // his alone (the member crown, the prestige mark) is made invisible, not switched off, which would close up
            // the row. The rank mark and level stay: her gear follows his level.
            Transform excludedLevel = item._levelPanel != null ? item._levelPanel.transform : null;
            Transform excludedName = item._chatSpecialIcon != null ? item._chatSpecialIcon.transform : null;
            DefaultUiButtonNewStyle eye = item._eyeButton;
            Transform excludedEye = eye != null ? eye.transform : null;
            if (item._chatSpecialIcon != null)
            {
                if (item._chatSpecialIcon._specialLabel != null)
                {
                    item._chatSpecialIcon._specialLabel.text = HerName;
                    item._chatSpecialIcon._specialLabel.color = Color.white;
                }
                // The crown is switched off, so her name starts where it stood; this closes up only the name's own
                // group, not the row.
                if (item._chatSpecialIcon._icon != null)
                {
                    item._chatSpecialIcon._icon.gameObject.SetActive(false);
                }
                Invisible(item._chatSpecialIcon._iconPrestige);
            }
            Image rank = item._levelPanel != null ? item._levelPanel._icon : null;
            Sprite rankSprite = rank != null ? LoadSprite(RankFile, "rank mark") : null;
            if (rankSprite != null)
            {
                rank.sprite = rankSprite;
                rank.color = Color.white;
                rank.preserveAspect = true;
            }
            Object.Destroy(item);
            foreach (Selectable selectable in copy.GetComponentsInChildren<Selectable>(true))
            {
                if (excludedEye == null || !selectable.transform.IsChildOf(excludedEye))
                {
                    selectable.interactable = false;
                }
            }
            if (eye != null)
            {
                // The copy has its own click event, empty; it opens her gear as the player's eye opens a member's.
                // Available when the game makes the player's available (once the raid can still be left).
                eye.gameObject.SetActive(true);
                eye.SetAvailability(false);
                eye.UpdateState();
                eye.OnClick.Subscribe(ToggleHerEquipment);
                _herEye = eye;
            }

            // Her picture goes where the player's avatar is: the square image that is none of the above.
            bool Excluded(Transform t) =>
                (excludedLevel != null && t.IsChildOf(excludedLevel)) || (excludedName != null && t.IsChildOf(excludedName))
                || (excludedEye != null && t.IsChildOf(excludedEye));
            var images = copy.GetComponentsInChildren<Image>(true).Where(i => !Excluded(i.transform) && i.sprite != null).ToList();
            Image avatar = images.FirstOrDefault(i => Named(i.name))
                ?? images.Where(i => Square(i.rectTransform) && i.rectTransform.rect.width >= 16f).OrderBy(i => i.rectTransform.rect.width).FirstOrDefault();
            Plugin.Log.LogInfo($"Menu: her row added; images [{string.Join("; ", images.Select(i => $"{i.name} {i.rectTransform.rect.width:F0}x{i.rectTransform.rect.height:F0} '{i.sprite?.name}'"))}], picture into '{avatar?.name}'");
            Sprite picture = LoadSprite(AvatarFile, "picture");
            if (avatar != null && picture != null)
            {
                avatar.sprite = picture;
                avatar.color = Color.white;
                avatar.preserveAspect = true;
            }
        }

        private static void Invisible(Component part)
        {
            if (part == null)
            {
                return;
            }
            CanvasGroup group = part.gameObject.GetComponent<CanvasGroup>() ?? part.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false;
        }

        [HarmonyPatch(typeof(PartyInfoPanel), nameof(PartyInfoPanel.SetEquipmentViewClicksAvailable))]
        [HarmonyPostfix]
        private static void EyesAvailable(bool available)
        {
            if (_herEye != null)
            {
                _herEye.SetAvailability(available);
            }
        }

        /// <summary>The loading screen closes: her gear window goes with it.</summary>
        [HarmonyPatch(typeof(PartyInfoPanel), nameof(PartyInfoPanel.Close))]
        [HarmonyPrefix]
        private static void PartyClosing()
        {
            _herEye = null;
            CloseHerEquipment();
        }

        /// <summary>The copy of her gear her loading-screen window shows, while it is open: its secure slot is hidden.</summary>
        public static Item ViewedGear { get; private set; }

        private static void CloseHerEquipment()
        {
            PlayerEquipmentWindowContext window = _herWindow;
            _herWindow = null;
            window?.Close();
        }

        /// <summary>
        /// The game's window for a group member's gear, shown for her: a copy of the gear window's gear (the window
        /// moves what it shows into an inventory of its own), her name, and her health from the server mod.
        /// </summary>
        private static async void ToggleHerEquipment()
        {
            if (_herWindow != null)
            {
                CloseHerEquipment();
                return;
            }
            if (_opening)
            {
                return;
            }
            _opening = true;
            try
            {
                Profile profile = ClientAppUtils.GetMainApp()?.Session?.Profile;
                InventoryEquipment gear = GearProbe.Find(profile?.Inventory);
                if (profile == null || gear == null)
                {
                    Plugin.Log.LogInfo("Menu: no gear item of hers to show");
                    return;
                }
                Dictionary<EBodyPart, CompanionHealth.Part> parts = await CompanionHealth.Fetch();
                Profile.HealthInfo mine = profile.Health;
                var health = new Profile.HealthInfo
                {
                    Energy = mine.Energy,
                    Hydration = mine.Hydration,
                    Temperature = mine.Temperature,
                    Poison = mine.Poison
                };
                foreach (KeyValuePair<EBodyPart, float> pair in CompanionDirector.BodyPartHealth)
                {
                    CompanionHealth.Part part = parts != null && parts.TryGetValue(pair.Key, out CompanionHealth.Part p) ? p : null;
                    health.BodyParts[pair.Key] = new Profile.HealthInfo.BodyPartInfo
                    {
                        Health = new Profile.HealthInfo.ValueInfo
                        {
                            Current = part?.Current ?? pair.Value,
                            Minimum = 0f,
                            Maximum = part?.Max ?? pair.Value
                        }
                    };
                }
                var info = new PlayerInfo
                {
                    Nickname = HerName,
                    Side = profile.Info.Side,
                    Level = profile.Info.Level,
                    MemberCategory = EMemberCategory.Default,
                    SelectedMemberCategory = EMemberCategory.Default,
                    Health = health
                };
                var member = new GroupPlayer
                {
                    AccountId = HerAccountId,
                    Id = HerAccountId,
                    Info = info,
                    // The same ids: insurance marks go by item id, and fresh ids showed nothing insured (user, 2026-11-20).
                    PlayerVisualRepresentation = new PlayerVisualRepresentation(info, profile.Customization, gear.CloneItemWithSameId())
                };
                // Clicked again, or the screen gone, while her health was asked for.
                if (_herWindow != null || ItemUiContext.Instance == null || _herEye == null || !_herEye.isActiveAndEnabled)
                {
                    return;
                }
                Item viewed = member.PlayerVisualRepresentation.Equipment;
                ViewedGear = viewed;
                PlayerEquipmentWindowContext window = ItemUiContext.Instance.ShowPlayerEquipmentWindow(member, profile);
                _herWindow = window;
                window.OnClose += () =>
                {
                    if (_herWindow == window)
                    {
                        _herWindow = null;
                    }
                    if (ViewedGear == viewed)
                    {
                        ViewedGear = null;
                    }
                };
                Plugin.Log.LogInfo($"Menu: her gear window shown, health {(parts != null ? "from the server" : "unknown, full")}");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"Menu: her gear window failed: {ex}");
            }
            finally
            {
                _opening = false;
            }
        }

        private static bool Named(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("avatar") || n.Contains("portrait") || n.Contains("face") || n.Contains("photo") || n.Contains("side");
        }

        private static bool Square(RectTransform rect) =>
            rect.rect.height > 0f && Mathf.Abs(rect.rect.width / rect.rect.height - 1f) < 0.15f;

        /// <summary>
        /// A picture beside the plugin (PNG or JPG), loaded again only when the file changes, so a new one shows on the
        /// next loading screen without a restart. Null when there is none.
        /// </summary>
        private static Sprite LoadSprite(string file, string what)
        {
            string path = Path.Combine(Path.GetDirectoryName(Plugin.ModelFolder), file);
            if (!File.Exists(path))
            {
                Plugin.Log.LogInfo($"Menu: no {what} at {path}");
                return null;
            }
            System.DateTime written = File.GetLastWriteTimeUtc(path);
            if (Sprites.TryGetValue(path, out (System.DateTime Written, Sprite Sprite) known) && known.Written == written)
            {
                return known.Sprite;
            }
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!texture.LoadImage(File.ReadAllBytes(path)))
            {
                Plugin.Log.LogWarning($"Menu: {path} is not a PNG or JPG");
                Object.Destroy(texture);
                return null;
            }
            texture.filterMode = FilterMode.Bilinear;
            if (known.Sprite != null)
            {
                Object.Destroy(known.Sprite.texture);
                Object.Destroy(known.Sprite);
            }
            Sprite sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
            Sprites[path] = (written, sprite);
            Plugin.Log.LogInfo($"Menu: her {what} {texture.width}x{texture.height} from {path}");
            return sprite;
        }
    }

    /// <summary>
    /// Keeps her beside the player on the confirmation screen, for as long as his model is there: a second menu body
    /// loaded the way the game loads his, wearing her gear from the gear window and breathing as his does, with her
    /// model put on it as in raid.
    /// </summary>
    internal class PreviewKeeper : MonoBehaviour
    {
        private const float SideOffset = -1.0f;
        // The preview camera draws into a texture shown by a picture as wide as the player alone; the picture and the
        // texture are widened together about the centre, which keeps the models' size and shows more to the sides.
        private const float WidenFactor = 2f;

        public PlayerModelView View;
        public PlayerNamePanel NamePanel;
        public Transform Screen;
        public MatchMakerGroupPreview GroupPreview;
        // With PitFireTeam: in units from the player, used until it can be measured.
        private const float BesideTeamOffset = -2.2f;
        private Quaternion _herRotation = Quaternion.identity;
        private Vector4 _picturePadding;
        private TakeAlongSwitch _switch;
        private RawImage _modelImage;
        private float _nextImageSearch;
        private PlayerModelLoader _loader;
        private CancellationTokenSource _loading;
        // The player's body she was placed beside, compared by reference: a destroyed body equals null in Unity's sense.
        private PlayerBody _body;
        // Her own body's root under the view, hidden until placed.
        private Transform _herRoot;
        private bool _placed;
        private bool _spawnStarted;
        private bool _herLoaded;
        private float _enabledAt;
        private Camera _camera;
        private RectTransform _picture;
        private Vector2 _pictureSize;
        private Vector2 _picturePosition;

        /// <summary>
        /// Widens the picture showing the preview camera once while she is shown. The game's CameraImage on it makes
        /// a texture to the picture's new size by itself, so the models keep their proportions.
        /// </summary>
        private void LateUpdate()
        {
            PlaceSwitch();
            // Left wide while she is only switched off: the picture need not be made anew.
            if (_loader?.PlayerBody == null || (!_placed && Plugin.TakeAlong.Value))
            {
                RestoreCamera();
                return;
            }
            if (_picture != null || !_placed)
            {
                return;
            }
            RawImage image = _modelImage;
            if (image == null)
            {
                return;
            }
            RectTransform rect = image.rectTransform;
            float factor = WidenFor(rect);
            _picture = rect;
            _pictureSize = rect.sizeDelta;
            _picturePosition = rect.anchoredPosition;
            float width = rect.rect.width;
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width * factor);
            // Widened about its centre whatever its pivot.
            rect.anchoredPosition = _picturePosition + new Vector2((rect.pivot.x - 0.5f) * width * (factor - 1f), 0f);
            // Clicks only where the picture was: the wider one lies over the other members.
            _picturePadding = image.raycastPadding;
            float side = (rect.rect.width - width) / 2f;
            image.raycastPadding = _picturePadding + new Vector4(side, 0f, side, 0f);
            Plugin.Log.LogInfo($"Menu: preview picture '{image.name}' widened from {width:F0} to {rect.rect.width:F0} px");
        }

        /// <summary>The switch under her place, level with the player's name, shown whether or not she stands there.</summary>
        private void PlaceSwitch()
        {
            if (_modelImage == null || _modelImage.texture == null || _camera == null || _camera.targetTexture != _modelImage.texture)
            {
                if (Time.unscaledTime < _nextImageSearch)
                {
                    return;
                }
                _nextImageSearch = Time.unscaledTime + 0.2f;
                int bit = 1 << LayersMaskController.WeaponPreview;
                // The view's own: every other member of the group has one too.
                List<Camera> cameras = Camera.allCameras.Where(c => c.enabled && (c.cullingMask & bit) != 0 && c.cullingMask != ~0).ToList();
                Camera camera = cameras.FirstOrDefault(c => View != null && c.transform.IsChildOf(View.transform)) ?? cameras.FirstOrDefault();
                RenderTexture texture = camera != null ? camera.targetTexture : null;
                RawImage image = texture == null ? null : FindObjectsOfType<RawImage>().FirstOrDefault(r => r.texture == texture);
                if (image == null)
                {
                    return;
                }
                _camera = camera;
                _modelImage = image;
            }
            PlayerBody body = View != null ? View.PlayerBody : null;
            if (body == null || !body.transform.IsChildOf(View.transform) || Screen == null)
            {
                return;
            }
            Transform root = RootOf(body);
            float offset = SideOffsetNow(root, out _, out _);
            Vector3 at = At(root, offset);
            if (_placed && _herRoot != null && PitFireTeamCompat.Present)
            {
                StandBesideTeam(root, offset);
            }
            Vector3 seen = _camera.WorldToViewportPoint(at);
            var corners = new Vector3[4];
            _modelImage.rectTransform.GetWorldCorners(corners);
            Vector3 position = Vector3.LerpUnclamped(corners[0], corners[3], seen.x);
            TMP_Text name = NamePanel != null ? NamePanel.GetComponentInChildren<TMP_Text>() : null;
            position.y = name != null
                ? name.transform.TransformPoint(name.textBounds.center).y
                : Vector3.LerpUnclamped(corners[0], corners[1], seen.y).y;
            if (_switch == null)
            {
                _switch = TakeAlongSwitch.Create(Screen, name);
                Plugin.Log.LogInfo($"Menu: her switch at {position}, the picture from {corners[0]} to {corners[2]}, she is at {seen.x:F2} of it");
            }
            _switch.transform.position = position;
            _switch.transform.SetAsLastSibling();
            if (!_switch.gameObject.activeSelf)
            {
                _switch.gameObject.SetActive(true);
            }
        }

        private static Vector3 At(Transform playerRoot, float offset) =>
            playerRoot.parent.TransformPoint(playerRoot.localPosition + playerRoot.localRotation * new Vector3(offset, 0f, 0f));

        private float ScreenX(Vector3 point, Vector3[] corners) =>
            Vector3.LerpUnclamped(corners[0], corners[3], _camera.WorldToViewportPoint(point).x).x;

        /// <summary>
        /// How far from the player she stands. With PitFireTeam, right of its last possible member, one member's spacing
        /// further. Also that distance on the screen, and the spacing (both 0 when not measured).
        /// </summary>
        private float SideOffsetNow(Transform playerRoot, out float distance, out float spacing)
        {
            distance = 0f;
            spacing = 0f;
            if (!PitFireTeamCompat.Present)
            {
                return SideOffset;
            }
            if (_camera == null || _modelImage == null || GroupPreview == null)
            {
                return BesideTeamOffset;
            }
            List<float> members = GroupPreview._comradesPositions.Where(m => m != null)
                .Select(m => (RectTransform)m.transform).Select(m => m.TransformPoint(m.rect.center).x).OrderBy(x => x).ToList();
            if (members.Count < 2)
            {
                return BesideTeamOffset;
            }
            var corners = new Vector3[4];
            _modelImage.rectTransform.GetWorldCorners(corners);
            float player = ScreenX(At(playerRoot, 0f), corners);
            float unit = ScreenX(At(playerRoot, -1f), corners) - player;
            float gap = members[members.Count - 1] - members[members.Count - 2];
            float target = members[members.Count - 1] + gap;
            Canvas canvas = _modelImage.canvas;
            if (canvas != null)
            {
                var edges = new Vector3[4];
                ((RectTransform)canvas.rootCanvas.transform).GetWorldCorners(edges);
                target = Mathf.Min(target, edges[3].x - gap * 0.6f);
            }
            if (unit <= 0f || gap <= 0f || target <= player)
            {
                return BesideTeamOffset;
            }
            distance = target - player;
            spacing = gap;
            return -distance / unit;
        }

        private float WidenFor(RectTransform picture)
        {
            if (!PitFireTeamCompat.Present)
            {
                return WidenFactor;
            }
            SideOffsetNow(RootOf(View.PlayerBody), out float distance, out float spacing);
            var corners = new Vector3[4];
            picture.GetWorldCorners(corners);
            float width = corners[3].x - corners[0].x;
            return distance > 0f && width > 0f ? Mathf.Clamp(2f * (distance + spacing * 0.8f) / width, WidenFactor, 5f) : 3.2f;
        }

        /// <summary>So far to the side she is turned to the camera as much as the player is, or she would be seen from her side.</summary>
        private void StandBesideTeam(Transform playerRoot, float offset)
        {
            Vector3 position = At(playerRoot, offset);
            if ((position - _herRoot.position).sqrMagnitude < 0.0001f)
            {
                return;
            }
            _herRoot.position = position;
            Vector3 fromPlayer = _camera.transform.position - playerRoot.position;
            Vector3 fromHer = _camera.transform.position - position;
            fromPlayer.y = 0f;
            fromHer.y = 0f;
            _herRoot.localRotation = _herRotation;
            _herRoot.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(fromPlayer, fromHer, Vector3.up), Vector3.up) * _herRoot.rotation;
            Plugin.Log.LogInfo($"Menu: she stands beside the team, {offset:F2} from the player");
        }

        private Transform RootOf(PlayerBody body)
        {
            Transform root = body.transform;
            while (root.parent != null && root.parent != View.transform)
            {
                root = root.parent;
            }
            return root;
        }

        private void RestoreCamera()
        {
            if (_picture != null)
            {
                _picture.GetComponent<RawImage>().raycastPadding = _picturePadding;
                _picture.sizeDelta = _pictureSize;
                _picture.anchoredPosition = _picturePosition;
            }
            _picture = null;
        }

        private void Update()
        {
            if (View == null)
            {
                return;
            }
            // Her body loaded and then destroyed with the view's content (the view reloading): load her again.
            if (_herLoaded && _herRoot == null)
            {
                DestroyHer();
                _spawnStarted = false;
            }
            // Her body loads at once, alongside the player's, not after his (it showed seconds late; user, 2026-11-23).
            if (!_spawnStarted)
            {
                _spawnStarted = true;
                _enabledAt = Time.unscaledTime;
                Spawn();
            }
            PlayerBody body = View.PlayerBody;
            // The loader sets the body before it is parented and switched on: wait until it stands in the view.
            bool standing = body != null && body.transform.IsChildOf(View.transform) && body.gameObject.activeInHierarchy;
            if (!standing)
            {
                if (_placed)
                {
                    Hide();
                }
                return;
            }
            if (!ReferenceEquals(body, _body))
            {
                _body = body;
                _placed = false;
            }
            if (!Plugin.TakeAlong.Value)
            {
                if (_placed)
                {
                    Hide();
                }
                return;
            }
            if (!_placed && _herRoot != null)
            {
                Place(body);
            }
        }

        /// <summary>His body went (or is being reloaded): she waits hidden until it stands again.</summary>
        private void Hide()
        {
            _body = null;
            _placed = false;
            if (_herRoot != null)
            {
                _herRoot.gameObject.SetActive(false);
            }
        }

        /// <summary>Beside the player, wherever his body stands in the view.</summary>
        private void Place(PlayerBody playerBody)
        {
            Transform playerRoot = RootOf(playerBody);
            _herRoot.localPosition = playerRoot.localPosition + playerRoot.localRotation * new Vector3(SideOffset, 0f, 0f);
            _herRoot.gameObject.SetActive(true);
            _placed = true;
            Plugin.Log.LogInfo($"Menu: she stands beside the player at {_herRoot.localPosition}, {Time.unscaledTime - _enabledAt:F1} s after the screen showed");
        }

        private void OnDisable()
        {
            DestroyHer();
            RestoreCamera();
            _camera = null;
            _modelImage = null;
            if (_switch != null)
            {
                _switch.gameObject.SetActive(false);
            }
            _body = null;
            _spawnStarted = false;
        }

        private void OnDestroy() => DestroyHer();

        private async void Spawn()
        {
            Profile profile = ClientAppUtils.GetMainApp()?.Session?.Profile;
            InventoryEquipment gear = GearProbe.Find(profile?.Inventory);
            if (profile == null || gear == null)
            {
                Plugin.Log.LogInfo("Menu: no gear item of hers, nobody beside the player");
                return;
            }
            // Loaded off to the side and kept hidden; Place puts her beside the player once his body stands.
            Vector3 position = new Vector3(SideOffset, 0f, 0f);
            // The player's own body customisation: it is hidden under her model anyway.
            var visual = new PlayerVisualRepresentation(profile.GetVisualEquipmentState(false).Info, profile.Customization, gear);
            var loader = new PlayerModelLoader();
            var loading = new CancellationTokenSource();
            _loader = loader;
            _loading = loading;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                await loader.Load(visual, null, 0f, ThirdPersonCustomizationFilter.Default, null, loading.Token, position,
                    View.transform, LayersMaskController.WeaponPreview, true);
            }
            catch (System.Exception ex)
            {
                if (!loading.IsCancellationRequested)
                {
                    Plugin.Log.LogWarning($"Menu: her body did not load: {ex.Message}");
                }
                loader.Clear();
                return;
            }
            if (loading.IsCancellationRequested || _loader != loader || loader.PlayerBody == null)
            {
                loader.Clear();
                return;
            }
            Transform root = loader.PlayerBody.transform;
            while (root.parent != null && root.parent != View.transform)
            {
                root = root.parent;
            }
            long bodyMs = watch.ElapsedMilliseconds;
            GameObject model = CompanionModel.ApplyToMenuBody(loader.PlayerBody, Plugin.ModelFolder);
            long modelMs = watch.ElapsedMilliseconds - bodyMs;
            _herRoot = root;
            _herRotation = root.localRotation;
            _herLoaded = true;
            _placed = false;
            // The loader set her weapon pose on the animator once; switched off and on it would fall back to the
            // controller's defaults without this, as the game keeps it for its pooled fighters.
            foreach (Animator animator in root.GetComponentsInChildren<Animator>(true))
            {
                animator.keepAnimatorStateOnDisable = true;
            }
            root.gameObject.SetActive(false);
            Plugin.Log.LogInfo($"Menu: her body loaded in her gear in {bodyMs} ms, model {(model != null ? "on" : "failed, plain body")} in {modelMs} ms, "
                + $"the player's body {(View.PlayerBody != null && View.PlayerBody.gameObject.activeInHierarchy ? "already standing" : "not standing yet")}");
        }

        private void DestroyHer()
        {
            _herRoot = null;
            _herLoaded = false;
            _placed = false;
            _loading?.Cancel();
            _loading = null;
            _loader?.Clear();
            _loader = null;
        }
    }
}
