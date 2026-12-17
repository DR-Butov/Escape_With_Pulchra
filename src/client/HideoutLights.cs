using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace PulchraCompanion
{
    /// <summary>
    /// The lights her toon shader uses, chosen here rather than by Unity: Unity's choice of the lights that reach a
    /// forward object changes as she walks, and her whole body jumped in brightness each time. Every frame the point
    /// and spot lights that reach her are scored by how much light they bring to her chest; the strongest are faded
    /// in and the others out over FadeSeconds, so no light comes or goes at once. Written into her renderer's
    /// property block for the Pulchra/Toon shader (_PL* arrays), with the hideout's ambient.
    /// </summary>
    internal class HideoutLights : MonoBehaviour
    {
        private const int MaxLights = 16;      // the shader's PL_MAX
        private const int Chosen = 12;         // fading in; the slots left over let faded-out ones finish
        private const float FadeSeconds = 0.6f;
        private const float RescanSeconds = 5f;
        private const float ChestHeight = 1.2f;
        private const float MinScore = 1e-4f;

        private static readonly int PosId = Shader.PropertyToID("_PLPos");
        private static readonly int ColorId = Shader.PropertyToID("_PLColor");
        private static readonly int SpotId = Shader.PropertyToID("_PLSpot");
        private static readonly int SpotInnerId = Shader.PropertyToID("_PLSpotInner");
        private static readonly int CountId = Shader.PropertyToID("_PLCount");
        private static readonly int AmbientId = Shader.PropertyToID("_PLAmbient");

        // One list for her and her things, scanned once for all of them.
        private static readonly List<Light> _lights = new List<Light>();
        private static float _nextScanAt;

        private Renderer _renderer;
        private MaterialPropertyBlock _block;
        private float _height;
        private readonly Dictionary<Light, float> _fade = new Dictionary<Light, float>();
        private readonly Vector4[] _pos = new Vector4[MaxLights];
        private readonly Vector4[] _color = new Vector4[MaxLights];
        private readonly Vector4[] _spot = new Vector4[MaxLights];
        private readonly Vector4[] _spotInner = new Vector4[MaxLights];
        private bool _logged;

        /// <summary>height: where above the object's origin its lights are judged; her chest by default.</summary>
        public static void Attach(GameObject owner, Renderer renderer, float height = ChestHeight)
        {
            var lights = owner.AddComponent<HideoutLights>();
            lights._renderer = renderer;
            lights._block = new MaterialPropertyBlock();
            lights._height = height;
            // A new visit: the last one's lights are gone.
            _nextScanAt = 0f;
        }

        private static void Scan()
        {
            _lights.Clear();
            _lights.AddRange(FindObjectsOfType<Light>().Where(l => l.type == LightType.Point || l.type == LightType.Spot));
            _nextScanAt = Time.time + RescanSeconds;
        }

        private static Color LinearColour(Light light)
        {
            float intensity = light.intensity;
            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
            {
                return light.color.linear * (GraphicsSettings.lightsUseLinearIntensity ? intensity : Mathf.GammaToLinearSpace(intensity));
            }
            return light.color * intensity;
        }

        /// <summary>How much light it brings to a point, by the shader's own falloff and spot cone.</summary>
        private static float Score(Light light, Vector3 point)
        {
            Vector3 to = light.transform.position - point;
            float range = Mathf.Max(light.range, 0.01f);
            float x = to.sqrMagnitude / (range * range);
            if (x >= 1f)
            {
                return 0f;
            }
            float edge = 1f - x * x;
            float strength = edge * edge / (1f + 25f * x);
            if (light.type == LightType.Spot)
            {
                float cosine = Vector3.Dot(-to.normalized, light.transform.forward);
                float outer = Mathf.Cos(light.spotAngle * 0.5f * Mathf.Deg2Rad);
                float inner = Mathf.Cos(Mathf.Min(light.innerSpotAngle, light.spotAngle) * 0.5f * Mathf.Deg2Rad);
                // A little outside the cone still counts: her body is wider than the point.
                strength *= Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(outer - 0.2f, inner, cosine));
            }
            Color c = LinearColour(light);
            return strength * Mathf.Max(c.r, c.g, c.b);
        }

        private void LateUpdate()
        {
            if (_renderer == null)
            {
                return;
            }
            if (Time.time >= _nextScanAt)
            {
                Scan();
            }
            Vector3 chest = transform.position + Vector3.up * _height;
            var wanted = new HashSet<Light>(_lights
                .Where(l => l != null && l.isActiveAndEnabled)
                .Select(l => (light: l, score: Score(l, chest)))
                .Where(p => p.score > MinScore)
                .OrderByDescending(p => p.score)
                .Take(Chosen)
                .Select(p => p.light));
            float step = Time.deltaTime / FadeSeconds;
            foreach (Light light in wanted)
            {
                _fade.TryGetValue(light, out float f);
                _fade[light] = Mathf.Min(1f, f + step);
            }
            foreach (Light light in _fade.Keys.ToList())
            {
                if (light == null)
                {
                    _fade.Remove(light);
                }
                else if (!wanted.Contains(light))
                {
                    float f = _fade[light] - step;
                    if (f <= 0f)
                    {
                        _fade.Remove(light);
                    }
                    else
                    {
                        _fade[light] = f;
                    }
                }
            }

            int count = 0;
            foreach (KeyValuePair<Light, float> pair in _fade.OrderByDescending(p => p.Value))
            {
                if (count >= MaxLights)
                {
                    break;
                }
                Light light = pair.Key;
                // A light switched off fades by its own colour: it is 0 at once, as it should be.
                Color colour = light.isActiveAndEnabled ? LinearColour(light) * pair.Value : Color.black;
                float range = Mathf.Max(light.range, 0.01f);
                _pos[count] = new Vector4(light.transform.position.x, light.transform.position.y, light.transform.position.z, 1f / (range * range));
                _color[count] = new Vector4(colour.r, colour.g, colour.b, 1f);
                if (light.type == LightType.Spot)
                {
                    Vector3 forward = light.transform.forward;
                    _spot[count] = new Vector4(forward.x, forward.y, forward.z, Mathf.Cos(light.spotAngle * 0.5f * Mathf.Deg2Rad));
                    _spotInner[count] = new Vector4(Mathf.Cos(Mathf.Min(light.innerSpotAngle, light.spotAngle) * 0.5f * Mathf.Deg2Rad), 0f, 0f, 0f);
                }
                else
                {
                    _spot[count] = new Vector4(0f, 0f, 0f, -2f);
                    _spotInner[count] = Vector4.zero;
                }
                count++;
            }
            Color ambient = RenderSettings.ambientLight * RenderSettings.ambientIntensity;
            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
            {
                ambient = ambient.linear;
            }
            _renderer.GetPropertyBlock(_block);
            _block.SetVectorArray(PosId, _pos);
            _block.SetVectorArray(ColorId, _color);
            _block.SetVectorArray(SpotId, _spot);
            _block.SetVectorArray(SpotInnerId, _spotInner);
            _block.SetFloat(CountId, count);
            _block.SetVector(AmbientId, ambient);
            _renderer.SetPropertyBlock(_block);
            if (!_logged)
            {
                _logged = true;
                Plugin.Log.LogInfo($"Hideout lights: {_lights.Count} point and spot lights in the hideout, {wanted.Count} reach her where she stands, ambient {ambient}, colour space {QualitySettings.activeColorSpace}");
            }
        }
    }
}
