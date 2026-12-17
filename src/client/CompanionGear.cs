using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI.Insurance;
using JsonType;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using SPT.Reflection.Utils;

namespace PulchraCompanion
{
    /// <summary>
    /// Decides what she wears: what the gear window holds, otherwise the server's generated gear, re-rolled until it matches
    /// the player's progression tier when a tier table exists. See docs/Gear Window.md.
    /// </summary>
    internal static class CompanionGear
    {
        private const string TierFile = "SPT_Runtime/user/mods/acidphantasm-progressivebotsystem/Data/Tiers/TierData.json";
        private const int MaxTierRolls = 6;
        private const string AssaultRifleClass = "assaultRifle";
        private const string SaveRoute = "/pulchra/gear/save";
        private const string LostRoute = "/pulchra/gear/lost";
        private const string TakenRoute = "/pulchra/gear/taken";

        // Her secure container stays the generated one, with the medicine the game gives bots. Her dogtag is handled apart.
        private static readonly EquipmentSlot[] WornSlots =
        {
            EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster,
            EquipmentSlot.Scabbard, EquipmentSlot.Backpack, EquipmentSlot.TacticalVest, EquipmentSlot.ArmorVest,
            EquipmentSlot.Eyewear, EquipmentSlot.FaceCover, EquipmentSlot.Headwear, EquipmentSlot.Earpiece,
            EquipmentSlot.ArmBand, EquipmentSlot.Pockets
        };

        private static InventoryEquipment _gear;
        private static bool _wearingGear;
        // She died wearing it; told to the server when the raid ends, when it is known what the player took off her.
        private static bool _lostPending;
        // Slots whose item could not be put on her: those items never went into the raid, so the server keeps them.
        private static readonly HashSet<EquipmentSlot> Kept = new HashSet<EquipmentSlot>();
        private static List<EquipmentSlot> _carriedKept = new List<EquipmentSlot>();
        // Each item she wears in the raid is a copy with a new id; this maps it back to the item of her gear it came
        // from, so the server can carry the insurance of an item over to what she brings back.
        private static readonly Dictionary<string, string> Originals = new Dictionary<string, string>();
        private static readonly Dictionary<string, Item> Clones = new Dictionary<string, Item>();

        // A transit to another location: what she wore at its end, carried to the next raid in memory, as the game carries
        // the player's own items; saved only at the final extraction. Each copy remembers the gear window item it came
        // from (none for loot), so insurance still carries over then. Kept for the next raid only, and not for long.
        private static Dictionary<EquipmentSlot, Item> _carried;
        private static readonly Dictionary<string, string> CarriedOriginals = new Dictionary<string, string>();
        // Every copy she has had in this chain of transits: what the player took off her in an earlier raid counts as his.
        private static readonly Dictionary<string, string> ChainOriginals = new Dictionary<string, string>();
        private static float _carriedAt;
        // She died in a raid the player left by a transit: she stays out of the rest of the chain, until a raid from the menu.
        private static bool _lostBeforeTransit;
        private const float CarryForSeconds = 900f;

        private class TierRange
        {
            public int Tier = 0;
            public int PlayerMinLevel = 0;
            public int PlayerMaxLevel = 0;
        }

        private static List<TierRange> _tiers;

        /// <summary>Whether a generated profile is acceptable, or another roll is worth asking for.</summary>
        public static bool ShouldReroll(Profile profile, int playerLevel, int rollsSoFar)
        {
            if (rollsSoFar >= MaxTierRolls)
            {
                return false;
            }
            int wanted = TierFor(playerLevel);
            int got = TierFor(profile.Info.Level);
            if (wanted < 0 || got < 0)
            {
                return false;
            }
            Plugin.Log.LogInfo($"Gear roll {rollsSoFar}: bot level {profile.Info.Level} tier {got}, player level {playerLevel} tier {wanted}");
            return got != wanted;
        }

        /// <summary>
        /// Remembers her gear item while in the menus: the quest stash is out of reach during a raid, so it cannot be looked
        /// up at spawn time.
        /// </summary>
        public static void Remember(InventoryEquipment gear)
        {
            _gear = gear ?? _gear;
        }

        public static void Reset()
        {
            _wearingGear = false;
            _lostPending = false;
        }

        /// <summary>Whether she wears copies of the gear window's gear, which an extraction saves back.</summary>
        public static bool WearingGear => _wearingGear;

