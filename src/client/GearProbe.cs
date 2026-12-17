using System;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using SPT.Reflection.Utils;

namespace PulchraCompanion
{
    /// <summary>
    /// A test for the gear window: asks the server for the gear item once, then reports how the client built it. The item
    /// reaches the client with the profile, so it shows on the game start after the one that created it.
    /// </summary>
    internal static class GearProbe
    {
        private const string GearTemplateId = "70756c6368726100006b6965"; // same id as the server mod
        private const string EnsureRoute = "/pulchra/gear/ensure";
        private const string FillRoute = "/pulchra/gear/fill";
        private const string BotRoute = "/client/game/bot/generate";
        private const string FilledTag = "pulchra_filled"; // same as the server mod
        private static bool _done;

        /// <summary>The server has put a random set on her that this client does not know yet: nothing may be put on her until a restart.</summary>
        public static bool RestartNeeded { get; private set; }

        /// <summary>Off the main thread, so a slow server cannot stall the menu.</summary>
        private static void Prepare(string role, bool filled)
        {
            bool sent = false;
            try
            {
                RequestHandler.PostJson(EnsureRoute, "{}");
                if (filled)
                {
                    return;
                }
                string body = new JObject { ["conditions"] = new JArray(new JObject { ["Role"] = role, ["Limit"] = 1, ["Difficulty"] = "hard" }) }.ToString();
                JObject inventory = (JObject)JObject.Parse(RequestHandler.PostJson(BotRoute, body))["data"]?[0]?["Inventory"];
                if (inventory == null)
                {
                    Plugin.Log.LogError("Random gear: the server sent no bot");
                    RestartNeeded = false;
                    return;
                }
                sent = true;
                string answer = RequestHandler.PostJson(FillRoute, new JObject { ["equipment"] = inventory["equipment"], ["items"] = inventory["items"] }.ToString());
                RestartNeeded = !string.IsNullOrEmpty(answer) && (bool?)JObject.Parse(answer)["ok"] == true;
                Plugin.Log.LogInfo(RestartNeeded ? "Random gear given. Restart the game to see it." : "Random gear: not given, she has gear already");
            }
            catch (Exception ex)
            {
                if (!sent)
                {
                    RestartNeeded = false;
                }
                Plugin.Log.LogError($"Random gear failed: {ex}");
            }
        }

        public static InventoryEquipment Find(Inventory inventory) =>
            inventory?.QuestStashItems?.GetAllItems().FirstOrDefault(i => i.StringTemplateId == GearTemplateId) as InventoryEquipment;

        public static void Run()
        {
            Inventory inventory = ClientAppUtils.GetMainApp()?.Session?.Profile?.Inventory;
            if (inventory?.QuestStashItems == null || inventory.Equipment == null)
            {
                return;
            }
            CompanionGear.Remember(Find(inventory));
            if (_done)
            {
                return;
            }
            _done = true;
            try
            {
                Item gear = inventory.QuestStashItems.GetAllItems().FirstOrDefault(i => i.StringTemplateId == GearTemplateId);
                // Also fills in anything the item lacks. What changes reaches the client with the next profile load.
                string role = ClientAppUtils.GetMainApp().Session.Profile.Side == EPlayerSide.Usec ? "pmcUSEC" : "pmcBEAR";
                bool filled = gear?.GetItemComponent<TagComponent>()?.Name == FilledTag;
                RestartNeeded = !filled;
                Task.Run(() => Prepare(role, filled));
                if (gear == null)
                {
                    Plugin.Log.LogInfo("Gear probe: no gear item yet. Restart the game to see it.");
                    return;
                }
                var equipment = gear as InventoryEquipment;
                Plugin.Log.LogInfo($"Gear probe: class {gear.GetType().Name}, is equipment {equipment != null}, parent {gear.Parent?.Container?.ID}, "
                    + $"slots {equipment?.Slots?.Count() ?? 0}, player's equipment untouched {inventory.Equipment.Id != gear.Id && inventory.Equipment.StringTemplateId != GearTemplateId}, "
                    + $"player's stash {inventory.Stash?.GetAllItems().Count() ?? 0} items");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Gear probe failed: {ex}");
            }
        }
    }
}
