using EFT;
using HarmonyLib;

namespace PulchraCompanion
{
    [HarmonyPatch(typeof(PlayerBody), nameof(PlayerBody.IsVisible))]
    internal static class VisibilityPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(PlayerBody __instance, ref bool __result)
        {
            if (!CompanionModel.TryGetVisibility(__instance, out bool visible))
            {
                return true;
            }
            __result = visible;
            return false;
        }
    }

    [HarmonyPatch(typeof(Player), "LateUpdate")]
    internal static class BoneShorteningPatch
    {
        [HarmonyPrefix]
        private static void Torso(Player __instance) => CompanionModel.ShortenBones(__instance, fingers: false);

        [HarmonyPostfix]
        private static void Fingers(Player __instance) => CompanionModel.ShortenBones(__instance, fingers: true);
    }
}
