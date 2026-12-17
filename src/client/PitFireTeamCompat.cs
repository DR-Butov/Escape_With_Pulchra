using System;
using System.Reflection;
using BepInEx.Bootstrap;
using EFT;
using HarmonyLib;

namespace PulchraCompanion
{
    /// <summary>
    /// PitFireTeam (optional) takes her for a lone PMC. Its teammates and she are kept from ever becoming enemies, and
    /// it from taking her into its team. Found by name; a version without a method goes without that one part.
    /// </summary>
    internal static class PitFireTeamCompat
    {
        private static Type _teamGroup;
        private static Func<string, bool> _isFollower;

        /// <summary>The mod is installed, whether or not its code is as expected.</summary>
        public static bool Present { get; private set; }

        public static bool IsTeammate(string profileId) => _isFollower != null && !string.IsNullOrEmpty(profileId) && _isFollower(profileId);

        /// <summary>Its group of the player's teammates.</summary>
        public static bool IsTeam(BotsGroup group) => _teamGroup != null && _teamGroup.IsInstanceOfType(group);

        public static void TryPatch(Harmony harmony)
        {
            Present = Chainloader.PluginInfos.ContainsKey("xyz.pit.fireteam");
            if (!Present)
            {
                return;
            }
            Part("teammates", () =>
            {
                _teamGroup = AccessTools.TypeByName("pitTeam.Patches.BotsGroupPlayer") ?? throw new MissingMemberException("BotsGroupPlayer");
                _isFollower = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>),
                    Find("pitTeam.Modules.BossPlayers:IsFollowerProfileId"));
            });
            Part("hostility", () => Patch(harmony, "pitTeam.Modules.FollowerGroupHostility:ShareHostility", nameof(ShareHostility)));
            Part("joining", () => harmony.Patch(Find("pitTeam.Modules.BossPlayers:AddBotFollower"),
                new HarmonyMethod(typeof(PitFireTeamCompat), nameof(Joining)), new HarmonyMethod(typeof(PitFireTeamCompat), nameof(Joined))));
            Part("recruiting", () => Patch(harmony, "pitTeam.Modules.AllegiancePmcFriendship:CanRecruit", nameof(No)));
            Part("strangers", () =>
            {
                Patch(harmony, "pitTeam.Modules.AllegiancePmcFriendship:Apply", nameof(SkipHer));
                Patch(harmony, "pitTeam.Modules.AllegiancePmcFriendship:IsCandidate", nameof(No));
            });
            Part("karma", () => Patch(harmony, "pitTeam.Modules.PmcKarmaRuntime:IsFriendlyTarget", nameof(NotFriendlyTarget)));
            Part("the follow order", () => harmony.Patch(AccessTools.Method(typeof(BotGroupRequestController), nameof(BotGroupRequestController.TryAskFollowMeRequest)),
                new HarmonyMethod(typeof(PitFireTeamCompat), nameof(FollowOrder)) { priority = Priority.First }));
            Plugin.Log.LogInfo("PitFireTeam: patches applied");
        }

        private static void Part(string what, Action apply)
        {
            try
            {
                apply();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"PitFireTeam: {what} not patched, its code has changed: {ex.Message}");
            }
        }

        private static MethodInfo Find(string method) => AccessTools.Method(method) ?? throw new MissingMethodException(method);

        private static void Patch(Harmony harmony, string method, string prefix) =>
            harmony.Patch(Find(method), new HarmonyMethod(typeof(PitFireTeamCompat), prefix));

        private static bool IsHer(BotOwner bot) => bot != null && Companion.IsHerProfile(bot.ProfileId);

        private static bool ShareHostility(BotsGroup __0) => !Companion.IsGroup(__0);

        private static bool SkipHer(BotOwner __0) => !IsHer(__0);

        private static bool No(BotOwner __0, ref bool __result)
        {
            if (!IsHer(__0))
            {
                return true;
            }
            __result = false;
            return false;
        }

        private static bool NotFriendlyTarget(Player __0, ref bool __result)
        {
            if (__0 == null || !Companion.IsHerProfile(__0.ProfileId))
            {
                return true;
            }
            __result = false;
            return false;
        }

        private static bool FollowOrder(BotOwner posibleExecuter, ref bool __result)
        {
            if (!IsHer(posibleExecuter))
            {
                return true;
            }
            __result = false;
            return false;
        }

        private static bool Joining(BotOwner __0) => !IsHer(__0);

        /// <summary>Someone met in the raid joined the player: whatever was between them and her is over.</summary>
        private static void Joined(BotOwner __0, object __result)
        {
            try
            {
                Player member = __0 != null ? __0.GetPlayer : null;
                if (__result == null || member == null || !Companion.IsAlive || Companion.Group == null || IsHer(__0))
                {
                    return;
                }
                if (Companion.Group.Enemies.ContainsKey(member))
                {
                    Companion.Group.RemoveEnemy(member);
                    Plugin.Log.LogInfo($"PitFireTeam: {member.Profile?.Nickname} joined the player, no longer her enemy");
                }
                Companion.ForgetAttacker(member);
                if (__0.BotsGroup != null && __0.BotsGroup.Enemies.ContainsKey(Companion.Bot.GetPlayer))
                {
                    __0.BotsGroup.RemoveEnemy(Companion.Bot.GetPlayer);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"PitFireTeam: peace with a new teammate failed: {ex}");
            }
        }
    }
}
