using System.Collections.Generic;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace PulchraCompanion
{
    /// <summary>
    /// Where the player has walked lately, with his pose, his vaults and whether each spot is on the navmesh. She
    /// replays it where it leaves the navmesh (<see cref="Footsteps"/>): a route over a leaning fence panel and then
    /// over the fence is not a straight line from her to him (user, 2026-11-27).
    /// </summary>
    internal static class PlayerTrail
    {
        internal struct Step
        {
            public Vector3 Position;
            public float Pose;       // 1 standing, 0 lowest crouch; -1 prone, which she does not copy
            public bool Vault;       // he was vaulting or climbing here
            public bool OnNavMesh;
            public Vector3 NavPosition;
            // On the navmesh, but on a piece the last step's piece does not join: a passage the navmesh was cut at
            // (rubble in a gap in a wall), walked by the player but not by the mover (user, 2026-11-28).
            public bool Gap;
            public float Time;

            public bool Special => Vault || Pose < CrouchedBelow || !OnNavMesh || Gap;
        }

        public const float CrouchedBelow = 0.8f;
        private const float SampleDistance = 0.5f;
        private const float MaxAgeSeconds = 90f;
        private const int MaxSteps = 240;
        private const float TeleportDistance = 6f;
        private const float NavMeshDistance = 0.4f;
        private const float GapPathFactor = 3f;
        private const float GapPathSlack = 3f;

        private static float PathLength(NavMeshPath path)
        {
            float length = 0f;
            Vector3[] corners = path.corners;
            for (int i = 1; i < corners.Length; i++)
            {
                length += Vector3.Distance(corners[i - 1], corners[i]);
            }
            return length;
        }

        private static readonly List<Step> _steps = new List<Step>();
        private static bool _wasVaulting;
        private static float _lastPose = 1f;

        public static List<Step> Steps => _steps;

        /// <summary>
        /// When he walked the last stretch she crossed (Footsteps): older stretches are behind her. Kept here, not in
        /// the follow logic, which the brain may make again after a fight.
        /// </summary>
        public static float CrossedUpTo = -1f;

        public static void Reset()
        {
            _steps.Clear();
            CrossedUpTo = -1f;
            _wasVaulting = false;
            _lastPose = 1f;
        }

        /// <summary>Called every frame of the raid with the player alive.</summary>
        public static void Record(Player player)
        {
            if (player?.MovementContext == null)
            {
                return;
            }
            Vector3 position = player.Position;
            EPlayerState state = player.MovementContext.CurrentState?.Name ?? EPlayerState.None;
            bool vaulting = state == EPlayerState.ClimbOver || state == EPlayerState.ClimbUp || state == EPlayerState.Jump
                || (player.VaultingComponent is EFT.Vaulting.VaultingComponent component && component.IsVaulting());
            float pose = state == EPlayerState.ProneIdle || state == EPlayerState.ProneMove ? -1f : player.PoseLevel;
            bool poseChanged = (pose < CrouchedBelow) != (_lastPose < CrouchedBelow);
            int count = _steps.Count;
            if (count > 0)
            {
                float moved = Vector3.Distance(_steps[count - 1].Position, position);
                if (moved > TeleportDistance)
                {
                    // A transit, a teleport: the old trail leads nowhere from here.
                    _steps.Clear();
                }
                else if (moved < SampleDistance && vaulting == _wasVaulting && !poseChanged)
                {
                    return;
                }
            }
            _wasVaulting = vaulting;
            _lastPose = pose;
            bool onNavMesh = NavMesh.SamplePosition(position, out NavMeshHit hit, NavMeshDistance, NavMesh.AllAreas);
            bool gap = false;
            if (onNavMesh && _steps.Count > 0 && _steps[_steps.Count - 1].OnNavMesh)
            {
                Vector3 last = _steps[_steps.Count - 1].NavPosition;
                // A navmesh ray along a short step hits an edge only where the two spots are not joined; one that
                // hits is checked with a path, which a bend round a corner still has.
                if (NavMesh.Raycast(last, hit.position, out NavMeshHit _, NavMesh.AllAreas))
                {
                    var path = new NavMeshPath();
                    gap = !NavMesh.CalculatePath(last, hit.position, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete
                        || PathLength(path) > Vector3.Distance(last, hit.position) * GapPathFactor + GapPathSlack;
                }
            }
            _steps.Add(new Step
            {
                Position = position,
                Pose = pose,
                Vault = vaulting,
                OnNavMesh = onNavMesh,
                NavPosition = onNavMesh ? hit.position : position,
                Gap = gap,
                Time = UnityEngine.Time.time,
            });
            while (_steps.Count > MaxSteps || (_steps.Count > 0 && UnityEngine.Time.time - _steps[0].Time > MaxAgeSeconds))
            {
                _steps.RemoveAt(0);
            }
        }
    }
}
