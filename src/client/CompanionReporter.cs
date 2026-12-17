using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>Watches what she sees and suffers, and turns it into spoken lines.</summary>
    internal static class CompanionReporter
    {
        private const float CheckIntervalSeconds = 0.5f;
        private const float SameEnemyCooldownSeconds = 30f;
        private const float EnemyLineCooldownSeconds = 4f;
        private const float HitLineCooldownSeconds = 15f;
        private const float WoundedLineCooldownSeconds = 60f;
        private const int WoundedPercent = 35;
        private const float MinIdleSeconds = 120f;
        private const float MaxIdleSeconds = 240f;
        private const float TreatmentLineCooldownSeconds = 30f;
        private const float CloseEnemyDistance = 8f;
        private const float CloseEnemyVoiceCooldownSeconds = 20f;
        private const float LookDistance = 8f;
        private const float LookAngle = 10f;
        private const float LookSeconds = 4f;
        private const float LookVoiceCooldownSeconds = 120f;
        private const float FarDistance = 30f;
        private const float FarVoiceCooldownSeconds = 90f;
        private const float StillDistance = 1f;
        private const float StillSeconds = 90f;
        private const float StillVoiceCooldownSeconds = 300f;
        private const int PlayerHitPercent = 3;   // a hit in one check, not a bleeding's slow loss
        private const float PlayerHitVoiceCooldownSeconds = 60f;
        private const float NoAmmoVoiceCooldownSeconds = 60f;
        private const float AmmoCheckSeconds = 2f;   // with her guns empty the check walks her inventory
        private const float MoreEnemiesSeconds = 15f;
        private const float MoreEnemiesVoiceCooldownSeconds = 30f;
        private const float AimDistance = 60f;
        private const float AimMiss = 0.5f;       // metres between the player's line of sight and her chest
        private const float AimSeconds = 1f;
        private const float AimVoiceCooldownSeconds = 60f;

        private static readonly Dictionary<string, float> _announcedUntil = new Dictionary<string, float>();
        private static float _nextCheckAt;
        private static int _lastHealth = -1;
        private static float _nextIdleAt;
        private static bool _wasTreating;
        private static float _lookedFor;
        private static Vector3 _stillAt;
        private static float _stillSince;
        private static int _lastPlayerHealth = -1;
        private static bool _hadAmmo = true;
        private static float _nextAmmoCheckAt;
        private static float _lastAnnouncedAt = -1000f;
        private static float _aimedFor;

        public static void Reset()
        {
            _announcedUntil.Clear();
            _nextCheckAt = 0f;
            _lastHealth = -1;
            _wasTreating = false;
            _lookedFor = 0f;
            _stillSince = Time.time;
            _stillAt = Vector3.zero;
            _lastPlayerHealth = -1;
            _hadAmmo = true;
            _nextAmmoCheckAt = 0f;
            _lastAnnouncedAt = -1000f;
            _aimedFor = 0f;
            _nextIdleAt = Time.time + Random.Range(MinIdleSeconds, MaxIdleSeconds);
        }

        public static void Update(BotOwner bot, Player player)
        {
            CompanionVoice.Update();
            if (Time.time < _nextCheckAt)
            {
                return;
            }
            _nextCheckAt = Time.time + CheckIntervalSeconds;

            bool anyVisible = AnnounceVisibleEnemies(bot, player);
            ReportHealth(bot);
            ReportTreatment(bot);
            ReportLongLook(bot, anyVisible);
            ReportPlayerFar(bot, player, anyVisible);
            ReportPlayerStill(player, anyVisible);
            ReportPlayerHit(player);
            ReportPlayerAim(bot, player);
            ReportAmmo(bot);
            if (anyVisible)
            {
                _nextIdleAt = Time.time + Random.Range(MinIdleSeconds, MaxIdleSeconds);
            }
            else if (Time.time >= _nextIdleAt)
            {
                _nextIdleAt = Time.time + Random.Range(MinIdleSeconds, MaxIdleSeconds);
                CompanionChat.Say("idle", 0f);
            }
        }

        private static bool AnnounceVisibleEnemies(BotOwner bot, Player player)
        {
            bool any = false;
            foreach (EnemyInfo enemy in CompanionOrders.VisibleEnemies(bot))
            {
                any = true;
                if (Vector3.Distance(enemy.Person.Position, bot.Position) <= CloseEnemyDistance)
                {
                    CompanionVoice.Play("enemy_close", CloseEnemyVoiceCooldownSeconds);
                }
                string id = enemy.ProfileId;
                if (_announcedUntil.TryGetValue(id, out float until) && Time.time < until)
                {
                    continue;
                }
                _announcedUntil[id] = Time.time + SameEnemyCooldownSeconds;
                // Another one soon after the last: "more?" in her voice, the text still says where.
                if (Time.time - _lastAnnouncedAt <= MoreEnemiesSeconds)
                {
                    CompanionVoice.Play("enemy_more", MoreEnemiesVoiceCooldownSeconds);
                }
                _lastAnnouncedAt = Time.time;
                Vector3 position = enemy.Person.Position;
                CompanionChat.Say(LineGroupFor(enemy.Person.Profile.Info.Settings.Role), EnemyLineCooldownSeconds,
                    ("dir", DirectionFrom(player, position)),
                    ("distance", Mathf.RoundToInt(Vector3.Distance(position, player.Position))),
                    ("enemy", enemy.Nickname));
            }
            return any;
        }

        /// <summary>The player has kept the crosshair on her for a while, with nothing else going on.</summary>
        private static void ReportLongLook(BotOwner bot, bool enemyVisible)
        {
            Camera camera = Camera.main;
            bool looking = false;
            if (camera != null && !enemyVisible)
            {
                Vector3 from = camera.transform.position;
                Vector3 head = bot.GetPlayer.PlayerBones.Head.Original.position;
                looking = Vector3.Distance(from, head) <= LookDistance
                    && Vector3.Angle(camera.transform.forward, head - from) <= LookAngle
                    && !Physics.Linecast(from, head, LayersMaskController.HighPolyWithTerrainMask);
            }
            _lookedFor = looking ? _lookedFor + CheckIntervalSeconds : 0f;
            if (_lookedFor >= LookSeconds)
            {
                _lookedFor = 0f;
                CompanionVoice.Play("long_look", LookVoiceCooldownSeconds);
            }
        }

        /// <summary>The player has run far off while she follows him (voice only: "player_far").</summary>
        private static void ReportPlayerFar(BotOwner bot, Player player, bool enemyVisible)
        {
            if (!enemyVisible && CompanionOrders.Current == OrderType.Follow
                && Vector3.Distance(bot.Position, player.Position) > FarDistance)
            {
                CompanionVoice.Play("player_far", FarVoiceCooldownSeconds);
            }
        }

        /// <summary>The player has stood about in one place for a long while, nothing going on ("player_idle").</summary>
        private static void ReportPlayerStill(Player player, bool enemyVisible)
        {
            if (enemyVisible || Vector3.Distance(player.Position, _stillAt) > StillDistance)
            {
                _stillAt = player.Position;
                _stillSince = Time.time;
                return;
            }
            if (Time.time - _stillSince >= StillSeconds)
            {
                _stillSince = Time.time;
                CompanionVoice.Play("player_idle", StillVoiceCooldownSeconds);
            }
        }

        /// <summary>The player aims down his sights at her for a second (voice only: "player_aims").</summary>
        private static void ReportPlayerAim(BotOwner bot, Player player)
        {
            Camera camera = Camera.main;
            bool aiming = false;
            if (camera != null && player.HandsController != null && player.HandsController.IsAiming)
            {
                Vector3 from = camera.transform.position;
                Vector3 chest = bot.GetPlayer.PlayerBones.Spine3.Original.position;
                Vector3 to = chest - from;
                float along = Vector3.Dot(to, camera.transform.forward);
                aiming = along > 0f && to.magnitude <= AimDistance
                    && Vector3.Cross(camera.transform.forward, to).magnitude <= AimMiss
                    && !Physics.Linecast(from, chest, LayersMaskController.HighPolyWithTerrainMask);
            }
            _aimedFor = aiming ? _aimedFor + CheckIntervalSeconds : 0f;
            if (_aimedFor >= AimSeconds)
            {
                _aimedFor = 0f;
                CompanionVoice.Play("player_aims", AimVoiceCooldownSeconds);
            }
        }

        /// <summary>The player has just been hurt (voice only: "player_hit").</summary>
        private static void ReportPlayerHit(Player player)
        {
            int health = CompanionOrders.HealthPercent(player);
            if (_lastPlayerHealth >= 0 && _lastPlayerHealth - health >= PlayerHitPercent && player.HealthController.IsAlive)
            {
                CompanionVoice.Play("player_hit", PlayerHitVoiceCooldownSeconds);
            }
            _lastPlayerHealth = health;
        }

        /// <summary>None of her guns can shoot any more, not even after a reload (voice only: "no_ammo").</summary>
        private static void ReportAmmo(BotOwner bot)
        {
            if (Time.time < _nextAmmoCheckAt)
            {
                return;
            }
            _nextAmmoCheckAt = Time.time + AmmoCheckSeconds;
            bool hasAmmo = CompanionAmmo.CanFireAny(bot.GetPlayer);
            if (_hadAmmo && !hasAmmo)
            {
                CompanionVoice.Play("no_ammo", NoAmmoVoiceCooldownSeconds);
            }
            _hadAmmo = hasAmmo;
        }

        private static void ReportHealth(BotOwner bot)
        {
            int health = CompanionOrders.HealthPercent(bot.GetPlayer);
            if (_lastHealth >= 0 && health < _lastHealth)
            {
                if (health <= WoundedPercent)
                {
                    CompanionChat.Say("heavily_wounded", WoundedLineCooldownSeconds);
                }
                else
                {
                    CompanionChat.Say("hit", HitLineCooldownSeconds);
                }
            }
            _lastHealth = health;
        }

        private static void ReportTreatment(BotOwner bot)
        {
            bool treating = bot.Medecine.Using;
            if (treating && !_wasTreating)
            {
                Plugin.Log.LogInfo($"Treating herself, hp={CompanionOrders.HealthPercent(bot.GetPlayer)}");
                CompanionChat.Say(CompanionMeds.Treating == EDamageEffectType.Fracture ? "heal_splint" : "heal_start",
                    TreatmentLineCooldownSeconds);
            }
            else if (!treating && _wasTreating)
            {
                Plugin.Log.LogInfo($"Treatment over, hp={CompanionOrders.HealthPercent(bot.GetPlayer)}");
            }
            _wasTreating = treating;
        }

        private static string LineGroupFor(WildSpawnType role)
        {
            if (role == WildSpawnType.pmcBEAR || role == WildSpawnType.pmcUSEC)
            {
                return "enemy_pmc";
            }
            if (role.IsBoss())
            {
                return "enemy_boss";
            }
            if (role == WildSpawnType.assault || role == WildSpawnType.marksman || role == WildSpawnType.cursedAssault)
            {
                return "enemy_scav";
            }
            return "enemy_other";
        }

        private static string DirectionFrom(Player player, Vector3 position)
        {
            Vector3 flatLook = player.LookDirection;
            flatLook.y = 0f;
            Vector3 flatTo = position - player.Position;
            flatTo.y = 0f;
            float angle = Vector3.SignedAngle(flatLook, flatTo, Vector3.up);
            if (Mathf.Abs(angle) <= 45f)
            {
                return Loc.T("dir_ahead");
            }
            if (Mathf.Abs(angle) >= 135f)
            {
                return Loc.T("dir_behind");
            }
            return angle > 0f ? Loc.T("dir_right") : Loc.T("dir_left");
        }
    }
}
