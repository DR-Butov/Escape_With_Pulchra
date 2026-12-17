using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.LanguageExtensions;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using JsonType;
using SPT.Reflection.Utils;
using UnityEngine;
using UnityEngine.UI;

namespace PulchraCompanion
{
    /// <summary>
    /// Her health in her gear window, where the player's own would be: each part's hit points, with the Therapist's
    /// treatment for roubles from the stash, and a medkit (or, for a destroyed part, a surgical kit) from the stash.
    /// The money goes by the game's own treatment operation, so the stash shown stays right; the healing itself is the
    /// server mod's. The state is fetched when the window opens and every half minute, regeneration included.
    /// </summary>
    internal class MenuHealthPanel : MonoBehaviour
    {
        private const float RefreshSeconds = 30f;
        private const string RoublesTemplate = "5449016a4bdc2d6f028b456f";
        private const string TherapistId = "54cb57776803fa99248b456e";
        private const float Width = 430f;
        private const float RowHeight = 30f;
        private const float RaiseBy = 40f;



        private Dictionary<EBodyPart, CompanionHealth.Part> _state;
        private bool _wasOpen;
        private float _nextRefreshAt;
        private bool _busy;
        private int _version;
        private string _message = "";
        private GUIStyle _label;
        private GUIStyle _title;
        private GUIStyle _button;
        private Texture2D _white;

        private void Update()
        {
            bool open = CompanionGearScreen.IsOpen;
            if (open && (!_wasOpen || Time.time >= _nextRefreshAt))
            {
                _nextRefreshAt = Time.time + RefreshSeconds;
                Refresh();
            }
            if (!open)
            {
                _gearScroll = null;
                _gearScrollSoughtAt = -1f;
                _scrollLogged = false;
            }
            if (open && !_wasOpen)
            {
                _openedAt = Time.unscaledTime;
            }
            _wasOpen = open;
        }

        private async void Refresh()
        {
            if (_busy)
            {
                return;
            }
            int version = ++_version;
            Dictionary<EBodyPart, CompanionHealth.Part> state = await CompanionHealth.Fetch();
            // A treatment that finished meanwhile has the newer state.
            if (version != _version)
            {
                return;
            }
            if (state != null)
            {
                _state = state;
            }
            else if (_state == null)
            {
                _message = Loc.T("server_no_answer");
            }
        }

        private void OnGUI()
        {
            if (!CompanionGearScreen.IsOpen || (_state == null && _message == ""))
            {
                return;
            }
            EnsureStyles();
            Rect area = Area(out Rect clip);
            // Clipped to the gear list's view, as her rig and backpack are, when it scrolls away under the top.
            bool clipped = clip.width > 0f;
            if (clipped)
            {
                GUI.BeginGroup(clip);
                area.position -= clip.position;
            }
            try
            {
                // A click on the part of the panel scrolled out of view must not reach its buttons.
                Event current = Event.current;
                bool hiddenClick = clipped && current.isMouse && !clip.Contains(current.mousePosition + clip.position);
                if (!hiddenClick)
                {
                    Draw(area);
                }
            }
            finally
            {
                if (clipped)
                {
                    GUI.EndGroup();
                }
            }
        }

