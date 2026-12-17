using DrakiaXYZ.BigBrain.Brains;
using HarmonyLib;
using SAIN.Models.Preset.Personalities;
using SAIN.Preset.Shared.Models.Preset.Personalities;
using SAIN.Preset.Shared.Personalities.BasePersonality;
using SAIN.SAINComponent.Classes.Info;

namespace PulchraCompanion
{
    /// <summary>
    /// Fixes her SAIN personality at Chad, at the user's choice: she fights rather than falls back. Runs last so it also wins over mods that assign personalities,
    /// such as SAIN Personality Mixer. Only touch this class when SAIN is loaded: it references SAIN's types.
    /// </summary>
    internal static class SainPersonality
    {
        public static void Apply(Harmony harmony)
        {
            var target = AccessTools.Method(typeof(PersonalityDictionary), nameof(PersonalityDictionary.GetPersonality));
            var postfix = new HarmonyMethod(typeof(SainPersonality), nameof(ForceNormal)) { priority = Priority.Last };
            harmony.Patch(target, postfix: postfix);
            // Extract ranks above SAIN's combat, so late in a raid or badly hurt she would leave the fight, and the raid.
            var extract = AccessTools.Method("SAIN.Layers.ExtractLayer:IsActive");
            if (extract == null)
            {
                Plugin.Log.LogWarning("SAIN's extract layer not found: she may leave a fight for an extract");
                return;
            }
            harmony.Patch(extract, prefix: new HarmonyMethod(typeof(SainPersonality), nameof(NoExtract)));
        }

        private static bool NoExtract(CustomLayer __instance, ref bool __result)
        {
            if (!Companion.IsBot(__instance.BotOwner?.ProfileId))
            {
                return true;
            }
            __result = false;
            return false;
        }

        private static void ForceNormal(PersonalityDictionary __instance, SAINBotInfoClass __0, ref PersonalitySettingsClass __1, ref EPersonality __result)
        {
            // Asks the bot itself: SAIN's BotProfile.NickName field is never filled in.
            if (System.Array.IndexOf(Companion.Nicknames, __0?.BotOwner?.Profile?.Nickname) < 0)
            {
                return;
            }
            __result = EPersonality.Chad;
            __1 = __instance[EPersonality.Chad];
            Plugin.Log.LogInfo($"SAIN personality fixed at {__result}");
        }
    }
}
