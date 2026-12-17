using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;

namespace PulchraCompanion
{
    /// <summary>
    /// The game treats a living bot's gear as unknown and unsearched from the player's side, so every move is
    /// refused. She hands her gear over herself: anything she owns counts as known and searched.
    /// </summary>
    [HarmonyPatch]
    internal static class SharedInventoryPatches
    {
        [HarmonyPatch(typeof(SearchController), nameof(SearchController.GetObserverItemState))]
        [HarmonyPostfix]
        private static void ItemState(ItemAddress address, ref EObserverItemState __result)
        {
            if (IsHers(address))
            {
                __result = EObserverItemState.Known;
            }
        }

        [HarmonyPatch(typeof(SearchController), nameof(SearchController.TryFindChangedContainer))]
        [HarmonyPostfix]
        private static void ChangedContainer(ItemAddress address, ref bool __result)
        {
            if (IsHers(address))
            {
                __result = false;
            }
        }

        /// <summary>Her dogtag stays hers while she lives. On her corpse it can be taken like any other.</summary>
        [HarmonyPatch(typeof(ItemManipulator), nameof(ItemManipulator.CanModifyItem))]
        [HarmonyPostfix]
        private static void KeepDogtag(Item item, ItemAddress from, ref Error error, ref bool __result)
        {
            // Her special slots refuse anyone but their owner in a raid (user, 2026-11-28); the check after that one
            // is whether the item is known, which hers always are.
            if (!__result && Companion.IsAlive && error is ItemManipulator.CantRemoveFromEquipmentSlotDuringRaid && IsHers(from) && from.IsSpecialSlotAddress())
            {
                error = null;
                __result = true;
            }
            if (__result && Companion.IsAlive && IsHers(from) && from.Container is Slot slot && slot.ID == nameof(EquipmentSlot.Dogtag))
            {
                error = new ItemManipulator.CantRemoveFromEquipmentSlotDuringRaid(item, slot.ID);
                __result = false;
            }
        }

        /// <summary>
        /// Her special slots (inside her pockets) are shown only to their owner: the slot view draws them when the
        /// screen's item controller owns the pockets, and the player's does not (user, 2026-11-28).
        /// </summary>
        [HarmonyPatch(typeof(EFT.UI.DragAndDrop.SearchableSlotView), nameof(EFT.UI.DragAndDrop.SearchableSlotView.Show))]
        [HarmonyPostfix]
        private static void ShowHerSpecialSlots(EFT.UI.DragAndDrop.SearchableSlotView __instance, Slot slot)
        {
            InventoryController hers = Companion.Bot?.GetPlayer?.InventoryController;
            if (hers == null || !Companion.IsAlive || slot?.ParentItem?.Owner != hers || slot.ID != nameof(EquipmentSlot.Pockets) || ShowSlotsField == null
                || (bool)ShowSlotsField.GetValue(__instance))
            {
                return;
            }
            ShowSlotsField.SetValue(__instance, true);
            __instance.CreateSlots(slot.ContainedItem);
        }

        // Its only bool field; the name is obfuscated in the game's assembly.
        private static readonly System.Reflection.FieldInfo ShowSlotsField = System.Linq.Enumerable.FirstOrDefault(
            typeof(EFT.UI.DragAndDrop.SearchableSlotView).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly),
            f => f.FieldType == typeof(bool));

        private static bool IsHers(ItemAddress address)
        {
            InventoryController hers = Companion.Bot?.GetPlayer?.InventoryController;
            return hers != null && address != null && address.GetOwnerOrNull() == hers;
        }
    }
}