        /// <summary>Dresses her in copies of what the gear window holds, or leaves generated gear if it holds nothing worn. True if item models need loading.</summary>
        public static bool ApplyGear(Profile profile)
        {
            _wearingGear = false;
            Originals.Clear();
            Clones.Clear();
            Kept.Clear();
            InventoryEquipment equipment = profile.Inventory.Equipment;
            bool hasDogtag = ApplyDogtag(equipment);
            Dictionary<EquipmentSlot, Item> carried = PeekCarried();
            Func<EquipmentSlot, Item> sourceOf = name => carried != null
                ? (carried.TryGetValue(name, out Item item) ? item : null)
                : _gear?.GetSlot(name).ContainedItem;
            if (carried == null && (_gear == null || !WornSlots.Any(name => name != EquipmentSlot.Pockets && _gear.GetSlot(name).ContainedItem != null)))
            {
                Plugin.Log.LogInfo("Gear window holds nothing worn: generated gear, which is not saved");
                return hasDogtag;
            }
            if (carried != null)
            {
                Kept.UnionWith(_carriedKept);
            }
            int worn = 0;
            // Everything generated off first: an armoured rig cannot go on while the generated body armour is still
            // worn (her 6B45-M was lost so after a transit, user 2026-11-20).
            foreach (EquipmentSlot name in WornSlots)
            {
                Slot slot = equipment.GetSlot(name);
                if (slot.ContainedItem == null)
                {
                    continue;
                }
                // The pockets' slot is locked, so they came off neither for her own pockets nor for what is in them:
                // until 0.54.0 she wore the bot's pockets, and what the player had put in hers was lost on the save.
                var removed = name == EquipmentSlot.Pockets ? slot.RemoveItemWithoutRestrictions() : slot.RemoveItem();
                if (removed.Failed)
                {
                    Plugin.Log.LogWarning($"Gear: the generated item in {name} does not come off: {removed.Error}");
                }
            }
            foreach (EquipmentSlot name in WornSlots)
            {
                Slot slot = equipment.GetSlot(name);
                Item source = sourceOf(name);
                if (source != null)
                {
                    Item clone = source.CloneItem();
                    RememberOriginals(source, clone);
                    var added = name == EquipmentSlot.Pockets ? slot.AddWithoutRestrictions(clone) : slot.Add(clone, false);
                    if (added.Succeeded)
                    {
                        worn++;
                    }
                    else
                    {
                        Plugin.Log.LogWarning($"Gear: {clone.ShortName.Localized()} ({clone.TemplateId}) does not fit {name}: {added.Error}; slot holds {slot.ContainedItem?.ShortName.Localized() ?? "nothing"}");
                        // Still in her gear window, unless what was carried here is not the item there.
                        Item owned = _gear?.GetSlot(name).ContainedItem;
                        if (owned != null && (carried == null
                            || (CarriedOriginals.TryGetValue(source.Id.ToString(), out string ownedId) && ownedId == owned.Id.ToString())))
                        {
                            Kept.Add(name);
                        }
                    }
                }
            }
            if (carried != null)
            {
                // Her copies now point at the carried items; point them on at the gear window items those came from.
                foreach (string clone in Originals.Keys.ToList())
                {
                    if (CarriedOriginals.TryGetValue(Originals[clone], out string original))
                    {
                        Originals[clone] = original;
                    }
                    else
                    {
                        Originals.Remove(clone);
                    }
                }
            }
            _wearingGear = true;
            Plugin.Log.LogInfo(carried != null ? $"Gear carried over from the transit: {worn} slots" : $"Gear window applied: {worn} slots");
            try
            {
                MarkInsured();
            }
            catch (Exception ex)
            {
                // Only marks: never a reason to leave her out of the raid.
                Plugin.Log.LogWarning($"Gear: insured marks failed: {ex.Message}");
            }
            return true;
        }

        /// <summary>
        /// Her raid items are copies with new ids, so the game does not show the insurance of the gear they came from.
        /// Each copy of an insured item is registered as insured with the same insurer, for the raid only: what the
        /// server returns or keeps goes by the profile's own list, which this does not touch.
        /// </summary>
        private static void MarkInsured()
        {
            var session = ClientAppUtils.GetMainApp()?.Session;
            InsuranceCompany insurance = session?.InsuranceCompany;
            InsuredProfileItems[] insured = session?.Profile?.InsuredItems;
            if (insurance == null || insured == null || insured.Length == 0)
            {
                return;
            }
            var byOriginal = insured.Where(i => i?.ItemId != null).GroupBy(i => i.ItemId).ToDictionary(g => g.Key, g => g.First());
            int marked = 0;
            foreach (KeyValuePair<string, string> pair in Originals)
            {
                if (byOriginal.TryGetValue(pair.Value, out InsuredProfileItems entry) && Clones.TryGetValue(pair.Key, out Item clone)
                    && insurance.RegisterSingleItem(new InsuredProfileItems { TraderId = entry.TraderId, ItemId = pair.Key }, clone) != null)
                {
                    marked++;
                }
            }
            Plugin.Log.LogInfo($"Gear: {marked} of her raid items shown as insured");
        }

