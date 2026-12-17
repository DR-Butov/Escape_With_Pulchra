using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;

namespace PulchraCompanion
{
    /// <summary>
    /// Her life in the hideout. She wanders over the navmesh, walking to random points and standing a while. When her
    /// time to wander is up, she picks one of the spots she can use, all equally likely, walks there and plays one of its
    /// clip sets. Then she either goes straight on to another spot or wanders again, half and half. A spot she has just
    /// used sits out the next two picks. A spot is the place where its sets start: sets starting at one place (the
    /// sofa, the stove) belong to one spot. While she moves her walk loop plays at the pace she moves, otherwise her idle.
    /// An activity is a spot run by code, not by a clip set (the shooting range, <see cref="HideoutRange"/>): picked like
    /// the others while it can be used, and in charge of her until it says it is done. Petting stops her where she is:
    /// she turns to the player and plays the petting clip (<see cref="HideoutPet"/>).
    /// </summary>
    internal class HideoutWander : MonoBehaviour
    {
        private const float WalkSpeed = 1.1f;
        private const float TurnDegreesPerSecond = 300f;
        private const float MinStandSeconds = 2f;
        private const float MaxStandSeconds = 6f;
        private const float MinWanderSeconds = 20f;
        private const float MaxWanderSeconds = 45f;
        private const int SpotCooldownPicks = 2;
        private const float StraightOnChance = 0.5f;
        private const float MinAlignSeconds = 0.4f;
        private const float SpotNavSearch = 2f;
        private const float StartNavSearch = 5f;
        private const float MinWalkDistance = 2.5f;
        private const int RandomPointTries = 12;
        private const float SpotKeyPrecision = 10f;
        private const float MinStepSpeed = 0.2f;   // m/s; slower than this she stands while she turns

        private class Spot
        {
            public string Name;
            public Vector3 Anchor;
            public float Yaw;
            public List<List<HideoutAnimation.Clip>> Sets = new List<List<HideoutAnimation.Clip>>();
            public int Cooldown;
            // An activity: whether it can be used now, and how it runs (it calls back when it is done).
            public Func<bool> CanUse;
            public Action<Action> Run;
        }

        private enum State { WaitingForNavMesh, Standing, Walking, Aligning, Playing, Busy, TurningToPet }

        private Vector3 _petFrom;
        private List<HideoutAnimation.Clip> _petSet;
        private Action _petStarted;

        /// <summary>A clip set starts playing at a spot (for its sounds).</summary>
        public event Action<List<HideoutAnimation.Clip>> SetStarted;

        private HideoutNavMesh _navMesh;
        private HideoutClipPlayer _clips;
        private HideoutAnimation.Clip _walk;
        private HideoutAnimation.Clip _idle;
        private readonly List<Spot> _spots = new List<Spot>();
        private State _state;
        private float _until;
        private float _wanderUntil;
        private readonly List<Vector3> _corners = new List<Vector3>();
        private int _corner;
        private Spot _target;
        private List<HideoutAnimation.Clip> _targetSet;
        private Vector3 _alignFromPosition;
        private Quaternion _alignFromRotation;
        private float _alignStartedAt;
        private float _alignSeconds;
        private float _alignSpeed;
        private Vector3[] _meshVertices;
        private int[] _meshIndices;
        private float[] _cumulativeArea;

        public void Begin(HideoutNavMesh navMesh, HideoutClipPlayer clips, List<List<HideoutAnimation.Clip>> sets,
            HideoutAnimation.Clip walk, HideoutAnimation.Clip idle)
        {
            _navMesh = navMesh;
            _clips = clips;
            _walk = walk;
            _idle = idle;
            foreach (List<HideoutAnimation.Clip> set in sets.Where(s => s.Count > 0))
            {
                HideoutAnimation.Clip first = set[0];
                Spot spot = _spots.FirstOrDefault(s => Key(s.Anchor) == Key(first.AnchorPosition));
                if (spot == null)
                {
                    spot = new Spot { Name = first.Name, Anchor = first.AnchorPosition, Yaw = first.AnchorYaw };
                    _spots.Add(spot);
                }
                spot.Sets.Add(set);
            }
            foreach (Spot spot in _spots)
            {
                Plugin.Log.LogInfo($"Hideout spot '{spot.Name}' at {Format(spot.Anchor)}: {spot.Sets.Count} sets ({string.Join("; ", spot.Sets.Select(s => string.Join(" > ", s.Select(c => c.Name))))})");
            }
            _state = State.WaitingForNavMesh;
            Animate();
        }

