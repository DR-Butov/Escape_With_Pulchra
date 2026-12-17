using HarmonyLib;

namespace PulchraCompanion
{
    /// <summary>
    /// Keeps the game's own exfiltration layer (PMC brains, priority 79, above hers) from walking her to an exit late in
    /// a raid. SAIN removes that layer only while its own extracts are on, and its extract layer is already off for her
    /// (<see cref="SainPersonality"/>); with SAIN's extracts off, or without SAIN, this one would take her away.
    /// </summary>
    [HarmonyPatch(typeof(ExfiltrationLayer), nameof(ExfiltrationLayer.ShallUseNow))]
    internal static class NoExfil
    {
        [HarmonyPrefix]
        private static bool Prefix(ExfiltrationLayer __instance, ref bool __result)
        {
            if (__instance._owner == null || !Companion.IsBot(__instance._owner.ProfileId))
            {
                return true;
            }
            __result = false;
            return false;
        }
    }
}