        private void Draw(Rect area)
        {
            bool collapsed = Plugin.HealthPanelCollapsed;
            if (collapsed && _state != null)
            {
                area.height = 40f;
            }
            if (_state == null)
            {
                GUI.Label(new Rect(area.x + 12f, area.y + 10f, area.width - 24f, 26f), _message, _title);
                return;
            }
            GUI.color = new Color(0.04f, 0.05f, 0.05f, 0.92f);
            GUI.DrawTexture(area, _white);
            GUI.color = Color.white;
            float y = area.y + 10f;
            float total = _state.Values.Sum(p => p.Current), max = _state.Values.Sum(p => p.Max);
            // The title folds the panel away, so it does not cover her rig and pockets; the choice is remembered.
            if (GUI.Button(new Rect(area.x + 6f, y - 4f, area.width - 12f, 30f), $"{(collapsed ? "▶" : "▼")}  {Loc.T("menu_health_title")}   {total:F0}/{max:F0}", _title))
            {
                Plugin.HealthPanelCollapsed = !collapsed;
            }
            if (collapsed)
            {
                return;
            }
            y += 34f;
            List<Item> stash = StashItems();
            foreach (EBodyPart part in CompanionHealth.Parts)
            {
                if (_state.TryGetValue(part, out CompanionHealth.Part health))
                {
                    DrawPart(new Rect(area.x + 12f, y, area.width - 24f, RowHeight), part, health, stash);
                    y += RowHeight + 6f;
                }
            }
            y += 6f;
            int all = CompanionHealth.Parts.Where(_state.ContainsKey).Sum(p => Cost(_state[p]));
            int money = Money(stash).Sum(m => m.StackObjectsCount);
            GUI.enabled = !_busy && all > 0 && money >= all;
            if (GUI.Button(new Rect(area.x + 12f, y, area.width - 24f, 30f), all > 0 ? Loc.T("heal_all", ("cost", all.ToString("N0"))) : Loc.T("healthy"), _button))
            {
                Treat(CompanionHealth.Parts.Where(p => _state.ContainsKey(p) && Cost(_state[p]) > 0).ToList(), all, stash);
            }
            GUI.enabled = true;
            y += 36f;
            GUI.Label(new Rect(area.x + 12f, y, area.width - 24f, 22f), $"{Loc.T("in_stash", ("money", money.ToString("N0")))}   {_message}", _label);
        }

        private void DrawPart(Rect row, EBodyPart part, CompanionHealth.Part health, List<Item> stash)
        {
            bool destroyed = health.Current <= 0f;
            float nameWidth = 128f, barWidth = 110f, gap = 6f;
            GUI.Label(new Rect(row.x, row.y + 5f, nameWidth, 20f), Loc.BodyPart(part), _label);
            var bar = new Rect(row.x + nameWidth, row.y + 6f, barWidth, 18f);
            GUI.color = new Color(0.02f, 0.03f, 0.03f, 1f);
            GUI.DrawTexture(bar, _white);
            float share = health.Max > 0f ? Mathf.Clamp01(health.Current / health.Max) : 0f;
            GUI.color = destroyed ? new Color(0.3f, 0.05f, 0.05f, 1f) : share < 0.25f ? new Color(0.7f, 0.08f, 0.05f, 1f) : share < 0.5f ? new Color(0.75f, 0.55f, 0f, 1f) : new Color(0f, 0.52f, 0.05f, 1f);
            GUI.DrawTexture(new Rect(bar.x, bar.y, destroyed ? bar.width : bar.width * share, bar.height), _white);
            GUI.color = Color.white;
            GUI.Label(bar, destroyed ? Loc.T("part_destroyed") : $"{health.Current:F0}/{health.Max:F0}", _label);

            float x = bar.xMax + gap;
            int cost = Cost(health);
            GUI.enabled = !_busy && cost > 0 && Money(stash).Sum(m => m.StackObjectsCount) >= cost;
            if (GUI.Button(new Rect(x, row.y + 2f, 96f, 26f), cost > 0 ? $"{cost:N0} ₽" : "—", _button))
            {
                Treat(new List<EBodyPart> { part }, cost, stash);
            }
            x += 96f + gap;
            Item medicine = destroyed ? SurgicalKits(stash).FirstOrDefault() : MedKits(stash).OrderBy(Resource).FirstOrDefault();
            GUI.enabled = !_busy && medicine != null && (destroyed || health.Current < health.Max);
            if (GUI.Button(new Rect(x, row.y + 2f, row.xMax - x, 26f), destroyed ? Loc.T("surgery") : Loc.T("medkit"), _button))
            {
                UseMedicine(medicine, part);
            }
            GUI.enabled = true;
        }

