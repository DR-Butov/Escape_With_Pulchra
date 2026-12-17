using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace PulchraCompanion
{
    /// <summary>Spawns one companion per raid once the raid has started, and runs her per-frame reporting.</summary>
    internal class CompanionDirector : MonoBehaviour
    {
        private const float GearProbeIntervalSeconds = 2f;
        private const float DiagnosticsIntervalSeconds = 30f;
        private const float TestDiagnosticsIntervalSeconds = 5f;
        private const float TestEnemyDistance = 8f;
        private const float TestEnemyNavSearchRadius = 6f;
        private const float FacePlayerDistance = 2.5f;

        internal static readonly Dictionary<EBodyPart, float> BodyPartHealth = new Dictionary<EBodyPart, float>
        {
            { EBodyPart.Head, 35f },
            { EBodyPart.Chest, 160f },
            { EBodyPart.Stomach, 130f },
            { EBodyPart.LeftArm, 100f },
            { EBodyPart.RightArm, 100f },
            { EBodyPart.LeftLeg, 110f },
            { EBodyPart.RightLeg, 110f }
        };

        private GameWorld _world;
        private bool _spawnRequested;
        // Her profile and gear, made while the raid loads, so she comes in at the start with everyone else.
        private Task<BotCreationData> _prepared;
        // Where her preparation stands, for the log when she is late; and when the wait began.
        private static volatile string _stage = "";
        // Which preparation counts: a hung one started again must not touch her gear's records if it wakes up later.
        private static int _attempt;
        // The spawner her preparation used: after a transit the raid's bot game can be replaced after it began.
        private BotSpawner _preparedWith;
        private float _waitingSince = -1f;
        private float _nextWaitLogAt;
        private bool _retried;
        private const float WaitLogSeconds = 10f;
        private const float RetryAfterSeconds = 45f;
        private float _nextDiagnosticsAt;
        // Right after she comes in: if the player is far from her by then (he was moved after her spawn place was
        // taken; 150 m on Woods, 2026-11-20), she is brought behind him once, unless she already fights.
        private static float _spawnedAt = -1f;
        private float _nextSpawnCheckAt;
        private const float SpawnCheckSeconds = 30f;
        private const float SpawnFarMetres = 30f;
        private float _nextGearProbeAt;
        private static bool _modelPreloaded;

        private void Update()
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            if (world != _world)
            {
                _world = world;
                _spawnRequested = false;
                _prepared = null;
                _waitingSince = -1f;
                _nextWaitLogAt = 0f;
                _retried = false;
                _preparedWith = null;
                _spawnedAt = -1f;
                _stage = "";
                Companion.Reset();
                CompanionOrders.Reset();
                CompanionChat.Reset();
                CompanionReporter.Reset();
                CompanionLoot.Reset();
                CompanionGear.Reset();
                CompanionWeapons.Reset();
                CompanionMeds.Reset();
                CoopBridge.Reset();
                if (world != null)
                {
                    CompanionGearScreen.Reset();
                }
            }
            if (world == null && Time.time >= _nextGearProbeAt)
            {
                _nextGearProbeAt = Time.time + GearProbeIntervalSeconds;
                GearProbe.Run();
                if (!_modelPreloaded)
                {
                    _modelPreloaded = true;
                    CompanionModel.Preload(Plugin.ModelFolder);
                }
                HerMenuBundles.Keep();
            }
            if (world != null)
            {
                HerMenuBundles.Release();
                // Before the bot game check: in Fika another player's game has none, and shows the host's companion.
                CoopBridge.Update();
            }
            if (world == null || !Singleton<IBotGame>.Instantiated)
            {
                return;
            }

            if (!_spawnRequested)
            {
                TrySpawn(world);
                return;
            }

            BotOwner bot = Companion.Bot;
            Player player = Companion.MainPlayer;
            if (bot == null || bot.IsDead || player == null)
            {
                return;
            }

            BringNearAfterSpawn(bot, player);
            CompanionReporter.Update(bot, player);
            CompanionLoot.UpdateAutoLoot(bot, player);
            CompanionWeapons.Update(bot);
            CompanionMeds.Update();
            PlayerTrail.Record(player);
            if (Plugin.TestEnemyKey.Value && Input.GetKeyDown(KeyCode.F9))
            {
                SpawnTestEnemy();
            }
            if (Plugin.TestEnemyKey.Value && Input.GetKeyDown(KeyCode.F10))
            {
                CompanionOrders.DebugFacePlayer(FacePlayerDistance);
            }
            MoveProbe.CheckKeys(bot, player);
            if (Time.time >= _nextDiagnosticsAt)
            {
                _nextDiagnosticsAt = Time.time + (Plugin.TestEnemyKey.Value ? TestDiagnosticsIntervalSeconds : DiagnosticsIntervalSeconds);
                LogDiagnostics(bot, player);
            }
        }

        private void BringNearAfterSpawn(BotOwner bot, Player player)
        {
            if (_spawnedAt < 0f || Time.time < _nextSpawnCheckAt)
            {
                return;
            }
            if (Time.time > _spawnedAt + SpawnCheckSeconds)
            {
                _spawnedAt = -1f;
                return;
            }
            _nextSpawnCheckAt = Time.time + 1f;
            // Only while she follows: an order to hold or to scout may well send her or leave her far away.
            if (CompanionOrders.Current != OrderType.Follow)
            {
                _spawnedAt = -1f;
                return;
            }
            float distance = Vector3.Distance(bot.Position, player.Position);
            if (distance <= SpawnFarMetres || CompanionOrders.VisibleEnemies(bot).Any())
            {
                return;
            }
            Vector3 from = bot.Position;
            Vector3 to = FindSpawnPosition(player);
            // The mover's own teleport: the player's alone leaves the mover tied to where she was, and it sets her back there.
            bot.Mover.Teleport(to);
            _spawnedAt = -1f;
            Plugin.Log.LogWarning($"Companion: {distance:F0} m from the player {Time.time - _spawnedAtLogged:F1} s after her spawn, at {from}; brought behind him to {to}");
        }

        private static float _spawnedAtLogged;

        private void TrySpawn(GameWorld world)
        {
            IBotGame game = Singleton<IBotGame>.Instance;
            Player player = world.MainPlayer;
            BotSpawner spawner = game.BotsController?.BotSpawner;
            if (player == null || spawner == null || !spawner.IsProfilesLoaded)
            {
                return;
            }
            if (player.Side == EPlayerSide.Savage)
            {
                _spawnRequested = true;
                Plugin.Log.LogInfo("Scav raid: companion stays home");
                return;
            }
            // Fika: only the host's game has her; a headless host has no player of its own to follow.
            if (CoopBridge.NotHere)
            {
                _spawnRequested = true;
                Plugin.Log.LogInfo("Fika: this game is not the host, or a headless host: no companion here");
                return;
            }
            // Switched only in the menu, so it holds for the whole transit chain.
            if (!Plugin.TakeAlong.Value)
            {
                _spawnRequested = true;
                Plugin.Log.LogInfo("Companion: not taken into this raid");
                return;
            }
            if (CompanionGear.DiedBeforeTransit)
            {
                // The raid's end must know the player, to end the chain.
                Companion.MainPlayer = player;
                // Dead is dead for the rest of the transit chain; she is back in the next raid from the menu.
                _spawnRequested = true;
                Plugin.Log.LogInfo("Companion: she died before the transit; she does not come into this raid");
                return;
            }
            if (_prepared != null && _preparedWith != spawner)
            {
                // A transit: the bot game she was prepared with was the last raid's, replaced since. Prepare again.
                Plugin.Log.LogWarning($"Companion: the raid's bot game changed after her preparation began (raid {game.Status}); preparing her again");
                _prepared = null;
            }
            if (_prepared == null)
            {
                Companion.MainPlayer = player;
                Plugin.Log.LogInfo($"Companion: preparing her while the raid is {game.Status}");
                _preparedWith = spawner;
                _prepared = Prepare(spawner, player, ++_attempt);
            }
            if (!Started(game) || !_prepared.IsCompleted)
            {
                WatchLate(game, spawner, player);
                return;
            }
            // A cancelled task counts as failed too; its result must not be asked for.
            bool failed = _prepared.Status != TaskStatus.RanToCompletion || _prepared.Result == null;
            if (failed && !_retried)
            {
                _retried = true;
                Plugin.Log.LogWarning($"Companion: her preparation failed, once more: {_prepared.Exception?.GetBaseException()}");
                _preparedWith = spawner;
                _prepared = Prepare(spawner, player, ++_attempt);
                return;
            }
            _spawnRequested = true;
            if (failed)
            {
                Plugin.Log.LogError($"Companion spawn failed while preparing: {_prepared.Exception?.GetBaseException()}");
                return;
            }
            Activate(game, spawner, player, _prepared.Result);
        }

        /// <summary>
        /// Whether the raid has begun: the bot game says so, or the game itself does. After a transit the first may lag.
        /// </summary>
        private static bool Started(IBotGame game) =>
            game.Status == GameStatus.Started
            || (Singleton<AbstractGame>.Instantiated && Singleton<AbstractGame>.Instance.Status == GameStatus.Started);

        /// <summary>
        /// While she has not come in: every 10 s the log says both games' states and her preparation's stage. If the raid
        /// has run 45 s and her preparation still hangs, it starts again, once.
        /// </summary>
        private void WatchLate(IBotGame game, BotSpawner spawner, Player player)
        {
            if (Time.time >= _nextWaitLogAt)
            {
                _nextWaitLogAt = Time.time + WaitLogSeconds;
                string main = Singleton<AbstractGame>.Instantiated ? $"{Singleton<AbstractGame>.Instance.GetType().Name} {Singleton<AbstractGame>.Instance.Status}" : "none";
                Plugin.Log.LogWarning($"Companion: not in yet: bot game {game.GetType().Name} {game.Status}, game {main}, preparation {_prepared?.Status}, stage '{_stage}', waited {(_waitingSince < 0f ? 0f : Time.time - _waitingSince):F0} s since the start");
            }
            // The wait counts from the raid's start, not from the loading screen.
            if (!Started(game))
            {
                return;
            }
            if (_waitingSince < 0f)
            {
                _waitingSince = Time.time;
            }
            float waited = Time.time - _waitingSince;
            if (!_retried && waited >= RetryAfterSeconds && _prepared != null && !_prepared.IsCompleted)
            {
                _retried = true;
                Plugin.Log.LogWarning("Companion: her preparation hangs; starting it again");
                _preparedWith = spawner;
                _prepared = Prepare(spawner, player, ++_attempt);
            }
        }

        /// <summary>Her generated profile, with her health and the gear window's gear, and its models loaded.</summary>
        private static async Task<BotCreationData> Prepare(BotSpawner spawner, Player player, int attempt)
        {
            WildSpawnType role = player.Side == EPlayerSide.Bear ? WildSpawnType.pmcBEAR : WildSpawnType.pmcUSEC;
            // Server PMC profiles arrive as Savage; SPT's PmcBotSidePatch assigns the real side when one is chosen.
            var request = new GetProfileDataParams(EPlayerSide.Savage, role, BotDifficulty.hard, 0f, new BotSpawnParams { Id_spawn = "pulchra_companion" });
            _stage = "generating her profile";
            BotCreationData data = await CreateProfileForPlayerLevel(request, spawner, player.Profile.Info.Level);
            _stage = "fetching her health from the server";
            Dictionary<EBodyPart, CompanionHealth.Part> kept = await CompanionHealth.Fetch();
            if (attempt != _attempt)
            {
                Plugin.Log.LogWarning($"Companion: an abandoned preparation ({attempt}) woke up; it stops before her gear");
                return null;
            }
            foreach (Profile profile in data.Profiles)
            {
                ApplyHealth(profile, kept);
            }
            _stage = "putting on her gear and loading its models";
            await ApplyGear(data);
            foreach (Profile profile in data.Profiles)
            {
                CompanionGear.PreferAssaultRifle(profile);
            }
            _stage = "ready";
            Plugin.Log.LogInfo("Companion: prepared");
            return data;
        }

        private static async void Activate(IBotGame game, BotSpawner spawner, Player player, BotCreationData data)
        {
            try
            {
                Vector3 position = FindSpawnPosition(player);
                Plugin.Log.LogInfo($"Companion: spawn place {position}, the player at {player.Position}");
                data.AddPosition(position, AICorePointHolder.GetClosest(position).Id);
                BotZone zone = spawner.GetClosestZone(position, out _);

                foreach (Profile profile in data.Profiles)
                {
                    Companion.ProfileId = profile.Id;
                    profile.Info.Nickname = Companion.Nickname;
                    ModCompat.LeavePbt(profile);
                }
                spawner._inSpawnProcess++; // balanced by ActivateBotCallback
                await spawner._botCreator.ActivateBot(
                    data, zone, shallBeGroup: false,
                    (bot, botZone) => CreateOwnGroup(game, spawner, bot, botZone),
                    bot => OnActivated(spawner, bot, data),
                    spawner.GetCancelToken());
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Companion spawn failed: {ex}");
            }
        }

        /// <summary>Rolls bot profiles until the generated gear belongs to the player's tier.</summary>
        private static async Task<BotCreationData> CreateProfileForPlayerLevel(GetProfileDataParams request, BotSpawner spawner, int playerLevel)
        {
            int rolls = 1;
            BotCreationData data = await BotCreationData.Create(request, spawner._botCreator, 1, spawner);
            while (data.Profiles.Count > 0 && CompanionGear.ShouldReroll(data.Profiles[0], playerLevel, rolls))
            {
                rolls++;
                data = await BotCreationData.Create(request, spawner._botCreator, 1, spawner);
            }
            return data;
        }

        /// <summary>Her own items' models were not part of the generated profile, so their bundles load here.</summary>
        private static async Task ApplyGear(BotCreationData data)
        {
            foreach (Profile profile in data.Profiles)
            {
                if (CompanionGear.ApplyGear(profile))
                {
                    await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(
                        ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Local,
                        profile.GetAllPrefabPaths(allCustomization: false).ToArray(), JobYieldPriority.General, null, ObjectsFactory.DefaultCancellationToken);
                }
            }
        }

        /// <summary>
        /// Registers her before the group is built: PreActivate evaluates this first, and the hostility
        /// patches and the ORBIT exclusion must already know her when the brain is created.
        /// </summary>
        private static BotsGroup CreateOwnGroup(IBotGame game, BotSpawner spawner, BotOwner bot, BotZone zone)
        {
            Companion.Bot = bot;
            bot.Profile.Info.Nickname = Companion.Nickname;
            spawner.SetBotAsEnemy(bot);
            // Not those who leave the player alone.
            var enemies = spawner.GetBotEnemiesList(bot).Where(e => e.BotsGroup == null || Companion.HostileToPlayer(e.BotsGroup)).ToList();
            var group = new BotsGroup(zone, game, bot, enemies, spawner._deadBodiesController, spawner._allPlayers, forBoss: false);
            spawner.Groups.AddNoKey(group, zone);
            Companion.Group = group;
            foreach (BotOwner other in spawner._bots.BotOwners.ToList())
            {
                Companion.MirrorPlayerHostility(other, other.BotsGroup);
            }
            return group;
        }

        private static void OnActivated(BotSpawner spawner, BotOwner bot, BotCreationData data)
        {
            spawner.ActivateBotCallback(bot, data, null, false, Stopwatch.StartNew());
            _spawnedAt = _spawnedAtLogged = Time.time;
            MoveProbe.Reset();
            PlayerTrail.Reset();
            CompanionModel.Apply(bot, Plugin.ModelFolder);
            CompanionGear.CarryUsed();
            CompanionChat.Say("raid_start", 0f);
            var health = bot.GetPlayer.HealthController;
            Plugin.Log.LogInfo($"Companion spawned: profile={bot.ProfileId} side={bot.Profile.Info.Side} " +
                $"head={health.GetBodyPartHealth(EBodyPart.Head).Maximum} chest={health.GetBodyPartHealth(EBodyPart.Chest).Maximum} " +
                $"stomach={health.GetBodyPartHealth(EBodyPart.Stomach).Maximum} arm={health.GetBodyPartHealth(EBodyPart.LeftArm).Maximum} " +
                $"leg={health.GetBodyPartHealth(EBodyPart.LeftLeg).Maximum}");
        }

        /// <summary>Raider-level health. Set on the profile because the health controller is built from it.</summary>
        /// <summary>
        /// Her maxima, and the hit points she kept from the last raid (full without the server mod). A destroyed part
        /// starts at 1 hit point: a bot given 0 would start with the part already gone, or dead.
        /// </summary>
        private static void ApplyHealth(Profile profile, Dictionary<EBodyPart, CompanionHealth.Part> kept)
        {
            var text = new List<string>();
            foreach (var part in BodyPartHealth)
            {
                Profile.HealthInfo.ValueInfo value = profile.Health.BodyParts[part.Key].Health;
                value.Maximum = part.Value;
                float current = part.Value;
                if (kept != null && kept.TryGetValue(part.Key, out CompanionHealth.Part saved))
                {
                    current = Mathf.Clamp(saved.Current, 1f, part.Value);
                }
                value.Current = current;
                text.Add($"{part.Key} {current:F0}/{part.Value:F0}");
            }
            Plugin.Log.LogInfo($"Health: she starts with {string.Join(", ", text)}{(kept == null ? " (nothing kept)" : "")}");
        }

        private static Vector3 FindSpawnPosition(Player player)
        {
            Vector3 behind = player.Position - player.Transform.forward * 2f;
            return NavMesh.SamplePosition(behind, out NavMeshHit hit, 3f, NavMesh.AllAreas) ? hit.position : player.Position;
        }

        private static void LogDiagnostics(BotOwner bot, Player player)
        {
            BotsGroup group = bot.BotsGroup;
            Plugin.Log.LogInfo(
                $"Companion: order={CompanionOrders.Current} dist={Vector3.Distance(bot.Position, player.Position):F1} " +
                $"player={player.Position} bot={bot.Position} hp={CompanionOrders.HealthPercent(bot.GetPlayer)} " +
                $"layer={bot.Brain?.ActiveLayerName()} enemies={group?.Enemies.Count} " +
                $"playerIsEnemy={group?.Enemies.ContainsKey(player)}");
        }

        private static async void SpawnTestEnemy()
        {
            try
            {
                IBotGame game = Singleton<IBotGame>.Instance;
                BotSpawner spawner = game.BotsController.BotSpawner;
                Player player = Companion.MainPlayer;
                var request = new GetProfileDataParams(EPlayerSide.Savage, WildSpawnType.assault, BotDifficulty.normal, 0f, new BotSpawnParams { Id_spawn = "pulchra_test" });
                BotCreationData data = await BotCreationData.Create(request, spawner._botCreator, 1, spawner);
                Vector3 wanted = player.Position + player.LookDirection * TestEnemyDistance;
                Vector3 position = NavMesh.SamplePosition(wanted, out NavMeshHit hit, TestEnemyNavSearchRadius, NavMesh.AllAreas) ? hit.position : player.Position;
                data.AddPosition(position, AICorePointHolder.GetClosest(position).Id);
                BotZone zone = spawner.GetClosestZone(position, out _);
                spawner._inSpawnProcess++;
                await spawner._botCreator.ActivateBot(
                    data, zone, shallBeGroup: false, spawner.GetGroupAndSetEnemies,
                    bot =>
                    {
                        spawner.ActivateBotCallback(bot, data, null, false, Stopwatch.StartNew());
                        Plugin.Log.LogInfo($"TEST enemy {bot.Profile.Nickname} spawned {Vector3.Distance(position, player.Position):F1} from player");
                    },
                    spawner.GetCancelToken());
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Test enemy spawn failed: {ex}");
            }
        }
    }
}
