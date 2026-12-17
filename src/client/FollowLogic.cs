using System.Linq;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.AI;

namespace PulchraCompanion
{
    /// <summary>Carries out the current order outside of combat.</summary>
    internal class FollowLogic : CustomLogic
    {
        private const float StopDistance = 5f;
        private const float ResumeDistance = 7f;
        private const float SprintDistance = 12f;
        private const float RepathIntervalSeconds = 0.75f;
        private const float FollowReachDistance = 2.5f;
        // She is sent closer than she has to come: the mover stops near its reach distance, not within it.
        private const float DestinationReachDistance = 2.5f;
        private const float DestinationMoveReach = 1f;
        // Standing still this close (a container against a wall, a partial path), she has arrived all the same.
        // Still means her own position moved less than StuckProgress, so walking round a wall does not count.
        private const float StuckArrivalDistance = 4f;
        private const float StuckSeconds = 3f;
        private const float StuckProgress = 0.25f;
        private const float InspectSeconds = 2.5f;
        private const float OrderTimeoutSeconds = 90f;
        private const int MaxInvalidPaths = 4; // one failed path search can be transient
        private const float TreatmentCheckIntervalSeconds = 1f;
        private const float MinGlanceSeconds = 3f;
        private const float MaxGlanceSeconds = 8f;
        private const float GlanceAtPlayerChance = 0.25f;
        private const float GlanceDistance = 10f;
        private const float EyeHeight = 1.5f;
        private const float MaxGlanceDegrees = 30f;
        private const float EasedTurnRate = 3f;     // per second: degrees a second for each degree still to turn
        private const float EasedTurnMin = 4f;
        private const float EasedTurnMax = 90f;
        private const float EasedTurnAccel = 150f;  // degrees a second, gained each second
        private const float EasedTurnPause = 0.2f;
        private const float BehindDegrees = 150f;
        private float _glanceSide;
        private float _turnSpeed;
        private float _turnSpeedAt;
        private const float OwnInitiativeLeash = 35f;
        private const float OwnInitiativeTimeoutSeconds = 20f;
        private const float MinDetourLogDistance = 5f;
        private const float DetourFactor = 2f;
        private const float PathLogIntervalSeconds = 15f;
        private const float PathCheckIntervalSeconds = 2f;
        private const float DoorLogDistance = 12f;

        private bool _moving;
        private float _nextPathAt;
        private float _inspectUntil = -1f;
        private int _invalidPaths;
        private float _nextTreatmentCheckAt;
        private float _nextGlanceAt;
        private bool _glanceAtPlayer;
        private Vector3 _glanceDirection = Vector3.forward;
        private int _trackedSerial = -1;
        private const float HeadingSampleSeconds = 0.5f;
        private const float LeadMinSpeed = 1.2f;
        private const float LeadMaxTurnDegrees = 30f;
        private const float LeadAfterSeconds = 6f;
        private const float LeadMaxStartDistance = 15f;
        private const float LeadAhead = 5f;
        private const float LeadSideOffset = 1.5f;
        private const float LeadNavSearch = 2f;
        private float _nextHeadingSampleAt;
        private Vector3 _lastPlayerSample;
        private Vector3 _playerHeading;
        private float _steadySince;
        private bool _leading;
        private float _leadSide = 1f;
        private const float LeadKeepSeconds = 2f;
        private const float LeadPassSide = 2f;
        private const float LeadPassAlong = 1.5f;
        private const float LeadReachDistance = 1f;
        private Vector3 _leadTarget;
        private float _leadTargetAt = -100f;
        private bool _passing;
        private const float LeadFallenBehind = -1f;
        private const float LeadCarrot = 8f;
        private const float LeadSlowAhead = 1.5f;
        private const float LeadStopAhead = 4f;
        private const float LeadSlowSpeed = 0.5f;
        private const float LeadSprintStart = 3f;
        private const float LeadSprintStop = 1f;
        private const float LeadPlayerRunSpeed = 4.5f;
        private const float LeadLogSeconds = 1f;
        private const float JumpDistance = 2f;
        private bool _leadSprint;
        private float _playerSpeed;
        private float _herSpeed;
        private Vector3 _lastHerSample;
        private float _nextLeadLogAt;
        private Vector3 _lastFramePosition;
        private float _lastFrameAt;
        private const float LeadStaleSeconds = 1f;
        private float _lastLeadTick;
        private int _leadSerial = -1;
        private Vector3 _stillAt;
        private float _stillSince;
        private float _nextPathLogAt;

