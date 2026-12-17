using CommonAssets.Scripts.Game;
using EFT;
using EFT.HealthSystem;
using EFT.Interactive;
using HarmonyLib;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Situations the game itself notices for her, turned into her voice (voice only, no text): what her bot would say
    /// with the game's voice, which <see cref="BotVoicePatches"/> silences, and the player's exfil starting.
    /// </summary>
    [HarmonyPatch]
    internal static class SituationPatches
    {
        private const float ReloadCooldownSeconds = 20f;
        private const float GrenadeCooldownSeconds = 10f;
        private const float UnderFireCooldownSeconds = 45f;
        private const float InjuryCooldownSeconds = 60f;
        private const float ExtractionCooldownSeconds = 60f;
        private const float PlayerGrenadeDangerDistance = 15f;

        /// <summary>What the game has her (or anyone) say directly: a reload, a grenade thrown.</summary>
        [HarmonyPatch(typeof(Player), nameof(Player.Say))]
        [HarmonyPrefix]
        private static void PlayerSay(Player __instance, EPhraseTrigger phrase)
        {
            if (Companion.IsBot(__instance.ProfileId))
            {
                Heard(phrase);
            }
        }

        /// <summary>What her bot means to say, before the game's own delays and its "can talk" setting drop it.</summary>
        [HarmonyPatch(typeof(BotTalk), nameof(BotTalk.Say))]
        [HarmonyPrefix]
        private static void BotSay(BotTalk __instance, EPhraseTrigger type)
        {
            if (__instance._owner != null && Companion.IsBot(__instance._owner.ProfileId))
            {
                Heard(type);
            }
        }

        [HarmonyPatch(typeof(BotTalk), nameof(BotTalk.TrySay), typeof(EPhraseTrigger), typeof(ETagStatus?), typeof(bool))]
        [HarmonyPrefix]
        private static void BotTrySay(BotTalk __instance, EPhraseTrigger type)
        {
            if (__instance._owner != null && Companion.IsBot(__instance._owner.ProfileId))
            {
                Heard(type);
            }
        }

        private static void Heard(EPhraseTrigger phrase)
        {
            switch (phrase)
            {
                case EPhraseTrigger.OnWeaponReload:
                    CompanionVoice.Play("reload", ReloadCooldownSeconds);
                    break;
                case EPhraseTrigger.OnGrenade:
                    CompanionVoice.Play("grenade_throw", GrenadeCooldownSeconds);
                    break;
                case EPhraseTrigger.OnEnemyGrenade:
                    CompanionVoice.Play("grenade_warning", GrenadeCooldownSeconds);
                    break;
            }
        }

        /// <summary>
        /// The player's own grenade coming down near her: the game warns no bot of a friend's grenade aloud, so this
        /// does, from where the bots' own warning takes its danger point.
        /// </summary>
        [HarmonyPatch(typeof(BotsController), nameof(BotsController.OnGrenadeThrow))]
        [HarmonyPostfix]
        private static void GrenadeThrown(Grenade grenade, Vector3 position, Vector3 force, float mass)
        {
            Player her = Companion.Bot?.GetPlayer;
            if (grenade == null || grenade is SmokeGrenade || her == null || !Companion.IsAlive
                || grenade.ProfileId == null || grenade.ProfileId != Companion.MainPlayer?.ProfileId)
            {
                return;
            }
            Vector3 danger = AIGrenadeHelper.FindDangerPoint(position, force, mass);
            if (Vector3.Distance(danger, her.Position) <= PlayerGrenadeDangerDistance)
            {
                CompanionVoice.Play("grenade_warning", GrenadeCooldownSeconds);
            }
        }

        /// <summary>Bullets flying past her, not from the player (his are friendly fire, said elsewhere).</summary>
        [HarmonyPatch(typeof(BotMemory), nameof(BotMemory.SetUnderFire))]
        [HarmonyPostfix]
        private static void UnderFire(BotMemory __instance, IPlayer source)
        {
            if (__instance._owner == null || !Companion.IsBot(__instance._owner.ProfileId))
            {
                return;
            }
            if (source != null && (source.ProfileId == Companion.MainPlayer?.ProfileId || Companion.IsBot(source.ProfileId)))
            {
                return;
            }
            CompanionVoice.Play("under_fire", UnderFireCooldownSeconds);
        }

        /// <summary>A broken leg, or a bleeding starting.</summary>
        [HarmonyPatch(typeof(BotMemory), nameof(BotMemory.EffectStartedEvent))]
        [HarmonyPostfix]
        private static void EffectStarted(BotMemory __instance, IHealthEffect obj)
        {
            if (__instance._owner == null || !Companion.IsBot(__instance._owner.ProfileId))
            {
                return;
            }
            if (obj is IFracture && (obj.BodyPart == EBodyPart.LeftLeg || obj.BodyPart == EBodyPart.RightLeg))
            {
                CompanionVoice.Play("leg_broken", InjuryCooldownSeconds);
            }
            else if (obj is IHeavyBleeding || obj is ILightBleeding)
            {
                CompanionVoice.Play("bleeding", InjuryCooldownSeconds);
            }
        }

        /// <summary>The player's exfil timer starts, at an exit with its own timer (a car is <see cref="CarCountdown"/>).</summary>
        [HarmonyPatch(typeof(EndByExitTrigerScenario), nameof(EndByExitTrigerScenario.StartExtraction))]
        [HarmonyPostfix]
        private static void ExtractionStarted(Player player)
        {
            if (player != null && player.ProfileId == Companion.MainPlayer?.ProfileId && Companion.IsAlive)
            {
                CompanionVoice.Play("extraction", ExtractionCooldownSeconds);
            }
        }

        /// <summary>
        /// A car's countdown starts with the player at it: an exit with a shared timer and a fare (the player has just
        /// paid). Its point turns to Countdown, which the scenario follows here.
        /// </summary>
        [HarmonyPatch(typeof(EndByExitTrigerScenario), nameof(EndByExitTrigerScenario.OnStatusChangedHandler))]
        [HarmonyPostfix]
        private static void CarCountdown(ExfiltrationPoint point, EExfiltrationStatus prevStatus)
        {
            Player player = Companion.MainPlayer;
            if (point == null || player == null || !Companion.IsAlive || prevStatus == EExfiltrationStatus.Countdown
                || point.Status != EExfiltrationStatus.Countdown || point.Settings.ExfiltrationType != EExfiltrationType.SharedTimer
                || point.TransferItemRequirement == null || !point.Entered.Contains(player))
            {
                return;
            }
            CompanionVoice.Play("extraction_car", ExtractionCooldownSeconds);
        }
    }
}
