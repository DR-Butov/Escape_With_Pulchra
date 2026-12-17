using System.Collections.Generic;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace PulchraCompanion
{
    /// <summary>
    /// Shortcuts while following: where the player left the navmesh (vaulted a fence, climbed a pipe, crouched
    /// through a hole, walked up a leaning panel) and the navmesh way round is long, she walks to where he left it
    /// and then goes his way step by step, vaulting where he vaulted and crouching where he crouched. Off the
    /// navmesh the mover is kept from pulling her back (<see cref="NavMeshHold"/>). The F11 probe tried only the
    /// straight line to him, which fails where his way bends (user, 2026-11-27: the fence with leaning panels).
    /// </summary>
    internal class Footsteps
    {
        private enum Phase { None, Approach, Replay }

        private const float CheckSeconds = 1f;
        private const float NearTrailDistance = 6f;
        private const float NearTrailHeight = 1.5f;
        // Worth it when the navmesh way from where he left it to where he came back is this much longer.
        private const float SavingFactor = 2f;
        private const float MinSaving = 8f;
        private const float MaxApproachPath = 25f;
        private const float ApproachSeconds = 15f;
        private const float ApproachRepathSeconds = 2f;
        private const float EntryReach = 0.6f;
        private const float StepReach = 0.45f;
        private const float LookAhead = 1.5f;
        private const float WalkWithinDegrees = 60f;
        private const float VaultTryDistance = 1.5f;
        private const float StuckSeconds = 4f;
        private const float StuckDirectSeconds = 0.6f;
        private const float StuckVaultSeconds = 1.2f;
        private const float StuckCrouchSeconds = 2f;
        private const float ChestHeight = 1f;
        private const float StuckProgress = 0.2f;
        private const float BackOnNavMeshSeconds = 3f;
        private const float NavMeshLinkDistance = 0.4f;
        private const int StepsAfterExit = 3;
        private const float FailedRetrySeconds = 30f;
        private const float FailedSameSpot = 3f;
        private const float EyeHeight = 1.5f;
        private const float HoldSeconds = 0.5f;
        private const int MaxStretchesPerCheck = 6;
        private const int MaxJoinPaths = 8;
        private const int StepWindow = 4;
        private const int MergeSteps = 8;
        private const float ExitJoinedLength = 3f;
        private const float PassedReach = 1f;
        private const float ReplayMinSpeed = 1f;
        private const float ReplaySpareSeconds = 8f;
        // A vault under way when she is taken off his way is left to land before the mover may pull her back.
        private const float LandSeconds = 1.5f;

        private readonly BotOwner _bot;
        private Phase _phase;
        private readonly List<PlayerTrail.Step> _route = new List<PlayerTrail.Step>();
        private int _index;
        private int _exitIndex;
        private float _routeLength;
        private float _nextCheckAt;
        private float _phaseSince;
        private float _nextRepathAt;
        private Vector3 _progressFrom;
        private float _progressSince;
        private float _pastEndSince = -1f;
        private Vector3 _failedExit;
        private float _failedAt = -100f;

        public Footsteps(BotOwner bot)
        {
            _bot = bot;
        }

        public bool Active => _phase != Phase.None;

        /// <summary>Run while she follows; true while it drives her.</summary>
        public bool Update(Player player, float distance, float resumeDistance)
        {
            Player me = _bot.GetPlayer;
            if (me == null)
            {
                return false;
            }
            try
            {
                switch (_phase)
                {
                    case Phase.None:
                        if (distance > resumeDistance && Time.time >= _nextCheckAt)
                        {
                            _nextCheckAt = Time.time + CheckSeconds;
                            Plan(player);
                        }
                        return _phase != Phase.None;
                    case Phase.Approach:
                        return Approach();
                    default:
                        return Replay(me);
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"Footsteps failed: {ex}");
                End("error", failed: true);
                return false;
            }
        }

        /// <summary>Another order or another layer: she stops where she is.</summary>
        public void Abort(string why)
        {
            if (_phase != Phase.None)
            {
                End(why, failed: false);
            }
        }

        /// <summary>
        /// The first stretch of his trail ahead of her that leaves the navmesh and saves a long way round. Stretches
        /// that save nothing (he crouched by a box, hopped on the run) are skipped, not the end of the search.
        /// </summary>
        private void Plan(Player player)
        {
            List<PlayerTrail.Step> steps = PlayerTrail.Steps;
            if (steps.Count < 3)
            {
                return;
            }
            // Where she is along his trail: the nearest step. Stretches wholly before it are behind her; one it lies in
            // or just after is weighed by the navmesh below, as the nearest step can be just over the fence.
            int here = -1;
            float best = NearTrailDistance;
            for (int i = 0; i < steps.Count; i++)
            {
                Vector3 d = steps[i].Position - _bot.Position;
                float flat = new Vector2(d.x, d.z).magnitude;
                if (Mathf.Abs(d.y) < NearTrailHeight && flat < best)
                {
                    best = flat;
                    here = i;
                }
            }
            if (here < 0)
            {
                return; // far from his trail: the mover takes her nearer first
            }
            // Where he is on the navmesh: under him, else his last step on it (he may stand on a crate or a pipe).
            Vector3 him = player.Position;
            if (!NavMesh.SamplePosition(him, out NavMeshHit _, 1f, NavMesh.AllAreas))
            {
                for (int i = steps.Count - 1; i >= 0; i--)
                {
                    if (steps[i].OnNavMesh && !steps[i].Gap)
                    {
                        him = steps[i].NavPosition;
                        break;
                    }
                }
            }
            int pathsLeft = MaxJoinPaths;
            int start = 0;
            for (int tried = 0; tried < MaxStretchesPerCheck; tried++)
            {
                while (start < steps.Count && !steps[start].Special)
                {
                    start++;
                }
                if (start >= steps.Count)
                {
                    return;
                }
                int exit = FindExit(steps, start, out bool crawled);
                if (exit >= steps.Count)
                {
                    return; // he has not come back to the navmesh yet
                }
                int entry = start - 1;
                if (exit < here - 1 || steps[exit].Time <= PlayerTrail.CrossedUpTo)
                {
                    start = exit + 1;
                    continue; // behind her, or crossed already
                }
                // Back on a piece of navmesh that does not join where he is now (a car's roof he stood on, then jumped
                // off): the stretch goes on to his next one, so she does not stop there; if there is none yet, she waits.
                // Only a proven split ("partial") goes on; and a few paths at most each check, as a path from the main
                // navmesh onto an island searches most of it.
                while (pathsLeft-- > 0 && NavLength(steps[exit].Position, him, out float _) == "partial")
                {
                    int next = exit + 1;
                    while (next < steps.Count && !steps[next].Special)
                    {
                        next++;
                    }
                    if (next >= steps.Count)
                    {
                        return;
                    }
                    exit = FindExit(steps, next, out bool crawledToo);
                    crawled |= crawledToo;
                    if (exit >= steps.Count)
                    {
                        return;
                    }
                }
                start = exit + 1;
                if (entry < 0 || crawled)
                {
                    continue; // the trail starts mid-way, or he crawled (she does not go prone)
                }
                if (TryStretch(steps, entry, exit, here))
                {
                    return;
                }
            }
        }

        /// <summary>
        /// From a step off the navmesh, the step where his stretch ends: the first on the navmesh again, past a few
        /// steps on it and off it again (the inside of a passage cut off at both ends: one stretch, or she would stop
        /// on the cut-off piece, where the mover finds no way out). steps.Count when he has not come back yet.
        /// </summary>
        private static int FindExit(List<PlayerTrail.Step> steps, int start, out bool crawled)
        {
            int exit = start;
            crawled = false;
            while (exit < steps.Count)
            {
                if (steps[exit].Special)
                {
                    crawled |= steps[exit].Pose < 0f;
                    exit++;
                    continue;
                }
                int next = exit;
                while (next < steps.Count && next - exit <= MergeSteps && !steps[next].Special)
                {
                    next++;
                }
                if (next < steps.Count && next - exit <= MergeSteps)
                {
                    exit = next;
                    continue;
                }
                break;
            }
            return exit;
        }

        private bool TryStretch(List<PlayerTrail.Step> steps, int entry, int exit, int here)
        {
            // Already on its steps, where its start cannot be reached (on the car's roof it led onto): from her step.
            if (here > entry && here < exit && NavLength(_bot.Position, steps[entry].Position, out float _) != "complete")
            {
                entry = here;
            }
            Vector3 from = steps[entry].Position;
            Vector3 to = steps[exit].Position;
            if (Time.time - _failedAt < FailedRetrySeconds && Vector3.Distance(to, _failedExit) < FailedSameSpot)
            {
                return false;
            }
            float trailLength = 0f;
            for (int i = entry + 1; i <= exit; i++)
            {
                trailLength += Vector3.Distance(steps[i - 1].Position, steps[i].Position);
            }
            string around = NavLength(from, to, out float aroundLength);
            if (around == "complete" && aroundLength < Mathf.Max(trailLength * SavingFactor, trailLength + MinSaving))
            {
                return false; // the navmesh way is about as short: the mover goes it
            }
            string approach = NavLength(_bot.Position, from, out float approachLength);
            if (approach != "complete" || approachLength > MaxApproachPath)
            {
                return false;
            }
            // Already on his side of it (she went round, or he came this way twice): nothing to cross.
            if (NavLength(_bot.Position, to, out float toExit) == "complete" && toExit <= approachLength)
            {
                return false;
            }
            _route.Clear();
            for (int i = entry; i < steps.Count && i <= exit + StepsAfterExit; i++)
            {
                _route.Add(steps[i]);
            }
            _exitIndex = exit - entry;
            _index = 0;
            int vaults = 0;
            int crouched = 0;
            _routeLength = 0f;
            for (int i = 0; i < _route.Count; i++)
            {
                vaults += _route[i].Vault ? 1 : 0;
                crouched += _route[i].Pose < PlayerTrail.CrouchedBelow ? 1 : 0;
                _routeLength += i > 0 ? Vector3.Distance(_route[i - 1].Position, _route[i].Position) : 0f;
            }
            Plugin.Log.LogInfo($"Footsteps: his way from {from} to {to} is {trailLength:F0} m, the navmesh way {(around == "complete" ? aroundLength.ToString("F0") + " m" : around)}; "
                + $"{_route.Count} steps ({vaults} vaulting, {crouched} crouched); she walks {approachLength:F0} m to where he left the navmesh");
            SetPhase(Phase.Approach);
            return true;
        }

        private bool Approach()
        {
            Vector3 entry = _route[0].Position;
            Vector3 d = entry - _bot.Position;
            if (new Vector2(d.x, d.z).magnitude <= EntryReach)
            {
                _bot.StopMove();
                _bot.Sprint(false);
                SetPhase(Phase.Replay);
                Plugin.Log.LogInfo($"Footsteps: at {_bot.Position}, going his way");
                return true;
            }
            if (Time.time - _phaseSince > ApproachSeconds)
            {
                End($"did not reach where he left the navmesh in {ApproachSeconds} s", failed: true);
                return false;
            }
            _bot.SetPose(1f);
            _bot.SetTargetMoveSpeed(1f);
            _bot.Sprint(d.magnitude > 8f);
            _bot.Steering.LookToMovingDirection();
            if (Time.time >= _nextRepathAt)
            {
                _nextRepathAt = Time.time + ApproachRepathSeconds;
                // The navmesh's own path, not the bot path finder's: that one searches its graph of points, refused a
                // way the navmesh has (the wall passage, log 2026-11-28), and on a refusal may teleport her.
                var path = new NavMeshPath();
                if (!NavMesh.SamplePosition(_bot.Position, out NavMeshHit from, 1f, NavMesh.AllAreas)
                    || !NavMesh.SamplePosition(entry, out NavMeshHit to, 1f, NavMesh.AllAreas)
                    || !NavMesh.CalculatePath(from.position, to.position, NavMesh.AllAreas, path)
                    || path.status != NavMeshPathStatus.PathComplete || path.corners.Length < 2)
                {
                    End("no navmesh path to where he left the navmesh", failed: true);
                    return false;
                }
                _bot.GoToByWay(path.corners, 0.2f);
            }
            return true;
        }

        private bool Replay(Player me)
        {
            NavMeshHold.Hold(HoldSeconds);
            _bot.Sprint(false);
            bool vaulting = me.VaultingComponent is EFT.Vaulting.VaultingComponent component && component.IsVaulting();
            if (Time.time - _phaseSince > _routeLength / ReplayMinSpeed + ReplaySpareSeconds)
            {
                End($"his way took too long, at step {_index} of {_route.Count}", failed: true);
                return false;
            }
            // Steps reached are passed, also ones she cut past on a bend or landed beside after a vault: the furthest
            // step near her within the next few counts.
            for (int i = Mathf.Min(_index + StepWindow, _route.Count - 1); i >= _index; i--)
            {
                Vector3 d = _route[i].Position - _bot.Position;
                if (new Vector2(d.x, d.z).magnitude <= (i == _index ? StepReach : PassedReach) && Mathf.Abs(d.y) < NearTrailHeight)
                {
                    _index = i + 1;
                    break;
                }
            }
            // On his side only when the navmesh joins her to where he came back: on a 1 m stretch every step is within
            // reach from where he left, and she "arrived" without crossing, again and again (log, 2026-11-27).
            if (!vaulting && _index > _exitIndex && Linked() && NavLength(_bot.Position, _route[_exitIndex].Position, out float toExit) == "complete" && toExit <= ExitJoinedLength)
            {
                PlayerTrail.CrossedUpTo = _route[_exitIndex].Time;
                End("back on the navmesh past where he came back", failed: false);
                return false;
            }
            if (_index >= _route.Count)
            {
                if (_pastEndSince < 0f)
                {
                    _pastEndSince = Time.time;
                }
                if (!vaulting && Time.time - _pastEndSince > BackOnNavMeshSeconds)
                {
                    End("his steps ran out off the navmesh", failed: true);
                    return false;
                }
            }
            PlayerTrail.Step target = _route[Mathf.Min(_index, _route.Count - 1)];
            // Pose of the step she goes to; the lower of it and the one she has just passed, so she is down before a hole.
            float pose = target.Pose;
            if (_index > 0)
            {
                pose = Mathf.Min(pose, _route[_index - 1].Pose);
            }
            float stuckFor = Time.time - _progressSince;
            // Not getting on: lower, in case the way is lower than she stands (a sagging lintel, a beam).
            if (!vaulting && stuckFor > StuckCrouchSeconds)
            {
                pose = 0f;
            }
            _bot.SetPose(pose < PlayerTrail.CrouchedBelow ? Mathf.Max(0f, pose) : 1f);
            // She looks at a point a little further along, so a step right under her does not swing her round; while
            // not getting on, at the step itself, so she does not press into the wall at a bend.
            Vector3 look = stuckFor > StuckDirectSeconds ? target.Position : LookPoint();
            _bot.Steering.LookToPoint(look + Vector3.up * EyeHeight);
            Vector3 toLook = look - _bot.Position;
            toLook.y = 0f;
            Vector3 facing = _bot.LookDirection;
            facing.y = 0f;
            bool facingIt = vaulting || toLook.sqrMagnitude < 0.01f || Vector3.Angle(facing, toLook) <= WalkWithinDegrees;
            me.Move(facingIt ? Vector2.up : Vector2.zero);
            // A vault where he vaulted; while not getting on, anywhere (rubble he stepped over may be a climb for her).
            if (!vaulting && facingIt && (NearVault() || stuckFor > StuckVaultSeconds) && me.MovementContext.TryVaulting())
            {
                Plugin.Log.LogInfo($"Footsteps: vaulting at {_bot.Position}, state {me.MovementContext.CurrentState?.Name}");
            }
            if (vaulting || Vector3.Distance(_bot.Position, _progressFrom) > StuckProgress)
            {
                _progressFrom = _bot.Position;
                _progressSince = Time.time;
            }
            else if (Time.time - _progressSince > StuckSeconds)
            {
                End($"stuck at step {_index} of {_route.Count}, {FlatDistance(target.Position):F1} m from it", failed: true);
                return false;
            }
            return true;
        }

        /// <summary>A step where he vaulted is near her, behind or ahead.</summary>
        private bool NearVault()
        {
            for (int i = Mathf.Max(0, _index - 1); i < _route.Count && i <= _index + 3; i++)
            {
                if (_route[i].Vault && FlatDistance(_route[i].Position) <= VaultTryDistance)
                {
                    return true;
                }
            }
            return false;
        }

        private Vector3 LookPoint()
        {
            Vector3 chest = _bot.Position + Vector3.up * ChestHeight;
            for (int i = _index; i < _route.Count; i++)
            {
                // A step round a corner is not looked at through the wall: the last one in sight instead.
                if (i > _index && Physics.Linecast(chest, _route[i].Position + Vector3.up * ChestHeight, LayersMaskController.PlayerStaticCollisionsMask))
                {
                    return _route[i - 1].Position;
                }
                if (FlatDistance(_route[i].Position) >= LookAhead)
                {
                    return _route[i].Position;
                }
            }
            return _route[_route.Count - 1].Position;
        }

        private float FlatDistance(Vector3 point)
        {
            Vector3 d = point - _bot.Position;
            return new Vector2(d.x, d.z).magnitude;
        }

        private bool Linked() => NavMesh.SamplePosition(_bot.Position, out NavMeshHit _, NavMeshLinkDistance, NavMesh.AllAreas);

        private void SetPhase(Phase phase)
        {
            _phase = phase;
            _phaseSince = Time.time;
            _nextRepathAt = 0f;
            _progressFrom = _bot.Position;
            _progressSince = Time.time;
            _pastEndSince = -1f;
        }

        private void End(string why, bool failed)
        {
            Phase phase = _phase;
            _phase = Phase.None;
            _nextCheckAt = Time.time + CheckSeconds;
            if (failed && _route.Count > 0)
            {
                _failedExit = _route[Mathf.Min(_exitIndex, _route.Count - 1)].Position;
                _failedAt = Time.time;
            }
            // The probe taking over keeps its own hold, pose and input.
            if (phase == Phase.Replay && !MoveProbe.Active)
            {
                NavMeshHold.Release();
                if (_bot.GetPlayer?.VaultingComponent is EFT.Vaulting.VaultingComponent component && component.IsVaulting())
                {
                    NavMeshHold.Hold(LandSeconds);
                }
                else if (Linked())
                {
                    NavMeshHold.Relink(_bot);
                }
                _bot.GetPlayer?.Move(Vector2.zero);
                _bot.SetPose(1f);
            }
            Plugin.Log.LogInfo($"Footsteps: end ({why}) at {_bot.Position}, {(Linked() ? "on the navmesh" : "off the navmesh, the mover may move her back")}");
        }

        private static string NavLength(Vector3 from, Vector3 to, out float length)
        {
            length = 0f;
            var path = new NavMeshPath();
            if (!NavMesh.SamplePosition(from, out NavMeshHit a, 1f, NavMesh.AllAreas) || !NavMesh.SamplePosition(to, out NavMeshHit b, 1f, NavMesh.AllAreas)
                || !NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, path) || path.status == NavMeshPathStatus.PathInvalid)
            {
                return "none";
            }
            Vector3[] corners = path.corners;
            for (int i = 1; i < corners.Length; i++)
            {
                length += Vector3.Distance(corners[i - 1], corners[i]);
            }
            return path.status == NavMeshPathStatus.PathComplete ? "complete" : "partial";
        }
    }
}