        private readonly OrderFire _fire;
        private readonly Footsteps _footsteps;
        private readonly GiveWay _giveWay;

        public FollowLogic(BotOwner botOwner) : base(botOwner)
        {
            _fire = new OrderFire(botOwner);
            _footsteps = new Footsteps(botOwner);
            _giveWay = new GiveWay(botOwner);
        }

        /// <summary>SAIN or another layer takes over: let go of the trigger and the aim.</summary>
        public override void Stop()
        {
            _fire.Release();
            MoveProbe.Abort(BotOwner);
            _footsteps.Abort("another layer took over");
            _giveWay.Abort("another layer took over");
        }

        public override void Update(CustomLayer.ActionData data)
        {
            Player player = Companion.MainPlayer;
            if (player == null)
            {
                return;
            }

            DetectJump();
            if (MoveProbe.Update(BotOwner))
            {
                _footsteps.Abort("the move probe");
                _giveWay.Abort("the move probe");
                if (_fire.Engaged)
                {
                    _fire.Release();
                }
                return;
            }
            GetUp();
            // Not while she goes the player's way off the navmesh: stopping there hands her to the mover's teleport.
            if (!_footsteps.Active)
            {
                TreatWounds();
            }
            // A surgical kit holds her legs and a splint goes on a still limb: she stands until it is done.
            if (CompanionMeds.Busy)
            {
                _footsteps.Abort("treating herself");
                _giveWay.Abort("treating herself");
                if (_fire.Engaged)
                {
                    _fire.Release();
                }
                StopMoving();
                LookAround(player);
                return;
            }
            if (!Plugin.FreeAmmo.Value)
            {
                CompanionAmmo.FillWhenCalm(BotOwner);
            }

            if (_trackedSerial != CompanionOrders.Serial)
            {
                _trackedSerial = CompanionOrders.Serial;
                _footsteps.Abort("a new order");
                _giveWay.Abort("a new order");
                _inspectUntil = -1f;
                _nextPathAt = 0f;
                _stillAt = BotOwner.Position;
                _stillSince = Time.time;
            }

            switch (CompanionOrders.Current)
            {
                case OrderType.Follow:
                    UpdateFollow(player);
                    break;
                case OrderType.Hold:
                    UpdateHold();
                    break;
                default:
                    UpdateDestination();
                    break;
            }
            // Orders keep moving her; enemies she sees are shot at on the way (user, 2026-11-27). Not while she goes
            // the player's way off the navmesh: that needs her look on his steps.
            if (!_footsteps.Active)
            {
                _fire.Update();
            }
            else if (_fire.Engaged)
            {
                _fire.Release();
            }
        }

        /// <summary>Her look, unless she is aiming at an enemy.</summary>
        private void LookToDirection(Vector3 direction)
        {
            if (!_fire.Engaged)
            {
                BotOwner.Steering.LookToDirection(direction, EasedTurnSpeed(direction));
            }
        }

        /// <summary>A jump of more than a couple of metres between two frames of this logic is a teleport: logged with what drove her.</summary>
        private void DetectJump()
        {
            Vector3 position = BotOwner.Position;
            if (_lastFrameAt > 0f && Time.time - _lastFrameAt < 0.25f)
            {
                float jump = Vector3.Distance(position, _lastFramePosition);
                if (jump > JumpDistance)
                {
                    Plugin.Log.LogWarning($"Jump: she moved {jump:F1} m in {Time.time - _lastFrameAt:F2} s, from {_lastFramePosition} to {position}, leading {_leading}, layer {BotOwner.Brain?.ActiveLayerName()}");
                }
            }
            _lastFramePosition = position;
            _lastFrameAt = Time.time;
        }

        /// <summary>Outside of combat nothing else starts her medicine: SAIN only treats her during its own layers.</summary>
        private void TreatWounds()
        {
            if (Time.time < _nextTreatmentCheckAt || BotOwner.Medecine.Using || CompanionMeds.Busy)
            {
                return;
            }
            _nextTreatmentCheckAt = Time.time + TreatmentCheckIntervalSeconds;
            // All of it our own, see CompanionMeds.
            CompanionMeds.TryTreat(BotOwner);
        }