        /// <summary>The Therapist's price: missing hit points, or a destroyed part's whole maximum.</summary>
        private static int Cost(CompanionHealth.Part health) =>
            Mathf.CeilToInt((health.Current <= 0f ? health.Max : Mathf.Max(0f, health.Max - health.Current)) * CompanionHealth.HealthPointPrice);

        private async void Treat(List<EBodyPart> parts, int cost, List<Item> stash)
        {
            if (parts.Count == 0 || !(ClientAppUtils.GetMainApp()?.Session is IEftSession session))
            {
                return;
            }
            var payment = new List<ItemToHandover>();
            int left = cost;
            foreach (Item money in Money(stash).OrderBy(m => m.StackObjectsCount))
            {
                if (left <= 0)
                {
                    break;
                }
                int take = Math.Min(left, money.StackObjectsCount);
                payment.Add(new ItemToHandover(money.Id.ToString(), take));
                left -= take;
            }
            if (left > 0)
            {
                _message = Loc.T("no_money");
                return;
            }
            _busy = true;
            _version++;
            try
            {
                // The game's own paid treatment, with nothing of the player's to heal: only the money moves. Sent at
                // once, not queued, and she is healed only once the server has taken the money.
                var paid = new TaskCompletionSource<IResult>();
                var operation = new RestoreHealthOperationParams<string, string, List<ItemToHandover>, HealthTreatmentData, int>(
                    "RestoreHealth", TherapistId, payment, new HealthTreatmentData(), DateTimeExtensions.UtcNowUnixInt);
                session.SendOperationRightNow(operation, result => paid.TrySetResult(result));
                IResult answer = await paid.Task;
                if (answer == null || answer.Failed)
                {
                    _message = Loc.T("therapist_refused");
                    Plugin.Log.LogWarning($"Health: the Therapist's payment failed: {answer?.Error}");
                    return;
                }
                Dictionary<EBodyPart, CompanionHealth.Part> state = await CompanionHealth.Heal(parts);
                if (state == null)
                {
                    // Paid, yet not healed: once more, since healing to full is the same however often it is done.
                    state = await CompanionHealth.Heal(parts);
                }
                if (state == null)
                {
                    _message = Loc.T("therapist_unhealed", ("cost", cost.ToString("N0")));
                    Plugin.Log.LogError($"Health: the Therapist was paid {cost} roubles, but the server did not heal her {string.Join(", ", parts)}");
                    return;
                }
                _state = state;
                _message = Loc.T("therapist_paid", ("cost", cost.ToString("N0")));
                Plugin.Log.LogInfo($"Health: the Therapist treated her {string.Join(", ", parts)} for {cost} roubles");
            }
            catch (Exception ex)
            {
                _message = Loc.T("heal_failed");
                Plugin.Log.LogError($"Health: treatment failed: {ex}");
            }
            finally
            {
                _busy = false;
            }
        }

        private async void UseMedicine(Item medicine, EBodyPart part)
        {
            if (medicine == null)
            {
                return;
            }
            _busy = true;
            try
            {
                CompanionHealth.MedicineResult result = await CompanionHealth.UseMedicine(medicine.Id.ToString(), part);
                if (result.State != null)
                {
                    _state = result.State;
                }
                if (!result.Ok)
                {
                    _message = result.Message;
                    return;
                }
                // The server has changed its copy; the client's follows, so the stash shows the same.
                MedKitComponent kit = medicine.GetItemComponent<MedKitComponent>();
                if (result.Removed)
                {
                    RemoveLocally(medicine);
                }
                else if (kit != null)
                {
                    kit.HpResource = result.Left;
                    medicine.RaiseRefreshEvent();
                }
                _message = $"{medicine.ShortName.Localized()}: {Loc.BodyPart(part).ToLowerInvariant()}";
            }
            finally
            {
                _busy = false;
            }
        }

