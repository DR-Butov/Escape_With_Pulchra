using DrakiaXYZ.BigBrain.Brains;
using EFT;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Outranks SAIN so orders win: she only hands control to SAIN combat when the fight is close or she is
    /// being hit, and never while a fresh order has priority or while she is past the order's leash.
    /// </summary>
    internal class FollowLayer : CustomLayer
    {
        private const float SeenEnemyMemorySeconds = 5f;
        private const float HitMemorySeconds = 5f;
        private const float RecheckIntervalSeconds = 0.5f;
        private const float FollowLeash = 40f;
        private const float HoldLeash = 20f;
        private const float DestinationEngageDistance = 25f;
        public const float DefendDistance = 150f;

        private bool _active;
        private float _nextCheckAt;
        private string _lastReason;

        public FollowLayer(BotOwner botOwner, int priority) : base(botOwner, priority) { }

        public override string GetName() => "PulchraFollow";

        public override bool IsActive()
        {
            if (!Companion.IsBot(BotOwner.ProfileId) || BotOwner.IsDead || Companion.MainPlayer == null)
            {
                return false;
            }
            if (Time.time >= _nextCheckAt)
            {
                _nextCheckAt = Time.time + RecheckIntervalSeconds;
                bool active = !ShouldFight(out string reason);
                if (active != _active || reason != _lastReason)
                {
                    Plugin.Log.LogInfo($"Control: {(active ? "orders" : "SAIN")} ({reason}), order={CompanionOrders.Current}");
                    _lastReason = reason;
                }
                _active = active;
                if (active && Plugin.SainLoaded)
                {
                    try
                    {
                        SainControl.ReleaseCombat(BotOwner);
                    }
                    catch (System.Exception ex)
                    {
                        Plugin.SainLoaded = false;
                        Plugin.Log.LogError($"SAIN control failed, switched off: {ex}");
                    }
                }
            }
            return _active;
        }

        public override Action GetNextAction() => new Action(typeof(FollowLogic), "Follow player");

        public override bool IsCurrentActionEnding() => false;

        private bool ShouldFight(out string reason)
        {
            if (Time.time < CompanionOrders.PriorityUntil)
            {
                reason = "fresh order";
                return false;
            }

            // Defending the player comes before staying near him or any order, except a fresh one.
            IPlayer attacker = Companion.Attacker;
            if (Time.time < Companion.DefendUntil && attacker?.HealthController?.IsAlive == true
                && Vector3.Distance(BotOwner.Position, attacker.Position) <= DefendDistance)
            {
                reason = "defending the player from " + attacker.Profile?.Nickname;
                return true;
            }

            float leash;
            float engageDistance;
            switch (CompanionOrders.Current)
            {
                case OrderType.Follow:
                    leash = FollowLeash;
                    engageDistance = Plugin.EngageDistance.Value;
                    break;
                case OrderType.Hold:
                    leash = HoldLeash;
                    engageDistance = float.MaxValue; // holding a position means shooting at whatever comes into view
                    break;
                default:
                    leash = float.MaxValue; // she is heading to the target, so distance from it is no reason to stop
                    engageDistance = DestinationEngageDistance;
                    break;
            }

            if (Vector3.Distance(BotOwner.Position, CompanionOrders.AnchorPosition) > leash)
            {
                reason = "past the leash";
                return false;
            }

            foreach (EnemyInfo enemy in BotOwner.EnemiesController.EnemyInfos.Values)
            {
                if (enemy.Person?.HealthController?.IsAlive != true)
                {
                    continue;
                }
                if (Time.time - enemy.LastGetHitTime < HitMemorySeconds)
                {
                    reason = "hit by " + enemy.Nickname;
                    return true;
                }
                if (Time.time - enemy.PersonalLastSeenTime < SeenEnemyMemorySeconds
                    && Vector3.Distance(BotOwner.Position, enemy.Person.Position) <= engageDistance)
                {
                    reason = "enemy close: " + enemy.Nickname;
                    return true;
                }
            }
            reason = "no close enemy";
            return false;
        }
    }

    /// <summary>
    /// Sits below SAIN combat. While FollowLayer yields to a fight SAIN normally takes over; if it does not,
    /// this stops vanilla patrol layers from walking her away.
    /// </summary>
    internal class FollowFallbackLayer : CustomLayer
    {
        public FollowFallbackLayer(BotOwner botOwner, int priority) : base(botOwner, priority) { }

        public override string GetName() => "PulchraFollowFallback";

        public override bool IsActive() =>
            Companion.IsBot(BotOwner.ProfileId) && !BotOwner.IsDead && Companion.MainPlayer != null;

        public override Action GetNextAction() => new Action(typeof(FollowLogic), "Follow player");

        public override bool IsCurrentActionEnding() => false;
    }
}