        private void UpdateFollow(Player player)
        {
            float distance = Vector3.Distance(BotOwner.Position, player.Position);
            if (_footsteps.Update(player, distance, ResumeDistance))
            {
                _giveWay.Abort("she goes his way");
                return;
            }
            if (UpdateLead(player))
            {
                _giveWay.Abort("she leads");
                return;
            }
            _moving = _moving ? distance > StopDistance : distance > ResumeDistance;
            if (!_moving)
            {
                // Standing in his way in a doorway or a corridor, she steps aside (user, 2026-11-28).
                if (_fire.Engaged)
                {
                    _giveWay.Abort("she shoots");
                }
                else if (_giveWay.Update(player))
                {
                    return;
                }
                StopMoving();
                LookAround(player);
                return;
            }
            _giveWay.Abort("she follows him");
            MoveTo(player.Position, distance, FollowReachDistance);
            LogLongPath(player);
        }

        /// <summary>
        /// When the player has kept walking one way for a while, she overtakes him and walks a little ahead, off to one
        /// side, on a point he could walk to. She falls back behind him when he stops or turns. True while leading.
        /// </summary>
        private bool UpdateLead(Player player)
        {
            // After another order, a fight or any pause the samples are stale: start counting afresh.
            if (Time.time - _lastLeadTick > LeadStaleSeconds || _leadSerial != CompanionOrders.Serial)
            {
                _leadSerial = CompanionOrders.Serial;
                _lastPlayerSample = player.Position;
                _playerHeading = Vector3.zero;
                _steadySince = Time.time;
                _nextHeadingSampleAt = Time.time + HeadingSampleSeconds;
                _leading = false;
            }
            _lastLeadTick = Time.time;
            if (Time.time >= _nextHeadingSampleAt)
            {
                _nextHeadingSampleAt = Time.time + HeadingSampleSeconds;
                Vector3 moved = player.Position - _lastPlayerSample;
                moved.y = 0f;
                _lastPlayerSample = player.Position;
                float speed = moved.magnitude / HeadingSampleSeconds;
                _playerSpeed = speed;
                Vector3 herMoved = BotOwner.Position - _lastHerSample;
                herMoved.y = 0f;
                _herSpeed = herMoved.magnitude / HeadingSampleSeconds;
                _lastHerSample = BotOwner.Position;
                Vector3 heading = speed > 0.01f ? moved.normalized : Vector3.zero;
                bool steady = speed >= LeadMinSpeed && _playerHeading != Vector3.zero && Vector3.Angle(heading, _playerHeading) <= LeadMaxTurnDegrees;
                if (!steady)
                {
                    _steadySince = Time.time;
                    if (_leading)
                    {
                        _leading = false;
                        Plugin.Log.LogInfo($"Lead: back behind the player ({(speed < LeadMinSpeed ? "he stopped" : "he turned")})");
                    }
                }
                _playerHeading = heading;
                if (!_leading && steady && Time.time - _steadySince >= LeadAfterSeconds
                    && Vector3.Distance(BotOwner.Position, player.Position) <= LeadMaxStartDistance)
                {
                    _leading = true;
                    _passing = false;
                    _leadSprint = true;
                    _leadTargetAt = -100f;
                    _leadSide = Random.value < 0.5f ? -1f : 1f;
                    Plugin.Log.LogInfo("Lead: the player keeps going one way, she goes ahead");
                }
            }
            if (!_leading)
            {
                return false;
            }
            Vector3 side = Vector3.Cross(Vector3.up, _playerHeading) * _leadSide;
            Vector3 target;
            if (ClearOfPlayer(player, player.Position + _playerHeading * LeadAhead + side * LeadSideOffset, out Vector3 ahead))
            {
                _leadTarget = ahead;
                _leadTargetAt = Time.time;
                target = ahead;
            }
            else if (Time.time - _leadTargetAt <= LeadKeepSeconds)
            {
                // A blocked moment (a post, a doorway): keep the last point rather than turn back at once.
                target = _leadTarget;
            }
            else
            {
                _leading = false;
                _steadySince = Time.time;
                Plugin.Log.LogInfo("Lead: no clear point ahead of the player, back behind him");
                return false;
            }
            // Behind or level with him she first goes round him on her side, so her way does not run into him.
            float along = Vector3.Dot(BotOwner.Position - player.Position, _playerHeading);
            float across = Vector3.Dot(BotOwner.Position - player.Position, side);
            // Once ahead, she only goes round again if she has clearly dropped behind him.
            bool passing = _passing ? along < LeadPassAlong : along < LeadFallenBehind && across < LeadPassSide - 0.5f;
            if (passing && ClearOfPlayer(player, player.Position + side * LeadPassSide + _playerHeading * LeadPassAlong, out Vector3 beside))
            {
                target = beside + _playerHeading * LeadPassAlong;
            }
            if (passing != _passing)
            {
                _passing = passing;
                Plugin.Log.LogInfo(passing ? "Lead: going round the player" : "Lead: ahead of the player");
            }
            // The bot's mover stops at the end of its path and starts again slowly, so she is never sent to where she
            // should be: she aims well past it, and her place in front of him is kept with her speed instead.
            Vector3 aim = target;
            // Going round him too: aimed at the point beside him she slowed to its end and stopped level with him,
            // never getting in front (user, 2026-11-20; traces with her speed down to 0.1 at along -1..1).
            if (ClearOfPlayer(player, target + _playerHeading * LeadCarrot, out Vector3 far))
            {
                aim = far;
            }
            float short_ = _passing ? Vector3.Dot(target - BotOwner.Position, _playerHeading) : LeadAhead - along;
            _leadSprint = _leadSprint ? short_ > LeadSprintStop || _playerSpeed > LeadPlayerRunSpeed : short_ > LeadSprintStart || _playerSpeed > LeadPlayerRunSpeed;
            // Too far in front: slower, and a stop only when well ahead, so he catches up.
            float pace = _leadSprint || short_ > -LeadSlowAhead ? 1f : short_ > -LeadStopAhead ? LeadSlowSpeed : 0f;
            NavMeshPathStatus status;
            if (pace <= 0f)
            {
                StopMoving();
                LookToDirection(_playerHeading);
                status = NavMeshPathStatus.PathComplete;
            }
            else
            {
                status = MoveTo(aim, _leadSprint ? SprintDistance + 1f : 0f, LeadReachDistance, slowAtTheEnd: false, pace);
            }
            if (Time.time >= _nextLeadLogAt)
            {
                _nextLeadLogAt = Time.time + LeadLogSeconds;
                Plugin.Log.LogInfo($"Lead trace: along {along:F1} across {across:F1}, short of point {short_:F1}, to point {Vector3.Distance(BotOwner.Position, target):F1}, "
                    + $"her speed {_herSpeed:F1}, his {_playerSpeed:F1}, sprint {_leadSprint}, move speed {pace:F1}, passing {_passing}, path {status}, layer {BotOwner.Brain?.ActiveLayerName()}");
            }
            return true;
        }