        /// <summary>A clone has the same items in the same order as its source.</summary>
        private static void RememberOriginals(Item source, Item clone)
        {
            List<Item> sources = source.GetAllItems().ToList();
            List<Item> clones = clone.GetAllItems().ToList();
            if (sources.Count != clones.Count)
            {
                Plugin.Log.LogWarning($"Gear: {clone.ShortName.Localized()} copy differs from its source ({clones.Count} items, {sources.Count}); its insurance is not carried over");
                return;
            }
            for (int i = 0; i < sources.Count; i++)
            {
                Originals[clones[i].Id.ToString()] = sources[i].Id.ToString();
                Clones[clones[i].Id.ToString()] = clones[i];
            }
        }

        /// <summary>
        /// At a transit, while she is alive and wears the gear window's gear: copies of everything she wears, for the next
        /// raid. Nothing goes to the server until the final extraction.
        /// </summary>
        public static void CarryOver(Player her)
        {
            if (!_wearingGear)
            {
                Plugin.Log.LogInfo("Transit: she wears generated gear, nothing to carry over");
                return;
            }
            try
            {
                InventoryEquipment equipment = her.InventoryController.Inventory.Equipment;
                var carried = new Dictionary<EquipmentSlot, Item>();
                CarriedOriginals.Clear();
                int items = 0;
                foreach (EquipmentSlot name in WornSlots)
                {
                    Item worn = equipment.GetSlot(name).ContainedItem;
                    if (worn == null)
                    {
                        continue;
                    }
                    Item copy = worn.CloneItem();
                    List<Item> sources = worn.GetAllItems().ToList();
                    List<Item> copies = copy.GetAllItems().ToList();
                    if (sources.Count != copies.Count)
                    {
                        Plugin.Log.LogWarning($"Transit: {worn.ShortName.Localized()} copy differs from its source ({copies.Count} items, {sources.Count}); its insurance is not carried over");
                        sources.Clear();
                    }
                    for (int i = 0; i < sources.Count; i++)
                    {
                        if (Originals.TryGetValue(sources[i].Id.ToString(), out string original))
                        {
                            CarriedOriginals[copies[i].Id.ToString()] = original;
                        }
                    }
                    carried[name] = copy;
                    items += copies.Count;
                }
                _carried = carried;
                _carriedKept = Kept.ToList();
                foreach (KeyValuePair<string, string> pair in Originals)
                {
                    ChainOriginals[pair.Key] = pair.Value;
                }
                _carriedAt = UnityEngine.Time.realtimeSinceStartup;
                // Still hers: if the next raid fails to dress her, her death there must not be reported for gear she lacks.
                _wearingGear = false;
                Plugin.Log.LogInfo($"Transit: her gear carried over in memory, {carried.Count} slots, {items} items ({CarriedOriginals.Count} from the gear window)");
            }
            catch (Exception ex)
            {
                _carried = null;
                Plugin.Log.LogError($"Transit: could not carry her gear over: {ex}");
            }
        }

        /// <summary>
        /// The carried gear, kept until she is actually in the next raid: after a transit her preparation may run twice
        /// (the raid's bot game is replaced), and both runs must dress her from it.
        /// </summary>
        private static Dictionary<EquipmentSlot, Item> PeekCarried()
        {
            if (_carried != null && UnityEngine.Time.realtimeSinceStartup - _carriedAt > CarryForSeconds)
            {
                Plugin.Log.LogWarning("Transit: carried gear too old, the gear window's is used");
                CarryUsed();
            }
            return _carried;
        }

        /// <summary>She died in a raid of this transit chain: she does not come into the next ones.</summary>
        public static bool DiedBeforeTransit => _lostBeforeTransit;

        /// <summary>She died in a raid that ends in a transit.</summary>
        public static void LostBeforeTransit()
        {
            _lostBeforeTransit = true;
            CarryUsed();
        }

