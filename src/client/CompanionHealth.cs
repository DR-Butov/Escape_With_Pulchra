using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using EFT.HealthSystem;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;

namespace PulchraCompanion
{
    /// <summary>
    /// Her health between raids, kept by the server mod (HealthRouter): what she ends a raid with, the regeneration
    /// since, and the Therapist's and the player's medicine. She starts a raid with it. After her death every part is
    /// left at 1 hit point; a part destroyed in a raid she survived stays destroyed until a surgical kit or the
    /// Therapist, and she starts a raid with it at 1 hit point.
    /// </summary>
    internal static class CompanionHealth
    {
        public const float HealthPointPrice = 30f; // roubles, the game's globals Health.HealPrice.HealthPointPrice
        public const float DeathHealth = 1f;
        private const string GetRoute = "/pulchra/health/get";
        private const string SetRoute = "/pulchra/health/set";
        private const string HealRoute = "/pulchra/health/heal";
        private const string MedicineRoute = "/pulchra/health/usemed";

        public class Part
        {
            public float Current;
            public float Max;
        }

        public static readonly EBodyPart[] Parts =
        {
            EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm, EBodyPart.LeftLeg, EBodyPart.RightLeg
        };

        /// <summary>Her state now from the server, regeneration included. Null when the server mod does not answer.</summary>
        public static async Task<Dictionary<EBodyPart, Part>> Fetch()
        {
            var maxima = new JObject();
            foreach (KeyValuePair<EBodyPart, float> pair in CompanionDirector.BodyPartHealth)
            {
                maxima[pair.Key.ToString()] = new JObject { ["current"] = pair.Value, ["max"] = pair.Value };
            }
            return Parse(await Post(GetRoute, new JObject { ["parts"] = maxima }));
        }

        /// <summary>At the end of a raid she lived through: her hit points as they are.</summary>
        public static void SaveFrom(Player her)
        {
            try
            {
                var parts = new JObject();
                foreach (EBodyPart part in Parts)
                {
                    ValueStruct health = her.HealthController.GetBodyPartHealth(part);
                    parts[part.ToString()] = new JObject { ["current"] = Math.Max(0f, health.Current), ["max"] = health.Maximum };
                }
                RequestHandler.PostJson(SetRoute, new JObject { ["parts"] = parts }.ToString());
                Plugin.Log.LogInfo("Health: hers kept for the next raid");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Health: could not keep hers: {ex.Message}");
            }
        }

        /// <summary>She died: badly wounded, every part at 1 hit point.</summary>
        public static void SaveDead()
        {
            var parts = new JObject();
            foreach (KeyValuePair<EBodyPart, float> pair in CompanionDirector.BodyPartHealth)
            {
                parts[pair.Key.ToString()] = new JObject { ["current"] = DeathHealth, ["max"] = pair.Value };
            }
            string body = new JObject { ["parts"] = parts }.ToString();
            Task.Run(() =>
            {
                try
                {
                    RequestHandler.PostJson(SetRoute, body);
                    Plugin.Log.LogInfo("Health: she died, badly wounded until treated");
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"Health: could not keep hers after her death: {ex.Message}");
                }
            });
        }

        /// <summary>After the Therapist has been paid: the parts are healed fully.</summary>
        public static async Task<Dictionary<EBodyPart, Part>> Heal(IEnumerable<EBodyPart> parts) =>
            Parse(await Post(HealRoute, new JObject { ["heal"] = new JArray(parts.Select(p => p.ToString())) }));

        public class MedicineResult
        {
            public bool Ok;
            public string Message;
            public float Left;
            public bool Removed;
            public Dictionary<EBodyPart, Part> State;
        }

        /// <summary>A medkit or surgical kit from the player's stash used on her part, by the server.</summary>
        public static async Task<MedicineResult> UseMedicine(string itemId, EBodyPart part)
        {
            JObject answer = await Post(MedicineRoute, new JObject { ["item"] = itemId, ["part"] = part.ToString() });
            if (answer == null)
            {
                return new MedicineResult { Message = "no answer" };
            }
            return new MedicineResult
            {
                Ok = answer.Value<bool?>("ok") == true,
                Message = answer.Value<string>("message") ?? "",
                Left = answer.Value<float?>("left") ?? 0f,
                Removed = answer.Value<bool?>("removed") == true,
                State = Parse(answer["state"] as JObject)
            };
        }

        private static async Task<JObject> Post(string route, JObject body)
        {
            string text = body.ToString();
            try
            {
                string answer = await Task.Run(() => RequestHandler.PostJson(route, text));
                return string.IsNullOrEmpty(answer) ? null : JObject.Parse(answer);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Health: {route} failed: {ex.Message}");
                return null;
            }
        }

        private static Dictionary<EBodyPart, Part> Parse(JObject state)
        {
            if (!(state?["parts"] is JObject parts))
            {
                return null;
            }
            var result = new Dictionary<EBodyPart, Part>();
            foreach (JProperty property in parts.Properties())
            {
                if (Enum.TryParse(property.Name, out EBodyPart part) && property.Value is JObject value)
                {
                    result[part] = new Part { Current = value.Value<float?>("current") ?? 0f, Max = value.Value<float?>("max") ?? 0f };
                }
            }
            return result;
        }
    }
}