        /// <summary>
        /// The navmesh point nearest the wanted one, if the player could walk straight to it: a navmesh ray from him
        /// hits an edge when a wall or a drop is in between.
        /// </summary>
        private static bool ClearOfPlayer(Player player, Vector3 wanted, out Vector3 point)
        {
            point = wanted;
            if (!NavMesh.SamplePosition(wanted, out NavMeshHit hit, LeadNavSearch, NavMesh.AllAreas)
                || !NavMesh.SamplePosition(player.Position, out NavMeshHit from, LeadNavSearch, NavMesh.AllAreas)
                || NavMesh.Raycast(from.position, hit.position, out NavMeshHit _, NavMesh.AllAreas))
            {
                return false;
            }
            point = hit.position;
            return true;
        }

        /// <summary>Evidence for detours: how long the path to the player is, and the state of doors near him.</summary>
        private void LogLongPath(Player player)
        {
            float straight = Vector3.Distance(BotOwner.Position, player.Position);
            if (Time.time < _nextPathLogAt || straight < MinDetourLogDistance)
            {
                return;
            }
            // Evidence only: at most one path search in a while, whatever it finds.
            _nextPathLogAt = Time.time + PathCheckIntervalSeconds;
            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(BotOwner.Position, player.Position, NavMesh.AllAreas, path))
            {
                return;
            }
            float length = 0f;
            Vector3[] corners = path.corners;
            for (int i = 1; i < corners.Length; i++)
            {
                length += Vector3.Distance(corners[i - 1], corners[i]);
            }
            if (path.status == NavMeshPathStatus.PathComplete && length < straight * DetourFactor)
            {
                return;
            }
            _nextPathLogAt = Time.time + PathLogIntervalSeconds;
            string doors = string.Join(", ", Object.FindObjectsOfType<Door>()
                .Where(door => Vector3.Distance(door.transform.position, player.Position) <= DoorLogDistance)
                .Select(door => $"{door.DoorState} obstacle={door.Obstacle != null && door.Obstacle.enabled} carving={door.Obstacle != null && door.Obstacle.carving}"));
            Plugin.Log.LogInfo($"Long path: straight {straight:F0} m, path {length:F0} m, {path.status}, {corners.Length} corners, from {BotOwner.Position} to {player.Position}, doors near player: [{doors}]");
        }