        /// <summary>A spot run by code: picked among the spots while it can be used; run takes over and calls back when done.</summary>
        public void AddActivity(string name, Vector3 anchor, float yaw, Func<bool> canUse, Action<Action> run)
        {
            _spots.Add(new Spot { Name = name, Anchor = anchor, Yaw = yaw, CanUse = canUse, Run = run });
            Plugin.Log.LogInfo($"Hideout activity '{name}' at {Format(anchor)}, facing {yaw:F0}");
        }

        /// <summary>Whether she can be petted now: standing or walking about, not at a spot or an activity.</summary>
        public bool Pettable => _state == State.Standing || _state == State.Walking;

        /// <summary>She stops, turns to the player and plays the petting set where she stands; then she wanders again.</summary>
        public bool Pet(Vector3 player, List<HideoutAnimation.Clip> set, Action started)
        {
            if (!Pettable || set == null || set.Count == 0)
            {
                return false;
            }
            _target = null;
            _petFrom = player;
            _petSet = set;
            _petStarted = started;
            _state = State.TurningToPet;
            return true;
        }

        private void TurnToPet()
        {
            Vector3 heading = _petFrom - transform.position;
            heading.y = 0f;
            Quaternion facing = heading.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(heading) : transform.rotation;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, facing, TurnDegreesPerSecond * Time.deltaTime);
            if (Quaternion.Angle(transform.rotation, facing) > 1f)
            {
                return;
            }
            _state = State.Playing;
            Plugin.Log.LogInfo("Hideout: petted, she plays " + string.Join(" > ", _petSet.Select(c => c.Name)));
            _petStarted?.Invoke();
            _clips.Play(_petSet, StartWandering);
        }

        /// <summary>Her loop for what she does now: the walk at her pace while she moves, else her idle.</summary>
        private void Animate()
        {
            // An activity plays what it wants itself.
            if (_clips.Playing || _state == State.Busy)
            {
                return;
            }
            // Lining up with a spot she may mostly turn: she steps at the pace she actually moves, or stands.
            float speed = _state == State.Walking ? WalkSpeed : _state == State.Aligning ? _alignSpeed : 0f;
            if (speed >= MinStepSpeed && _walk != null)
            {
                _clips.Loop(_walk, _walk.Speed > 0.01f ? speed / _walk.Speed : 1f);
            }
            else
            {
                // Without an idle the walk must not go on in place.
                _clips.Loop(_idle, 1f);
            }
        }

        private void Update()
        {
            Animate();
            switch (_state)
            {
                case State.WaitingForNavMesh:
                    if (_navMesh.Ready)
                    {
                        BeginWandering();
                    }
                    break;
                case State.Standing:
                    if (Time.time >= _until)
                    {
                        Next();
                    }
                    break;
                case State.Walking:
                    Walk();
                    break;
                case State.Aligning:
                    Align();
                    break;
                case State.TurningToPet:
                    TurnToPet();
                    break;
            }
        }

        private void BeginWandering()
        {
            NavMeshTriangulation mesh = NavMesh.CalculateTriangulation();
            _meshVertices = mesh.vertices;
            _meshIndices = mesh.indices;
            _cumulativeArea = new float[_meshIndices.Length / 3];
            float total = 0f;
            for (int t = 0; t < _cumulativeArea.Length; t++)
            {
                Vector3 a = _meshVertices[_meshIndices[t * 3]], b = _meshVertices[_meshIndices[t * 3 + 1]], c = _meshVertices[_meshIndices[t * 3 + 2]];
                total += Vector3.Cross(b - a, c - a).magnitude / 2f;
                _cumulativeArea[t] = total;
            }
            if (total <= 0f)
            {
                Plugin.Log.LogWarning("Hideout: the navmesh is empty, she stays where she is");
                enabled = false;
                return;
            }
            if (!NavMesh.SamplePosition(transform.position, out NavMeshHit hit, StartNavSearch, NavMesh.AllAreas))
            {
                hit.position = RandomPoint(transform.position);
            }
            transform.position = hit.position;
            Plugin.Log.LogInfo($"Hideout: she starts wandering at {Format(hit.position)}, {_spots.Count} spots");
            StartWandering();
        }

