using System;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Blinks her eyes with the raid model's "Blink" blend shape (a shape key made by hand in Blender, exported by
    /// export_pulchra.py), or in the hideout with her ZZZ face's eye-close shapes: every 2 to 6 s,
    /// sometimes twice in a row, closing quickly and opening a little slower. Eyes stay shut while Closed says so
    /// (she is dead). Does nothing when the model file has no such shape.
    /// </summary>
    internal class EyeBlink : MonoBehaviour
    {
        public const string ShapeName = "Blink";
        internal static int ShapeIndex = -1;

        private const float CloseSeconds = 0.06f;
        private const float HoldSeconds = 0.04f;
        private const float OpenSeconds = 0.1f;
        private const float MinGap = 2f;
        private const float MaxGap = 6f;
        private const float DoubleChance = 0.15f;
        private const float DoubleGap = 0.25f;

        private SkinnedMeshRenderer _renderer;
        private Func<bool> _closed;
        private int[] _shapes;
        private float _nextAt;
        private float _startedAt = -1f;

        /// <summary>How shut her eyes are now from blinking, 0 to 1.</summary>
        public float Weight { get; private set; }

        /// <summary>Set by whoever writes the eye shapes itself (her hideout face, which mixes blinks with expressions).</summary>
        public bool ExternalWrite;

        /// <summary>The raid model: its "Blink" shape.</summary>
        public static void Attach(SkinnedMeshRenderer renderer, Func<bool> closed) =>
            Attach(renderer, closed, ShapeIndex >= 0 ? new[] { ShapeIndex } : new int[0]);

        /// <summary>Blinks with these blend shapes together (the hideout model closes each eye with its own).</summary>
        public static void Attach(SkinnedMeshRenderer renderer, Func<bool> closed, int[] shapes)
        {
            if (renderer == null || shapes == null || shapes.Length == 0)
            {
                return;
            }
            var blink = renderer.gameObject.GetComponent<EyeBlink>() ?? renderer.gameObject.AddComponent<EyeBlink>();
            blink._renderer = renderer;
            blink._closed = closed;
            blink._shapes = shapes;
            blink._nextAt = Time.time + UnityEngine.Random.Range(MinGap, MaxGap);
        }

        private void LateUpdate()
        {
            if (_renderer == null)
            {
                Destroy(this);
                return;
            }
            float now = Time.time;
            float weight = 0f;
            if (_closed != null && _closed())
            {
                weight = 1f;
            }
            else if (_startedAt >= 0f)
            {
                float t = now - _startedAt;
                if (t < CloseSeconds)
                {
                    weight = t / CloseSeconds;
                }
                else if (t < CloseSeconds + HoldSeconds)
                {
                    weight = 1f;
                }
                else if (t < CloseSeconds + HoldSeconds + OpenSeconds)
                {
                    weight = 1f - (t - CloseSeconds - HoldSeconds) / OpenSeconds;
                }
                else
                {
                    _startedAt = -1f;
                }
            }
            else if (now >= _nextAt)
            {
                _startedAt = now;
                bool twice = UnityEngine.Random.value < DoubleChance;
                _nextAt = now + CloseSeconds + HoldSeconds + OpenSeconds + (twice ? DoubleGap : UnityEngine.Random.Range(MinGap, MaxGap));
            }
            Weight = weight;
            if (ExternalWrite)
            {
                return;
            }
            foreach (int shape in _shapes)
            {
                _renderer.SetBlendShapeWeight(shape, weight * 100f);
            }
        }
    }
}
