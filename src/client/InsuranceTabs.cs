using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using EFT.UI.Insurance;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PulchraCompanion
{
    /// <summary>
    /// Her gear on the insurance screen before a raid. Two tabs above the equipment on the left, "ПЕРСОНАЖ" and
    /// "НАПАРНИК", switch it between the player's equipment and hers; her items are picked one by one as his are, and
    /// "insure all" takes hers too. Her gear lives in the player's profile (the gear item in the quest stash), so the
    /// server insures it as it does his. What happens when she dies or comes back is the server mod's part.
    /// </summary>
    [HarmonyPatch]
    internal static class InsuranceTabs
    {
        private static string PlayerTabName => Loc.T("tab_character");
        private static string HerTabName => Loc.T("tab_companion");
        private const string TabsObjectName = "PulchraInsuranceTabs";
        private const float TabsHeight = 34f;
        private const float TabsGap = 4f;

        private static ItemsToInsureScreen _screen;
        private static Profile _profile;
        private static InventoryController _controller;
        private static InventoryEquipment _playerEquipment;
        private static InsuranceCompany _insurance;
        private static ItemUiContext _itemUiContext;
        private static InventoryEquipment _herGear;
        private static Image _playerTab;
        private static Image _herTab;
        private const float TabWidth = 150f;
        private const float TabSpacing = 4f;
        private static readonly Color IdleColour = new Color(0.12f, 0.13f, 0.13f, 0.95f);
        private static readonly Color LitColour = new Color(0.85f, 0.55f, 0.12f, 0.95f);
        private static bool _showingHers;

        [HarmonyPatch(typeof(ItemsToInsureScreen), nameof(ItemsToInsureScreen.Show))]
        [HarmonyPostfix]
        private static void Shown(ItemsToInsureScreen __instance, Profile profile, InventoryController controller, InventoryEquipment equipment,
            InsuranceCompany insurance, ItemUiContext itemUiContext)
        {
            _screen = __instance;
            _profile = profile;
            _controller = controller;
            _playerEquipment = equipment;
            _insurance = insurance;
            _itemUiContext = itemUiContext;
            _showingHers = false;
            _herGear = GearProbe.Find(controller?.Inventory);
            if (_herGear == null)
            {
                Plugin.Log.LogInfo("Insurance: no gear item of hers, no tabs");
                return;
            }
            try
            {
                RegisterHerInsured(profile, insurance);
                MakeTabs(__instance);
                SetLit(false);
                List<InsuredItem> hers = HerItems().Select(InsuredItem.FindOrCreate).ToList();
                // Prices come from the server per item; without them her items cannot be insured.
                insurance.UpdateInsuranceItemsPrices(hers, result => Plugin.Log.LogInfo($"Insurance: prices for {result.Length} of her items"));
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"Insurance: tabs failed: {ex}");
            }
        }

        [HarmonyPatch(typeof(ItemsToInsureScreen), nameof(ItemsToInsureScreen.Close))]
        [HarmonyPrefix]
        private static void Closing()
        {
            // The screen closes its panel itself; next time it opens on the player's equipment.
            _showingHers = false;
            _screen = null;
        }

        /// <summary>
        /// The game registers insured items from the player's own items only, without the quest stash her gear is in, so
        /// after a restart her insured items would show as uninsured and could be paid for twice.
        /// </summary>
        private static void RegisterHerInsured(Profile profile, InsuranceCompany insurance)
        {
            if (profile.InsuredItems == null)
            {
                return;
            }
            Dictionary<string, Item> hers = HerItems().ToDictionary(item => item.Id.ToString());
            int registered = 0;
            foreach (JsonType.InsuredProfileItems entry in profile.InsuredItems)
            {
                if (entry?.ItemId != null && hers.TryGetValue(entry.ItemId, out Item item) && insurance.RegisterSingleItem(entry, item) != null)
                {
                    registered++;
                }
            }
            if (registered > 0)
            {
                Plugin.Log.LogInfo($"Insurance: {registered} of her items are insured");
            }
        }

        /// <summary>"Insure all" on: the game queues the player's items, and hers are queued as well.</summary>
        [HarmonyPatch(typeof(ItemsToInsureScreen), nameof(ItemsToInsureScreen.CG_Awake))]
        [HarmonyPostfix]
        private static void InsureAll(bool arg)
        {
            if (!arg || _insurance == null || _herGear == null)
            {
                return;
            }
            int before = _insurance.AllItemsToInsure.Count;
            foreach (Item item in HerItems())
            {
                _insurance.AddItemToInsuranceQueue(item, addChildren: true, playSound: false);
            }
            Plugin.Log.LogInfo($"Insurance: insure all also queued her items, {_insurance.AllItemsToInsure.Count - before} more");
        }

        /// <summary>Her items as the game takes the player's: not the gear item itself, pockets, dogtag or a secure container.</summary>
        private static IEnumerable<Item> HerItems() =>
            _herGear.GetAllItems().Where(item => item != _herGear && !(item is Pockets)
                && _herGear.GetSlot(EquipmentSlot.Dogtag).ContainedItem != item
                && !(item is MobContainer container && container.isSecured));

        private static void MakeTabs(ItemsToInsureScreen screen)
        {
            Transform panel = screen._itemsPanel.transform;
            Transform parent = panel.parent;
            if (parent.Find(TabsObjectName) is Transform existing)
            {
                _playerTab = existing.GetChild(0).GetComponent<Image>();
                _herTab = existing.GetChild(1).GetComponent<Image>();
                // The game's language may have changed since they were made.
                _playerTab.GetComponentInChildren<TMP_Text>(true).text = PlayerTabName;
                _herTab.GetComponentInChildren<TMP_Text>(true).text = HerTabName;
                LogPlace(panel, existing);
                return;
            }
            // Room above the equipment: its top edge comes down by the tabs' height.
            var panelRect = (RectTransform)panel;
            panelRect.offsetMax -= new Vector2(0f, TabsHeight + TabsGap);

            var holder = new GameObject(TabsObjectName, typeof(RectTransform));
            var holderRect = (RectTransform)holder.transform;
            holderRect.SetParent(parent, false);
            holderRect.SetAsLastSibling();
            // Anchored at the equipment's top left corner, standing on it.
            var corner = new Vector2(panelRect.anchorMin.x, panelRect.anchorMax.y);
            holderRect.anchorMin = corner;
            holderRect.anchorMax = corner;
            holderRect.pivot = Vector2.zero;
            holderRect.anchoredPosition = new Vector2(panelRect.offsetMin.x, panelRect.offsetMax.y + TabsGap);
            holderRect.sizeDelta = new Vector2(2f * TabWidth + TabSpacing, TabsHeight);

            TMP_FontAsset font = screen.GetComponentsInChildren<TextMeshProUGUI>(true).Select(t => t.font).FirstOrDefault(f => f != null);
            _playerTab = MakeTab(holderRect, PlayerTabName, 0, font, false);
            _herTab = MakeTab(holderRect, HerTabName, 1, font, true);
            Plugin.Log.LogInfo("Insurance: tabs added");
            LogPlace(panel, holderRect);
        }

        /// <summary>Where the tabs and the equipment ended up, to place them by the log if they cannot be seen.</summary>
        private static void LogPlace(Transform panel, Transform holder)
        {
            string Corners(Transform t)
            {
                var corners = new Vector3[4];
                ((RectTransform)t).GetWorldCorners(corners);
                return $"({corners[0].x:F0}, {corners[0].y:F0})..({corners[2].x:F0}, {corners[2].y:F0}) active {t.gameObject.activeInHierarchy}";
            }
            Plugin.Log.LogInfo($"Insurance: equipment '{panel.name}' {Corners(panel)}; tabs {Corners(holder)}; screen {Screen.width}x{Screen.height}");
        }

        /// <summary>A plain tab of its own: a dark box with a label, lit in the game's orange when chosen.</summary>
        private static Image MakeTab(RectTransform holder, string text, int index, TMP_FontAsset font, bool hers)
        {
            var tab = new GameObject(hers ? "PulchraHerTab" : "PulchraPlayerTab", typeof(RectTransform), typeof(Image), typeof(Button));
            var rect = (RectTransform)tab.transform;
            rect.SetParent(holder, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.zero;
            rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(index * (TabWidth + TabSpacing), 0f);
            rect.sizeDelta = new Vector2(TabWidth, TabsHeight);
            var image = tab.GetComponent<Image>();
            image.color = IdleColour;

            var label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            var labelRect = (RectTransform)label.transform;
            labelRect.SetParent(rect, false);
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = Vector2.zero;
            labelRect.offsetMax = Vector2.zero;
            var tmp = label.GetComponent<TextMeshProUGUI>();
            if (font != null)
            {
                tmp.font = font;
            }
            tmp.text = text;
            tmp.fontSize = 16f;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = Color.white;
            tmp.raycastTarget = false;

            tab.GetComponent<Button>().onClick.AddListener(() => Switch(hers));
            return image;
        }

        private static void Switch(bool hers)
        {
            if (_screen == null || hers == _showingHers)
            {
                SetLit(_showingHers);
                return;
            }
            InventoryEquipment equipment = hers ? _herGear : _playerEquipment;
            ComplexStashPanel panel = _screen._itemsPanel;
            panel.Close();
            panel.UnConfigure();
            panel.Show(_controller, new DefaultItemContext<InventoryEquipment>(equipment, EItemViewType.Insurance), equipment, _profile.Skills, _insurance, _itemUiContext);
            _showingHers = hers;
            SetLit(hers);
            Plugin.Log.LogInfo($"Insurance: showing {(hers ? "her" : "the player's")} equipment");
        }

        private static void SetLit(bool hers)
        {
            if (_playerTab != null)
            {
                _playerTab.color = hers ? IdleColour : LitColour;
            }
            if (_herTab != null)
            {
                _herTab.color = hers ? LitColour : IdleColour;
            }
        }
    }
}
