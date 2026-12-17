using System.Linq;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.Builds;
using EFT.UI.DragAndDrop;
using EFT.UI.Health;
using EFT.UI.Screens;
using HarmonyLib;
using SPT.Reflection.Utils;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PulchraCompanion
{
    /// <summary>
    /// Keeps the tab's label in place, as something clears it after the copy is made, and reports what it finds.
    /// </summary>
    internal class GearTabLabel : MonoBehaviour
    {
        private const int ReportAfterFrames = 30;

        public float BaseWidth;
        public CanvasGroup[] SourceGroups;
        public CanvasGroup[] OwnGroups;
        private TMP_Text _label;
        private int _frames;
        private float _baseLabelWidth;
        private string _fitted;

        // Read anew: the game's language can be changed without a restart.
        private static string Text => Loc.T("tab_companion");

        /// <summary>Widens the tab when its word does not fit in one line ("COMPANION" was split), and only then.</summary>
        private void Fit()
        {
            var tab = (RectTransform)transform;
            RectTransform label = _label.rectTransform;
            if (_baseLabelWidth <= 1f)
            {
                _baseLabelWidth = label.rect.width;
                if (_baseLabelWidth <= 1f)
                {
                    return; // not laid out yet
                }
            }
            _fitted = Text;
            _label.enableWordWrapping = false;
            float wanted = _label.GetPreferredValues(_fitted).x;
            float extra = Mathf.Max(0f, Mathf.Ceil(wanted + 2f - _baseLabelWidth));
            LayoutElement layout = GetComponent<LayoutElement>();
            layout.minWidth = BaseWidth + extra;
            layout.preferredWidth = BaseWidth + extra;
            // Parts that neither stretch nor are laid out by the game keep up by hand.
            for (Transform part = label; part != null; part = part == transform ? null : part.parent)
            {
                var rect = (RectTransform)part;
                if (Mathf.Approximately(rect.anchorMin.x, rect.anchorMax.x))
                {
                    rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, (part == label ? _baseLabelWidth : BaseWidth) + extra);
                }
            }
            if (tab.parent is RectTransform row)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(row);
            }
            Plugin.Log.LogInfo($"Gear tab: '{_fitted}' wants {wanted:F0} px, its label had {_baseLabelWidth:F0}; tab {BaseWidth:F0} + {extra:F0} px, now {tab.rect.width:F0}, label {label.rect.width:F0}");
        }

        private void LateUpdate()
        {
            // Locked whenever the character tab is, such as while a raid loads and during it.
            for (int i = 0; i < OwnGroups.Length && i < SourceGroups.Length; i++)
            {
                OwnGroups[i].alpha = SourceGroups[i].alpha;
                OwnGroups[i].interactable = SourceGroups[i].interactable;
                OwnGroups[i].blocksRaycasts = SourceGroups[i].blocksRaycasts;
            }
            if (_label == null)
            {
                _label = GetComponentInChildren<TMP_Text>(true);
            }
            if (_label == null)
            {
                return;
            }
            if (!_label.gameObject.activeSelf)
            {
                Plugin.Log.LogInfo("Gear tab: label object was off, turning it on");
                _label.gameObject.SetActive(true);
            }
            if (_label.text != Text)
            {
                Plugin.Log.LogInfo($"Gear tab: label was '{_label.text}', setting it");
                _label.text = Text;
                LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)transform);
            }
            if (_fitted != Text)
            {
                Fit();
            }
            if (++_frames == ReportAfterFrames)
            {
                float alpha = GetComponentsInChildren<CanvasGroup>(true).Aggregate(1f, (total, group) => total * group.alpha);
                Plugin.Log.LogInfo($"Gear tab: label active={_label.gameObject.activeInHierarchy} enabled={_label.enabled} color={_label.color} size={_label.fontSize} "
                    + $"font={_label.font?.name} width={_label.rectTransform.rect.width:F0} tab width={((RectTransform)transform).rect.width:F0} group alpha={alpha}");
            }
        }
    }

    /// <summary>
    /// The "НАПАРНИК" tab of the bottom menu. It opens the player's own inventory screen with her gear item drawn as the
    /// equipment on the left, and the player's controller doing the moves. See docs/Gear Window.md.
    /// </summary>
    [HarmonyPatch]
    internal static class CompanionGearScreen
    {
        private static bool _open;
        private static AnimatedToggle _tab;
        private static InventoryEquipment _gear;
        private static ItemContext _equipmentContext;

        private static async void Open()
        {
            var app = ClientAppUtils.GetMainApp();
            var menu = Traverse.Create(app).Field("_menuOperation").GetValue<MainMenuShowOperation>();
            _gear = GearProbe.Find(menu?.InventoryController?.Inventory);
            if (_gear == null)
            {
                Plugin.Log.LogWarning("Gear screen: no gear item, restart the game");
                EFT.Communications.NotificationManager.DisplayWarningNotification(Loc.T("gear_first_start"));
                return;
            }
            if (GearProbe.RestartNeeded)
            {
                EFT.Communications.NotificationManager.DisplayWarningNotification(Loc.T("gear_restart"));
                return;
            }
            // The game has one inventory screen, so the player's own view has to close first.
            EftScreenManager screens = EftScreenManager.Instance;
            if (screens.CheckCurrentScreen(EEftScreenType.Inventory) && !await screens.TryReturnToKeyScreen())
            {
                return;
            }
            InventoryScreen.InventoryScreenController controller = menu.method_31();
            _open = true;
            controller.OnClose += () =>
            {
                _open = false;
                if (_tab != null)
                {
                    _tab.ToggleSilent(false);
                }
            };
            Plugin.Log.LogInfo("Gear screen: opening");
            bool shown = false;
            try
            {
                shown = await controller.ShowScreenAsync(EScreenState.Queued);
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"Gear screen: {ex}");
            }
            if (!shown)
            {
                // Refused: the screen never closes either, and the player's own inventory would show her gear.
                Reset();
            }
        }

        public static void Reset()
        {
            _open = false;
            if (_tab != null)
            {
                _tab.ToggleSilent(false);
            }
        }

        [HarmonyPatch(typeof(MenuTaskBar), nameof(MenuTaskBar.Awake))]
        [HarmonyPostfix]
        private static void AddTab(MenuTaskBar __instance)
        {
            if (!__instance._toggleButtons.TryGetValue(EMenuType.Player, out AnimatedToggle original))
            {
                Plugin.Log.LogWarning("Gear screen: no character button to copy");
                return;
            }
            // A button may sit in a holder of its own, with its label and spacing. If so, the holder is what to copy.
            Transform source = original.transform;
            bool sharesParent = __instance._toggleButtons.Values.Any(other => other != original && other.transform.parent == source.parent);
            if (!sharesParent)
            {
                source = source.parent;
            }
            LogHierarchy(source);
            GameObject copy = Object.Instantiate(source.gameObject, source.parent);
            copy.name = "PulchraGearTab";
            copy.transform.SetSiblingIndex(source.GetSiblingIndex());
            // These would overwrite the label and show the character tab's tooltip.
            foreach (MonoBehaviour component in copy.GetComponentsInChildren<MonoBehaviour>(true)
                .Where(c => c.GetType().Name == "LocalizedText" || c.GetType().Name == "HoverTooltipArea"))
            {
                Object.DestroyImmediate(component);
            }
            float width = ((RectTransform)source).rect.width;
            LayoutElement layout = copy.GetComponent<LayoutElement>();
            if (layout == null)
            {
                layout = copy.AddComponent<LayoutElement>();
            }
            layout.minWidth = width;
            layout.preferredWidth = width;
            // The game locks and unlocks each real tab through its list of tabs, which this copy is not on.
            GearTabLabel keeper = copy.AddComponent<GearTabLabel>();
            keeper.BaseWidth = width;
            keeper.SourceGroups = source.GetComponentsInChildren<CanvasGroup>(true);
            keeper.OwnGroups = copy.GetComponentsInChildren<CanvasGroup>(true);
            var toggle = copy.GetComponentInChildren<AnimatedToggle>(true);
            // A group of its own, so it does not switch off whichever tab is lit. Its click code needs some group.
            ToggleGroup ownGroup = toggle.gameObject.AddComponent<ToggleGroup>();
            ownGroup.allowSwitchOff = true;
            toggle.group = ownGroup;
            toggle.ToggleSilent(false);
            toggle.onValueChanged.AddListener(on =>
            {
                if (_open)
                {
                    toggle.ToggleSilent(true); // clicking the lit tab leaves it lit
                }
                else if (on)
                {
                    toggle.ToggleSilent(false);
                    Open();
                }
            });
            _tab = toggle;
            Plugin.Log.LogInfo("Gear screen: tab added");
        }

        /// <summary>Evidence for the tab's layout: the button's objects, and which of them hold text.</summary>
        private static void LogHierarchy(Transform source)
        {
            string parts = string.Join("; ", source.GetComponentsInChildren<Transform>(true).Select(part =>
                $"{part.name} width={(part as RectTransform)?.rect.width:F0} text='{part.GetComponent<TMP_Text>()?.text}'"));
            Plugin.Log.LogInfo($"Gear screen: copying {source.name} under {source.parent.name}: {parts}");
        }

        /// <summary>
        /// The character tab closes the inventory screen when that is what is showing, which from her view would leave the
        /// player in the main menu. So her view closes first, then the character tab opens as it would from anywhere else.
        /// </summary>
        [HarmonyPatch(typeof(MainMenuShowOperation), nameof(MainMenuShowOperation.ToggleScreen),
            new[] { typeof(EEftScreenType), typeof(System.Action) })]
        [HarmonyPrefix]
        private static bool SwitchToCharacter(EEftScreenType eftScreenType, System.Action showAction)
        {
            if (!_open || eftScreenType != EEftScreenType.Inventory)
            {
                return true;
            }
            CloseThenShow(showAction);
            return false;
        }

        private static async void CloseThenShow(System.Action showAction)
        {
            if (await EftScreenManager.Instance.TryReturnToKeyScreen())
            {
                showAction();
            }
        }

        [HarmonyPatch(typeof(ItemsPanel), nameof(ItemsPanel.Show))]
        [HarmonyPrefix]
        private static void ShowHerGear(ref InventoryEquipment equipment, ref EquipmentBuildsStorage buildsStorage)
        {
            if (_open)
            {
                equipment = _gear;
                buildsStorage = null; // saved presets apply to the player's own equipment
            }
        }

        [HarmonyPatch(typeof(EquipmentTab), nameof(EquipmentTab.Show))]
        [HarmonyPrefix]
        private static void RememberContext(ItemContext equipmentContext)
        {
            _equipmentContext = equipmentContext;
        }

        /// <summary>
        /// The equipment panel gives every dogtag an empty context, which answers clicks with nothing, on the player's own
        /// too. Hers gets the panel's real context, so it can be inspected.
        /// </summary>
        [HarmonyPatch(typeof(SlotView), nameof(SlotView.Show))]
        [HarmonyPrefix]
        private static void InspectableDogtag(Slot slot, ref ItemContext parentItemContext)
        {
            if (_open && _gear != null && _equipmentContext != null && slot.ParentItem == _gear && slot.ID == nameof(EquipmentSlot.Dogtag))
            {
                parentItemContext = _equipmentContext;
            }
        }

        /// <summary>She has no secure container, only in this view: the slot still exists on the item.</summary>
        [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.IsAllowedToSeeSlot))]
        [HarmonyPostfix]
        private static void HideSecureContainer(Slot slot, EquipmentSlot slotName, ref bool __result)
        {
            HideSecure(slot, slotName, ref __result);
        }

        // The equipment panel asks this one instead.
        [HarmonyPatch(typeof(InventoryController), nameof(InventoryController.IsAllowedToSeeEquipmentSlot))]
        [HarmonyPostfix]
        private static void HideSecureEquipmentSlot(Slot slot, EquipmentSlot slotName, ref bool __result)
        {
            HideSecure(slot, slotName, ref __result);
        }

        private static void HideSecure(Slot slot, EquipmentSlot slotName, ref bool __result)
        {
            // Also in her window from the loading screen, which shows a copy of her gear.
            if (slotName == EquipmentSlot.SecuredContainer && slot.ParentItem != null
                && ((_gear != null && slot.ParentItem == _gear) || slot.ParentItem == MenuCompanionPreview.ViewedGear))
            {
                __result = false;
            }
        }

        /// <summary>
        /// Her gear item lives in the hidden quest stash, where the game refuses ordinary items. During a move into her gear,
        /// the inventory has no quest stash to compare with, so only that rule lapses. Add's own ignoreRestrictions flag
        /// would be wrong here: it also skips whether an item fits the slot.
        /// </summary>
        [HarmonyPatch(typeof(ItemManipulator), nameof(ItemManipulator.Add),
            new[] { typeof(Item), typeof(ItemAddress), typeof(ItemController), typeof(bool), typeof(bool) })]
        [HarmonyPrefix]
        private static void LiftQuestStashRule(ItemAddress to, ItemController itemController, out Stash __state)
        {
            __state = null;
            if (_open && _gear != null && itemController is InventoryController controller && to.IsChildOf(_gear))
            {
                __state = controller.Inventory.QuestStashItems;
                controller.Inventory.QuestStashItems = null;
            }
        }

        [HarmonyPatch(typeof(ItemManipulator), nameof(ItemManipulator.Add),
            new[] { typeof(Item), typeof(ItemAddress), typeof(ItemController), typeof(bool), typeof(bool) })]
        [HarmonyFinalizer]
        private static void RestoreQuestStashRule(ItemController itemController, Stash __state)
        {
            if (__state != null && itemController is InventoryController controller)
            {
                controller.Inventory.QuestStashItems = __state;
            }
        }

        /// <summary>
        /// Her dogtag is hers: it can be inspected in this view, but neither moved nor thrown away. Refusing it through
        /// CanModifyItem would be simpler, but that also makes the item ignore clicks, and so blocks inspecting it.
        /// </summary>
        private static bool IsHerDogtag(Item item) =>
            _gear != null && item?.CurrentAddress?.Container is Slot slot && slot.ID == nameof(EquipmentSlot.Dogtag) && slot.ParentItem == _gear;

        [HarmonyPatch(typeof(ItemController), nameof(ItemController.CanMoveDogtag))]
        [HarmonyPostfix]
        private static void NoDraggingDogtag(Item item, ref bool __result)
        {
            if (IsHerDogtag(item))
            {
                __result = false;
            }
        }

        [HarmonyPatch(typeof(ItemManipulator), nameof(ItemManipulator.MovePathCheck))]
        [HarmonyPostfix]
        private static void NoMovingDogtag(Item item, ref Option<None> __result)
        {
            if (IsHerDogtag(item))
            {
                __result = new StringError("Cannot move her dogtag");
            }
        }

        [HarmonyPatch(typeof(ItemContextInteractionsSwitcher), nameof(ItemContextInteractionsSwitcher.IsActive))]
        [HarmonyPostfix]
        private static void OnlyInspectDogtag(ItemContextInteractionsSwitcher __instance, EItemInfoButton button, ref bool __result)
        {
            if (__result && button != EItemInfoButton.Inspect && IsHerDogtag(__instance._item))
            {
                __result = false;
            }
        }

        /// <summary>Lights this tab rather than the character tab, as both use the inventory screen.</summary>
        [HarmonyPatch(typeof(MenuTaskBar), nameof(MenuTaskBar.OnScreenChanged))]
        [HarmonyPrefix]
        private static bool LightTab(MenuTaskBar __instance, EEftScreenType eftScreenType)
        {
            if (!_open || eftScreenType != EEftScreenType.Inventory || _tab == null)
            {
                return true;
            }
            __instance.DeselectAllToggles();
            _tab.ToggleSilent(true);
            return false;
        }

        // Her view shows neither the player's quick slots nor his health. The panels stay closed until his own view opens them.
        [HarmonyPatch(typeof(InventoryScreenQuickAccessPanel), nameof(InventoryScreenQuickAccessPanel.Show),
            new[] { typeof(InventoryController), typeof(ItemUiContext) })]
        [HarmonyPrefix]
        private static bool SkipQuickAccess(InventoryScreenQuickAccessPanel __instance) => ShowUnlessOpen(__instance);

        [HarmonyPatch(typeof(InventoryScreenHealthPanel), nameof(InventoryScreenHealthPanel.Show))]
        [HarmonyPrefix]
        private static bool SkipHealth(InventoryScreenHealthPanel __instance)
        {
            // Where the player's health would be is where hers is drawn (MenuHealthPanel).
            HealthArea = __instance.transform as RectTransform;
            return ShowUnlessOpen(__instance);
        }

        /// <summary>Whether her gear window is open, and the place of the player's hidden health panel in it.</summary>
        public static bool IsOpen => _open;
        public static InventoryEquipment Gear => _gear;
        public static RectTransform HealthArea { get; private set; }

        [HarmonyPatch(typeof(HealthParametersPanel), nameof(HealthParametersPanel.Show))]
        [HarmonyPrefix]
        private static bool SkipParameters(HealthParametersPanel __instance) => ShowUnlessOpen(__instance);

        private static bool ShowUnlessOpen(MonoBehaviour panel)
        {
            if (!_open)
            {
                return true;
            }
            panel.gameObject.SetActive(false);
            return false;
        }
    }
}
