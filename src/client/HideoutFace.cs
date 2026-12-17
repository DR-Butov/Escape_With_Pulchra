using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Her face in the hideout, on her ZZZ face's blend shapes (Fac_Eye_*, Fac_Mth_*, Fac_Ebr_*). An expression is a mix
    /// of shapes, faded in, held and faded out, with a voice situation said with it. While she speaks her mouth opens
    /// with the loudness of the clip. Blinks come from <see cref="EyeBlink"/> and are mixed in here: an expression that
    /// shuts her eyes hides them, one that opens them wide gives way to them.
    /// What sets an expression off: the greeting; the player looking at her face from close by for a moment; the
    /// player running up to her. The expressions and those triggers are read from hideout_face.json beside her model,
    /// when it is there, so they can be tuned without a rebuild; it is read again on each hideout visit.
    /// </summary>
    internal class HideoutFace : MonoBehaviour
    {
        public const string FileName = "hideout_face.json";
        private const float FadeIn = 0.2f;
        private const float FadeOut = 0.4f;
        private const float MouthSmoothing = 0.05f;
        private const string EyeCloseMark = "_Close";

        internal class Expression
        {
            public Dictionary<string, float> Shapes = new Dictionary<string, float>();
            public string Voice;
            public float Seconds = 2.5f;
            /// <summary>Whether her mouth moves with the voice: not for a purr.</summary>
            public bool Talks = true;
        }

        internal class Settings
        {
            public Dictionary<string, Expression> Expressions = new Dictionary<string, Expression>();
            public string GreetingVoice = "hideout_greeting";
            public string GreetingExpression = "smile";
            public string TalkShape = "Fac_Mth_AaTalk";
            public float TalkGain = 1.5f;
            public float TalkMax = 0.7f;
            public string[] LookExpressions = { "smile", "laugh", "excited", "doubt", "embarrassed" };
            public float LookSeconds = 1.5f;
            public float LookAngle = 10f;
            public float LookDistance = 4f;
            public float LookCooldown = 25f;
            public string SurpriseExpression = "surprised";
            public float SurpriseDistance = 1.3f;
            public float SurpriseSpeed = 2.5f;
            public float SurpriseCooldown = 40f;
        }

        private static Settings Defaults() => new Settings
        {
            Expressions = new Dictionary<string, Expression>
            {
                ["smile"] = new Expression
                {
                    Voice = "hideout_smile", Seconds = 2.5f,
                    Shapes = { ["Fac_Mth_L_Up"] = 0.8f, ["Fac_Mth_R_Up"] = 0.8f, ["Fac_Ebr_L_Relax"] = 0.6f, ["Fac_Ebr_R_Relax"] = 0.6f,
                               ["Fac_Eye_L_HalfClose"] = 0.25f, ["Fac_Eye_R_HalfClose"] = 0.25f }
                },
                ["laugh"] = new Expression
                {
                    Voice = "hideout_laugh", Seconds = 2f,
                    Shapes = { ["Fac_Eye_L_Close"] = 0.8f, ["Fac_Eye_R_Close"] = 0.8f, ["Fac_Mth_L_Up"] = 1f, ["Fac_Mth_R_Up"] = 1f,
                               ["Fac_Mth_Aa2"] = 0.5f, ["Fac_Ebr_L_Relax"] = 0.8f, ["Fac_Ebr_R_Relax"] = 0.8f }
                },
                ["surprised"] = new Expression
                {
                    Voice = "hideout_surprised", Seconds = 1.8f,
                    Shapes = { ["Fac_Eye_L_Open"] = 1f, ["Fac_Eye_R_Open"] = 1f, ["Fac_Mth_Oo"] = 0.7f }
                },
                ["excited"] = new Expression
                {
                    Voice = "hideout_excited", Seconds = 2.5f,
                    Shapes = { ["Fac_Eye_L_Open"] = 0.5f, ["Fac_Eye_R_Open"] = 0.5f, ["Fac_Mth_L_Up"] = 1f, ["Fac_Mth_R_Up"] = 1f,
                               ["Fac_Mth_Aa2"] = 0.4f, ["Fac_Ebr_L_Relax"] = 0.5f, ["Fac_Ebr_R_Relax"] = 0.5f }
                },
                // One brow up, the mouth pulled aside.
                ["doubt"] = new Expression
                {
                    Voice = "hideout_doubt", Seconds = 1.8f,
                    Shapes = { ["Fac_Ebr_L_Angry"] = 0.5f, ["Fac_Ebr_R_Sad"] = 0.5f, ["Fac_Eye_L_HalfClose"] = 0.35f,
                               ["Fac_Mth_L_Down"] = 0.4f, ["Fac_Mth_R_In"] = 0.3f }
                },
                // Brows up and in, eyes lowered, a small smile.
                ["embarrassed"] = new Expression
                {
                    Voice = "hideout_embarrassed", Seconds = 2.2f,
                    Shapes = { ["Fac_Ebr_L_Sad"] = 0.7f, ["Fac_Ebr_R_Sad"] = 0.7f, ["Fac_Eye_L_HalfClose"] = 0.45f,
                               ["Fac_Eye_R_HalfClose"] = 0.45f, ["Fac_Mth_L_Up"] = 0.3f, ["Fac_Mth_R_Up"] = 0.3f }
                },
                // Being petted (HideoutPet): eyes shut, a content smile, her purr with the mouth closed.
                ["pet"] = new Expression
                {
                    Voice = "hideout_purr", Seconds = 3.6f, Talks = false,
                    Shapes = { ["Fac_Eye_L_Close"] = 1f, ["Fac_Eye_R_Close"] = 1f, ["Fac_Mth_L_Up"] = 0.7f, ["Fac_Mth_R_Up"] = 0.7f,
                               ["Fac_Ebr_L_Relax"] = 0.8f, ["Fac_Ebr_R_Relax"] = 0.8f }
                },
            }
        };

        private SkinnedMeshRenderer _renderer;
        private EyeBlink _blink;
        private Transform _head;
        private Settings _settings;
        private IReadOnlyDictionary<string, int> _shapes;
        // Every shape this face writes, so a shape an expression leaves is set back to 0.
        private readonly HashSet<int> _written = new HashSet<int>();
        private readonly Dictionary<int, float> _weights = new Dictionary<int, float>();

        private Expression _expression;
        private string _expressionName;
        private float _expressionAt = -1f;
        private CompanionVoice.Speech _speech;
        private bool _speechTalks;
        private float _mouth;

        private float _lookingFor;
        private float _nextLookAt;
        private float _nextSurpriseAt;
        private Vector3 _lastPlayer;
        private bool _havePlayer;

        /// <summary>Her face, on her hideout model. Null when the model has no face shapes.</summary>
        public static HideoutFace Attach(GameObject her, Transform head)
        {
            var renderer = her.GetComponentInChildren<SkinnedMeshRenderer>();
            if (renderer == null || HideoutModel.Shapes.Count == 0 || head == null)
            {
                Plugin.Log.LogWarning("Hideout face: no face shapes or no head bone; no expressions");
                return null;
            }
            var face = renderer.gameObject.AddComponent<HideoutFace>();
            face._renderer = renderer;
            face._head = head;
            face._shapes = HideoutModel.Shapes;
            face._blink = renderer.GetComponent<EyeBlink>();
            if (face._blink != null)
            {
                face._blink.ExternalWrite = true;
            }
            face._settings = Load(Plugin.ModelFolder);
            List<string> unknown = face._settings.Expressions.Values.SelectMany(e => e.Shapes.Keys)
                .Concat(new[] { face._settings.TalkShape }).Where(n => !face._shapes.ContainsKey(n)).Distinct().ToList();
            Plugin.Log.LogInfo($"Hideout face: {face._settings.Expressions.Count} expressions ({string.Join(", ", face._settings.Expressions.Keys)})"
                + (unknown.Count > 0 ? $"; shapes not on her face, ignored: {string.Join(", ", unknown)}" : ""));
            return face;
        }

        private static Settings Load(string folder)
        {
            string path = Path.Combine(folder, FileName);
            if (!File.Exists(path))
            {
                Plugin.Log.LogInfo($"Hideout face: no {path}, built-in expressions");
                return Defaults();
            }
            try
            {
                Settings settings = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path), new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
                if (settings?.Expressions == null || settings.Expressions.Count == 0)
                {
                    Plugin.Log.LogWarning($"Hideout face: {path} has no expressions, built-in ones used");
                    return Defaults();
                }
                // An empty entry written by hand must not break her face.
                if (string.IsNullOrEmpty(settings.TalkShape))
                {
                    settings.TalkShape = Defaults().TalkShape;
                }
                foreach (string name in settings.Expressions.Where(p => p.Value == null || p.Value.Shapes == null).Select(p => p.Key).ToList())
                {
                    Plugin.Log.LogWarning($"Hideout face: {FileName}: expression {name} has no shapes, left out");
                    settings.Expressions.Remove(name);
                }
                foreach (Expression expression in settings.Expressions.Values)
                {
                    foreach (string key in expression.Shapes.Keys.Where(k => k == null).ToList())
                    {
                        expression.Shapes.Remove(key);
                    }
                }
                return settings;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Hideout face: could not read {path}, built-in expressions used: {ex.Message}");
                return Defaults();
            }
        }

        /// <summary>The greeting: her greeting line with its expression.</summary>
        public void Greet() => React(_settings.GreetingExpression, _settings.GreetingVoice);

        /// <summary>
        /// Shows an expression and says its line (or the line given), unless she is still speaking; with always, the
        /// expression shows anyway and only the line waits (being petted).
        /// </summary>
        public void React(string expression, string voice = null, bool always = false)
        {
            bool speaking = _speech != null && _speech.Playing;
            if (speaking && !always)
            {
                return;
            }
            if (expression != null && _settings.Expressions.TryGetValue(expression, out Expression found))
            {
                _expression = found;
                _expressionName = expression;
                _expressionAt = Time.time;
            }
            string line = voice ?? _expression?.Voice;
            if (!string.IsNullOrEmpty(line) && !speaking)
            {
                _speech = CompanionVoice.PlayAt(line, _head.position);
                _speechTalks = voice != null || _expression == null || _expression.Talks;
            }
            Plugin.Log.LogInfo($"Hideout face: {expression ?? "no expression"}, line {line ?? "none"}");
        }

        /// <summary>Watches the player: a look at her face from close by, or running up to her.</summary>
        public void Watch(Vector3 player, Camera camera)
        {
            float now = Time.time;
            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            Vector3 step = player - _lastPlayer;
            step.y = 0f;
            float speed = _havePlayer ? step.magnitude / dt : 0f;
            _lastPlayer = player;
            _havePlayer = true;
            Vector3 flat = _head.position - player;
            flat.y = 0f;
            if (now >= _nextSurpriseAt && flat.magnitude < _settings.SurpriseDistance && speed > _settings.SurpriseSpeed)
            {
                _nextSurpriseAt = now + _settings.SurpriseCooldown;
                _nextLookAt = Mathf.Max(_nextLookAt, now + _settings.LookSeconds);
                React(_settings.SurpriseExpression);
                return;
            }
            if (camera == null)
            {
                return;
            }
            Vector3 toFace = _head.position - camera.transform.position;
            bool looking = toFace.magnitude < _settings.LookDistance && Vector3.Angle(camera.transform.forward, toFace) < _settings.LookAngle;
            _lookingFor = looking ? _lookingFor + Time.deltaTime : 0f;
            if (_lookingFor >= _settings.LookSeconds && now >= _nextLookAt && _settings.LookExpressions?.Length > 0)
            {
                _nextLookAt = now + _settings.LookCooldown;
                _lookingFor = 0f;
                React(_settings.LookExpressions[UnityEngine.Random.Range(0, _settings.LookExpressions.Length)]);
            }
        }

        private void LateUpdate()
        {
            if (_renderer == null)
            {
                return;
            }
            _weights.Clear();
            float strength = ExpressionStrength();
            if (_expression != null && strength > 0f)
            {
                foreach (KeyValuePair<string, float> shape in _expression.Shapes)
                {
                    if (_shapes.TryGetValue(shape.Key, out int index))
                    {
                        _weights[index] = Mathf.Clamp01(shape.Value) * strength;
                    }
                }
            }
            else if (strength <= 0f)
            {
                _expression = null;
            }

            // Blinks: eye-close shapes take the larger of the blink and the expression; other eye shapes give way.
            float blink = _blink != null ? _blink.Weight : 0f;
            foreach (KeyValuePair<string, int> shape in _shapes)
            {
                if (!shape.Key.StartsWith("Fac_Eye_", StringComparison.Ordinal))
                {
                    continue;
                }
                _weights.TryGetValue(shape.Value, out float weight);
                if (shape.Key.EndsWith(EyeCloseMark, StringComparison.Ordinal))
                {
                    weight = Mathf.Max(weight, blink);
                }
                else
                {
                    weight *= 1f - blink;
                }
                if (weight > 0f || _weights.ContainsKey(shape.Value))
                {
                    _weights[shape.Value] = weight;
                }
            }

            // Her mouth follows her voice, on top of the expression.
            float level = _speech != null && _speechTalks ? _speech.Level : 0f;
            float target = Mathf.Min(_settings.TalkMax, level * _settings.TalkGain);
            _mouth = Mathf.Lerp(_mouth, target, 1f - Mathf.Exp(-Time.deltaTime / MouthSmoothing));
            if (_shapes.TryGetValue(_settings.TalkShape, out int mouth) && (_mouth > 0.001f || _weights.ContainsKey(mouth)))
            {
                _weights.TryGetValue(mouth, out float weight);
                _weights[mouth] = Mathf.Clamp01(weight + _mouth);
            }
            if (_speech != null)
            {
                if (_speech.Playing && _speech.Source != null)
                {
                    // The line stays on her while she walks.
                    _speech.Source.Position = _head.position;
                }
                else if (!_speech.Playing)
                {
                    _speech = null;
                }
            }

            foreach (int index in _written)
            {
                if (!_weights.ContainsKey(index))
                {
                    _renderer.SetBlendShapeWeight(index, 0f);
                }
            }
            _written.Clear();
            foreach (KeyValuePair<int, float> weight in _weights)
            {
                _renderer.SetBlendShapeWeight(weight.Key, weight.Value * 100f);
                if (weight.Value > 0f)
                {
                    _written.Add(weight.Key);
                }
            }
        }

        /// <summary>0 to 1: faded in, held for its time (or as long as its line lasts), faded out.</summary>
        private float ExpressionStrength()
        {
            if (_expression == null || _expressionAt < 0f)
            {
                return 0f;
            }
            float t = Time.time - _expressionAt;
            float hold = Mathf.Max(_expression.Seconds, _speech != null && _speech.Playing ? _speech.StartedAt + _speech.Seconds - _expressionAt : 0f);
            if (t < FadeIn)
            {
                return t / FadeIn;
            }
            if (t < hold)
            {
                return 1f;
            }
            return Mathf.Clamp01(1f - (t - hold) / FadeOut);
        }
    }
}
