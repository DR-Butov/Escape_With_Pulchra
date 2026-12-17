using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using EFT;
using EFT.AssetsManager;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Burnice's glasses: an item of the server mod cloned from the ESS "Crossbow", so the game builds it from the
    /// Crossbow's model. Every model made for one gets her mesh and texture (items/berni_glasses.mesh and .png, from
    /// tools/export_berni_glasses.py) in place of the Crossbow's, on the player, on her (with the Crossbow's fit), on the
    /// ground and in the inspect window. The game pools models by bundle, so the same model may later serve a real
    /// Crossbow: it is put back as it was when it goes back to the pool and when it is taken out again.
    /// </summary>
    [HarmonyPatch]
    internal static class BerniGlasses
    {
        public const string TemplateId = "70756c6368726100006b6968"; // the server mod's id for them
        private const string Folder = "items";

        private static Mesh _source;
        private static Texture2D _texture;
        private static Texture2D _normal; // null when there is no normal map
        private static bool _loadFailed;
        private static readonly Dictionary<Material, Material> Materials = new Dictionary<Material, Material>();

        /// <summary>Kept on a model while it shows her glasses: what to put back.</summary>
        internal class Swapped : MonoBehaviour
        {
            public readonly List<(MeshFilter Filter, Mesh Mesh)> Meshes = new List<(MeshFilter, Mesh)>();
            public readonly List<(MeshRenderer Renderer, Material[] Materials)> Renderers = new List<(MeshRenderer, Material[])>();
            public readonly List<(CustomItem Item, Mesh Base, Mesh Custom)> Customs = new List<(CustomItem, Mesh, Mesh)>();
            public string OriginalMesh;

            public void Restore()
            {
                foreach (var (filter, mesh) in Meshes)
                {
                    if (filter != null)
                    {
                        filter.sharedMesh = mesh;
                    }
                }
                foreach (var (renderer, materials) in Renderers)
                {
                    if (renderer != null)
                    {
                        renderer.sharedMaterials = materials;
                    }
                }
                foreach (var (custom, baseMesh, customMesh) in Customs)
                {
                    if (custom != null)
                    {
                        custom._data.Base = baseMesh;
                        custom._data.Custom = customMesh;
                    }
                }
                // At once: the model may be taken out of the pool for her glasses again in this same frame.
                DestroyImmediate(this);
            }
        }

        /// <summary>The Crossbow's own nearest-detail mesh name, for her eyewear fit, when this model shows her glasses.</summary>
        public static string OriginalMeshOf(GameObject model) =>
            model != null && model.TryGetComponent(out Swapped swapped) ? swapped.OriginalMesh : null;

        public static bool Is(Item item) => item != null && item.StringTemplateId == TemplateId;

        /// <summary>Puts her glasses on a model the game just made for her glasses.</summary>
        public static void Apply(GameObject model)
        {
            if (model == null || model.GetComponent<Swapped>() != null || !Load())
            {
                return;
            }
            var swapped = model.AddComponent<Swapped>();
            Matrix4x4 root = model.transform.localToWorldMatrix;
            var meshes = new Dictionary<MeshFilter, Mesh>();
            foreach (MeshFilter filter in model.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!filter.TryGetComponent(out MeshRenderer renderer))
                {
                    continue;
                }
                // Her mesh is in the model root's space; each renderer may sit somewhere under it.
                Mesh mesh = InSpaceOf(filter.transform.worldToLocalMatrix * root);
                meshes[filter] = mesh;
                if (swapped.OriginalMesh == null && filter.sharedMesh != null
                    && filter.gameObject.name.IndexOf("lod0", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    swapped.OriginalMesh = filter.sharedMesh.name;
                }
                swapped.Meshes.Add((filter, filter.sharedMesh));
                filter.sharedMesh = mesh;
                Material[] originals = renderer.sharedMaterials;
                swapped.Renderers.Add((renderer, originals));
                Material frame = MaterialFrom(originals.Length > 0 ? originals[0] : null, false);
                // The lenses take the Crossbow's own glass, see-through; without one, the frame's.
                // EFT's glass shader left them dark whatever colour map it had (0.70.2, 0.70.3, user 2026-12-02): Unity's
                // Standard shader, see-through, in her lens colour; without it, opaque in the frame's material.
                Material lens = LensMaterial() ?? frame;
                renderer.sharedMaterials = mesh.subMeshCount > 1 ? new[] { frame, lens } : new[] { frame };
            }
            foreach (CustomItem custom in model.GetComponentsInChildren<CustomItem>(true))
            {
                if (custom._meshFilter == null || !meshes.TryGetValue(custom._meshFilter, out Mesh mesh))
                {
                    continue;
                }
                // EyewearFit names the fit after the base variant, as tools/extract_eyewear.py does.
                if (custom._data.Base != null && custom._meshFilter.gameObject.name.IndexOf("lod0", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    swapped.OriginalMesh = custom._data.Base.name;
                }
                swapped.Customs.Add((custom, custom._data.Base, custom._data.Custom));
                custom._data.Base = mesh;
                custom._data.Custom = mesh;
            }
            Plugin.Log.LogInfo($"Burnice's glasses on a model: {swapped.Meshes.Count} meshes, fit of {swapped.OriginalMesh ?? "none"}");
        }

        // Her mesh carried into a renderer's space, by that space: the Crossbow's nodes sit where they sit, so a few
        // of these serve every model made, and none is made again (the review found one made per model, never freed).
        private static readonly Dictionary<Matrix4x4, Mesh> InSpace = new Dictionary<Matrix4x4, Mesh>();

        private static Mesh InSpaceOf(Matrix4x4 rootToLocal)
        {
            if (rootToLocal == Matrix4x4.identity)
            {
                return _source;
            }
            for (int i = 0; i < 16; i++)
            {
                rootToLocal[i] = Mathf.Round(rootToLocal[i] * 100000f) / 100000f;
            }
            if (InSpace.TryGetValue(rootToLocal, out Mesh known) && known != null)
            {
                return known;
            }
            Vector3[] positions = _source.vertices;
            Vector3[] normals = _source.normals;
            for (int i = 0; i < positions.Length; i++)
            {
                positions[i] = rootToLocal.MultiplyPoint3x4(positions[i]);
                normals[i] = rootToLocal.MultiplyVector(normals[i]).normalized;
            }
            var mesh = new Mesh { name = _source.name, vertices = positions, normals = normals, uv = _source.uv, subMeshCount = _source.subMeshCount };
            for (int i = 0; i < _source.subMeshCount; i++)
            {
                mesh.SetTriangles(_source.GetTriangles(i), i);
            }
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            InSpace[rootToLocal] = mesh;
            return mesh;
        }

        /// <summary>
        /// The Crossbow's own material and shader with her maps. Its other maps follow the Crossbow's UVs, so they go,
        /// but its reflection cubemap stays. The frame gets a gloss map of the Crossbow's average gloss: with none the
        /// shader took full gloss, and her dark frame showed grey in game (user, 2026-12-02). The lens keeps its gloss
        /// map, which is nearly even, and its glass settings, and shows through by her map's alpha (Glassy).
        /// </summary>
        private static Material MaterialFrom(Material original, bool glass)
        {
            if (original == null)
            {
                original = new Material(Shader.Find("Standard"));
            }
            if (Materials.TryGetValue(original, out Material made) && made != null)
            {
                return made;
            }
            // A bundle unloaded and loaded again brings new originals: the copies of the old ones go.
            foreach (Material gone in new List<Material>(Materials.Keys))
            {
                if (gone == null)
                {
                    UnityEngine.Object.Destroy(Materials[gone]);
                    Materials.Remove(gone);
                }
            }
            made = new Material(original) { name = glass ? "berni_glasses_lens" : "berni_glasses" };
            foreach (string property in made.GetTexturePropertyNames())
            {
                if (property != "_Cube" && !(glass && property == "_SpecTex"))
                {
                    made.SetTexture(property, null);
                }
            }
            // The glass reads its map with a parallax shift, so on her small lens patch it read the dark frame beside
            // it and the lenses showed black (user, 2026-12-02): it gets a map of the lens colour alone.
            made.mainTexture = glass && _lens != null ? _lens : _texture;
            if (!glass && _normal != null && made.HasProperty("_BumpMap"))
            {
                made.SetTexture("_BumpMap", _normal);
            }
            if (!glass && made.HasProperty("_SpecMap"))
            {
                made.SetTexture("_SpecMap", Gloss());
            }
            Materials[original] = made;
            return made;
        }

        private static Texture2D _gloss;

        // The Crossbow frame's gloss map is an even 0.57 grey with alpha 1, on average.
        private static Texture2D Gloss()
        {
            if (_gloss == null)
            {
                _gloss = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { name = "berni_glasses_gloss" };
                var pixels = new Color32[16];
                for (int i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = new Color32(145, 145, 145, 255);
                }
                _gloss.SetPixels32(pixels);
                _gloss.Apply(false, true);
            }
            return _gloss;
        }

        // Her lenses' alpha: the Crossbow glass's average (0.47); the frame's colour map alpha averages 0.29.
        private const byte Glassy = 120;
        private const byte FrameAlpha = 74;

        /// <summary>
        /// EFT's maps keep something else in the colour map's alpha (gloss on the frame, see-through on the glass);
        /// hers has 1. Lens texels (red-orange, as tools/export_berni_glasses.py splits them) get the glass's, the rest
        /// the frame's.
        /// </summary>
        private static Texture2D _lens;
        private static Color32 _lensColour;
        private static Material _lensMaterial;

        // How much of the eyes shows: 1 - this.
        private const float LensOpacity = 0.55f;
        private const float LensGloss = 0.9f;

        /// <summary>Her lenses in Unity's Standard shader set to Transparent (as its editor does), or null without it.</summary>
        private static Material LensMaterial()
        {
            if (_lensMaterial != null)
            {
                return _lensMaterial;
            }
            Shader standard = Shader.Find("Standard");
            if (standard == null || _lens == null)
            {
                return null;
            }
            var material = new Material(standard) { name = "berni_glasses_lens" };
            Color colour = _lensColour;
            colour.a = LensOpacity;
            material.color = colour;
            material.SetFloat("_Glossiness", LensGloss);
            material.SetFloat("_Metallic", 0f);
            material.SetFloat("_Mode", 3f);
            material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
            material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetInt("_ZWrite", 0);
            material.DisableKeyword("_ALPHATEST_ON");
            material.DisableKeyword("_ALPHABLEND_ON");
            material.EnableKeyword("_ALPHAPREMULTIPLY_ON");
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            _lensMaterial = material;
            return material;
        }

        /// <summary>A small map of her lenses' colour (the mean of her map at the lens triangles), with the glass's alpha.</summary>
        private static void MakeLens(Texture2D texture)
        {
            if (_source.subMeshCount < 2)
            {
                return;
            }
            int[] lens = _source.GetTriangles(1);
            Vector2[] uv = _source.uv;
            Color sum = Color.clear;
            int samples = 0;
            for (int i = 0; i + 2 < lens.Length; i += 3)
            {
                Vector2 centre = (uv[lens[i]] + uv[lens[i + 1]] + uv[lens[i + 2]]) / 3f;
                sum += texture.GetPixelBilinear(centre.x, centre.y);
                samples++;
            }
            if (samples == 0)
            {
                return;
            }
            Color32 colour = sum / samples;
            colour.a = Glassy;
            _lensColour = colour;
            _lens = new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "berni_glasses_lens" };
            var pixels = new Color32[16];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = colour;
            }
            _lens.SetPixels32(pixels);
            _lens.Apply(false, true);
            Plugin.Log.LogInfo($"Burnice's glasses: lens colour {colour}");
        }

        private static void SetAlpha(Texture2D texture)
        {
            Color32[] pixels = texture.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i];
                bool lens = c.r > 115 && c.g < 90 && c.r - c.g > 64;
                pixels[i].a = lens ? Glassy : FrameAlpha;
            }
            texture.SetPixels32(pixels);
        }

        /// <summary>
        /// Her normal map keeps x in R and y in G, with A at 1. EFT's keep y in G and x in A, with R at 1 (as the
        /// Crossbow's do): moved so, both ways of unpacking read it.
        /// </summary>
        private static void ToEftNormal(Texture2D texture)
        {
            Color32[] pixels = texture.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 c = pixels[i];
                pixels[i] = new Color32(255, c.g, c.g, c.r);
            }
            texture.SetPixels32(pixels);
        }

        private static bool Load()
        {
            if (_source != null)
            {
                return true;
            }
            if (_loadFailed)
            {
                return false;
            }
            string folder = Path.Combine(Path.GetDirectoryName(Plugin.ModelFolder), Folder);
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(Path.Combine(folder, "berni_glasses.mesh"))))
                {
                    int version = new string(reader.ReadChars(4)) == "PLGL" ? reader.ReadInt32() : 0;
                    if (version != 1 && version != 2)
                    {
                        throw new InvalidDataException("not a glasses mesh of version 1 or 2");
                    }
                    int count = reader.ReadInt32();
                    var positions = new Vector3[count];
                    var normals = new Vector3[count];
                    var uvs = new Vector2[count];
                    for (int i = 0; i < count; i++)
                    {
                        positions[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    }
                    for (int i = 0; i < count; i++)
                    {
                        normals[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    }
                    for (int i = 0; i < count; i++)
                    {
                        uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                    }
                    // Version 2: frame and lenses; version 1: one submesh, no count.
                    int submeshes = version == 2 ? reader.ReadInt32() : 1;
                    _source = new Mesh { name = "berni_glasses", vertices = positions, normals = normals, uv = uvs, subMeshCount = submeshes };
                    for (int part = 0; part < submeshes; part++)
                    {
                        var indices = new int[reader.ReadInt32()];
                        for (int i = 0; i < indices.Length; i++)
                        {
                            indices[i] = reader.ReadInt32();
                        }
                        _source.SetTriangles(indices, part);
                    }
                    _source.RecalculateBounds();
                    // The normal map needs them; the file has none.
                    _source.RecalculateTangents();
                }
                _texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "berni_glasses" };
                _texture.LoadImage(File.ReadAllBytes(Path.Combine(folder, "berni_glasses.png")), false);
                MakeLens(_texture);
                SetAlpha(_texture);
                _texture.Apply(true, true);
                // Her ZZZ normal map, moved into EFT's channels; linear, not sRGB.
                string normalPath = Path.Combine(folder, "berni_glasses_n.png");
                if (File.Exists(normalPath))
                {
                    _normal = new Texture2D(2, 2, TextureFormat.RGBA32, true, true) { name = "berni_glasses_n" };
                    _normal.LoadImage(File.ReadAllBytes(normalPath), false);
                    ToEftNormal(_normal);
                    _normal.Apply(true, true);
                }
                Plugin.Log.LogInfo($"Burnice's glasses loaded: {_source.vertexCount} vertices, texture {_texture.width}x{_texture.height}, normal map {(_normal != null ? "yes" : "no")}");
                return true;
            }
            catch (Exception ex)
            {
                _loadFailed = true;
                _source = null;
                Plugin.Log.LogError($"Burnice's glasses could not be loaded from {folder}: {ex.Message}; they look like the Crossbow");
                return false;
            }
        }

        [HarmonyPatch(typeof(ObjectsFactory), nameof(ObjectsFactory.CreateItemAsync))]
        [HarmonyPostfix]
        private static void Created(Item item, ref Task<GameObject> __result)
        {
            if (Is(item) && __result != null)
            {
                __result = AfterCreated(__result);
            }
        }

        // Continues on the caller's context (Unity's main thread); a finished task goes on at once, as CreateItem needs.
        private static async Task<GameObject> AfterCreated(Task<GameObject> created)
        {
            GameObject model = await created;
            try
            {
                Apply(model);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Burnice's glasses: {ex}");
            }
            return model;
        }

        [HarmonyPatch(typeof(AssetPoolObject), nameof(AssetPoolObject.ReturnToPool), new Type[0])]
        [HarmonyPrefix]
        private static void Returning(AssetPoolObject __instance) => Restore(__instance);

        [HarmonyPatch(typeof(AssetPoolObject), nameof(AssetPoolObject.OnGetFromPool))]
        [HarmonyPrefix]
        private static void Taken(AssetPoolObject __instance) => Restore(__instance);

        private static void Restore(AssetPoolObject pooled)
        {
            if (pooled != null && pooled.TryGetComponent(out Swapped swapped))
            {
                swapped.Restore();
            }
        }
    }
}