        /// <summary>A raid started from the menu (not a transit): nothing carried applies, and the profile is fresh.</summary>
        public static void NewRaidFromMenu()
        {
            if (_carried != null || _lostBeforeTransit)
            {
                Plugin.Log.LogInfo("Transit state dropped: a new raid from the menu");
            }
            _lostBeforeTransit = false;
            ChainOriginals.Clear();
            // A raid she is not dressed for must not report the copies of an earlier one.
            Originals.Clear();
            Clones.Clear();
            CarryUsed();
        }

        /// <summary>She is in the raid the carried gear was for: it is spent.</summary>
        public static void CarryUsed()
        {
            _carried = null;
            _carriedKept.Clear();
            CarriedOriginals.Clear();
        }

        /// <summary>Her own dogtag, whatever else she wears. A copy with a new id: whoever loots her body keeps it, while the original stays with her gear.</summary>
        private static bool ApplyDogtag(InventoryEquipment equipment)
        {
            Item source = _gear?.GetSlot(EquipmentSlot.Dogtag).ContainedItem;
            if (source == null)
            {
                return false;
            }
            Slot slot = equipment.GetSlot(EquipmentSlot.Dogtag);
            slot.RemoveItem();
            // The slot on a bot's equipment does not list her own dogtag item.
            bool added = slot.AddWithoutRestrictions(source.CloneItem()).Succeeded;
            Plugin.Log.LogInfo($"Her dogtag on the bot: {added}");
            return added;
        }

        /// <summary>She came out alive with the player: what she carries now becomes her gear. True when the server saved it.</summary>
        public static bool SaveOnExtraction(Player her)
        {
            if (!_wearingGear)
            {
                Plugin.Log.LogWarning("Her gear is not saved: she wears generated gear (the gear window held nothing worn), so what she carries is lost");
                return false;
            }
            try
            {
                InventoryEquipment equipment = her.InventoryController.Inventory.Equipment;
                FlatItem[] items = Singleton<ItemFactory>.Instance.TreeToFlatItems(equipment);
                var originals = new JObject();
                foreach (KeyValuePair<string, string> pair in Originals)
                {
                    originals[pair.Key] = pair.Value;
                }
                var body = new JObject { ["equipment"] = equipment.Id.ToString(), ["items"] = JArray.Parse(items.ToJson()), ["originals"] = originals, ["kept"] = KeptNames() };
                // Waits for the answer, so the server has it before the raid's own end request.
                if (!Send(SaveRoute, body))
                {
                    Plugin.Log.LogError($"Could not save her gear ({items.Length} items): it stays as it was before the raid");
                    return false;
                }
                // Only now: a failed save leaves her still wearing it, so her death later can still be reported.
                _wearingGear = false;
                Plugin.Log.LogInfo($"Gear saved on extraction: {items.Length} items");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Could not save her gear: {ex}");
                return false;
            }
        }

        private static JArray KeptNames() => new JArray(Kept.Select(name => name.ToString()));

