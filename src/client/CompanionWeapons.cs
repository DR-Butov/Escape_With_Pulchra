using System.Linq;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// The game's weapon selector reads her weapon slots once and then trusts what it read, so a gun the player puts
    /// in one of her slots during the raid is never seen: with her gun empty she drew her knife even with a loaded MDR
    /// on her back (user, 2026-11-27). Here the selector reads the slots again whenever they change, and while she
    /// holds the knife, nothing, or a gun she cannot fire (empty, nothing to reload it with), she takes the first gun
    /// in her slots that she can fire, made her main weapon.
    /// </summary>
    internal static class CompanionWeapons
    {
        private const float CheckSeconds = 1f;
        private const float RetrySeconds = 3f;
        // A change whose answer never came is not waited for longer than this.
        private const float StuckChangeSeconds = 10f;
        // SAIN draws the knife itself for an enemy this close when its gun is dry; a gun with no rounds in it now is
        // not forced on her then, or the two would swap the knife and the dry gun back and forth.
        private const float MeleeEnemyDistance = 10f;
        private static readonly EquipmentSlot[] FirearmSlots =
            { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster };

        private const float SkipLogSeconds = 5f;

        private static float _nextCheckAt;
        private static string _lastSlots;
        private static float _changingSince = -1f;
        private static float _nextSkipLogAt;
        private static float _idleMedsSince = -1f;
        private static string _lastHeldId;
        private const float IdleMedsSeconds = 3f;

        public static void Reset()
        {
            _nextCheckAt = 0f;
            _lastSlots = null;
            _changingSince = -1f;
            _idleMedsSince = -1f;
            _lastHeldId = null;
        }

        public static void Update(BotOwner bot)
        {
            if (Time.time < _nextCheckAt)
            {
                return;
            }
            _nextCheckAt = Time.time + CheckSeconds;
            Player player = bot.GetPlayer;
            BotWeaponSelector selector = bot.WeaponManager?.Selector;
            InventoryController inventory = player?.InventoryController;
            InventoryEquipment equipment = inventory?.Inventory?.Equipment;
            if (selector == null || equipment == null)
            {
                return;
            }
            NoticeSlotChanges(bot, selector, equipment);
            IHandsController hands = player.HandsController;
            Weapon held = (hands as Player.FirearmController)?.Item as Weapon;
            bool knifeOrNothing = hands is Player.BaseKnifeController || hands is Player.EmptyHandsController;
            LogHeld(bot, selector, inventory, equipment, held, hands);
            // A change the player cut short by taking the gun being drawn never answers, and the selector then waits
            // for ever (user, 2026-11-27: the AK moved to her back while she drew it, the knife stayed in her hands).
            _changingSince = selector.IsChanging ? (_changingSince < 0f ? Time.time : _changingSince) : -1f;
            if (_changingSince > 0f && Time.time - _changingSince > StuckChangeSeconds && knifeOrNothing)
            {
                Plugin.Log.LogWarning($"Weapons: the selector has been changing for {Time.time - _changingSince:F0} s while she holds {hands?.GetType().Name ?? "nothing"}; released");
                selector.IsChanging = false;
                selector.IsWeaponReady = true;
                selector._startChangeTime = -1f;
                _changingSince = -1f;
            }
            // A change under way (the game's own or the last one asked for) is left to finish.
            if (selector.IsChanging || (selector._startChangeTime > 0f && Time.time - selector._startChangeTime < StuckChangeSeconds) || bot.WeaponManager.Reload.Reloading)
            {
                if (knifeOrNothing && Time.time >= _nextSkipLogAt)
                {
                    _nextSkipLogAt = Time.time + SkipLogSeconds;
                    Plugin.Log.LogInfo($"Weapons: she holds {hands?.GetType().Name ?? "nothing"}, waiting: changing {selector.IsChanging}, change started {Time.time - selector._startChangeTime:F0} s ago, reloading {bot.WeaponManager.Reload.Reloading}");
                }
                return;
            }
            // Meds and grenades are left alone, but not medicine left in her hands with no treatment under way (a kit
            // with uses left, when the weapon change after it was refused).
            if (!knifeOrNothing && held == null)
            {
                bool idleMeds = hands is Player.MedsController && !CompanionMeds.Busy && !bot.Medecine.Using;
                _idleMedsSince = idleMeds ? (_idleMedsSince < 0f ? Time.time : _idleMedsSince) : -1f;
                if (idleMeds && Time.time - _idleMedsSince > IdleMedsSeconds)
                {
                    Plugin.Log.LogInfo("Weapons: medicine left in her hands with no treatment; taking her gun");
                    _idleMedsSince = -1f;
                    selector._nextChangeTime = 0f;
                    selector.IsWeaponReady = true;
                    selector.ChangeToMain();
                    _nextCheckAt = Time.time + RetrySeconds;
                }
                return;
            }
            _idleMedsSince = -1f;
            bool heldFires = held != null && CompanionAmmo.CanFire(inventory, held);
            // The first gun in the game's order (rifle, back, pistol) she can fire.
            EquipmentSlot from = EquipmentSlot.FirstPrimaryWeapon;
            Weapon firearm = null;
            foreach (EquipmentSlot slot in FirearmSlots)
            {
                if (equipment.GetSlot(slot).ContainedItem is Weapon weapon && (weapon == held ? heldFires : CompanionAmmo.CanFire(inventory, weapon)))
                {
                    firearm = weapon;
                    from = slot;
                    break;
                }
            }
            if (firearm != null && firearm == held)
            {
                return;
            }
            // A gun she can fire is changed only for a rifle when she holds her pistol: the pistol made main while the
            // rifle was dry would otherwise stay main for the rest of the raid.
            if (heldFires && !(held == equipment.GetSlot(EquipmentSlot.Holster).ContainedItem && firearm != null && from != EquipmentSlot.Holster))
            {
                return;
            }
            if (firearm != null && knifeOrNothing && !CompanionAmmo.HasRounds(firearm) && bot.Memory?.GoalEnemy != null && bot.Memory.GoalEnemy.Distance < MeleeEnemyDistance)
            {
                return;
            }
            if (firearm == null)
            {
                if (Time.time >= _nextSkipLogAt)
                {
                    _nextSkipLogAt = Time.time + SkipLogSeconds;
                    Plugin.Log.LogInfo($"Weapons: she holds {(held != null ? held.ShortName.Localized() + ", which she cannot fire" : hands?.GetType().Name ?? "nothing")}, and no gun in her slots can fire");
                }
                return;
            }
            Plugin.Log.LogInfo($"Weapons: she holds {(held != null ? held.ShortName.Localized() + (heldFires ? "" : ", which she cannot fire") : hands?.GetType().Name ?? "nothing")} "
                + $"while {firearm.ShortName.Localized()} in {from} can fire; taking it");
            selector.UpdateWeaponsList();
            // Through the selector's own change, so it knows which slot she holds; its 25 s pause between changes and
            // its readiness flag (left as it was by the weapon taken away) would refuse it.
            selector._mainWeapon = from;
            KeepSupportApart(selector);
            selector._nextChangeTime = 0f;
            selector.IsWeaponReady = true;
            if (!selector.ChangeToMain())
            {
                Plugin.Log.LogWarning("Weapons: the selector refused the change");
            }
            _nextCheckAt = Time.time + RetrySeconds;
        }

        /// <summary>For the log: each time what she holds changes, her guns' rounds and what the selector thinks.</summary>
        private static void LogHeld(BotOwner bot, BotWeaponSelector selector, InventoryController inventory, InventoryEquipment equipment,
            Weapon held, IHandsController hands)
        {
            string id = held?.Id ?? hands?.GetType().Name ?? "nothing";
            if (id == _lastHeldId)
            {
                return;
            }
            _lastHeldId = id;
            try
            {
                LogHeldNow(bot, selector, inventory, equipment, held, hands);
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning($"Weapons: the log line failed: {ex.Message}");
            }
        }

        private static void LogHeldNow(BotOwner bot, BotWeaponSelector selector, InventoryController inventory, InventoryEquipment equipment,
            Weapon held, IHandsController hands)
        {
            var guns = FirearmSlots.Select(s => equipment.GetSlot(s).ContainedItem as Weapon).Where(w => w != null)
                .Select(w => $"{(w == held ? "*" : "")}{CompanionAmmo.Describe(inventory, w)}");
            Plugin.Log.LogInfo($"Weapons: now holds {(held != null ? held.ShortName.Localized() : hands?.GetType().Name ?? "nothing")}; "
                + $"selector main {selector._mainWeapon}, support {selector._supportWeapon}, slot {selector.EquipmentSlot}, reloading {bot.WeaponManager.Reload?.Reloading}; "
                + string.Join("; ", guns));
        }

        /// <summary>A gun put in or taken from her slots: the selector reads them again, so it can change to it.</summary>
        private static void NoticeSlotChanges(BotOwner bot, BotWeaponSelector selector, InventoryEquipment equipment)
        {
            string slots = "";
            foreach (EquipmentSlot slot in FirearmSlots)
            {
                slots += (equipment.GetSlot(slot).ContainedItem?.Id ?? "-") + "|";
            }
            if (slots == _lastSlots)
            {
                return;
            }
            string[] before = _lastSlots?.Split('|');
            string[] now = slots.Split('|');
            _lastSlots = slots;
            if (before == null)
            {
                return;
            }
            // The weapon manager keeps a weapon's description (its reload, made for that gun's kind) by slot, made once:
            // a new gun in a slot would be reloaded as the old one.
            for (int i = 0; i < FirearmSlots.Length; i++)
            {
                if (before[i] != now[i])
                {
                    bot.WeaponManager.info?.Remove(FirearmSlots[i]);
                }
            }
            selector.UpdateWeaponsList();
            KeepSupportApart(selector);
            Plugin.Log.LogInfo($"Weapons: her weapon slots changed, the selector read them again (main {selector._mainWeapon}, support {selector._supportWeapon}, can change to it {selector._canChangeToSupportWeapons})");
        }

        /// <summary>
        /// With her main weapon in the slot the selector also takes for support (the back), it would change "back to
        /// main" from it again and again: no support weapon then.
        /// </summary>
        private static void KeepSupportApart(BotWeaponSelector selector)
        {
            if (selector._mainWeapon == selector._supportWeapon)
            {
                selector._canChangeToSupportWeapons = false;
            }
        }
    }
}
