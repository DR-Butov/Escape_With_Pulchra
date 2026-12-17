using System.Reflection;
using EFT;
using HarmonyLib;

namespace PulchraCompanion
{
    /// <summary>Keeps ORBIT's brain layer away from her. ORBIT is optional and has no public exclusion by bot.</summary>
    internal static class OrbitCompat
    {
        public static void TryPatch(Harmony harmony)
        {
            // Another ORBIT version may rename the parameter or overload the method: that must not stop the plugin's start.
            try
            {
                MethodInfo target = AccessTools.Method("Orbit.Brain.OrbitBrainLayer:IsExcludedRole");
                if (target == null)
                {
                    Plugin.Log.LogInfo("ORBIT not found, or its layer changed: no exclusion applied");
                    return;
                }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(OrbitCompat), nameof(Excluded)));
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning($"ORBIT exclusion not applied: {ex.Message}");
            }
        }

        private static void Excluded(BotOwner botOwner, ref bool __result)
        {
            if (botOwner != null && Companion.IsBot(botOwner.ProfileId))
            {
                __result = true;
            }
        }
    }
}
