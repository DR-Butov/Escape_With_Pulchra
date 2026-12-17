using EFT.HealthSystem;
using HarmonyLib;

namespace PulchraCompanion
{
    /// <summary>Optional testing aid: keeps the player or her alive so a stray bullet does not end the test.</summary>
    [HarmonyPatch]
    internal static class TestPatches
    {
        [HarmonyPatch(typeof(ActiveHealthController), nameof(ActiveHealthController.ApplyDamage))]
        [HarmonyPrefix]
        private static bool ApplyDamage(ActiveHealthController __instance, ref float __result)
        {
            if (!IsProtected(__instance))
            {
                return true;
            }
            __result = 0f;
            return false;
        }

        [HarmonyPatch(typeof(ActiveHealthController), nameof(ActiveHealthController.Kill))]
        [HarmonyPrefix]
        private static bool Kill(ActiveHealthController __instance) => !IsProtected(__instance);

        private static bool IsProtected(ActiveHealthController health)
        {
            if (health.Player == null)
            {
                return false;
            }
            return (Plugin.InvulnerablePlayer.Value && health.Player.IsYourPlayer)
                || (Plugin.InvulnerableCompanion.Value && Companion.IsBot(health.Player.ProfileId));
        }
    }
}
