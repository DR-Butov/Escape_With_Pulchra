using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using EFT.UI.Insurance;
using HarmonyLib;
using JsonType;
using SPT.Reflection.Utils;

namespace PulchraCompanion
{
    /// <summary>
    /// The insured marks of her gear in the menu. When the menu opens the game registers the profile's insured items
    /// among the player's items without quest items, and her gear lives in QuestStashItems, so her insured things were
    /// left out ("Insured item with id ... is null" in the game's log) and showed uninsured until something else
    /// registered them (user, 2026-11-20). Those left out are looked up in her gear and registered as well.
    /// </summary>
    [HarmonyPatch]
    internal static class HerInsurance
    {
        [HarmonyPatch(typeof(InsuranceCompany), nameof(InsuranceCompany.RegisterInsuredItems))]
        [HarmonyPostfix]
        private static void RegisterHers(InsuranceCompany __instance, IEnumerable<InsuredProfileItems> insuredItems, IEnumerable<Item> playerItems)
        {
            try
            {
                Profile profile = ClientAppUtils.GetMainApp()?.Session?.Profile;
                InventoryEquipment gear = GearProbe.Find(profile?.Inventory);
                if (gear == null || insuredItems == null)
                {
                    return;
                }
                var hers = gear.GetAllItems().Where(i => i != gear).GroupBy(i => i.Id.ToString()).ToDictionary(g => g.Key, g => g.First());
                var known = new HashSet<string>(playerItems.Select(i => i.Id.ToString()));
                int marked = 0;
                foreach (InsuredProfileItems entry in insuredItems)
                {
                    if (entry?.ItemId == null || known.Contains(entry.ItemId) || !hers.TryGetValue(entry.ItemId, out Item item))
                    {
                        continue;
                    }
                    __instance._missingInsuredItems?.Remove(entry);
                    if (__instance.RegisterSingleItem(entry, item) != null)
                    {
                        marked++;
                    }
                }
                Plugin.Log.LogInfo($"Insurance: {marked} of her things registered as insured");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Insurance: her things could not be registered: {ex.Message}");
            }
        }
    }
}
