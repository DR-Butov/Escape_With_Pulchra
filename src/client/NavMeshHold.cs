using EFT;
using HarmonyLib;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Keeps the bot mover from putting her back on the navmesh while she climbs or vaults. With no path to walk the
    /// mover links her to the navmesh every 0.3 s (<c>BotMover.method_12</c>, from its fixed update); on top of a pipe
    /// or a panel there is no navmesh within its 0.4 m, so it moved her to a point on her old path instead: each climb
    /// onto the pipe ended a metre along it on the same side (probe log, 2026-11-27).
    /// </summary>
    [HarmonyPatch]
    internal static class NavMeshHold
    {
        private static float _holdUntil = -1f;

        /// <summary>No linking to the navmesh for this long from now.</summary>
        public static void Hold(float seconds)
        {
            _holdUntil = Mathf.Max(_holdUntil, Time.time + seconds);
        }

        public static void Release() => _holdUntil = -1f;

        public static bool Holding => Time.time < _holdUntil;

        /// <summary>
        /// Back on the navmesh across an obstacle: the mover is told she is here. It keeps the last spot where it
        /// linked her (<c>_prevSuccessLinkedFrom</c>) and, with a path to walk, puts her back there as soon as she is
        /// 0.3 m from it: twice she crossed and was moved back over at once (log, 2026-11-28, "Jump:" after "end").
        /// </summary>
        public static void Relink(BotOwner bot)
        {
            BotMover mover = bot?.Mover;
            if (mover == null)
            {
                return;
            }
            Vector3 here = bot.Position;
            mover._prevSuccessLinkedFrom = here;
            mover._prevPosLinkedTime = Time.time;
            mover.PositionOnWayInner = here;
            mover.SetPosition(here);
            mover.AllowTeleport();
        }

        [HarmonyPatch(typeof(BotMover), nameof(BotMover.method_12))]
        [HarmonyPrefix]
        private static bool LinkToNavMesh(BotMover __instance)
        {
            return !(Holding && Companion.Bot != null && __instance._owner == Companion.Bot);
        }
    }
}
