using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>Her phrases, grouped by event, in lines.ru.json and lines.eng.json next to the plugin.</summary>
    internal static class CompanionLines
    {
        private static readonly Dictionary<string, Dictionary<string, string[]>> _lines = new Dictionary<string, Dictionary<string, string[]>>();

        public static void Load(string folder)
        {
            foreach (string code in new[] { "ru", "eng" })
            {
                string path = Path.Combine(folder, $"lines.{code}.json");
                try
                {
                    _lines[code] = JsonConvert.DeserializeObject<Dictionary<string, string[]>>(File.ReadAllText(path));
                    Plugin.Log.LogInfo($"Loaded {_lines[code].Count} line groups from {path}");
                }
                catch (Exception ex)
                {
                    _lines[code] = new Dictionary<string, string[]>();
                    Plugin.Log.LogError($"Could not read {path}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// A random phrase with {name} placeholders filled, or null if the group is missing or empty. index is its place
        /// in the group, the same in both languages (a clip voicing that very phrase is "group#index" in voice.json).
        /// </summary>
        public static string Pick(string group, out int index, params (string Name, object Value)[] values)
        {
            string[] variants = null;
            index = -1;
            if (!_lines.TryGetValue(Loc.Code, out Dictionary<string, string[]> lines) || !lines.TryGetValue(group, out variants) || variants.Length == 0)
            {
                Plugin.Log.LogWarning($"No lines for '{group}'");
                return null;
            }
            index = UnityEngine.Random.Range(0, variants.Length);
            string text = variants[index];
            foreach ((string name, object value) in values)
            {
                text = text.Replace("{" + name + "}", value?.ToString() ?? "");
            }
            return text;
        }
    }
}
