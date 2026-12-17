using EFT;
using EFT.InputSystem;
using HarmonyLib;

namespace PulchraCompanion
{
    /// <summary>
    /// While the order menu is open, number keys choose an order instead of switching weapons or using quick slots.
    /// The menu closes on the press itself, so the key is kept from the game until it is let go.
    /// </summary>
    [HarmonyPatch]
    internal static class InputPatches
    {
        [HarmonyPatch(typeof(PlayerOwner), nameof(PlayerOwner.TranslateCommand))]
        [HarmonyPrefix]
        private static bool BlockNumberKeys(ECommand command, ref InputNode.ETranslateResult __result)
        {
            if (!CompanionUi.KeepsNumberKeys || !IsNumberKeyCommand(command))
            {
                return true;
            }
            __result = InputNode.ETranslateResult.BlockAll;
            return false;
        }

        private static bool IsNumberKeyCommand(ECommand command)
        {
            string name = command.ToString();
            return name.Contains("Slot") || name.StartsWith("SelectFirstPrimary") || name.StartsWith("SelectSecondPrimary")
                || name.Contains("SelectSecondaryWeapon");
        }
    }
}