        /// <summary>
        /// Posts and waits. Tried twice; the same id both times, so a request whose answer alone was lost is not done
        /// again. True when the server says it was done.
        /// </summary>
        private static bool Send(string route, JObject body)
        {
            body["request"] = Guid.NewGuid().ToString("N");
            string text = body.ToString();
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                try
                {
                    string answer = RequestHandler.PostJson(route, text);
                    if (!string.IsNullOrEmpty(answer) && (bool?)JObject.Parse(answer)["ok"] == true)
                    {
                        return true;
                    }
                    Plugin.Log.LogWarning($"{route}, try {attempt}: the server answered '{answer}'");
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"{route}, try {attempt}: {ex.Message}");
                }
            }
            return false;
        }

        /// <summary>She died. The server is told when the raid ends (ReportLost).</summary>
        public static void Died()
        {
            if (_wearingGear)
            {
                _wearingGear = false;
                _lostPending = true;
            }
        }

        /// <summary>
        /// At the end of the raid she died in: her gear is gone. Waits for the answer, so it never runs beside the raid's
        /// own end request. What the player carries out himself is left out of the insurance: he would have it twice.
        /// </summary>
        public static bool ReportLost(Player player, bool keepsEverything)
        {
            if (!_lostPending)
            {
                return false;
            }
            _lostPending = false;
            try
            {
                InventoryEquipment equipment = player.InventoryController.Inventory.Equipment;
                // Dead or left behind, he keeps only what is in his secure container.
                IEnumerable<Item> his = keepsEverything
                    ? equipment.GetAllItems()
                    : equipment.GetSlot(EquipmentSlot.SecuredContainer).ContainedItem?.GetAllItems() ?? Enumerable.Empty<Item>();
                JArray taken = OriginalsOf(his);
                // The map names the insurer's letter for what of hers was insured.
                var body = new JObject
                {
                    ["random"] = Plugin.RandomGearAfterDeath.Value,
                    ["location"] = Singleton<GameWorld>.Instance?.LocationId ?? "",
                    ["taken"] = taken,
                    ["kept"] = KeptNames()
                };
                bool sent = Send(LostRoute, body);
                Plugin.Log.LogInfo($"Gear reported lost: {sent}, {taken.Count} of its items are with the player");
                // Not sent: her gear stays on the server, so at least what he took off her must leave it (ReportTaken).
                return sent;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Could not report her lost gear: {ex}");
                return false;
            }
        }

        /// <summary>
        /// At the end of a chain her gear was not saved (he did not extract, she is not with him, or the save failed), so
        /// her gear stays as it was before the raid. Whatever he took off her leaves it: what he keeps is his now, what he
        /// lost with his death is gone. Otherwise an item moved to his secure container would be had twice.
        /// </summary>
        public static void ReportTaken(Player player, bool extracted)
        {
            try
            {
                InventoryEquipment equipment = player.InventoryController.Inventory.Equipment;
                // Dead or left behind, he keeps only what is in his secure container; the rest he took off her is lost,
                // and her insured items among it go to the insurer, as at her own death.
                JArray all = OriginalsOf(equipment.GetAllItems());
                JArray taken = extracted
                    ? all
                    : OriginalsOf(equipment.GetSlot(EquipmentSlot.SecuredContainer).ContainedItem?.GetAllItems() ?? Enumerable.Empty<Item>());
                var keptIds = new HashSet<string>(taken.Select(t => (string)t));
                var lost = new JArray(all.Where(t => !keptIds.Contains((string)t)));
                if (all.Count == 0)
                {
                    return;
                }
                var body = new JObject
                {
                    ["taken"] = taken,
                    ["lostWith"] = lost,
                    ["location"] = Singleton<GameWorld>.Instance?.LocationId ?? ""
                };
                bool sent = Send(TakenRoute, body);
                Plugin.Log.LogInfo($"Gear: her items the player took off her reported: {sent}, {taken.Count} kept by him, {lost.Count} lost with him");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Could not report what the player took off her: {ex}");
            }
        }

        /// <summary>The items of her gear the given raid copies came from, in this raid or earlier in the transit chain.</summary>
        private static JArray OriginalsOf(IEnumerable<Item> items)
        {
            var taken = new JArray();
            var seen = new HashSet<string>();
            foreach (Item item in items)
            {
                string id = item.Id.ToString();
                if ((Originals.TryGetValue(id, out string original) || ChainOriginals.TryGetValue(id, out original)) && seen.Add(original))
                {
                    taken.Add(original);
                }
            }
            return taken;
        }

        /// <summary>She takes the first primary slot as her main weapon, so an assault rifle goes there.</summary>
        public static void PreferAssaultRifle(Profile profile)
        {
            InventoryEquipment equipment = profile.Inventory.Equipment;
            Slot first = equipment.GetSlot(EquipmentSlot.FirstPrimaryWeapon);
            Slot second = equipment.GetSlot(EquipmentSlot.SecondPrimaryWeapon);
            Item firstWeapon = first.ContainedItem;
            Item secondWeapon = second.ContainedItem;
            if (firstWeapon == null || secondWeapon == null || IsAssaultRifle(firstWeapon) || !IsAssaultRifle(secondWeapon))
            {
                return;
            }
            first.RemoveItem();
            second.RemoveItem();
            bool swapped = first.Add(secondWeapon, false).Succeeded && second.Add(firstWeapon, false).Succeeded;
            Plugin.Log.LogInfo($"Main weapon: {secondWeapon.ShortName.Localized()} swapped into the first slot, ok={swapped}");
        }

        private static bool IsAssaultRifle(Item item) => (item.Template as WeaponTemplate)?.weapClass == AssaultRifleClass;

        private static int TierFor(int level)
        {
            if (_tiers == null)
            {
                _tiers = LoadTiers();
            }
            TierRange match = _tiers.FirstOrDefault(t => level >= t.PlayerMinLevel && level <= t.PlayerMaxLevel);
            return match?.Tier ?? -1;
        }

        private static List<TierRange> LoadTiers()
        {
            string path = Path.Combine(BepInEx.Paths.GameRootPath, TierFile);
            try
            {
                return JsonConvert.DeserializeObject<List<TierRange>>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogInfo($"No progression tiers ({ex.GetType().Name}): gear will not be matched to player level");
                return new List<TierRange>();
            }
        }
    }
}
