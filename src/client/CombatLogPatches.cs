using EFT;
using EFT.InventoryLogic;
using EFT.Ballistics;
using HarmonyLib;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>Records what she does in a fight, and voices the moments only the game's events reveal.</summary>
    [HarmonyPatch]
    internal static class CombatLogPatches
    {
        private const float ShotLogIntervalSeconds = 2f;
        private const float FriendlyFireCooldownSeconds = 10f;
        private const float ShootingVoiceCooldownSeconds = 30f;
        private const float PlayerKillVoiceCooldownSeconds = 30f;
        private const float PlayerKillVoiceDistance = 30f;

        private static int _shots;
        private static int _hits;
        private static float _nextShotLogAt;

        [HarmonyPatch(typeof(Player), nameof(Player.OnMakingShot))]
        [HarmonyPostfix]
        private static void Shot(Player __instance)
        {
            if (!Companion.IsBot(__instance.ProfileId))
            {
                // A shot that misses still counts as opening fire on the player.
                if (Companion.MainPlayer != null && __instance.AIData?.BotOwner?.Memory?.GoalEnemy?.Person?.ProfileId == Companion.MainPlayer.ProfileId)
                {
                    Companion.PlayerAttackedBy(__instance);
                }
                return;
            }
            _shots++;
            CompanionVoice.Play("shooting", ShootingVoiceCooldownSeconds);
            if (Time.time >= _nextShotLogAt)
            {
                _nextShotLogAt = Time.time + ShotLogIntervalSeconds;
                Plugin.Log.LogInfo($"Companion fired: total shots={_shots} hits={_hits} goal={Companion.Bot.Memory.GoalEnemy?.Nickname ?? "none"}");
                LogAim(__instance);
            }
        }

        /// <summary>How far each possible line of fire passes from the target's body, which shows whether her model throws off her aim.</summary>
        private static void LogAim(Player her)
        {
            Vector3? target = Companion.Bot.Memory.GoalEnemy?.Person?.MainParts?[BodyPartType.body]?.Position;
            if (target == null || !(her.HandsController is Player.FirearmController weapon))
            {
                return;
            }
            Vector3 barrel = weapon.CurrentFireport.position;
            Vector3 eyes = Companion.Bot.LookSensor.ShootStartPos;
            Plugin.Log.LogInfo($"Aim: range {Vector3.Distance(barrel, target.Value):F0} m, barrel line misses by {Miss(barrel, weapon.WeaponDirection, target.Value):F2} m, "
                + $"eye line by {Miss(eyes, her.LookDirection, target.Value):F2} m, barrel is {eyes.y - barrel.y:F2} m below the eyes");
        }

        private static float Miss(Vector3 from, Vector3 direction, Vector3 target) =>
            Vector3.Cross(direction.normalized, target - from).magnitude;

        /// <summary>Her shots start at the point the bot aims from, not at the barrel of a model that differs from the man it was fitted to.</summary>
        [HarmonyPatch(typeof(Player.FirearmController), nameof(Player.FirearmController.Shot))]
        [HarmonyPrefix]
        private static void AimFromEyes(Player.FirearmController __instance, Player ____player)
        {
            if (Companion.IsBot(____player.ProfileId))
            {
                __instance.IsAIShootFromEyes = () => true;
            }
        }

        // The game tops up a bot's ammunition for free when it reloads: its magazine refill also takes from the secure
        // container, where bots get rounds for nothing. Hers is real, so she refills from her own rounds instead.
        [HarmonyPatch(typeof(BotReload), nameof(BotReload.AddAmmoToMagazines))]
        [HarmonyPrefix]
        private static bool OwnRoundsForMagazines(BotReload __instance)
        {
            if (!IsHerFreeAmmo(__instance))
            {
                return true;
            }
            CompanionAmmo.Fill(Companion.Bot);
            return false;
        }

        /// <summary>For the log: each magazine change of hers, what was in the gun and what she takes.</summary>
        [HarmonyPatch(typeof(BotReload), nameof(BotReload.ReloadMagazine))]
        [HarmonyPrefix]
        private static void LogReload(BotReload __instance, Magazine foundMag)
        {
            if (Companion.Bot?.WeaponManager?.Reload != __instance)
            {
                return;
            }
            // Only a log line: whatever it throws must not reach the reload, which has set Reloading already.
            try
            {
                Weapon weapon = __instance._weapon;
                Magazine current = weapon?.GetCurrentMagazine();
                _reloads++;
                Plugin.Log.LogInfo($"Reload #{_reloads}: {weapon?.ShortName.Localized()}, magazine in it {(current != null ? $"{current.Count}/{current.MaxCount}" : "none")}, "
                    + $"taking {(foundMag != null ? $"{foundMag.Count}/{foundMag.MaxCount}" : "none")}; {CompanionAmmo.Describe(Companion.Bot.GetPlayer?.InventoryController, weapon)}");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning($"Reload log failed: {ex.Message}");
            }
        }

        private static int _reloads;

        [HarmonyPatch(typeof(BotReload), nameof(BotReload.AddAmmoToPockets))]
        [HarmonyPrefix]
        private static bool NoFreeRounds(BotReload __instance) => !IsHerFreeAmmo(__instance);

        private static bool IsHerFreeAmmo(BotReload reload) =>
            !Plugin.FreeAmmo.Value && Companion.Bot?.WeaponManager?.Reload == reload;

        [HarmonyPatch(typeof(Player), nameof(Player.ApplyShot))]
        [HarmonyPrefix]
        private static void ShotHit(Player __instance, DamageInfo damageInfo)
        {
            if (Companion.IsBot(damageInfo.Player?.iPlayer?.ProfileId))
            {
                _hits++;
            }
            if (Companion.MainPlayer != null && __instance.ProfileId == Companion.MainPlayer.ProfileId && damageInfo.Player?.iPlayer != null)
            {
                Companion.PlayerAttackedBy(damageInfo.Player.iPlayer);
            }
            if (Companion.IsBot(__instance.ProfileId))
            {
                Companion.SheWasHitBy(damageInfo.Player?.iPlayer);
            }
            if (Companion.MainPlayer != null && Companion.IsBot(__instance.ProfileId)
                && damageInfo.Player?.iPlayer?.ProfileId == Companion.MainPlayer.ProfileId)
            {
                CompanionChat.Say("friendly_fire", FriendlyFireCooldownSeconds);
            }
        }

        /// <summary>
        /// An extraction keeps what she carries. A transit carries it to the next raid in memory (CompanionGear.CarryOver),
        /// to be saved at the final extraction. If the player dies or runs out of time, her gear stays as it was.
        /// </summary>
        [HarmonyPatch(typeof(LocalGame), nameof(LocalGame.Stop))]
        [HarmonyPrefix]
        private static void RaidEnding(LocalGame __instance, string profileId, ExitStatus exitStatus) =>
            OnRaidEnding(__instance.Status, profileId, exitStatus);

        /// <summary>The raid's end for her; also from Fika's own game class (CoopBridge).</summary>
        internal static void OnRaidEnding(GameStatus status, string profileId, ExitStatus exitStatus)
        {
            // The game ignores a second call while it is ending; so must this, or it undoes what the first one kept.
            if (status == GameStatus.Stopping || status == GameStatus.Stopped)
            {
                return;
            }
            if (Companion.MainPlayer == null || profileId != Companion.MainPlayer.ProfileId)
            {
                return;
            }
            bool alive = Companion.IsAlive;
            if (alive)
            {
                // Whatever the player's end, she keeps the wounds she has for the next raid.
                CompanionHealth.SaveFrom(Companion.Bot.GetPlayer);
            }
            bool lostReported = CompanionGear.ReportLost(Companion.MainPlayer,
                exitStatus == ExitStatus.Transit || exitStatus == ExitStatus.Survived || exitStatus == ExitStatus.Runner);
            if (exitStatus == ExitStatus.Transit)
            {
                Plugin.Log.LogInfo($"Raid ends: Transit, she is {(alive ? "alive" : "dead or gone")}");
                if (alive)
                {
                    CompanionGear.CarryOver(Companion.Bot.GetPlayer);
                }
                else if (Companion.Bot != null)
                {
                    CompanionGear.LostBeforeTransit();
                }
                return;
            }
            bool extracted = exitStatus == ExitStatus.Survived || exitStatus == ExitStatus.Runner;
            Plugin.Log.LogInfo($"Raid ends: {exitStatus}, she is {(Companion.Bot == null ? "not in the raid" : alive ? "alive" : "dead or gone")}, "
                + $"wearing the gear window's gear: {CompanionGear.WearingGear}");
            bool saved = false;
            if (!extracted)
            {
                Plugin.Log.LogInfo($"Her gear is not saved: the player did not extract ({exitStatus})");
            }
            else if (!alive)
            {
                Plugin.Log.LogWarning("Her gear is not saved: she is not alive at the end of the raid");
            }
            else
            {
                saved = CompanionGear.SaveOnExtraction(Companion.Bot.GetPlayer);
            }
            // Her gear stays as it was, so what the player took off her must leave it, or he would have it twice.
            if (!saved && !lostReported)
            {
                CompanionGear.ReportTaken(Companion.MainPlayer, extracted);
            }
            // The transit chain is over, however the next raid is started. After the reports: they read the chain's copies.
            CompanionGear.NewRaidFromMenu();
        }

        /// <summary>Every death passes here, with a killer or without one (a mine, bleeding, a fall).</summary>
        [HarmonyPatch(typeof(Player), nameof(Player.OnDead))]
        [HarmonyPrefix]
        private static void Died(Player __instance, EDamageType damageType, IPlayer ___LastAggressor)
        {
            if (!Companion.IsBot(__instance.ProfileId))
            {
                return;
            }
            Plugin.Log.LogInfo($"Companion died: {damageType}, killer {___LastAggressor?.Profile?.Nickname ?? "none"}");
            CompanionChat.Say("death", 0f);
            CompanionGear.Died();
            CompanionHealth.SaveDead();
        }

        [HarmonyPatch(typeof(Player), nameof(Player.OnBeenKilledByAggressor))]
        [HarmonyPrefix]
        private static void Killed(Player __instance, IPlayer aggressor)
        {
            if (Companion.Bot == null || aggressor == null)
            {
                return;
            }
            if (Companion.IsBot(aggressor.ProfileId))
            {
                Plugin.Log.LogInfo($"Companion killed {__instance.Profile.Nickname} ({__instance.Profile.Info.Settings.Role})");
                CompanionChat.Say("enemy_killed", 0f, ("enemy", __instance.Profile.Nickname));
            }
            else if (Companion.IsBot(__instance.ProfileId))
            {
                // Her death itself is handled in Died, which also sees deaths without a killer.
                Plugin.Log.LogInfo($"Companion was killed by {aggressor.Profile.Nickname}");
            }
            else if (Companion.MainPlayer != null && __instance.ProfileId == Companion.MainPlayer.ProfileId)
            {
                Plugin.Log.LogInfo($"Player was killed by {aggressor.Profile.Nickname}");
            }
            else if (Companion.MainPlayer != null && aggressor.ProfileId == Companion.MainPlayer.ProfileId && Companion.IsAlive
                && Vector3.Distance(__instance.Position, Companion.Bot.Position) <= PlayerKillVoiceDistance)
            {
                CompanionVoice.Play("player_kill", PlayerKillVoiceCooldownSeconds);
            }
        }
    }
}
