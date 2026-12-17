using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Physics for her hair, ears, breasts, coat, tail and braid, the fourth design, tuned offline against a recorded
    /// raid (tools/physics_lab, MODLOG.md 2026-11-13). What the record showed: her bones move in steps (a bone stands
    /// still for frames, then jumps 3-6 degrees), frame times run from 5 to 39 ms, and her root moves 0 to 18 cm a frame.
    /// So:
    ///   - Every chain lives in its anchor bone's space (pelvis, head or chest). The anchor's jerks pass through rigidly,
    ///     as with no physics; only a smoothed copy of the anchor gives inertia and the direction of gravity.
    ///   - Fixed 1/90 s steps, drawn interpolated between the last two.
    ///   - Short chains (hair, ears, breasts, coat): a point per bone, a spring to the pose, damping, gravity, length,
    ///     an angle limit, body capsules (coat columns tied to their neighbours).
    ///   - Long chains (tail, braid) are one pendulum each, its swing spread along the chain as a bend; many light links
    ///     whipped. Their body capsules push softly, since hard pushes on stepped legs threw the tail about.
    ///   - The braid's shape is set first: each link between where her head and her chest carry it, so a head tilt does
    ///     not drive it into her back. It does not touch the backpack, which sits where the braid rests.
    /// Runs from CompanionModel in raid (after the bones are shortened and the hands posed), else in LateUpdate.
    /// </summary>
    [DefaultExecutionOrder(10001)]
    internal class SecondaryMotion : MonoBehaviour
    {
        internal class GroupSettings
        {
            public string Name;
            public Regex Pattern;
            public bool Swing;
            public string Anchor;            // swing chains: the bone they swing from
            public string[] Capsules;        // capsule names it is kept out of; null: none
            public float Keep = 1f;          // short chains: the share of stiffness left at a chain's far end
            public float[] LinkRadius;       // swing chains: each link's own thickness, instead of Radius
            public bool PushDrawn;           // swing chains: the drawn links are also pushed out of her body
            public float Stiffness, Damping, Gravity, Inertia, Limit, Radius;
            public float Sway, Lift;   // tail only
        }

        private class Joint
        {
            public Transform Bone;
            public GroupSettings Group;
            public Quaternion Pose;
            public Quaternion Written;
            public Vector3 LocalTail;
            public float Length;
            public int Parent = -1;          // index of a parent joint, or -1 when the parent is its anchor
            public float StiffnessShare = 1f;
            // Short chains: state in the anchor's space.
            public Transform Anchor;
            public Vector3 Tail, PreviousTail, Velocity;
            public Vector3 TieTail;          // its point at the start of the step, which coat ties read
            public Vector3 SimHead;
            public Quaternion SimRotation = Quaternion.identity;
            public readonly List<Neighbour> Neighbours = new List<Neighbour>();
        }

        private class Neighbour
        {
            public Joint Other;
            public float Rest;
        }

        /// <summary>A long chain as one pendulum.</summary>
        private class SwingChain
        {
            public GroupSettings Group;
            public Transform Anchor;
            public Transform Parent;          // the game bone the chain hangs from
            public readonly List<Joint> Links = new List<Joint>();
            public float[] Along;             // share of the swing each link's end takes, 0 at the root, 1 at the tip
            public float[] Blend;             // braid: how far each link's shape is carried by the anchor, not the parent
            public Vector3[] AnchorShape;     // braid: each link's end at rest in the anchor's space, off her back
            public Vector3[] Shape;           // this frame, in the anchor's space
            public Vector3 Base;
            public Vector3 Tip, PreviousTip, Velocity, Push;
            public Vector3[] Correction;      // smoothed push of each drawn link out of her body
            public bool Started;
            public float SwayNow;             // degrees, this frame
            public readonly System.Random Random = new System.Random();
            public float SwayClock, SwayNextAt = 3f, SwayStart, SwayLength, SwayFrequency, SwaySize;
        }

        private class AnchorState
        {
            public Transform Bone;
            public Vector3 Position;          // smoothed, in her root's space
            public Quaternion Rotation = Quaternion.identity;
            public Quaternion CarryTurn = Quaternion.identity;
            public Vector3 CarryShift;
            public Vector3 Down;              // gravity in its space, from the smoothed copy
            public bool Started;
        }

        private class ColliderDef
        {
            public string Name, BoneA, BoneB;
            public Vector3 LocalA, LocalB;
            public float Radius;
            public ColliderDef(string name, string boneA, Vector3 localA, string boneB, Vector3 localB, float radius)
            {
                Name = name; BoneA = boneA; LocalA = localA; BoneB = boneB; LocalB = localB; Radius = radius;
            }
        }

        private class Capsule
        {
            public ColliderDef Def;
            public Transform A, B;
            public Vector3 WorldA, WorldB;
        }

        // From the installed mesh (pulchra.mesh), in each bone's own space: capsules around her body, sized so that at
        // rest no hair, coat or tail point is inside one. See docs/Secondary Motion.md.
        private static readonly ColliderDef[] Colliders =
        {
            new ColliderDef("head", "Base HumanHead", new Vector3(-0.1014f, 0.0208f, -0.0001f), "Base HumanHead", new Vector3(-0.1014f, 0.0208f, -0.0001f), 0.08f),
            new ColliderDef("neck", "Base HumanNeck", Vector3.zero, "Base HumanHead", Vector3.zero, 0.05f),
            new ColliderDef("chest", "Base HumanSpine3", new Vector3(-0.0229f, 0.0313f, 0.0016f), "Base HumanSpine3", new Vector3(-0.1809f, 0.0061f, 0.0002f), 0.10f),
            new ColliderDef("waist", "Base HumanSpine1", new Vector3(-0.0329f, -0.0245f, 0f), "Base HumanSpine2", new Vector3(-0.0951f, 0.0094f, 0.0009f), 0.08f),
            new ColliderDef("hips", "Base HumanPelvis", new Vector3(-0.0451f, 0.0164f, 0.0700f), "Base HumanPelvis", new Vector3(-0.0451f, 0.0164f, -0.0700f), 0.11f),
            new ColliderDef("shoulders", "Base HumanLCollarbone", new Vector3(-0.0910f, -0.0163f, 0.0003f), "Base HumanRCollarbone", new Vector3(-0.0733f, -0.0564f, -0.0024f), 0.065f),
            new ColliderDef("left thigh", "Base HumanLThigh1", Vector3.zero, "Base HumanLThigh1", new Vector3(-0.4562f, 0f, 0f), 0.085f),
            new ColliderDef("right thigh", "Base HumanRThigh1", Vector3.zero, "Base HumanRThigh1", new Vector3(-0.4562f, 0f, 0f), 0.085f),
            new ColliderDef("left calf", "Base HumanLCalf", Vector3.zero, "Base HumanLCalf", new Vector3(-0.4603f, 0f, 0f), 0.055f),
            new ColliderDef("right calf", "Base HumanRCalf", Vector3.zero, "Base HumanRCalf", new Vector3(-0.4603f, 0f, 0f), 0.055f),
            new ColliderDef("left upper arm", "Base HumanLUpperarm", Vector3.zero, "Base HumanLUpperarm", new Vector3(-0.2965f, 0f, 0f), 0.055f),
            new ColliderDef("right upper arm", "Base HumanRUpperarm", Vector3.zero, "Base HumanRUpperarm", new Vector3(-0.2965f, 0f, 0f), 0.055f),
        };

        private static readonly string[] BodyCapsules = Colliders.Select(c => c.Name).ToArray();

        // Each tail link's thickness: the median distance of its vertices from its bone in pulchra.mesh
        // (tools/physics_lab/tail_radius.py), times 0.8 since fur gives a little. The tip link has none of its own.
        private static readonly float[] TailRadius =
            new[] { 0.054f, 0.028f, 0.053f, 0.035f, 0.052f, 0.051f, 0.055f, 0.063f, 0.075f, 0.079f, 0.088f, 0.092f, 0.105f, 0.108f,
                    0.115f, 0.113f, 0.104f, 0.088f, 0.070f, 0.101f, 0.090f }.Select(r => r * 0.8f).ToArray();
        private const float DrawnPushSeconds = 0.05f;   // how fast a drawn link's push follows, so stepped legs do not shake it


        private const float StepSeconds = 1f / 90f;
        private const int MaxSteps = 4;
        private const float SmoothSeconds = 0.12f;      // the anchor copy that gives inertia
        private const float SoftPush = 150f;            // 1/s², swing chains' push out of her body per metre inside
        private const float SwingPower = 1.5f;          // how the swing is spread: more of it towards the tip
        private const int BraidBlendLinks = 5;          // the braid is carried by her chest fully from this link down
        private const float BraidClearance = 0.03f;     // and lies this far further off her back than at rest
        private const float TeleportDistance = 1f;
        private const float LastBoneLength = 0.04f;

        private readonly List<Joint> _joints = new List<Joint>();          // short chains, parents first
        private readonly List<SwingChain> _swings = new List<SwingChain>();
        private readonly Dictionary<Transform, AnchorState> _anchors = new Dictionary<Transform, AnchorState>();
        private readonly Dictionary<string, Capsule> _capsules = new Dictionary<string, Capsule>();
        private readonly List<Joint> _allJoints = new List<Joint>();       // every chain bone, for the pose restore
        private bool _reset = true;
        private float _accumulator;
        private Vector3 _lastRootPosition;

        /// <summary>Driven from outside (in raid, after her bones are shortened); otherwise in its own LateUpdate.</summary>
        public bool ExternalDrive;

        /// <summary>When set and not visible, nothing is simulated and the chains start afresh when seen again.</summary>
        public Renderer VisibleBy;

        /// <summary>
        /// The tail takes the pose it is given (a hideout clip's own tail keys, else its modelled pose), with no swing,
        /// push, sway or holding back; it starts afresh when this is cleared.
        /// </summary>
        public bool TailStill;

        private bool Still(SwingChain chain) => TailStill && chain.Group.Name == "Tail";

        // Tuned offline on a recorded raid (0.42.0) and then in game by the user; fixed since 0.50.0.
        private static readonly GroupSettings[] Groups =
        {
            Tune(new GroupSettings { Name = "Tail", Pattern = new Regex(@"^尾_\d+_1$"), Swing = true, Anchor = "Base HumanPelvis",
                Capsules = new[] { "left thigh", "right thigh", "left calf", "right calf", "hips" }, LinkRadius = TailRadius, PushDrawn = true,
                Sway = 18f, Lift = 35f },
                stiffness: 30f, damping: 8f, gravity: 5f, inertia: 0.7f, limit: 50f, radius: 0.02f),
            Tune(new GroupSettings { Name = "Braid", Pattern = new Regex(@"^F_\d+_1$"), Swing = true, Anchor = "Base HumanSpine3",
                Capsules = new[] { "chest", "waist", "hips", "left thigh", "right thigh" } },
                stiffness: 25f, damping: 8f, gravity: 3f, inertia: 0.7f, limit: 40f, radius: 0.03f),
            Tune(new GroupSettings { Name = "Hair", Pattern = new Regex(@"^Ctr_[LR]_Hair_\d\d$"), Capsules = BodyCapsules, Keep = 0.8f },
                stiffness: 200f, damping: 10f, gravity: 0.5f, inertia: 0.6f, limit: 45f, radius: 0.015f),
            Tune(new GroupSettings { Name = "Ears", Pattern = new Regex(@"^Ctr_[LR]_Ear_0[12]$") },
                stiffness: 250f, damping: 14f, gravity: 0f, inertia: 0.5f, limit: 25f, radius: 0f),
            Tune(new GroupSettings { Name = "Breasts", Pattern = new Regex(@"^[左右]胸(上2|先)$") },
                stiffness: 300f, damping: 14f, gravity: 0f, inertia: 0.5f, limit: 10f, radius: 0f),
            Tune(new GroupSettings { Name = "Coat", Pattern = new Regex(@"^外套_\d+_\d+$"), Capsules = BodyCapsules, Keep = 0.6f },
                stiffness: 40f, damping: 8f, gravity: 4f, inertia: 0.6f, limit: 60f, radius: 0.015f),
        };

        /// <summary>Stiffness pulls it back to its pose; damping calms the swing; gravity (m/s²) hangs it down; inertia
        /// (0-1) is how much it lags her movements; the limit is in degrees (the whole chain for swing chains, each bone
        /// otherwise); the radius (m) is kept out of her body.</summary>
        private static GroupSettings Tune(GroupSettings g, float stiffness, float damping, float gravity, float inertia, float limit, float radius)
        {
            g.Stiffness = stiffness;
            g.Damping = damping;
            g.Gravity = gravity;
            g.Inertia = inertia;
            g.Limit = limit;
            g.Radius = radius;
            return g;
        }

        public static SecondaryMotion Attach(GameObject owner, Transform root)
        {
            var motion = owner.GetComponent<SecondaryMotion>() ?? owner.AddComponent<SecondaryMotion>();
            motion.Build(root);
            return motion;
        }

        /// <summary>Call when her root is moved on purpose (a hideout clip starts elsewhere): the chains start afresh.</summary>
        public void Teleported() => _reset = true;

        private void OnEnable() => _reset = true;

        // ---------------------------------------------------------------- building

        private void Build(Transform root)
        {
            _joints.Clear();
            _swings.Clear();
            _anchors.Clear();
            _capsules.Clear();
            _allJoints.Clear();
            _reset = true;
            var byName = new Dictionary<string, Transform>();
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (!byName.ContainsKey(t.name))
                {
                    byName[t.name] = t;
                }
            }
            foreach (ColliderDef def in Colliders)
            {
                if (byName.TryGetValue(def.BoneA, out Transform a) && byName.TryGetValue(def.BoneB, out Transform b))
                {
                    _capsules[def.Name] = new Capsule { Def = def, A = a, B = b };
                }
                else
                {
                    Plugin.Log.LogWarning($"Motion: no bones for the {def.Name} capsule");
                }
            }

            // Chain bones, parents first.
            var found = new List<Joint>();
            foreach (Transform t in byName.Values)
            {
                GroupSettings group = Groups.FirstOrDefault(g => g.Pattern.IsMatch(t.name));
                if (group == null || t.parent == null)
                {
                    continue;
                }
                Transform child = t.Cast<Transform>().FirstOrDefault(c => group.Pattern.IsMatch(c.name));
                Vector3 localTail = child != null && child.localPosition.sqrMagnitude > 1e-8f ? child.localPosition : Vector3.forward * LastBoneLength;
                found.Add(new Joint
                {
                    Bone = t,
                    Group = group,
                    Pose = t.localRotation,
                    Written = t.localRotation,
                    LocalTail = localTail,
                    Length = localTail.magnitude,
                });
            }
            found.Sort((x, y) => Depth(x.Bone).CompareTo(Depth(y.Bone)));
            _allJoints.AddRange(found);

            foreach (GroupSettings group in Groups.Where(g => g.Swing))
            {
                BuildSwing(group, found.Where(j => j.Group == group).ToList(), byName);
            }
            _joints.AddRange(found.Where(j => !j.Group.Swing));
            var index = new Dictionary<Transform, int>();
            for (int i = 0; i < _joints.Count; i++)
            {
                index[_joints[i].Bone] = i;
            }
            foreach (Joint joint in _joints)
            {
                joint.Parent = index.TryGetValue(joint.Bone.parent, out int p) ? p : -1;
                Transform anchor = joint.Bone.parent;
                int above = 0;
                while (index.ContainsKey(anchor))
                {
                    anchor = anchor.parent;
                    above++;
                }
                joint.Anchor = anchor;
                AnchorOf(anchor);
                int below = 0;
                for (Transform t = joint.Bone; t != null; t = t.Cast<Transform>().FirstOrDefault(c => joint.Group.Pattern.IsMatch(c.name)))
                {
                    below++;
                }
                int length = above + below;
                joint.StiffnessShare = 1f - (1f - joint.Group.Keep) * above / Mathf.Max(1, length - 1);
            }
            TieCoat();
            Plugin.Log.LogInfo($"Motion: {_joints.Count} bones on springs, {_swings.Count} swinging chains ({string.Join(", ", _swings.Select(s => $"{s.Group.Name.ToLowerInvariant()} {s.Links.Count}{(s.AnchorShape != null ? " laid on her back" : "")}"))}), {_capsules.Count} body capsules");
        }

        private AnchorState AnchorOf(Transform bone)
        {
            if (!_anchors.TryGetValue(bone, out AnchorState state))
            {
                state = new AnchorState { Bone = bone };
                _anchors[bone] = state;
            }
            return state;
        }

        private void BuildSwing(GroupSettings group, List<Joint> links, Dictionary<string, Transform> byName)
        {
            if (links.Count == 0 || !byName.TryGetValue(group.Anchor, out Transform anchor))
            {
                return;
            }
            var chain = new SwingChain { Group = group, Anchor = anchor, Parent = links[0].Bone.parent };
            chain.Links.AddRange(links);
            AnchorOf(anchor);
            int n = links.Count;
            chain.Along = new float[n];
            chain.Blend = new float[n];
            chain.Shape = new Vector3[n];
            chain.Correction = new Vector3[n];
            float total = links.Sum(l => l.Length), run = 0f;
            for (int i = 0; i < n; i++)
            {
                run += links[i].Length;
                chain.Along[i] = Mathf.Pow(run / total, SwingPower);
            }
            // The braid hangs from her head but swings from her chest: its lower links take a shape carried by her chest,
            // from the mesh's rest pose, a little further off her back.
            if (chain.Parent != anchor && CompanionModel.TryGetRest(anchor.name, out Matrix4x4 anchorRest)
                && CompanionModel.TryGetRest("Base HumanNeck", out Matrix4x4 neckRest))
            {
                Matrix4x4 toAnchor = anchorRest.inverse;
                Vector3 up = toAnchor.MultiplyPoint3x4(neckRest.GetColumn(3)).normalized;
                var shape = new Vector3[n];
                bool complete = true;
                for (int i = 0; i < n && complete; i++)
                {
                    if (!CompanionModel.TryGetRest(links[i].Bone.name, out Matrix4x4 rest))
                    {
                        complete = false;
                        break;
                    }
                    Vector3 point = toAnchor.MultiplyPoint3x4(rest.MultiplyPoint3x4(links[i].LocalTail));
                    Vector3 off = point - Vector3.Dot(point, up) * up;
                    shape[i] = point + (off.sqrMagnitude > 1e-8f ? off.normalized * BraidClearance : Vector3.zero);
                    float t = Mathf.Clamp01((float)i / BraidBlendLinks);
                    chain.Blend[i] = t * t * (3f - 2f * t);
                }
                if (complete)
                {
                    chain.AnchorShape = shape;
                }
            }
            _swings.Add(chain);
        }

        /// <summary>Coat grid 外套_row_column: each point is tied to the same row's point in the next column, at rest distance.</summary>
        private void TieCoat()
        {
            var grid = new Dictionary<(int, int), Joint>();
            var name = new Regex(@"^外套_(\d+)_(\d+)$");
            foreach (Joint joint in _joints)
            {
                Match match = name.Match(joint.Bone.name);
                if (match.Success)
                {
                    grid[(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value))] = joint;
                }
            }
            foreach (KeyValuePair<(int row, int column), Joint> cell in grid)
            {
                if (grid.TryGetValue((cell.Key.row, cell.Key.column + 1), out Joint next))
                {
                    float rest = Vector3.Distance(cell.Value.Bone.TransformPoint(cell.Value.LocalTail), next.Bone.TransformPoint(next.LocalTail));
                    cell.Value.Neighbours.Add(new Neighbour { Other = next, Rest = rest });
                    next.Neighbours.Add(new Neighbour { Other = cell.Value, Rest = rest });
                }
            }
        }

        private static int Depth(Transform t)
        {
            int depth = 0;
            for (; t != null; t = t.parent)
            {
                depth++;
            }
            return depth;
        }

        // ---------------------------------------------------------------- each frame

        private void LateUpdate()
        {
            if (!ExternalDrive)
            {
                Tick();
            }
        }

        public void Tick()
        {
            if (_allJoints.Count == 0)
            {
                return;
            }
            float dt = Time.deltaTime;
            if (dt <= 0f)
            {
                return;
            }
            Transform root = transform;
            if ((root.position - _lastRootPosition).sqrMagnitude > TeleportDistance * TeleportDistance)
            {
                _reset = true;
            }
            _lastRootPosition = root.position;

            // Her pose this frame: whatever animation wrote, else the pose kept from before.
            foreach (Joint joint in _allJoints)
            {
                if (!joint.Bone.localRotation.Equals(joint.Written))
                {
                    joint.Pose = joint.Bone.localRotation;
                }
                joint.Bone.localRotation = joint.Pose;
            }

            if ((VisibleBy != null && !VisibleBy.isVisible))
            {
                foreach (Joint joint in _allJoints)
                {
                    joint.Written = joint.Bone.localRotation;
                }
                _reset = true;
                return;
            }

            bool reset = _reset;
            UpdateAnchors(root, dt, reset);
            foreach (Capsule capsule in _capsules.Values)
            {
                capsule.WorldA = capsule.A.TransformPoint(capsule.Def.LocalA);
                capsule.WorldB = capsule.B.TransformPoint(capsule.Def.LocalB);
            }
            foreach (SwingChain chain in _swings)
            {
                if (Still(chain))
                {
                    chain.Started = false;
                    System.Array.Clear(chain.Correction, 0, chain.Correction.Length);
                    continue;
                }
                ShapeOf(chain);
                chain.SwayNow = SwayAngle(chain, dt);
            }

            int steps;
            if (reset)
            {
                _accumulator = 0f;
                steps = 1;
            }
            else
            {
                _accumulator = Mathf.Min(_accumulator + dt, StepSeconds * MaxSteps);
                steps = (int)(_accumulator / StepSeconds);
                _accumulator -= steps * StepSeconds;
                Carry();
            }
            for (int s = 0; s < steps; s++)
            {
                StepShort(reset && s == 0);
                foreach (SwingChain chain in _swings)
                {
                    if (!Still(chain))
                    {
                        StepSwing(chain, reset && s == 0);
                    }
                }
            }
            float alpha = reset ? 1f : _accumulator / StepSeconds;
            DrawShort(alpha);
            foreach (SwingChain chain in _swings)
            {
                if (!Still(chain))
                {
                    DrawSwing(chain, alpha, dt, reset);
                }
            }
            foreach (Joint joint in _allJoints)
            {
                joint.Written = joint.Bone.localRotation;
            }
            _reset = false;
        }

        /// <summary>Each anchor's smoothed copy in her root's space, and how a point fixed in her root moved in it.</summary>
        private void UpdateAnchors(Transform root, float dt, bool reset)
        {
            Quaternion toRoot = Quaternion.Inverse(root.rotation);
            Vector3 down = toRoot * Vector3.down;
            float blend = 1f - Mathf.Exp(-dt / SmoothSeconds);
            foreach (AnchorState a in _anchors.Values)
            {
                Vector3 position = root.InverseTransformPoint(a.Bone.position);
                Quaternion rotation = toRoot * a.Bone.rotation;
                if (reset || !a.Started)
                {
                    a.Position = position;
                    a.Rotation = rotation;
                    a.CarryTurn = Quaternion.identity;
                    a.CarryShift = Vector3.zero;
                    a.Started = true;
                }
                else
                {
                    Vector3 oldPosition = a.Position;
                    Quaternion oldRotation = a.Rotation;
                    a.Position = Vector3.Lerp(oldPosition, position, blend);
                    a.Rotation = Quaternion.Slerp(oldRotation, rotation, blend);
                    Quaternion inverse = Quaternion.Inverse(a.Rotation);
                    a.CarryTurn = inverse * oldRotation;
                    a.CarryShift = inverse * (oldPosition - a.Position);
                }
                a.Down = Quaternion.Inverse(a.Rotation) * down;
            }
        }

        /// <summary>Inertia: points, previous points and velocities follow a share of their anchor's smoothed motion.</summary>
        private void Carry()
        {
            foreach (Joint joint in _joints)
            {
                AnchorState a = _anchors[joint.Anchor];
                float share = joint.Group.Inertia;
                joint.Tail = Vector3.Lerp(joint.Tail, a.CarryTurn * joint.Tail + a.CarryShift, share);
                joint.PreviousTail = Vector3.Lerp(joint.PreviousTail, a.CarryTurn * joint.PreviousTail + a.CarryShift, share);
                joint.Velocity = Vector3.Lerp(joint.Velocity, a.CarryTurn * joint.Velocity, share);
            }
            foreach (SwingChain chain in _swings)
            {
                AnchorState a = _anchors[chain.Anchor];
                float share = chain.Group.Inertia;
                chain.Tip = Vector3.Lerp(chain.Tip, a.CarryTurn * chain.Tip + a.CarryShift, share);
                chain.PreviousTip = Vector3.Lerp(chain.PreviousTip, a.CarryTurn * chain.PreviousTip + a.CarryShift, share);
                chain.Velocity = Vector3.Lerp(chain.Velocity, a.CarryTurn * chain.Velocity, share);
            }
        }

        // ---------------------------------------------------------------- short chains

        private void StepShort(bool reset)
        {
            // Ties read every neighbour as it was before this step, so the coat is not pulled towards the solving order.
            foreach (Joint joint in _joints)
            {
                joint.TieTail = joint.Tail;
            }
            foreach (Joint joint in _joints)
            {
                GroupSettings g = joint.Group;
                Vector3 parentHead = Vector3.zero;
                Quaternion parentRotation = Quaternion.identity;
                if (joint.Parent >= 0)
                {
                    Joint parent = _joints[joint.Parent];
                    parentHead = parent.SimHead;
                    parentRotation = parent.SimRotation;
                }
                Vector3 head = parentHead + parentRotation * joint.Bone.localPosition;
                Quaternion restRotation = parentRotation * joint.Pose;
                Vector3 restDir = (restRotation * joint.LocalTail).normalized;
                Vector3 target = head + restDir * joint.Length;
                if (reset)
                {
                    joint.Tail = target;
                    joint.Velocity = Vector3.zero;
                }
                joint.PreviousTail = joint.Tail;

                AnchorState a = _anchors[joint.Anchor];
                Vector3 force = g.Stiffness * joint.StiffnessShare * (target - joint.Tail) + g.Gravity * a.Down;
                Vector3 velocity = joint.Velocity * Mathf.Exp(-g.Damping * StepSeconds) + force * StepSeconds;
                Vector3 next = KeepLength(head, joint.Tail + velocity * StepSeconds, joint.Length, restDir);
                next = Limit(head, next, restDir, joint.Length, g.Limit);
                if (joint.Neighbours.Count > 0)
                {
                    next = Tie(joint, head, next);
                }
                if (g.Capsules != null)
                {
                    next = KeepLength(head, OutOfBody(joint.Anchor, next, g.Radius, g.Capsules), joint.Length, restDir);
                }
                joint.Velocity = (next - joint.Tail) / StepSeconds;
                joint.Tail = next;
                joint.SimHead = head;
                joint.SimRotation = Quaternion.FromToRotation(restDir, (next - head).normalized) * restRotation;
            }
        }

        private void DrawShort(float alpha)
        {
            foreach (Joint joint in _joints)
            {
                Vector3 point = joint.Anchor.TransformPoint(Vector3.Lerp(joint.PreviousTail, joint.Tail, alpha));
                PointAt(joint.Bone, joint.LocalTail, point);
            }
        }

        private static Vector3 Limit(Vector3 head, Vector3 point, Vector3 restDir, float length, float limitDegrees)
        {
            Vector3 dir = (point - head) / length;
            float limit = limitDegrees * Mathf.Deg2Rad;
            if (Vector3.Angle(restDir, dir) * Mathf.Deg2Rad <= limit)
            {
                return point;
            }
            return head + Vector3.RotateTowards(restDir, dir, limit, 0f) * length;
        }

        private static Vector3 Tie(Joint joint, Vector3 head, Vector3 point)
        {
            Vector3 shift = Vector3.zero;
            int count = 0;
            foreach (Neighbour n in joint.Neighbours)
            {
                Vector3 way = n.Other.TieTail - point;
                float size = way.magnitude;
                if (size > 1e-6f)
                {
                    shift += way / size * ((size - n.Rest) * 0.5f);
                    count++;
                }
            }
            return count == 0 ? point : KeepLength(head, point + shift / count, joint.Length, (point - head).normalized);
        }

        /// <summary>A point in an anchor's space pushed out of the named capsules.</summary>
        private Vector3 OutOfBody(Transform anchor, Vector3 point, float radius, string[] names)
        {
            Vector3 world = anchor.TransformPoint(point);
            foreach (string name in names)
            {
                if (_capsules.TryGetValue(name, out Capsule capsule))
                {
                    world = OutOf(capsule.WorldA, capsule.WorldB, world, capsule.Def.Radius + radius, out _);
                }
            }
            return anchor.InverseTransformPoint(world);
        }

        private static Vector3 OutOf(Vector3 a, Vector3 b, Vector3 point, float reach, out Vector3 push)
        {
            push = Vector3.zero;
            Vector3 ab = b - a;
            float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector3.Dot(point - a, ab) / ab.sqrMagnitude) : 0f;
            Vector3 nearest = a + ab * t;
            Vector3 away = point - nearest;
            float distance = away.magnitude;
            if (distance >= reach || distance < 1e-5f)
            {
                return point;
            }
            push = away / distance * (reach - distance);
            return point + push;
        }

        private static Vector3 KeepLength(Vector3 head, Vector3 point, float length, Vector3 fallback)
        {
            Vector3 way = point - head;
            float size = way.magnitude;
            return head + (size > 1e-6f ? way / size : fallback) * length;
        }

        // ---------------------------------------------------------------- swinging chains

        /// <summary>Each link's end this frame with no swing, in the anchor's space, from her pose.</summary>
        private void ShapeOf(SwingChain chain)
        {
            Transform anchor = chain.Anchor;
            for (int i = 0; i < chain.Links.Count; i++)
            {
                Joint link = chain.Links[i];
                Vector3 carried = anchor.InverseTransformPoint(link.Bone.TransformPoint(link.LocalTail));
                chain.Shape[i] = chain.AnchorShape != null ? Vector3.Lerp(carried, chain.AnchorShape[i], chain.Blend[i]) : carried;
            }
            chain.Base = anchor.InverseTransformPoint(chain.Links[0].Bone.position);
            float lift = chain.Group.Lift;
            if (lift > 0f)
            {
                // Turned about its base towards behind her, as seen in the smoothed anchor.
                Vector3 forward = Quaternion.Inverse(_anchors[anchor].Rotation) * Vector3.forward;
                Vector3 axis = Vector3.Cross(chain.Shape[chain.Shape.Length - 1] - chain.Base, forward);
                if (axis.sqrMagnitude > 1e-10f)
                {
                    Quaternion turn = Quaternion.AngleAxis(-lift, axis.normalized);
                    for (int i = 0; i < chain.Shape.Length; i++)
                    {
                        chain.Shape[i] = chain.Base + turn * (chain.Shape[i] - chain.Base);
                    }
                }
            }
        }

        /// <summary>The tail's idle sway this frame, in degrees: now and then a few seconds of swaying, a faint slow sway always.</summary>
        private static float SwayAngle(SwingChain chain, float dt)
        {
            float amplitude = chain.Group.Sway;
            chain.SwayClock += dt;
            if (amplitude <= 0f)
            {
                return 0f;
            }
            float t = chain.SwayClock;
            if (chain.SwayLength == 0f && t >= chain.SwayNextAt)
            {
                chain.SwayStart = t;
                chain.SwayLength = Range(chain.Random, 2.5f, 5f);
                chain.SwayFrequency = Range(chain.Random, 0.6f, 1f);
                chain.SwaySize = amplitude * Range(chain.Random, 0.7f, 1.2f);
            }
            float angle = 3f * Mathf.Sin(2f * Mathf.PI * 0.23f * t);
            if (chain.SwayLength > 0f)
            {
                float u = (t - chain.SwayStart) / chain.SwayLength;
                if (u >= 1f)
                {
                    chain.SwayLength = 0f;
                    chain.SwayNextAt = t + Range(chain.Random, 4f, 10f);
                }
                else
                {
                    float envelope = Mathf.Sin(Mathf.PI * u);
                    angle += chain.SwaySize * envelope * envelope * Mathf.Sin(2f * Mathf.PI * chain.SwayFrequency * (t - chain.SwayStart));
                }
            }
            return angle;
        }

        private static float Range(System.Random random, float min, float max) => min + (float)random.NextDouble() * (max - min);

        private void StepSwing(SwingChain chain, bool reset)
        {
            GroupSettings g = chain.Group;
            Vector3 tipRest = chain.Shape[chain.Shape.Length - 1];
            float length = (tipRest - chain.Base).magnitude;
            if (length < 1e-4f)
            {
                return;
            }
            if (reset || !chain.Started)
            {
                chain.Tip = tipRest;
                chain.Velocity = chain.Push = Vector3.zero;
                chain.Started = true;
            }
            chain.PreviousTip = chain.Tip;
            AnchorState a = _anchors[chain.Anchor];
            Vector3 target = tipRest;
            if (chain.SwayNow != 0f)
            {
                // Side to side: about her front-back axis, as seen in the smoothed anchor.
                Vector3 forward = Quaternion.Inverse(a.Rotation) * Vector3.forward;
                target = chain.Base + Quaternion.AngleAxis(chain.SwayNow, forward) * (tipRest - chain.Base);
            }
            Vector3 force = g.Stiffness * (target - chain.Tip) + g.Gravity * a.Down + SoftPush * chain.Push;
            chain.Velocity = chain.Velocity * Mathf.Exp(-g.Damping * StepSeconds) + force * StepSeconds;
            Vector3 restDir = (tipRest - chain.Base) / length;
            Vector3 next = KeepLength(chain.Base, chain.Tip + chain.Velocity * StepSeconds, length, restDir);
            next = Limit(chain.Base, next, restDir, length, g.Limit);
            chain.Velocity = (next - chain.Tip) / StepSeconds;
            chain.Tip = next;
            chain.Push = SwingPush(chain, tipRest, next, g.Radius);
        }

        /// <summary>The swing's turn about its base, as an angle in degrees within ±180 and an axis.</summary>
        private static void SwingTurn(Vector3 from, Vector3 to, out float angle, out Vector3 axis)
        {
            Quaternion.FromToRotation(from, to).ToAngleAxis(out angle, out axis);
            if (angle > 180f)
            {
                angle -= 360f;
            }
        }

        /// <summary>
        /// How far the swing's tip should move for its deepest link to leave her body: that link's push, scaled up by
        /// its share of the swing. Applied as a soft force on the next step.
        /// </summary>
        private Vector3 SwingPush(SwingChain chain, Vector3 tipRest, Vector3 tip, float radius)
        {
            Vector3 best = Vector3.zero;
            if (chain.Group.Capsules == null)
            {
                return best;
            }
            SwingTurn(tipRest - chain.Base, tip - chain.Base, out float angle, out Vector3 axis);
            for (int i = 0; i < chain.Shape.Length; i++)
            {
                if (chain.Along[i] <= 0.05f)
                {
                    continue;
                }
                Vector3 point = chain.Base + Quaternion.AngleAxis(angle * chain.Along[i], axis) * (chain.Shape[i] - chain.Base);
                Vector3 world = chain.Anchor.TransformPoint(point);
                foreach (string name in chain.Group.Capsules)
                {
                    if (!_capsules.TryGetValue(name, out Capsule capsule))
                    {
                        continue;
                    }
                    OutOf(capsule.WorldA, capsule.WorldB, world, capsule.Def.Radius + LinkRadius(chain, i, radius), out Vector3 push);
                    if (push.sqrMagnitude > 0f)
                    {
                        Vector3 want = chain.Anchor.InverseTransformVector(push) / chain.Along[i];
                        if (want.sqrMagnitude > best.sqrMagnitude)
                        {
                            best = want;
                        }
                    }
                }
            }
            return best;
        }

        private static float LinkRadius(SwingChain chain, int i, float fallback) =>
            chain.Group.LinkRadius != null && i < chain.Group.LinkRadius.Length ? chain.Group.LinkRadius[i] : fallback;

        private void DrawSwing(SwingChain chain, float alpha, float dt, bool reset)
        {
            Vector3 tipRest = chain.Shape[chain.Shape.Length - 1];
            Vector3 tip = Vector3.Lerp(chain.PreviousTip, chain.Tip, alpha);
            SwingTurn(tipRest - chain.Base, tip - chain.Base, out float angle, out Vector3 axis);
            float follow = reset ? 1f : 1f - Mathf.Exp(-dt / DrawnPushSeconds);
            Vector3 previous = chain.Base;
            for (int i = 0; i < chain.Links.Count; i++)
            {
                Vector3 point = chain.Base + Quaternion.AngleAxis(angle * chain.Along[i], axis) * (chain.Shape[i] - chain.Base);
                if (chain.Group.PushDrawn)
                {
                    // Each link's end out of her body, by a push that follows smoothly, then back to its length from the
                    // link before: her stepped legs move it softly, and nothing of it goes back into the swing.
                    Vector3 wanted = chain.Along[i] > 0.05f ? PushOut(chain, point, LinkRadius(chain, i, chain.Group.Radius)) : Vector3.zero;
                    chain.Correction[i] = Vector3.Lerp(chain.Correction[i], wanted, follow);
                    point = KeepLength(previous, point + chain.Correction[i], chain.Links[i].Length, (point - previous).normalized);
                    previous = point;
                }
                PointAt(chain.Links[i].Bone, chain.Links[i].LocalTail, chain.Anchor.TransformPoint(point));
            }
        }

        /// <summary>How far a point in a chain's anchor space must move to leave the chain's capsules.</summary>
        private Vector3 PushOut(SwingChain chain, Vector3 point, float radius)
        {
            Vector3 world = chain.Anchor.TransformPoint(point);
            Vector3 moved = world;
            foreach (string name in chain.Group.Capsules)
            {
                if (_capsules.TryGetValue(name, out Capsule capsule))
                {
                    moved = OutOf(capsule.WorldA, capsule.WorldB, moved, capsule.Def.Radius + radius, out _);
                }
            }
            return chain.Anchor.InverseTransformVector(moved - world);
        }

        /// <summary>Turns a bone so its end points at a world point.</summary>
        private static void PointAt(Transform bone, Vector3 localTail, Vector3 point)
        {
            Vector3 now = bone.rotation * localTail;
            Vector3 wanted = point - bone.position;
            if (now.sqrMagnitude > 1e-10f && wanted.sqrMagnitude > 1e-10f)
            {
                bone.rotation = Quaternion.FromToRotation(now, wanted) * bone.rotation;
            }
        }
    }
}