        private static void RemoveLocally(Item item)
        {
            try
            {
                var app = ClientAppUtils.GetMainApp();
                var menu = Traverse.Create(app).Field("_menuOperation").GetValue<object>();
                InventoryController controller = Traverse.Create(menu).Property("InventoryController").GetValue<InventoryController>();
                var removed = ItemManipulator.Remove(item, controller, simulate: false);
                if (removed.Failed)
                {
                    Plugin.Log.LogWarning($"Health: used-up {item.ShortName.Localized()} stays shown until a restart: {removed.Error}");
                    return;
                }
                // As the game does for items the server deleted, so the stash view drops it.
                removed.Value.RaiseEvents(controller, CommandStatus.Begin);
                removed.Value.RaiseEvents(controller, CommandStatus.Succeed);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Health: used-up item stays shown until a restart: {ex.Message}");
            }
        }

        private static List<Item> StashItems() =>
            ClientAppUtils.GetMainApp()?.Session?.Profile?.Inventory?.Stash?.GetAllItems().ToList() ?? new List<Item>();

        private static IEnumerable<Item> Money(List<Item> stash) => stash.Where(i => i.StringTemplateId == RoublesTemplate);

        private static float Resource(Item item) => item.GetItemComponent<MedKitComponent>()?.HpResource ?? 0f;

        private static IEnumerable<Item> MedKits(List<Item> stash) =>
            stash.Where(i => i is Meds && i.Template is MedKitTemplate && Resource(i) > 0f);

        private static IEnumerable<Item> SurgicalKits(List<Item> stash) =>
            stash.Where(i => i is Meds && i.Template is MedsTemplate t && t.DamageEffects != null
                && t.DamageEffects.ContainsKey(EDamageEffectType.DestroyedPart) && Resource(i) > 0f);

        /// <summary>Where the player's health panel would be, or a place of its own when it is not known.</summary>
        private static bool _placeLogged;

        private static void LogPlaceOnce(string where)
        {
            if (!_placeLogged)
            {
                _placeLogged = true;
                Plugin.Log.LogInfo($"Her health panel in the gear window: placed by {where}, raised {RaiseBy} px");
            }
        }

        /// <summary>
        /// Its place as the gear list stands unscrolled: over the player's hidden health panel, or a place of its own
        /// when that is not known. Then it moves with the gear list, as her rig and backpack do, so it never covers them
        /// (user, 2026-11-19), and clip is the list's view it is cut to.
        /// </summary>
        private static Rect Area(out Rect clip)
        {
            clip = default;
            ScrollRect scroll = GearScroll();
            // With her gear list found, always its own place: the player's health panel it was once put over may be
            // one left from another screen (after choosing a location it was, and her panel went to the top; user,
            // 2026-11-20).
            Rect area = BaseArea(scroll == null && Time.unscaledTime > _openedAt + SearchSeconds);
            if (scroll == null)
            {
                return area;
            }
            Canvas canvas = scroll.GetComponentInParent<Canvas>();
            Camera camera = canvas != null && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.rootCanvas.worldCamera : null;
            RectTransform viewport = scroll.viewport != null ? scroll.viewport : scroll.transform as RectTransform;
            var view = new Vector3[4];
            viewport.GetWorldCorners(view);
            Vector2 viewMin = RectTransformUtility.WorldToScreenPoint(camera, view[0]);
            Vector2 viewMax = RectTransformUtility.WorldToScreenPoint(camera, view[2]);
            // From the scroll bar's own position, 0 at the top of the list: the content's top is not the view's top
            // even unscrolled, and measuring between them raised the panel over the tabs (user, 2026-11-20).
            var content = new Vector3[4];
            scroll.content.GetWorldCorners(content);
            float contentHeight = RectTransformUtility.WorldToScreenPoint(camera, content[1]).y - RectTransformUtility.WorldToScreenPoint(camera, content[0]).y;
            float travel = Mathf.Max(0f, contentHeight - (viewMax.y - viewMin.y));
            float scrolled = travel * Mathf.Clamp01(1f - scroll.verticalNormalizedPosition);
            // Wide enough sideways for the panel; only top and bottom cut, with room above for its raised title.
            float viewTop = Screen.height - viewMax.y;
            float clipTop = Mathf.Min(viewTop, area.y) - 2f;
            clip = new Rect(0f, clipTop, Screen.width, Screen.height - viewMin.y - clipTop);
            area.y -= scrolled;
            if (!_scrollLogged)
            {
                _scrollLogged = true;
                Plugin.Log.LogInfo($"Her health panel moves with the gear list {scroll.name}, view top {viewTop:F0}, bottom {Screen.height - viewMin.y:F0}, "
                    + $"content {contentHeight:F0} px, scrolled {scrolled:F0} px, panel top {area.y:F0}");
            }
            return area;
        }

