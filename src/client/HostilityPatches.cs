using EFT;
using HarmonyLib;

namespace PulchraCompanion
{
    /// <summary>
    /// Her group never treats the player as an enemy. Other groups treat her exactly as they treat the player.
    /// </summary>
    [HarmonyPatch]
    internal static class HostilityPatches
    {
        [HarmonyPatch(typeof(BotsGroup), nameof(BotsGroup.IsPlayerEnemy))]
        [HarmonyPostfix]
        private static void IsPlayerEnemy(BotsGroup __instance, IPlayer player, ref bool __result)
        {
            Player main = Companion.MainPlayer;
            if (main == null || Companion.Bot == null || player == null)
            {
                return;
            }
            if (Companion.IsGroup(__instance))
            {
                if (player.Id == main.Id || Companion.IsOtherHuman(player))
                {
                    __result = false;
                }
                return;
            }
            if (player.Id == main.Id)
            {
                Companion.RememberRoll(__instance, __result);
            }
            if (Companion.IsBot(player.ProfileId))
            {
                __result = Companion.HostileToPlayer(__instance);
            }
        }

        [HarmonyPatch(typeof(BotsGroup), nameof(BotsGroup.AddEnemy))]
        [HarmonyPrefix]
        private static bool AddEnemy(BotsGroup __instance, IPlayer person, EBotEnemyCause cause, ref bool __result)
        {
            Player main = Companion.MainPlayer;
            if (main == null || Companion.Bot == null || person == null)
            {
                return true;
            }

            bool block = Companion.IsGroup(__instance) && (person.Id == main.Id || PitFireTeamCompat.IsTeammate(person.ProfileId) || Companion.IsOtherHuman(person));
            // The player's other teammates are never her enemies, nor she theirs, whoever hits whom.
            block |= Companion.IsBot(person.ProfileId) && PitFireTeamCompat.IsTeam(__instance);
            if (!block && Companion.IsBot(person.ProfileId) && IsAutomaticCause(cause))
            {
                block = !Companion.HostileToPlayer(__instance);
            }
            // Nor does she start on those who leave the player alone (rogues to a USEC, Santa), unless they attacked.
            if (!block && Companion.IsGroup(__instance) && !Companion.Forced && IsAutomaticCause(cause))
            {
                BotOwner other = person.AIData?.BotOwner;
                // A bot still without a group is decided on when it has one (GroupAssigned, PlayerBecameEnemy).
                block = other != null && other.BotsGroup != __instance && (other.BotsGroup == null || !Companion.HostileToPlayer(other.BotsGroup));
            }
            if (block)
            {
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(BotsGroup), nameof(BotsGroup.AddEnemy))]
        [HarmonyPostfix]
        private static void PlayerBecameEnemy(BotsGroup __instance, IPlayer person, bool __result)
        {
            if (__result && Companion.MainPlayer != null && Companion.Bot != null && person != null && person.Id == Companion.MainPlayer.Id)
            {
                Companion.GroupTurnedOnPlayer(__instance);
            }
        }

        [HarmonyPatch(typeof(BotSpawner), nameof(BotSpawner.GetGroupAndSetEnemies))]
        [HarmonyPostfix]
        private static void GroupAssigned(BotOwner bot, BotsGroup __result)
        {
            Companion.MirrorPlayerHostility(bot, __result);
        }

        // Causes that only reflect faction rules. Being shot at must still make a bot fight back.
        private static bool IsAutomaticCause(EBotEnemyCause cause) =>
            cause == EBotEnemyCause.initial || cause == EBotEnemyCause.initCauseEnemy || cause == EBotEnemyCause.checkAddTODO
            || cause == EBotEnemyCause.addBotAtGroup || cause == EBotEnemyCause.addBotNoGroup;
    }
}