        /// <summary>
        /// Standing by, she glances around and at the player instead of copying the player's view. Glances while she stands: a direction, or the player, within MaxGlanceDegrees of where her body faced when the
        /// glance was chosen. The game turns a standing body's feet in a step once the look is some 45 degrees off it, and
        /// the step overshoots: a look near that edge stepped her feet back and forth for seconds, the twitching the user
        /// saw (log, 2026-12-09: turns of -77, +77, -70, +70 degrees each half second with one glance held).
        /// </summary>
        private void LookAround(Player player)
        {
            if (_fire.Engaged)
            {
                return;
            }
            if (Time.time >= _nextGlanceAt)
            {
                _nextGlanceAt = Time.time + Random.Range(MinGlanceSeconds, MaxGlanceSeconds);
                _glanceAtPlayer = Random.value < GlanceAtPlayerChance;
                Vector3 facing = BotOwner.GetPlayer?.Transform?.Original != null ? BotOwner.GetPlayer.Transform.Original.forward : BotOwner.LookDirection;
                facing.y = 0f;
                _glanceBase = facing.sqrMagnitude > 1e-4f ? facing.normalized : Vector3.forward;
                _glanceDirection = Quaternion.Euler(0f, Random.Range(-MaxGlanceDegrees, MaxGlanceDegrees), 0f) * _glanceBase;
            }
            Vector3 eyes = BotOwner.Position + Vector3.up * EyeHeight;
            Vector3 direction = _glanceDirection;
            if (_glanceAtPlayer)
            {
                // Towards him as far as the glance may turn; his height kept, so she looks up or down at him.
                Vector3 toHim = player.Position - BotOwner.Position;
                toHim.y = 0f;
                float off = toHim.sqrMagnitude > 1e-4f ? Vector3.SignedAngle(_glanceBase, toHim, Vector3.up) : 0f;
                // Him right behind her: a step of his would flip the side, and her look with it; the side is kept.
                if (Mathf.Abs(off) > BehindDegrees && _glanceSide != 0f && Mathf.Sign(off) != _glanceSide)
                {
                    off = _glanceSide * 180f;
                }
                _glanceSide = Mathf.Sign(off);
                direction = Quaternion.Euler(0f, Mathf.Clamp(off, -MaxGlanceDegrees, MaxGlanceDegrees), 0f) * _glanceBase;
                direction.y = (player.Position.y - BotOwner.Position.y) / Mathf.Max(toHim.magnitude, 1f);
            }
            Vector3 point = eyes + direction * GlanceDistance;
            // Measured from where the game aims her look from.
            BotOwner.Steering.LookToPoint(point, EasedTurnSpeed(point - BotOwner.WeaponRoot.position));
        }

        /// <summary>
        /// A calm turn speed for a look while she stands: it rises at EasedTurnAccel degrees a second each second (ease
        /// in), and is never more than the angle still to turn allows (EasedTurnRate a second per degree: ease out), at
        /// most EasedTurnMax. The game's own is a constant 270, which starts and stops at once (user, 2026-12-09: her
        /// turns too abrupt, then still starting too sharply).
        /// </summary>
        private float EasedTurnSpeed(Vector3 direction)
        {
            Vector3 now = BotOwner.LookDirection;
            now.y = 0f;
            direction.y = 0f;
            float left = now.sqrMagnitude > 1e-4f && direction.sqrMagnitude > 1e-4f ? Vector3.Angle(now, direction) : 0f;
            float wanted = Mathf.Min(left * EasedTurnRate, EasedTurnMax);
            // After a pause (a fight, a walk) the turn starts from rest again.
            if (Time.time - _turnSpeedAt > EasedTurnPause)
            {
                _turnSpeed = 0f;
            }
            float dt = Mathf.Clamp(Time.time - _turnSpeedAt, 0f, 0.1f);
            _turnSpeedAt = Time.time;
            // Up only as fast as the acceleration lets it; down at once, so the end still eases out.
            _turnSpeed = wanted > _turnSpeed ? Mathf.Min(wanted, _turnSpeed + EasedTurnAccel * dt) : wanted;
            return Mathf.Max(_turnSpeed, left > 0.5f ? EasedTurnMin : 0f);
        }

