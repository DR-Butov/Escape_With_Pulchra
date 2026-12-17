using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>PNG pictures from the plugin's ui folder, read once; and drawing one fitted into a rectangle.</summary>
    internal static class UiImages
    {
        public const string InventorySilhouette = "silhouette_inventory.png";
        public const string HealthSilhouette = "silhouette_health.png";

        private static readonly Dictionary<string, Texture2D> Loaded = new Dictionary<string, Texture2D>();

        public static Texture2D Get(string file)
        {
            if (Loaded.TryGetValue(file, out Texture2D texture))
            {
                return texture;
            }
            string path = Path.Combine(Path.GetDirectoryName(Plugin.ModelFolder), "ui", file);
            texture = null;
            if (File.Exists(path))
            {
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = file };
                texture.LoadImage(File.ReadAllBytes(path));
                Plugin.Log.LogInfo($"UI picture {file}: {texture.width}x{texture.height}");
            }
            else
            {
                Plugin.Log.LogWarning($"UI picture not found: {path}");
            }
            Loaded[file] = texture;
            return texture;
        }

        /// <summary>Draws the picture as large as fits in the area, keeping its shape, centred. Returns where it went.</summary>
        public static Rect DrawFitted(string file, Rect area)
        {
            Texture2D texture = Get(file);
            if (texture == null || area.width <= 0f || area.height <= 0f)
            {
                return Rect.zero;
            }
            float scale = Mathf.Min(area.width / texture.width, area.height / texture.height);
            float width = texture.width * scale, height = texture.height * scale;
            var rect = new Rect(area.x + (area.width - width) / 2f, area.y + (area.height - height) / 2f, width, height);
            GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, true);
            return rect;
        }
    }
}
