using EFT;
using SAIN;
using SAIN.Components;
using SAIN.Models.Enums;

namespace PulchraCompanion
{
    /// <summary>
    /// A SAIN layer clears its "active" mark only from its own IsActive, and the game stops asking lower layers once a
    /// higher one is active. So when orders take over mid-fight, SAIN goes on believing she is in combat, and its patches
    /// skip BotMover's updates: she gets paths but never walks. Only touch this class when SAIN is loaded.
    /// </summary>
    internal static class SainControl
    {
        public static void ReleaseCombat(BotOwner bot)
        {
            SAINEnableClass.GetSAIN(bot.ProfileId, out BotComponent sain);
            if (sain == null || sain.ActiveLayer == ESAINLayer.None)
            {
                return;
            }
            Plugin.Log.LogInfo($"Cleared SAIN's active layer {sain.ActiveLayer}, so her own movement runs");
            sain.ActiveLayer = ESAINLayer.None;
        }
    }
}
