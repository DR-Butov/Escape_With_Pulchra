using System;
using System.Reflection;
using BepInEx.Bootstrap;
using EFT;
using HarmonyLib;

namespace PulchraCompanion
{
    /// <summary>
    /// Optional mods that should know she is the player's ally. Found by name, so none is needed;
    /// another version of one that lacks the patched method is left as it is.
    /// </summary>
    internal static class ModCompat
    {
        private static readonly FieldInfo LastAggressor = AccessTools.Field(typeof(Player), "LastAggressor");
        private static readonly FieldInfo AccountId = AccessTools.Field(typeof(Profile), nameof(Profile.AccountId));

        private static Type _record;
        private static PropertyInfo _recordId;
        private static PropertyInfo _recordType;
        private static PropertyInfo _recordBrain;
        private static PropertyInfo _recordGroup;

        public static void TryPatch(Harmony harmony)
        {
            Try("DynamicMaps", "com.mpstark.dynamicmaps", () =>
            {
                Patch(harmony, "DynamicMaps.Utils.GameUtils:IsGroupedWithMainPlayer", null, nameof(Grouped));
                Patch(harmony, "DynamicMaps.Utils.GameUtils:DidTeammateKill", null, nameof(TeammateKill));
            });
            Try("Raid Review", "ekky.raidreview", () =>
            {
                _record = AccessTools.TypeByName("RAID_REVIEW.TrackingPlayer") ?? throw new MissingMemberException("TrackingPlayer");
                _recordId = AccessTools.Property(_record, "profileId");
                _recordType = AccessTools.Property(_record, "type");
                _recordBrain = AccessTools.Property(_record, "mod_SAIN_brain");
                _recordGroup = AccessTools.Property(_record, "group");
                if (_recordId == null || _recordType == null || _recordBrain == null || _recordGroup == null)
                {
                    throw new MissingMemberException("TrackingPlayer's properties");
                }
                Patch(harmony, "RAID_REVIEW.OrderedPacketSender:Enqueue", nameof(Recorded), null);
            });
        }

        /// <summary>
        /// PBT gives each PMC bot a career account, and drives those it picks as cheaters by that account. Without
        /// one she is nobody's career: PBT neither takes her over nor counts her kills and death.
        /// </summary>
        public static void LeavePbt(Profile profile)
        {
            if (Chainloader.PluginInfos.ContainsKey("com.local.pbt.client") && AccountId != null)
            {
                Plugin.Log.LogInfo($"PBT: her career account {profile.AccountId} is taken off her");
                AccountId.SetValue(profile, "0");
            }
        }

        private static void Try(string name, string guid, Action patch)
        {
            if (!Chainloader.PluginInfos.ContainsKey(guid))
            {
                return;
            }
            try
            {
                patch();
                Plugin.Log.LogInfo($"{name}: she is shown as an ally");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"{name}: she cannot be shown as an ally, its code has changed: {ex.Message}");
            }
        }

        private static void Patch(Harmony harmony, string method, string prefix, string postfix)
        {
            MethodInfo target = AccessTools.Method(method) ?? throw new MissingMethodException(method);
            harmony.Patch(target,
                prefix == null ? null : new HarmonyMethod(typeof(ModCompat), prefix),
                postfix == null ? null : new HarmonyMethod(typeof(ModCompat), postfix));
        }

        private static void Grouped(IPlayer __0, ref bool __result)
        {
            if (!__result && Companion.IsHerProfile(__0?.ProfileId))
            {
                __result = true;
            }
        }

        private static void TeammateKill(IPlayer __0, ref bool __result)
        {
            if (!__result && __0 is Player && LastAggressor?.GetValue(__0) is IPlayer killer && Companion.IsHerProfile(killer.ProfileId))
            {
                __result = true;
            }
        }

        // Raid Review's page knows no allied bots, only other players: they share the player's group and colour.
        private static void Recorded(object __1)
        {
            try
            {
                if (__1 == null || __1.GetType() != _record || !Companion.IsHerProfile(_recordId.GetValue(__1) as string))
                {
                    return;
                }
                _recordType.SetValue(__1, "HUMAN");
                _recordBrain.SetValue(__1, "PLAYER");
                _recordGroup.SetValue(__1, 0);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Raid Review: her record is left as it is: {ex.Message}");
            }
        }
    }
}