        private static bool _scrollLogged;

        private static Rect BaseArea(bool overPlayersPanel)
        {
            float height = 34f + CompanionHealth.Parts.Length * (RowHeight + 6f) + 80f;
            RectTransform health = overPlayersPanel ? CompanionGearScreen.HealthArea : null;
            if (health != null)
            {
                var corners = new Vector3[4];
                health.GetWorldCorners(corners);
                Canvas canvas = health.GetComponentInParent<Canvas>();
                Camera camera = canvas != null && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.rootCanvas.worldCamera : null;
                Vector2 min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
                Vector2 max = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
                if (max.x - min.x > 100f)
                {
                    float x = (min.x + max.x) / 2f - Width / 2f;
                    float top = Screen.height - max.y;
                    LogPlaceOnce($"the player's health panel at {min.x:F0}..{max.x:F0}, top {top:F0}");
                    // Raised so its title clears the rig slot's label below (user, 2026-11-16).
                    return new Rect(Mathf.Max(0f, x), Mathf.Max(0f, top - 5f - RaiseBy), Width, height);
                }
            }
            LogPlaceOnce("its own place");
            return new Rect(Screen.width * 0.36f, Mathf.Max(0f, Screen.height * 0.12f - RaiseBy), Width, height);
        }

        private static ScrollRect _gearScroll;
        private static float _gearScrollSoughtAt = -1f;
        private static float _openedAt;
        // While the window has just opened its gear list may not be there yet: sought every frame, and the panel kept
        // in its own place, not over a player's panel that may be left from another screen.
        private const float SearchSeconds = 2f;

        /// <summary>The list her rig, pockets and backpack scroll in; sought when the window opens, again each second until found.</summary>
        private static ScrollRect GearScroll()
        {
            bool justOpened = Time.unscaledTime < _openedAt + SearchSeconds;
            if (_gearScroll != null || (!justOpened && _gearScrollSoughtAt >= 0f && Time.unscaledTime < _gearScrollSoughtAt + 1f))
            {
                return _gearScroll;
            }
            _gearScrollSoughtAt = Time.unscaledTime;
            _gearScroll = FindObjectsOfType<EFT.UI.ContainersPanel>()
                .Select(panel => panel.GetComponentInParent<ScrollRect>())
                .FirstOrDefault(scroll => scroll != null && scroll.content != null);
            return _gearScroll;
        }

        private void EnsureStyles()
        {
            if (_white != null)
            {
                return;
            }
            _white = Texture2D.whiteTexture;
            _label = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.MiddleLeft, normal = { textColor = new Color(0.85f, 0.85f, 0.82f) } };
            _title = new GUIStyle(_label) { fontSize = 16, fontStyle = FontStyle.Bold, hover = { textColor = new Color(1f, 0.87f, 0.6f) } };
            _button = new GUIStyle(GUI.skin.button) { fontSize = 12 };
        }
    }
}