        private void UpdateHold()
        {
            Vector3 target = CompanionOrders.Target;
            float distance = Vector3.Distance(BotOwner.Position, target);
            // Holding a doorway, she still lets him through, and goes back to her point after.
            if (_fire.Engaged)
            {
                _giveWay.Abort("she shoots");
            }
            else if ((_giveWay.Active || distance <= DestinationReachDistance) && _giveWay.Update(Companion.MainPlayer))
            {
                return;
            }
            if (distance <= DestinationReachDistance)
            {
                StopMoving();
                LookToDirection(CompanionOrders.FacingDirection);
                return;
            }
            MoveTo(target, distance, DestinationMoveReach);
        }

        private void UpdateDestination()
        {
            if (CompanionOrders.Current == OrderType.Loot && CompanionOrders.IsOwnInitiative
                && Time.time - CompanionOrders.StartedAt > OwnInitiativeTimeoutSeconds)
            {
                CompanionOrders.CancelOwnInitiative();
                return;
            }
            if (Time.time - CompanionOrders.StartedAt > OrderTimeoutSeconds)
            {
                CompanionOrders.Abort("timeout");
                return;
            }

            if (CompanionOrders.Current == OrderType.Loot && CompanionOrders.IsOwnInitiative
                && Vector3.Distance(BotOwner.Position, Companion.MainPlayer.Position) > OwnInitiativeLeash)
            {
                CompanionOrders.CancelOwnInitiative();
                return;
            }

            Vector3 target = CompanionOrders.Target;
            float distance = Vector3.Distance(BotOwner.Position, target);
            // The clock runs only while she is close and not moving.
            if (distance > StuckArrivalDistance || Vector3.Distance(BotOwner.Position, _stillAt) > StuckProgress)
            {
                _stillAt = BotOwner.Position;
                _stillSince = Time.time;
            }
            bool stuckClose = Time.time - _stillSince > StuckSeconds;
            if (_inspectUntil < 0f && distance > DestinationReachDistance && !stuckClose)
            {
                bool repathing = Time.time >= _nextPathAt;
                NavMeshPathStatus status = MoveTo(target, distance, DestinationMoveReach);
                if (repathing)
                {
                    _invalidPaths = status == NavMeshPathStatus.PathInvalid ? _invalidPaths + 1 : 0;
                    if (_invalidPaths >= MaxInvalidPaths)
                    {
                        Plugin.Log.LogInfo($"No path to {target} from {BotOwner.Position} after {_invalidPaths} tries");
                        _invalidPaths = 0;
                        CompanionOrders.Abort("no_path");
                    }
                }
                return;
            }

            StopMoving();
            if (_inspectUntil < 0f)
            {
                if (stuckClose && distance > DestinationReachDistance)
                {
                    Plugin.Log.LogInfo($"Stuck {distance:F1} m from {target} for {StuckSeconds} s: taken as arrived");
                }
                _inspectUntil = Time.time + InspectSeconds;
            }
            else if (Time.time >= _inspectUntil)
            {
                _inspectUntil = -1f;
                CompanionOrders.CompleteArrival();
            }
        }

        private NavMeshPathStatus MoveTo(Vector3 target, float distance, float reachDistance, bool slowAtTheEnd = true, float speed = 1f)
        {
            BotOwner.SetPose(1f);
            BotOwner.SetTargetMoveSpeed(speed);
            // A bot cannot aim while sprinting, and her aim turns her look itself.
            BotOwner.Sprint(distance > SprintDistance && !_fire.Engaged);
            if (!_fire.Engaged)
            {
                BotOwner.Steering.LookToMovingDirection();
            }
            if (Time.time < _nextPathAt)
            {
                return NavMeshPathStatus.PathComplete;
            }
            _nextPathAt = Time.time + RepathIntervalSeconds;
            return BotOwner.GoToPoint(target, slowAtTheEnd: slowAtTheEnd, reachDist: reachDistance);
        }

        private Vector3 _glanceBase = Vector3.forward;

        private void StopMoving()
        {
            BotOwner.Sprint(false);
            BotOwner.StopMove();
            BotOwner.SetPose(1f);
        }

        /// <summary>
        /// The game lays a bot down when it is hit with no enemy about (a panic choice of lie, run or sit), and gets it
        /// up only to a crouch; her orders never called it back. Shot in the leg by the player, she lay down and later
        /// stayed crouched (user, 2026-11-28).
        /// </summary>
        private void GetUp()
        {
            if (BotOwner.BotLay != null && BotOwner.BotLay.IsLay)
            {
                Plugin.Log.LogInfo("Pose: she was lying down outside of combat; up");
                BotOwner.BotLay.IsLay = false;
            }
        }
    }
}
