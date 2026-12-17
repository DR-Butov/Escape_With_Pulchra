using System;
using System.IO;
using System.Text;
using EFT.UI.Health;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace PulchraCompanion
{
    /// <summary>
    /// One-off probe at the user's request: what the body silhouette of the health screen is made of. The first time
    /// the panel shows, every image under its silhouette object is logged and saved as a PNG into a folder beside the
    /// plugin, the sprite cut out of its atlas. The textures are not readable, so they are copied through the GPU.
    /// </summary>
    [HarmonyPatch]
    internal static class SilhouetteProbe
    {
        private const string FolderName = "probe_silhouette";
        private static bool _done;

        [HarmonyPatch(typeof(InventoryScreenHealthPanel), nameof(InventoryScreenHealthPanel.Show))]
        [HarmonyPostfix]
        private static void Shown(InventoryScreenHealthPanel __instance)
        {
            if (_done || __instance._silhouette == null)
            {
                return;
            }
            _done = true;
            try
            {
                string folder = Path.Combine(Path.GetDirectoryName(Plugin.ModelFolder), FolderName);
                Directory.CreateDirectory(folder);
                var text = new StringBuilder($"Silhouette probe: '{HierarchyPath(__instance._silhouette.transform)}'");
                int saved = 0;
                foreach (Graphic graphic in __instance._silhouette.GetComponentsInChildren<Graphic>(true))
                {
                    text.Append($"\n  {HierarchyPath(graphic.transform)}: {graphic.GetType().Name}, colour {graphic.color}, material {graphic.material?.name}");
                    Texture texture = null;
                    Rect rect = default;
                    if (graphic is Image image && image.sprite != null)
                    {
                        texture = image.sprite.texture;
                        try
                        {
                            rect = image.sprite.textureRect;
                        }
                        catch (Exception)
                        {
                            // A tightly packed sprite has no rectangle: the whole atlas is saved instead.
                            rect = new Rect(0, 0, texture.width, texture.height);
                        }
                        text.Append($", sprite '{image.sprite.name}' in '{texture?.name}' {texture?.width}x{texture?.height}, rect {rect}");
                    }
                    else if (graphic is RawImage raw && raw.texture != null)
                    {
                        texture = raw.texture;
                        rect = new Rect(0, 0, texture.width, texture.height);
                        text.Append($", texture '{texture.name}' {texture.width}x{texture.height} ({texture.GetType().Name})");
                    }
                    if (texture != null)
                    {
                        try
                        {
                            string file = System.IO.Path.Combine(folder, $"{saved:D2}_{Safe(graphic.name)}_{Safe(texture.name)}.png");
                            File.WriteAllBytes(file, Copy(texture, rect));
                            text.Append($" -> {file}");
                            saved++;
                        }
                        catch (Exception ex)
                        {
                            text.Append($" (not saved: {ex.Message})");
                        }
                    }
                }
                Plugin.Log.LogInfo(text.ToString());
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Silhouette probe failed: {ex}");
            }
        }

        private static byte[] Copy(Texture texture, Rect rect)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture target = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            try
            {
                Graphics.Blit(texture, target);
                RenderTexture.active = target;
                int width = Mathf.Max(1, Mathf.RoundToInt(rect.width)), height = Mathf.Max(1, Mathf.RoundToInt(rect.height));
                var copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(rect.x, rect.y, width, height), 0, 0);
                copy.Apply();
                byte[] png = copy.EncodeToPNG();
                UnityEngine.Object.Destroy(copy);
                return png;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static string HierarchyPath(Transform transform) =>
            transform.parent == null ? transform.name : HierarchyPath(transform.parent) + "/" + transform.name;

        private static string Safe(string name)
        {
            foreach (char c in System.IO.Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            return name;
        }
    }
}