        private void StartWandering()
        {
            _wanderUntil = Time.time + UnityEngine.Random.Range(MinWanderSeconds, MaxWanderSeconds);
            Stand();
        }

        private void Stand()
        {
            _state = State.Standing;
            _until = Time.time + UnityEngine.Random.Range(MinStandSeconds, MaxStandSeconds);
        }

        /// <summary>After standing or walking: a spot when her time to wander is up, otherwise a walk after standing and a stand after walking.</summary>
        private void Next()
        {
            if (Time.time >= _wanderUntil)
            {
                PickSpot();
                return;
            }
            if (_state == State.Standing)
            {
                WalkTo(RandomPoint(transform.position), null);
            }
            else
            {
                Stand();
            }
        }

        private void PickSpot()
        {
            if (_spots.Count == 0)
            {
                // No activity clips on her skeleton yet: she only wanders.
                StartWandering();
                return;
            }
            List<Spot> free = _spots.Where(s => s.Cooldown == 0 && (s.CanUse == null || s.CanUse())).ToList();
            foreach (Spot spot in _spots.Where(s => s.Cooldown > 0))
            {
                spot.Cooldown--;
            }
            if (free.Count == 0)
            {
                Plugin.Log.LogInfo("Hideout: every spot is resting, she wanders on");
                StartWandering();
                return;
            }
            Spot chosen = free[UnityEngine.Random.Range(0, free.Count)];
            chosen.Cooldown = SpotCooldownPicks;
            // The set is chosen now: she lines up with its own first clip, which may face another way than the spot's first set.
            _targetSet = chosen.Run != null ? null : chosen.Sets[UnityEngine.Random.Range(0, chosen.Sets.Count)];
            Vector3 approach = NavMesh.SamplePosition(AnchorOf(chosen), out NavMeshHit hit, SpotNavSearch, NavMesh.AllAreas) ? hit.position : chosen.Anchor;
            Plugin.Log.LogInfo($"Hideout: she goes to '{chosen.Name}' (of {free.Count} free spots)");
            if (!WalkTo(approach, chosen))
            {
                Plugin.Log.LogWarning($"Hideout: no way to '{chosen.Name}' from {Format(transform.position)}");
                StartWandering();
            }
        }

