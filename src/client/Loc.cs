using System;
using System.Collections.Generic;
using System.IO;
using EFT;
using Newtonsoft.Json;

namespace PulchraCompanion
{
    /// <summary>
    /// The mod's two languages, Russian and English. Interface text is in ui.ru.json and ui.eng.json beside the plugin,
    /// her phrases in lines.ru.json and lines.eng.json; all are read at start and can be edited without a rebuild.
    /// The language follows the game's (Russian for "ru", English for anything else).
    /// </summary>
    internal static class Loc
    {
        private static readonly Dictionary<string, Dictionary<string, string>> Ui = new Dictionary<string, Dictionary<string, string>>();

        public static void Init(string folder)
        {
            foreach (string code in new[] { "ru", "eng" })
            {
                string path = Path.Combine(folder, $"ui.{code}.json");
                try
                {
                    Ui[code] = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(path));
                    Plugin.Log.LogInfo($"Loaded {Ui[code].Count} interface strings from {path}");
                }
                catch (Exception ex)
                {
                    Ui[code] = new Dictionary<string, string>();
                    Plugin.Log.LogError($"Could not read {path}: {ex.Message}");
                }
            }
        }

        /// <summary>"ru" or "eng", the suffix of the language's files.</summary>
        public static string Code
        {
            get
            {
                string culture = null;
                try
                {
                    culture = LocalizationManager.Instance?.Culture;
                }
                catch (Exception)
                {
                    // Too early in loading: fall back below.
                }
                return culture != null && culture.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "eng";
            }
        }

        public static bool Russian => Code == "ru";

        /// <summary>An interface string with {name} placeholders filled; the other language's, or the key, when missing.</summary>
        public static string T(string key, params (string Name, object Value)[] values)
        {
            string code = Code;
            if (!Ui.TryGetValue(code, out Dictionary<string, string> strings) || !strings.TryGetValue(key, out string text))
            {
                string other = code == "ru" ? "eng" : "ru";
                if (!Ui.TryGetValue(other, out strings) || !strings.TryGetValue(key, out text))
                {
                    return key;
                }
            }
            foreach ((string name, object value) in values)
            {
                text = text.Replace("{" + name + "}", value?.ToString() ?? "");
            }
            return text;
        }

        /// <summary>A count with its noun: Russian picks one of three forms (patron, patrona, patronov), English one of two.</summary>
        public static string Count(int count, string key)
        {
            string forms = T(key);
            string[] parts = forms.Split('|');
            string word;
            if (Russian && parts.Length >= 3)
            {
                int tens = count % 100, ones = count % 10;
                word = tens >= 11 && tens <= 14 ? parts[2] : ones == 1 ? parts[0] : ones >= 2 && ones <= 4 ? parts[1] : parts[2];
            }
            else
            {
                word = count == 1 || parts.Length < 2 ? parts[0] : parts[parts.Length - 1];
            }
            return count + " " + word;
        }

        /// <summary>"a, b and c" in the current language.</summary>
        public static string List(IList<string> parts)
        {
            if (parts.Count == 0)
            {
                return "";
            }
            if (parts.Count == 1)
            {
                return parts[0];
            }
            return string.Join(", ", System.Linq.Enumerable.Take(parts, parts.Count - 1)) + T("list_and") + parts[parts.Count - 1];
        }

        public static string Name => T("her_name");

        public static string BodyPart(EBodyPart part)
        {
            switch (part)
            {
                case EBodyPart.Head: return T("part_head");
                case EBodyPart.Chest: return T("part_chest");
                case EBodyPart.Stomach: return T("part_stomach");
                case EBodyPart.LeftArm: return T("part_left_arm");
                case EBodyPart.RightArm: return T("part_right_arm");
                case EBodyPart.LeftLeg: return T("part_left_leg");
                case EBodyPart.RightLeg: return T("part_right_leg");
                default: return part.ToString();
            }
        }
    }
}
