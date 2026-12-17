using System.Linq;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace PulchraCompanion
{
    /// <summary>
    /// Standing in a doorway or a narrow corridor with the player walking at her, she steps out of his way: to one side
    /// if there is room, else on ahead of him to where there is (user, 2026-11-28). She then waits there, facing him,
    /// until he has gone by. Per FollowLogic; only while she stands (following close by, or holding a point).
    /// </summary>
    internal class GiveWay
    {
        // He walks at her: at least this fast, she is in front of him within this, and no further off his line.
        private const float MinPlayerSpeed = 0.7f;
        private const float AheadDistance = 3f;
        private const float InTheWayAcross = 0.9f;
        // Narrow: the navmesh edge this close to her. In the open he walks round her, unless he is right at her.
        private const float NarrowEdge = 0.8f;
        private const float BumpDistance = 1.2f;
        // Where she goes: this far off his line, by a navmesh way no longer than this.
        private const float ClearOfLine = 1.1f;
        private const float MaxWay = 9f;
        private static readonly float[] Sideways = { 1.2f, 1.7f, 2.3f };
        private static readonly float[] Forward = { 1.5f, 3f, 4.5f, 6f };
        private const float SnapDistance = 0.6f;
        private const float ReachDistance = 0.5f;
        private const float MoveSeconds = 5f;
        private const float RepathSeconds = 1.5f;
        private const float MinWaitSeconds = 1.5f;
        private const float MaxWaitSeconds = 8f;
        private const float CooldownSeconds = 1.5f;
        private const float NoSpotCooldownSeconds = 3f;

        private enum Phase { None, Moving, Waiting }

        private readonly BotOwner _bot;
        private Phase _phase;
        private float _phaseSince;
        private float _nextRepathAt;
        private float _nextTryAt;
        private Vector3 _spot;
        private Vector3 _heading;
        private Vector3[] _way;

        public GiveWay(BotOwner bot)
        {
            _bot = bot;
        }

        public bool Active => _phase != Phase.None;

        /// <summary>Called while she stands. True while she is getting or keeping out of his way.</summary>
        public bool Update(Player player)
        {
            if (player == null)
            {
                return false;
            }
            switch (_phase)
            {
                case Phase.Moving:
                    return Move(player);
                case Phase.Waiting:
                    return Wait(player);
            }
            if (Time.time < _nextTryAt || !InTheWay(player, out Vector3 heading, out string why))
            {
                return false;
            }
            if (!FindSpot(player, heading, out _spot, out _way))
            {
                Plugin.Log.LogInfo($"Give way: the player walks at her ({why}), but there is no room out of his way within {MaxWay:F0} m");
                _nextTryAt = Time.time + NoSpotCooldownSeconds;
                return false;
            }
            Plugin.Log.LogInfo($"Give way: the player walks at her ({why}); she steps {Vector3.Distance(_bot.Position, _spot):F1} m to {_spot}");
            _phase = Phase.Moving;
            _phaseSince = Time.time;
            _heading = heading;
            _nextRepathAt = Time.time + RepathSeconds;
            _bot.GoToByWay(_way, 0.2f);
            return Move(player);
        }

        public void Abort(string why)
        {
            if (_phase == Phase.None)
            {
                return;
            }
            Plugin.Log.LogInfo($"Give way: stopped, {why}");
            End();
        }

        private void End()
        {
            if (_phase == Phase.Moving)
            {
                _bot.StopMove();
            }
            _phase = Phase.None;
            _nextTryAt = Time.time + CooldownSeconds;
        }

        private bool InTheWay(Player player, out Vector3 heading, out string why)
        {
            heading = Vector3.zero;
            why = null;
            Vector3 velocity = player.Velocity;
            velocity.y = 0f;
            if (velocity.magnitude < MinPlayerSpeed)
            {
                return false;
            }
            heading = velocity.normalized;
            Vector3 offset = _bot.Position - player.Position;
            offset.y = 0f;
            float along = Vector3.Dot(offset, heading);
            float across = Mathf.Abs(Vector3.Dot(offset, Vector3.Cross(Vector3.up, heading)));
            if (along <= 0f || along > AheadDistance || across > InTheWayAcross || Mathf.Abs(_bot.Position.y - player.Position.y) > 1.5f)
            {
                return false;
            }
            float edge = float.PositiveInfinity;
            if (NavMesh.SamplePosition(_bot.Position, out NavMeshHit here, 1f, NavMesh.AllAreas)
                && NavMesh.FindClosestEdge(here.position, out NavMeshHit edgeHit, NavMesh.AllAreas))
            {
                edge = edgeHit.distance;
            }
            if (edge <= NarrowEdge)
            {
                why = $"narrow, a wall {edge:F1} m from her";
                return true;
            }
            if (offset.magnitude <= BumpDistance)
            {
                why = $"{offset.magnitude:F1} m from her";
                return true;
            }
            return false;
        }

        /// <summary>
        /// The nearest point by navmesh way that is clear of his line: beside her first, then further on ahead of him
        /// (out of a corridor or through a door). Never back past him.
        /// </summary>
        private bool FindSpot(Player player, Vector3 heading, out Vector3 spot, out Vector3[] way)
        {
            spot = Vector3.zero;
            way = null;
            if (!NavMesh.SamplePosition(_bot.Position, out NavMeshHit from, 1f, NavMesh.AllAreas))
            {
                return false;
            }
            Vector3 side = Vector3.Cross(Vector3.up, heading);
            // Her own side of his line first: shorter, and she does not cross in front of him.
            float own = Vector3.Dot(_bot.Position - player.Position, side) >= 0f ? 1f : -1f;
            float best = float.PositiveInfinity;
            var path = new NavMeshPath();
            foreach (float ahead in new[] { 0f }.Concat(Forward))
            {
                foreach (float sign in new[] { own, -own })
                {
                    foreach (float sideways in Sideways)
                    {
                        Vector3 wanted = _bot.Position + heading * ahead + side * (sign * sideways);
                        if (!NavMesh.SamplePosition(wanted, out NavMeshHit hit, SnapDistance, NavMesh.AllAreas))
                        {
                            continue;
                        }
                        Vector3 offset = hit.position - player.Position;
                        offset.y = 0f;
                        if (Mathf.Abs(Vector3.Dot(offset, side)) < ClearOfLine || Vector3.Dot(offset, heading) < 0.5f
                            || Mathf.Abs(hit.position.y - _bot.Position.y) > 1f)
                        {
                            continue;
                        }
                        if (!NavMesh.CalculatePath(from.position, hit.position, NavMesh.AllAreas, path)
                            || path.status != NavMeshPathStatus.PathComplete || path.corners.Length < 2)
                        {
                            continue;
                        }
                        float length = 0f;
                        for (int i = 1; i < path.corners.Length; i++)
                        {
                            length += Vector3.Distance(path.corners[i - 1], path.corners[i]);
                        }
                        if (length <= MaxWay && length < best)
                        {
                            best = length;
                            spot = hit.position;
                            way = path.corners;
                        }
                    }
                }
                // The nearest ring with room wins: no walking on through the room when the doorway's side is free.
                if (way != null)
                {
                    return true;
                }
            }
            return false;
        }

        private bool Move(Player player)
        {
            float flat = Vector2.Distance(new Vector2(_bot.Position.x, _bot.Position.z), new Vector2(_spot.x, _spot.z));
            if (flat <= ReachDistance || Time.time - _phaseSince > MoveSeconds)
            {
                if (flat > ReachDistance)
                {
                    Plugin.Log.LogInfo($"Give way: did not reach the spot in {MoveSeconds:F0} s, {flat:F1} m short; waits where she is");
                }
                _bot.StopMove();
                _phase = Phase.Waiting;
                _phaseSince = Time.time;
                return Wait(player);
            }
            _bot.SetPose(1f);
            _bot.SetTargetMoveSpeed(1f);
            _bot.Sprint(false);
            _bot.Steering.LookToMovingDirection();
            if (Time.time >= _nextRepathAt)
            {
                _nextRepathAt = Time.time + RepathSeconds;
                var path = new NavMeshPath();
                if (NavMesh.SamplePosition(_bot.Position, out NavMeshHit from, 1f, NavMesh.AllAreas)
                    && NavMesh.CalculatePath(from.position, _spot, NavMesh.AllAreas, path)
                    && path.status == NavMeshPathStatus.PathComplete && path.corners.Length >= 2)
                {
                    _bot.GoToByWay(path.corners, 0.2f);
                }
            }
            return true;
        }

        private bool Wait(Player player)
        {
            _bot.StopMove();
            _bot.SetPose(1f);
            _bot.Steering.LookToPoint(player.Position + Vector3.up * 1.5f);
            float waited = Time.time - _phaseSince;
            float distance = Vector3.Distance(_bot.Position, player.Position);
            // Gone by: he is past her along the way he came, and a little away; or he stopped (he came to her, not
            // through). Only distance is not enough: stepped far ahead, she would be done before he reached her, and
            // when holding a point walk back into the doorway at him (review, 2026-11-28).
            bool past = Vector3.Dot(_bot.Position - player.Position, _heading) < 0f && distance > 1.5f;
            if (waited >= MinWaitSeconds && (past || player.Velocity.magnitude < 0.2f) || waited > MaxWaitSeconds)
            {
                Plugin.Log.LogInfo($"Give way: done after {waited:F1} s, the player {distance:F1} m away");
                End();
                return false;
            }
            return true;
        }
    }
}
