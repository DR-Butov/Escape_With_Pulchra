using System.Collections.Generic;
using System.Linq;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Fills her spare magazines with rounds she carries in her rig, pockets and backpack. The game's own refill also
    /// takes from the secure container, where bots get rounds for free, so with free ammunition off it is replaced by
    /// this. Runs when the game would refill (after a reload, when looking for a magazine) and every few seconds out of
    /// combat. Magazines inside a weapon or a slot are left alone, as the game does.
    /// </summary>
    internal static class CompanionAmmo
    {
        private const float CalmIntervalSeconds = 5f;

        private static readonly EquipmentSlot[] AmmoSlots = { EquipmentSlot.TacticalVest, EquipmentSlot.Pockets, EquipmentSlot.Backpack };
        private static readonly EquipmentSlot[] AmmoSlotsWithSecure = { EquipmentSlot.TacticalVest, EquipmentSlot.Pockets, EquipmentSlot.Backpack, EquipmentSlot.SecuredContainer };
        private static readonly EquipmentSlot[] WeaponSlots = { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster };
        private static readonly List<Magazine> Magazines = new List<Magazine>();
        private static float _nextCalmFillAt;

        /// <summary>Out of combat, at most every few seconds.</summary>
        public static void FillWhenCalm(BotOwner bot)
        {
            if (Time.time < _nextCalmFillAt)
            {
                return;
            }
            _nextCalmFillAt = Time.time + CalmIntervalSeconds;
            Fill(bot);
        }

        /// <summary>Tops up every spare magazine of each of her weapons, the fullest stack of a matching round first.</summary>
        public static void Fill(BotOwner bot)
        {
            Player her = bot?.GetPlayer;
            if (her == null || !her.HealthController.IsAlive)
            {
                return;
            }
            InventoryController inventory = her.InventoryController;
            InventoryEquipment equipment = inventory.Inventory.Equipment;
            var names = new List<string>();
            foreach (EquipmentSlot weaponSlot in WeaponSlots)
            {
                if (!(equipment.GetSlot(weaponSlot).ContainedItem is Weapon weapon) || weapon.ReloadMode != Weapon.EReloadMode.ExternalMagazine)
                {
                    continue;
                }
                Slot magazineSlot = weapon.GetMagazineSlot();
                if (magazineSlot == null)
                {
                    continue;
                }
                Magazines.Clear();
                inventory.GetReachableItemsOfTypeNonAlloc(Magazines, m => magazineSlot.CanAccept(m) && m.Count < m.MaxCount && !(m.Parent?.Container is Slot));
                foreach (Magazine magazine in Magazines)
                {
                    Ammo ammo = AmmoFor(equipment, magazine);
                    if (ammo == null)
                    {
                        continue;
                    }
                    OperationResult result = magazine.Apply(inventory, ammo, ammo.StackObjectsCount, simulate: true);
                    if (result.Failed)
                    {
                        Plugin.Log.LogInfo($"Ammo: could not load {ammo.ShortName.Localized()} into {magazine.ShortName.Localized()}: {result.Error}");
                        continue;
                    }
                    inventory.TryRunNetworkTransaction(result);
                    names.Add(magazine.ShortName.Localized());
                }
            }
            Magazines.Clear();
            if (names.Count > 0)
            {
                Plugin.Log.LogInfo($"Ammo: she topped up {names.Count} magazines from her own rounds ({string.Join(", ", names)})");
            }
        }

        /// <summary>
        /// For the log: a gun's rounds in it, every magazine for it she can reach (rounds/capacity) and the loose rounds of
        /// its calibre in her rig, pockets and backpack.
        /// </summary>
        public static string Describe(InventoryController inventory, Weapon weapon)
        {
            if (inventory == null || weapon == null)
            {
                return "none";
            }
            var parts = new List<string> { $"{weapon.ShortName.Localized()}: in it {weapon.GetCurrentMagazineCount()}+{weapon.ChamberAmmoCount}" };
            Slot magazineSlot = weapon.GetMagazineSlot();
            if (magazineSlot != null)
            {
                Magazines.Clear();
                inventory.GetReachableItemsOfTypeNonAlloc(Magazines, m => magazineSlot.CanAccept(m) && !(m.Parent?.Container is Slot));
                parts.Add($"spare magazines [{string.Join(", ", Magazines.Select(m => $"{m.Count}/{m.MaxCount}"))}]");
                Magazines.Clear();
            }
            InventoryEquipment equipment = inventory.Inventory.Equipment;
            int loose = 0;
            foreach (EquipmentSlot slot in AmmoSlots)
            {
                Item container = equipment.GetSlot(slot).ContainedItem;
                if (container != null)
                {
                    loose += container.GetAllItems().OfType<Ammo>()
                        .Where(a => a.CurrentAddress is GridItemAddress && a.Caliber == weapon.AmmoCaliber).Sum(a => a.StackObjectsCount);
                }
            }
            parts.Add($"loose {weapon.AmmoCaliber} rounds {loose}");
            parts.Add(CanFire(inventory, weapon) ? "can fire" : "cannot fire");
            return string.Join(", ", parts);
        }

        /// <summary>Whether any gun she carries can shoot, now or after a reload (true with no gun at all: nothing ran out).</summary>
        public static bool CanFireAny(Player her)
        {
            InventoryController inventory = her?.InventoryController;
            if (inventory == null)
            {
                return true;
            }
            bool anyWeapon = false;
            foreach (EquipmentSlot slot in WeaponSlots)
            {
                if (inventory.Inventory.Equipment.GetSlot(slot).ContainedItem is Weapon weapon)
                {
                    anyWeapon = true;
                    if (CanFire(inventory, weapon))
                    {
                        return true;
                    }
                }
            }
            return !anyWeapon;
        }

        /// <summary>Live rounds in the gun: its magazine, or its chambers (a spent case left in a chamber does not count).</summary>
        public static bool HasRounds(Weapon weapon) => weapon.GetCurrentMagazineCount() > 0 || weapon.ChamberAmmoCount > 0;

        /// <summary>
        /// Whether she can shoot this gun now or after a reload: rounds in it, a loaded magazine for it in her gear,
        /// or loose rounds of its calibre with an empty magazine for it (or with no magazine needed).
        /// </summary>
        public static bool CanFire(InventoryController inventory, Weapon weapon)
        {
            if (HasRounds(weapon))
            {
                return true;
            }
            bool needsMagazine = weapon.ReloadMode == Weapon.EReloadMode.ExternalMagazine;
            if (needsMagazine)
            {
                Slot magazineSlot = weapon.GetMagazineSlot();
                if (magazineSlot == null)
                {
                    return false;
                }
                Magazines.Clear();
                inventory.GetReachableItemsOfTypeNonAlloc(Magazines, m => magazineSlot.CanAccept(m) && !(m.Parent?.Container is Slot));
                bool loaded = Magazines.Any(m => m.Count > 0);
                bool any = Magazines.Count > 0;
                Magazines.Clear();
                if (loaded)
                {
                    return true;
                }
                if (!any)
                {
                    return false;
                }
            }
            InventoryEquipment equipment = inventory.Inventory.Equipment;
            string calibre = weapon.AmmoCaliber;
            // The game also loads an internal magazine, and with free ammunition any magazine, from the secure container.
            bool secure = !needsMagazine || Plugin.FreeAmmo.Value;
            foreach (EquipmentSlot slot in secure ? AmmoSlotsWithSecure : AmmoSlots)
            {
                Item container = equipment.GetSlot(slot).ContainedItem;
                if (container != null && container.GetAllItems().OfType<Ammo>()
                    .Any(a => a.CurrentAddress is GridItemAddress && a.StackObjectsCount > 0 && a.Caliber == calibre))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// A loose stack in her rig, pockets or backpack that fits the magazine: the round already in it if she has
        /// that, so a magazine is not mixed, otherwise the largest stack.
        /// </summary>
        private static Ammo AmmoFor(InventoryEquipment equipment, Magazine magazine)
        {
            string inside = magazine.Cartridges.Items.FirstOrDefault()?.TemplateId.ToString();
            Ammo best = null;
            foreach (EquipmentSlot slot in AmmoSlots)
            {
                Item container = equipment.GetSlot(slot).ContainedItem;
                if (container == null)
                {
                    continue;
                }
                foreach (Ammo ammo in container.GetAllItems().OfType<Ammo>())
                {
                    // Loose rounds only, not those already in a magazine.
                    if (!(ammo.CurrentAddress is GridItemAddress) || ammo.StackObjectsCount <= 0 || !magazine.Cartridges.Filters.CheckItemFilter(ammo))
                    {
                        continue;
                    }
                    bool same = inside != null && ammo.TemplateId.ToString() == inside;
                    bool bestSame = best != null && inside != null && best.TemplateId.ToString() == inside;
                    if (best == null || (same && !bestSame) || (same == bestSame && ammo.StackObjectsCount > best.StackObjectsCount))
                    {
                        best = ammo;
                    }
                }
            }
            return best;
        }
    }
}
