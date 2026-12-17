using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Her dogtag wears the user's textures (dogtag/dogtag.png, colour with alpha; dogtag/dogtag_normal.png, the normal
    /// map; dogtag/dogtag_spec.png, grey, used only if the shader has such a slot; the game's has not) on the
    /// game's dogtag model, wherever a model of it is made: on her body, as loot, in the inspect view. Models come from a
    /// pool, so the original materials are kept on the object and put back when it is reused for another dogtag.
    /// </summary>
    [HarmonyPatch]
    internal static class DogtagSkin
    {
        private const string HerDogtagTemplate = "70756c6368726100006b6967";
        private static Texture2D _main;
        private static Texture2D _spec;
        private static Texture2D _normal;
        private static bool _loaded;
        private static bool _logged;

        private class Originals : MonoBehaviour
        {
            public readonly Dictionary<Renderer, Material[]> Materials = new Dictionary<Renderer, Material[]>();
            public readonly List<Material> Created = new List<Material>();
            public bool Skinned;
        }

        private static MethodBase TargetMethod() =>
            AccessTools.GetDeclaredMethods(typeof(ObjectsFactory)).First(m => m.Name == nameof(ObjectsFactory.CreateItemAsync) && m.GetParameters().Length == 6);

        [HarmonyPostfix]
        private static void Created(Item item, ref Task<GameObject> __result)
        {
            // Only dogtags: hers to dress, others to undress a pooled model that was hers.
            if (item == null || item.GetItemComponent<DogtagComponent>() == null)
            {
                return;
            }
            __result = Skin(__result, item);
        }

        private static async Task<GameObject> Skin(Task<GameObject> creating, Item item)
        {
            GameObject model = await creating;
            try
            {
                if (model != null)
                {
                    Apply(model, item.TemplateId.ToString() == HerDogtagTemplate);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Dogtag skin failed: {ex.Message}");
            }
            return model;
        }

        private static void Apply(GameObject model, bool hers)
        {
            Originals originals = model.GetComponent<Originals>();
            if (!hers)
            {
                // A pooled model that was hers once goes back to the game's look.
                if (originals != null && originals.Skinned)
                {
                    foreach (KeyValuePair<Renderer, Material[]> entry in originals.Materials.Where(e => e.Key != null))
                    {
                        entry.Key.sharedMaterials = entry.Value;
                    }
                    foreach (Material material in originals.Created.Where(m => m != null))
                    {
                        UnityEngine.Object.Destroy(material);
                    }
                    originals.Created.Clear();
                    originals.Skinned = false;
                }
                return;
            }
            if (!LoadTextures() || (originals != null && originals.Skinned))
            {
                return;
            }
            if (originals == null)
            {
                originals = model.AddComponent<Originals>();
            }
            foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                Material[] shared = renderer.sharedMaterials;
                originals.Materials[renderer] = shared;
                Material[] skinned = shared.Select(Skinned).ToArray();
                originals.Created.AddRange(skinned.Where((m, i) => m != null && m != shared[i]));
                renderer.sharedMaterials = skinned;
            }
            originals.Skinned = true;
        }

        private static Material Skinned(Material original)
        {
            if (original == null)
            {
                return null;
            }
            if (!_logged)
            {
                _logged = true;
                Shader shader = original.shader;
                var properties = Enumerable.Range(0, shader.GetPropertyCount())
                    .Where(i => shader.GetPropertyType(i) == UnityEngine.Rendering.ShaderPropertyType.Texture)
                    .Select(i => $"{shader.GetPropertyName(i)}={original.GetTexture(shader.GetPropertyName(i))?.name}");
                Plugin.Log.LogInfo($"Dogtag skin: material {original.name}, shader {shader.name}, textures {string.Join(", ", properties)}");
            }
            var material = new Material(original) { name = original.name + " (Pulchra)" };
            material.mainTexture = _main;
            if (_normal != null && material.HasProperty("_BumpMap"))
            {
                material.SetTexture("_BumpMap", _normal);
            }
            if (_spec != null)
            {
                foreach (string name in new[] { "_SpecMap", "_SpecGlossMap", "_GlossMap" })
                {
                    if (material.HasProperty(name))
                    {
                        material.SetTexture(name, _spec);
                    }
                }
            }
            return material;
        }

        private static bool LoadTextures()
        {
            if (_loaded)
            {
                return _main != null;
            }
            _loaded = true;
            string folder = Path.Combine(Path.GetDirectoryName(Plugin.ModelFolder), "dogtag");
            _main = Load(Path.Combine(folder, "dogtag.png"), false);
            _spec = Load(Path.Combine(folder, "dogtag_spec.png"), true);
            _normal = LoadNormal(Path.Combine(folder, "dogtag_normal.png"));
            Plugin.Log.LogInfo(_main != null ? $"Dogtag skin: {_main.width}x{_main.height}{(_normal != null ? ", normal map" : "")}{(_spec != null ? ", grey map" : "")}" : "Dogtag skin: dogtag/dogtag.png not found, her dogtag keeps the game's look");
            return _main != null;
        }

        /// <summary>
        /// A normal map from an ordinary RGB picture, repacked for Unity's runtime reading: x goes to alpha and red is set
        /// to full, so both the two-channel reading (x from alpha) and the RG-or-AG reading (x from alpha times red) give x
        /// back; y stays in green. Linear, as normals are not colours.
        /// </summary>
        private static Texture2D LoadNormal(string path)
        {
            Texture2D source = Load(path, true);
            if (source == null)
            {
                return null;
            }
            Color32[] pixels = source.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i];
                pixels[i] = new Color32(255, c.g, c.g, c.r);
            }
            source.SetPixels32(pixels);
            source.Apply(true, false);
            return source;
        }

        private static Texture2D Load(string path, bool linear)
        {
            if (!File.Exists(path))
            {
                return null;
            }
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { name = Path.GetFileNameWithoutExtension(path) };
            texture.LoadImage(File.ReadAllBytes(path));
            return texture;
        }
    }
}
