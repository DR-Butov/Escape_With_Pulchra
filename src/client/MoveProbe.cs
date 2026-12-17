using System.Text;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace PulchraCompanion
{
    /// <summary>
    /// A probe for shortcuts while following (2026-11-27): can she vault a window or a low wall, and can she crouch
    /// through a hole, off the navmesh, without the bot mover pulling her back? Only with Debug / Enable test enemy
    /// key. F11: she walks straight towards the player and tries the game's vault each frame. F6: she crouches and
    /// walks straight towards the player. Both log what stands between, her player state, how far she is from the
    /// navmesh, and any jump (a teleport by the mover shows as "Jump:" from FollowLogic). See docs/Dev Log.md.
    /// </summary>
    internal static class MoveProbe
    {
        private enum Kind { None, Vault, Crouch }

        private const float TurnSeconds = 0.4f;
        private const float VaultSeconds = 4f;
        private const float AfterVaultSeconds = 3f;
        // After the last move she walks on until she is back on the navmesh, or the mover would teleport her back to
        // where she was last linked, on the other side.
        private const float BackOnNavMeshSeconds = 3f;
        private const float NavMeshLinkDistance = 0.4f;
        private const float CrouchSeconds = 8f;
        private const float CrouchReach = 1.5f;
        private const float StuckSeconds = 1.5f;
        private const float StuckProgress = 0.2f;
        private const float TraceSeconds = 0.5f;
        private const float ScanDistance = 4f;
        private const float EyeHeight = 1.5f;
        private static readonly float[] ScanHeights = { 0.3f, 0.6f, 0.9f, 1.2f, 1.5f, 1.8f };

        private static Kind _kind;
        private static float _startedAt;
        private static float _vaultedAt = -1f;
        private static Vector3 _direction;
        private static float _nextTraceAt;
        private static Vector3 _progressFrom;
        private static float _progressSince;
        private static string _lastRefusal;
        private static bool _environmentLogged;

        public static bool Active => _kind != Kind.None;

        /// <summary>Another layer (SAIN) took her over: the probe ends rather than resume minutes later.</summary>
        public static void Abort(BotOwner bot)
        {
            if (_kind != Kind.None)
            {
                End(bot, "another layer took over");
            }
        }

        /// <summary>Called by the director each frame of the raid, with her alive.</summary>
        public static void CheckKeys(BotOwner bot, Player player)
        {
            if (!Plugin.TestEnemyKey.Value)
            {
                return;
            }
            if (Input.GetKeyDown(KeyCode.F11))
            {
                Begin(bot, player, Kind.Vault);
            }
            else if (Input.GetKeyDown(KeyCode.F6))
            {
                Begin(bot, player, Kind.Crouch);
            }
        }

        /// <summary>
        /// Run by FollowLogic before the order. True while the probe drives her, so the order leaves her alone.
        /// </summary>
        public static bool Update(BotOwner bot)
        {
            if (_kind == Kind.None)
            {
                return false;
            }
            Player me = bot.GetPlayer;
            Player player = Companion.MainPlayer;
            if (me == null || player == null || bot.IsDead)
            {
                End(bot, "she or the player is gone");
                return false;
            }
            try
            {
                return _kind == Kind.Vault ? UpdateVault(bot, me) : UpdateCrouch(bot, me, player);
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"Move probe failed: {ex}");
                End(bot, "error");
                return false;
            }
        }

        private static void Begin(BotOwner bot, Player player, Kind kind)
        {
            if (_kind != Kind.None)
            {
                End(bot, "restarted");
            }
            LogEnvironment(bot);
            Vector3 toPlayer = player.Position - bot.Position;
            toPlayer.y = 0f;
            if (toPlayer.sqrMagnitude < 0.01f)
            {
                Plugin.Log.LogInfo("Move probe: she stands on the player, nothing to do");
                return;
            }
            _direction = toPlayer.normalized;
            _kind = kind;
            _startedAt = Time.time;
            _vaultedAt = -1f;
            _nextTraceAt = 0f;
            _progressFrom = bot.Position;
            _progressSince = Time.time;
            _lastRefusal = null;
            bot.StopMove();
            bot.Sprint(false);
            if (kind == Kind.Crouch)
            {
                bot.SetPose(0f);
                NavMeshHold.Hold(CrouchSeconds);
            }
            Plugin.Log.LogInfo($"Move probe {kind}: start at {bot.Position}, player at {player.Position}, {toPlayer.magnitude:F1} m, "
                + $"navmesh path {PathLength(bot.Position, player.Position)}, {OffNavMesh(bot.Position)}");
            Plugin.Log.LogInfo($"Move probe {kind}: obstacle towards the player: {Scan(bot.Position, _direction)}");
        }

        private static bool UpdateVault(BotOwner bot, Player me)
        {
            float elapsed = Time.time - _startedAt;
            Face(bot);
            if (elapsed < TurnSeconds)
            {
                return true;
            }
            if (_vaultedAt < 0f)
            {
                me.Move(Vector2.up);
                if (me.MovementContext.TryVaulting())
                {
                    _vaultedAt = Time.time;
                    NavMeshHold.Hold(AfterVaultSeconds);
                    Plugin.Log.LogInfo($"Move probe Vault: vaulting at {bot.Position} after {elapsed:F1} s, state {State(me)}; {VaultModel(me)}");
                }
                else
                {
                    LogRefusal(me);
                }
                if (elapsed > VaultSeconds)
                {
                    End(bot, $"no vault in {VaultSeconds} s; last refusal: {_lastRefusal}");
                }
            }
            else
            {
                me.Move(Vector2.up);
                // After a climb onto something thick (a pipe, a leaning panel) the way down is another move.
                if (me.VaultingComponent is EFT.Vaulting.VaultingComponent vaulting && !vaulting.IsVaulting() && me.MovementContext.TryVaulting())
                {
                    _vaultedAt = Time.time;
                    NavMeshHold.Hold(AfterVaultSeconds);
                    Plugin.Log.LogInfo($"Move probe Vault: another move at {bot.Position}, state {State(me)}; {VaultModel(me)}");
                }
                if (Time.time - _vaultedAt > AfterVaultSeconds)
                {
                    bool linked = NavMesh.SamplePosition(bot.Position, out NavMeshHit _, NavMeshLinkDistance, NavMesh.AllAreas);
                    if (linked)
                    {
                        End(bot, "vaulted, back on the navmesh");
                    }
                    else if (Time.time - _vaultedAt > AfterVaultSeconds + BackOnNavMeshSeconds)
                    {
                        End(bot, "vaulted, but off the navmesh: the mover will teleport her back (a Jump: line)");
                    }
                    else
                    {
                        NavMeshHold.Hold(0.5f);
                    }
                }
            }
            Trace(bot, me);
            return true;
        }

        private static bool UpdateCrouch(BotOwner bot, Player me, Player player)
        {
            float elapsed = Time.time - _startedAt;
            bot.SetPose(0f);
            Face(bot);
            if (elapsed < TurnSeconds)
            {
                return true;
            }
            me.Move(Vector2.up);
            Trace(bot, me);
            Vector3 flat = player.Position - bot.Position;
            flat.y = 0f;
            if (flat.magnitude <= CrouchReach)
            {
                End(bot, "reached the player");
            }
            else if (elapsed > CrouchSeconds)
            {
                End(bot, $"time up, {flat.magnitude:F1} m from the player");
            }
            else if (Vector3.Distance(bot.Position, _progressFrom) > StuckProgress)
            {
                _progressFrom = bot.Position;
                _progressSince = Time.time;
            }
            else if (Time.time - _progressSince > StuckSeconds)
            {
                End(bot, $"stuck, {flat.magnitude:F1} m from the player; ahead: {Scan(bot.Position, _direction)}");
            }
            return true;
        }

        private static void Face(BotOwner bot)
        {
            bot.Steering.LookToPoint(bot.Position + Vector3.up * EyeHeight + _direction * 10f);
        }

        private static void End(BotOwner bot, string why)
        {
            Kind kind = _kind;
            _kind = Kind.None;
            NavMeshHold.Release();
            if (bot != null && !(bot.GetPlayer?.VaultingComponent is EFT.Vaulting.VaultingComponent v && v.IsVaulting())
                && NavMesh.SamplePosition(bot.Position, out NavMeshHit _, NavMeshLinkDistance, NavMesh.AllAreas))
            {
                NavMeshHold.Relink(bot);
            }
            Player me = bot?.GetPlayer;
            if (me != null)
            {
                me.Move(Vector2.zero);
            }
            if (bot != null && !bot.IsDead)
            {
                bot.SetPose(1f);
                Plugin.Log.LogInfo($"Move probe {kind}: end ({why}) at {bot.Position}, state {State(me)}, {OffNavMesh(bot.Position)}");
            }
        }

        private static void Trace(BotOwner bot, Player me)
        {
            if (Time.time < _nextTraceAt)
            {
                return;
            }
            _nextTraceAt = Time.time + TraceSeconds;
            Plugin.Log.LogInfo($"Move probe {_kind}: at {bot.Position}, state {State(me)}, pose {me.PoseLevel:F2}, grounded {me.MovementContext.IsGrounded}, "
                + $"{OffNavMesh(bot.Position)}, mover moving {bot.Mover?.IsMoving}, layer {bot.Brain?.ActiveLayerName()}");
        }

        private static void LogRefusal(Player me)
        {
            string why;
            if (me.VaultingComponent == null)
            {
                why = "no vaulting component (SAIN's patch did not give her one)";
            }
            else if (me.VaultingGameplayRestrictions == null)
            {
                why = "no vaulting restrictions object";
            }
            else if (!me.VaultingGameplayRestrictions.CanVaulting())
            {
                why = "restricted (inventory, medicine, pose, weapon or grenade)";
            }
            else if (!me.IsForwardInputDirection)
            {
                why = $"no forward input ({me.InputDirection})";
            }
            else
            {
                why = "the game's vault finds no move";
            }
            if (why != _lastRefusal)
            {
                _lastRefusal = why;
                Plugin.Log.LogInfo($"Move probe Vault: not vaulting: {why}; {VaultModel(me)}");
            }
        }

        /// <summary>What the game's vault model sees: the obstacle, which move it allows, and her stamina.</summary>
        private static string VaultModel(Player me)
        {
            if (!(me.VaultingComponent is EFT.Vaulting.VaultingComponent component) || component._vaultingModelDebug == null)
            {
                return "no vault model";
            }
            var model = component._vaultingModelDebug;
            var obstacle = model._obstacleCalculatorModel;
            return $"obstacle height {obstacle.MainObstacleHeight:F2}, length {obstacle.MainObstacleLength:F2}, behind ratio {obstacle.BehindObstacleRatio:F2}, terrain {obstacle.IsTerrain}, "
                + $"vault move {model._vaultingStatesModel.VaultState.CanMove()}, climb move {model._vaultingStatesModel.ClimbState.CanMove()}, "
                + $"stairs {model._stairsCalculatorModel.IsStairsCondition()}, auto vault setting {me.MovementContext.AutoVaultingSettingEnabled}, "
                + $"stamina: can vault {me.Physical.CanVault}, can climb {me.Physical.CanClimb}, legs {me.Physical.Stamina.Current:F0}, hands {me.Physical.HandsStamina.Current:F0}, "
                + $"sprint {me.IsSprintEnabled}, grounded {me.MovementContext.IsGrounded}";
        }

        private static string State(Player me) => me?.MovementContext?.CurrentState?.Name.ToString() ?? "?";

        /// <summary>Once a raid, on the first probe: the navmesh's agent sizes and her vaulting ability.</summary>
        private static void LogEnvironment(BotOwner bot)
        {
            if (_environmentLogged)
            {
                return;
            }
            _environmentLogged = true;
            var text = new StringBuilder("Move probe: navmesh agents:");
            for (int i = 0; i < NavMesh.GetSettingsCount(); i++)
            {
                NavMeshBuildSettings s = NavMesh.GetSettingsByIndex(i);
                text.Append($" [{NavMesh.GetSettingsNameFromID(s.agentTypeID)} id {s.agentTypeID}: height {s.agentHeight:F2}, radius {s.agentRadius:F2}, climb {s.agentClimb:F2}, slope {s.agentSlope:F0}]");
            }
            Player me = bot.GetPlayer;
            text.Append($"; her vaulting component {(me?.VaultingComponent != null ? "yes" : "no")}");
            if (me?.VaultingParameters != null)
            {
                text.Append($", vault height {me.MovementContext.VaultingHeight:F2}");
            }
            Plugin.Log.LogInfo(text.ToString());
        }

        /// <summary>Resets the once-a-raid log; called when a raid starts.</summary>
        public static void Reset()
        {
            _kind = Kind.None;
            _environmentLogged = false;
        }

        /// <summary>What a ray at each height towards the player hits within a few metres: the shape of a window or hole.</summary>
        private static string Scan(Vector3 feet, Vector3 direction)
        {
            var text = new StringBuilder();
            foreach (float height in ScanHeights)
            {
                Vector3 from = feet + Vector3.up * height;
                text.Append(Physics.Raycast(from, direction, out RaycastHit hit, ScanDistance, LayersMaskController.PlayerStaticCollisionsMask)
                    ? $" {height:F1} m: {hit.distance:F2} m ({hit.collider.name});"
                    : $" {height:F1} m: clear;");
            }
            return text.ToString();
        }

        private static string OffNavMesh(Vector3 position) =>
            NavMesh.SamplePosition(position, out NavMeshHit hit, 2f, NavMesh.AllAreas)
                ? $"navmesh {Vector3.Distance(position, hit.position):F2} m away"
                : "no navmesh within 2 m";

        private static string PathLength(Vector3 from, Vector3 to)
        {
            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(from, to, NavMesh.AllAreas, path))
            {
                return "none";
            }
            float length = 0f;
            for (int i = 1; i < path.corners.Length; i++)
            {
                length += Vector3.Distance(path.corners[i - 1], path.corners[i]);
            }
            return $"{length:F1} m ({path.status})";
        }
    }
}