        /// <summary>Sets off along the navmesh. With a spot, she uses it on arrival. False when there is no complete path.</summary>
        private bool WalkTo(Vector3 destination, Spot spot)
        {
            Vector3 from = NavMesh.SamplePosition(transform.position, out NavMeshHit start, StartNavSearch, NavMesh.AllAreas) ? start.position : transform.position;
            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(from, destination, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
            {
                if (spot == null)
                {
                    Stand();
                }
                return false;
            }
            _corners.Clear();
            // From where she stands, which after a set is the spot's anchor, possibly just off the navmesh.
            _corners.Add(transform.position);
            _corners.AddRange(path.corners);
            _corner = 1;
            _target = spot;
            _state = State.Walking;
            return true;
        }

        private void Walk()
        {
            float step = WalkSpeed * Time.deltaTime;
            Vector3 position = transform.position;
            while (_corner < _corners.Count)
            {
                Vector3 corner = _corners[_corner];
                float distance = Vector3.Distance(position, corner);
                if (distance > step)
                {
                    position = Vector3.MoveTowards(position, corner, step);
                    break;
                }
                position = corner;
                step -= distance;
                _corner++;
            }
            Vector3 heading = (_corner < _corners.Count ? _corners[_corner] : position) - transform.position;
            heading.y = 0f;
            Quaternion rotation = transform.rotation;
            if (heading.sqrMagnitude > 1e-6f)
            {
                rotation = Quaternion.RotateTowards(rotation, Quaternion.LookRotation(heading), TurnDegreesPerSecond * Time.deltaTime);
            }
            transform.SetPositionAndRotation(position, rotation);
            if (_corner < _corners.Count)
            {
                return;
            }
            if (_target != null)
            {
                _state = State.Aligning;
                _alignFromPosition = transform.position;
                _alignFromRotation = transform.rotation;
                _alignStartedAt = Time.time;
                float turn = Quaternion.Angle(transform.rotation, Quaternion.Euler(0f, YawOf(_target), 0f)) / TurnDegreesPerSecond;
                float distance = Vector3.Distance(transform.position, AnchorOf(_target));
                _alignSeconds = Mathf.Max(MinAlignSeconds, distance / WalkSpeed, turn);
                _alignSpeed = distance / _alignSeconds;
                return;
            }
            Next();
        }

        /// <summary>From the end of the path onto the spot's anchor, turning to face as the clip does.</summary>
        private void Align()
        {
            float t = Mathf.Clamp01((Time.time - _alignStartedAt) / _alignSeconds);
            transform.SetPositionAndRotation(Vector3.Lerp(_alignFromPosition, AnchorOf(_target), t),
                Quaternion.Slerp(_alignFromRotation, Quaternion.Euler(0f, YawOf(_target), 0f), t));
            if (t < 1f)
            {
                return;
            }
            Spot spot = _target;
            if (spot.Run != null)
            {
                // Her idle while the activity gets ready (a gun may take seconds to load): not a walk in place.
                _clips.Loop(_idle, 1f);
                _state = State.Busy;
                Plugin.Log.LogInfo($"Hideout: at '{spot.Name}'");
                spot.Run(() => SetDone(spot));
                return;
            }
            List<HideoutAnimation.Clip> set = _targetSet;
            _state = State.Playing;
            Plugin.Log.LogInfo($"Hideout: at '{spot.Name}', playing {string.Join(" > ", set.Select(c => c.Name))}");
            _clips.Play(set, () => SetDone(spot));
            SetStarted?.Invoke(set);
        }

        private void SetDone(Spot spot)
        {
            // An activity may call back after she left the hideout: nothing to resume then.
            if (this == null)
            {
                return;
            }
            _target = null;
            if (UnityEngine.Random.value < StraightOnChance)
            {
                Plugin.Log.LogInfo($"Hideout: done at '{spot.Name}', straight on to another spot");
                PickSpot();
            }
            else
            {
                Plugin.Log.LogInfo($"Hideout: done at '{spot.Name}', wandering again");
                _wanderUntil = Time.time + UnityEngine.Random.Range(MinWanderSeconds, MaxWanderSeconds);
                _state = State.Standing;
                Next();
            }
        }

        /// <summary>A point on the navmesh, every square metre equally likely, preferably a few steps away.</summary>
        private Vector3 RandomPoint(Vector3 awayFrom)
        {
            Vector3 point = awayFrom;
            for (int attempt = 0; attempt < RandomPointTries; attempt++)
            {
                float pick = UnityEngine.Random.value * _cumulativeArea[_cumulativeArea.Length - 1];
                int t = System.Array.BinarySearch(_cumulativeArea, pick);
                t = t < 0 ? ~t : t;
                t = Mathf.Min(t, _cumulativeArea.Length - 1);
                Vector3 a = _meshVertices[_meshIndices[t * 3]], b = _meshVertices[_meshIndices[t * 3 + 1]], c = _meshVertices[_meshIndices[t * 3 + 2]];
                float r1 = Mathf.Sqrt(UnityEngine.Random.value), r2 = UnityEngine.Random.value;
                point = (1f - r1) * a + r1 * (1f - r2) * b + r1 * r2 * c;
                if (Vector3.Distance(point, awayFrom) >= MinWalkDistance)
                {
                    break;
                }
            }
            return point;
        }

        // A clip set's own first clip; an activity's own anchor.
        private Vector3 AnchorOf(Spot spot) => spot.Run != null ? spot.Anchor : _targetSet[0].AnchorPosition;

        private float YawOf(Spot spot) => spot.Run != null ? spot.Yaw : _targetSet[0].AnchorYaw;

        private static Vector3Int Key(Vector3 v) =>
            new Vector3Int(Mathf.RoundToInt(v.x * SpotKeyPrecision), Mathf.RoundToInt(v.y * SpotKeyPrecision), Mathf.RoundToInt(v.z * SpotKeyPrecision));

        private static string Format(Vector3 v) => $"({v.x:F2}, {v.y:F2}, {v.z:F2})";
    }
}
