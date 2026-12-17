using System;
using System.Collections.Generic;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Plays her hideout clips on her ZZZ skeleton, after anything else has moved it this frame. Either one clip set at
    /// a spot (clips in order, she is moved to each clip's anchor when it starts; a clip ends on its last frame and the
    /// next starts on its first), or, between sets, a loop: her walk while she moves and her idle while she stands,
    /// played wherever she is moved. A change of loop, and the start and end of a set, fade over a short time.
    /// </summary>
    internal class HideoutClipPlayer : MonoBehaviour
    {
        private const int MaxClipsPerFrame = 16;
        private const float FadeSeconds = 0.25f;

        private readonly Dictionary<HideoutAnimation.Clip, Transform[]> _bones = new Dictionary<HideoutAnimation.Clip, Transform[]>();
        private IReadOnlyDictionary<string, Transform> _skeleton;
        private List<HideoutAnimation.Clip> _set;
        private int _index;
        private float _clipStartedAt;
        private Action _done;

        private HideoutAnimation.Clip _loop;
        private float _loopFrame;
        private float _loopRate = 1f;

        // The pose faded from, as it was when the change began.
        private Pose[] _from;
        private Vector3[] _fromScale;
        private string[] _fromPaths;
        private float _fadeStartedAt = -1f;

        public bool Playing => _set != null;

        public void Init(IReadOnlyDictionary<string, Transform> skeleton)
        {
            _skeleton = skeleton;
        }

        /// <summary>
        /// Between sets: loops this clip at this rate (1 is its own pace). Calling again with the same clip only
        /// changes the rate; another clip fades in from the pose she has now. Null stops the loop: she keeps her pose.
        /// </summary>
        public void Loop(HideoutAnimation.Clip clip, float rate)
        {
            _loopRate = Mathf.Max(rate, 0f);
            if (clip == _loop)
            {
                return;
            }
            if (clip != null)
            {
                BeginFade();
            }
            _loop = clip;
            _loopFrame = 0f;
        }

        /// <summary>Plays the set from its first clip; when it ends, done is called and the loop goes on.</summary>
        public void Play(List<HideoutAnimation.Clip> set, Action done)
        {
            BeginFade();
            _set = set;
            _done = done;
            StartClip(0, Time.time);
        }

        /// <summary>From the first frame to the last; a one-frame clip is a pose held for one frame's time.</summary>
        public static float Duration(HideoutAnimation.Clip clip) =>
            Mathf.Max(clip.FrameCount - 1, 1) / Mathf.Max(clip.Fps, 1f);

        private HideoutAnimation.Clip Current => _set[_index];

        private void StartClip(int index, float at)
        {
            _index = index;
            _clipStartedAt = at;
            // A clip made to be played anywhere (being petted) starts where she stands.
            if (Current.Anchored)
            {
                transform.SetPositionAndRotation(Current.AnchorPosition, Quaternion.Euler(0f, Current.AnchorYaw, 0f));
                GetComponent<SecondaryMotion>()?.Teleported();
            }
        }

        private void LateUpdate()
        {
            Step();
            // Runs before SecondaryMotion this frame (its execution order is later), so the flag holds for this frame.
            SecondaryMotion motion = GetComponent<SecondaryMotion>();
            if (motion != null)
            {
                motion.TailStill = _set != null;
            }
        }

        private void Step()
        {
            if (_set != null)
            {
                // A long frame can pass more than one short clip.
                for (int guard = 0; guard < MaxClipsPerFrame && _set != null && Time.time - _clipStartedAt >= Duration(Current); guard++)
                {
                    if (_index + 1 < _set.Count)
                    {
                        StartClip(_index + 1, _clipStartedAt + Duration(Current));
                        continue;
                    }
                    // The root goes to where her body stands, so the loop that follows does not jump her away.
                    HideoutAnimation.Clip last = Current;
                    transform.position += transform.rotation * PelvisShift(last, last.FrameCount - 1);
                    GetComponent<SecondaryMotion>()?.Teleported();
                    Apply(last, last.FrameCount - 1, PelvisShift(last, last.FrameCount - 1));
                    BeginFade();
                    Action done = _done;
                    _set = null;
                    _done = null;
                    done?.Invoke();
                }
                if (_set != null)
                {
                    Apply(Current, Mathf.Clamp((Time.time - _clipStartedAt) * Current.Fps, 0f, Current.FrameCount - 1), Vector3.zero);
                    return;
                }
            }
            if (_loop != null && _loop.FrameCount > 0)
            {
                int span = Mathf.Max(_loop.FrameCount - 1, 1);
                _loopFrame = Mathf.Repeat(_loopFrame + Time.deltaTime * _loop.Fps * _loopRate, span);
                Apply(_loop, _loopFrame, Vector3.zero);
            }
        }

        /// <summary>Where the pelvis stands from the root on this frame, flat, in her own space.</summary>
        private static Vector3 PelvisShift(HideoutAnimation.Clip clip, int frame)
        {
            int pelvis = Array.FindIndex(clip.BonePaths, p => p.EndsWith("Pelvis", StringComparison.Ordinal));
            if (pelvis < 0 || clip.FrameCount == 0)
            {
                return Vector3.zero;
            }
            int a = Mathf.Clamp(frame, 0, clip.FrameCount - 1) * clip.BonePaths.Length * clip.Stride + pelvis * clip.Stride;
            return new Vector3(clip.Values[a], 0f, clip.Values[a + 2]);
        }

        /// <summary>Remembers the pose she has now; the next poses fade from it.</summary>
        private void BeginFade()
        {
            HideoutAnimation.Clip shown = _set != null ? Current : _loop;
            if (shown == null)
            {
                _fadeStartedAt = -1f;
                return;
            }
            Transform[] bones = Bones(shown);
            Transform root = transform;
            if (_from == null || _from.Length != bones.Length)
            {
                _from = new Pose[bones.Length];
                _fromScale = new Vector3[bones.Length];
            }
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] != null)
                {
                    // In her own space, so the fade holds wherever she is moved.
                    _from[i] = new Pose(root.InverseTransformPoint(bones[i].position), Quaternion.Inverse(root.rotation) * bones[i].rotation);
                    _fromScale[i] = bones[i].localScale;
                }
            }
            _fromPaths = shown.BonePaths;
            _fadeStartedAt = Time.time;
        }

        private Transform[] Bones(HideoutAnimation.Clip clip)
        {
            if (_bones.TryGetValue(clip, out Transform[] bones))
            {
                return bones;
            }
            bones = new Transform[clip.BonePaths.Length];
            int missing = 0;
            for (int i = 0; i < bones.Length; i++)
            {
                if (_skeleton == null || !_skeleton.TryGetValue(clip.BonePaths[i], out bones[i]))
                {
                    missing++;
                }
            }
            if (missing > 0)
            {
                Plugin.Log.LogWarning($"Hideout: clip '{clip.Name}' has {missing} bones not on her skeleton");
            }
            _bones[clip] = bones;
            return bones;
        }

        private void Apply(HideoutAnimation.Clip clip, float frame, Vector3 shift)
        {
            if (clip.FrameCount == 0)
            {
                return;
            }
            Transform[] bones = Bones(clip);
            int from = Mathf.FloorToInt(frame);
            int to = Mathf.Min(from + 1, clip.FrameCount - 1);
            float blend = frame - from;
            Transform root = transform;
            float[] values = clip.Values;
            int s = clip.Stride;
            int stride = bones.Length * s;
            float fade = _fadeStartedAt < 0f ? 1f : Mathf.Clamp01((Time.time - _fadeStartedAt) / FadeSeconds);
            if (fade >= 1f)
            {
                _fadeStartedAt = -1f;
            }
            // Clips of one export list the same bones in the same order; a fade needs that.
            bool fading = fade < 1f && _fromPaths != null
                && (_fromPaths == clip.BonePaths || System.Linq.Enumerable.SequenceEqual(_fromPaths, clip.BonePaths));
            for (int i = 0; i < bones.Length; i++)
            {
                Transform bone = bones[i];
                if (bone == null)
                {
                    continue;
                }
                int a = from * stride + i * s, b = to * stride + i * s;
                Vector3 position = Vector3.Lerp(new Vector3(values[a], values[a + 1], values[a + 2]), new Vector3(values[b], values[b + 1], values[b + 2]), blend) - shift;
                Quaternion rotation = Quaternion.Slerp(new Quaternion(values[a + 3], values[a + 4], values[a + 5], values[a + 6]),
                    new Quaternion(values[b + 3], values[b + 4], values[b + 5], values[b + 6]), blend);
                Vector3 scale = Vector3.one;
                if (s >= 10)
                {
                    scale = Vector3.Lerp(new Vector3(values[a + 7], values[a + 8], values[a + 9]), new Vector3(values[b + 7], values[b + 8], values[b + 9]), blend);
                    // The file holds her own-space scale; the transform wants it under its parent.
                    Vector3 parent = bone.parent != null ? bone.parent.lossyScale : Vector3.one;
                    scale = new Vector3(scale.x / NonZero(parent.x), scale.y / NonZero(parent.y), scale.z / NonZero(parent.z));
                }
                if (fading)
                {
                    position = Vector3.Lerp(_from[i].position, position, fade);
                    rotation = Quaternion.Slerp(_from[i].rotation, rotation, fade);
                    scale = Vector3.Lerp(_fromScale[i], scale, fade);
                }
                bone.SetPositionAndRotation(root.TransformPoint(position), root.rotation * rotation);
                if (s >= 10 || fading)
                {
                    bone.localScale = scale;
                }
            }
        }

        private static float NonZero(float v) => Mathf.Abs(v) < 1e-6f ? 1e-6f : v;
    }
}
