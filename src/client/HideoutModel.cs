using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace PulchraCompanion
{
    /// <summary>
    /// Her original ZZZ model in the hideout, on its own ZZZ skeleton (Bip001 ...), from pulchra_hideout.mesh written
    /// by tools/export_zzz_hideout.py. No mask: it is not in the file. The raid model is not used here.
    /// The file is in her own space (Unity, origin between her feet, facing +z), so the bones are placed from the bind
    /// poses as they are. The returned object's origin is between her feet, facing its forward.
    /// </summary>
    internal static class HideoutModel
    {
        public const string MeshFile = "pulchra_hideout.mesh";
        public const string HeadBone = "Bip001 Head";
        private const string PelvisBone = "Bip001 Pelvis";
        private static readonly string[] BlinkShapes = { "Fac_Eye_L_Close", "Fac_Eye_R_Close" };
        private const float Smoothness = 0.1f;
        public const string ToonBundle = "pulchra_toon.bundle";
        private static readonly Vector3 BoundsSize = new Vector3(4f, 4f, 4f);

        private static Mesh _mesh;
        private static string[] _bonePaths;
        private static Matrix4x4[] _bindPoses;
        private static Material[] _materials;
        private static int[] _blink;
        private static Dictionary<string, int> _shapes = new Dictionary<string, int>();

        /// <summary>Her face's blend shapes by name, read before the mesh is made unreadable.</summary>
        public static IReadOnlyDictionary<string, int> Shapes => _shapes;

        /// <summary>Her model with its skeleton; skeleton maps each bone's full path to its transform. Null on failure (logged).</summary>
        public static GameObject Create(string folder, out Dictionary<string, Transform> skeleton)
        {
            skeleton = null;
            GameObject root = null;
            try
            {
                if (_mesh == null && !Load(folder))
                {
                    return null;
                }
                LogLighting();
                foreach (Material material in _materials.Where(m => m != null && _toon != null && m.shader == _toon).Distinct())
                {
                    ApplyToonSettings(folder, material);
                }
                root = new GameObject("PulchraHideout");
                var holder = new GameObject("Model");
                holder.transform.SetParent(root.transform, false);

                skeleton = new Dictionary<string, Transform>();
                var bones = new Transform[_bonePaths.Length];
                // The file lists parents first.
                for (int i = 0; i < _bonePaths.Length; i++)
                {
                    string path = _bonePaths[i];
                    int slash = path.LastIndexOf('/');
                    Transform parent = slash < 0 ? holder.transform : skeleton[path.Substring(0, slash)];
                    var bone = new GameObject(path.Substring(slash + 1)).transform;
                    bone.SetParent(parent, false);
                    Matrix4x4 rest = _bindPoses[i].inverse;
                    bone.SetPositionAndRotation(holder.transform.TransformPoint(rest.GetColumn(3)), holder.transform.rotation * rest.rotation);
                    skeleton[path] = bone;
                    bones[i] = bone;
                }

                var meshObject = new GameObject("Mesh");
                meshObject.layer = LayerMask.NameToLayer("Player");
                meshObject.transform.SetParent(holder.transform, false);
                SkinnedMeshRenderer renderer = meshObject.AddComponent<SkinnedMeshRenderer>();
                renderer.sharedMesh = _mesh;
                renderer.sharedMaterials = _materials;
                renderer.bones = bones;
                renderer.rootBone = bones.FirstOrDefault(b => b.name == PelvisBone) ?? bones[0];
                renderer.updateWhenOffscreen = true;
                renderer.quality = SkinQuality.Bone4;
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.receiveShadows = true;
                EyeBlink.Attach(renderer, null, _blink);
                Plugin.Log.LogInfo($"Hideout model (ZZZ): {bones.Length} bones, {_mesh.vertexCount} vertices, {_materials.Length} materials, blink shapes {_blink.Length}");
                return root;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Hideout model failed: {ex}");
                if (root != null)
                {
                    UnityEngine.Object.Destroy(root);
                }
                skeleton = null;
                return null;
            }
        }

        public static Vector3 HeadPosition(GameObject model)
        {
            foreach (Transform bone in model.GetComponentInChildren<SkinnedMeshRenderer>()?.bones ?? new Transform[0])
            {
                if (bone.name == HeadBone)
                {
                    return bone.position;
                }
            }
            return model.transform.position + Vector3.up * 1.5f;
        }

        private static bool Load(string folder)
        {
            string path = Path.Combine(folder, MeshFile);
            if (!File.Exists(path))
            {
                Plugin.Log.LogWarning($"Hideout model file not found: {path}");
                return false;
            }
            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                if (new string(reader.ReadChars(4)) != "PLHM" || reader.ReadInt32() != 1)
                {
                    Plugin.Log.LogError("Hideout model file has an unknown format");
                    return false;
                }
                int boneCount = reader.ReadInt32();
                var paths = new string[boneCount];
                var bindPoses = new Matrix4x4[boneCount];
                for (int i = 0; i < boneCount; i++)
                {
                    paths[i] = ReadString(reader);
                    bindPoses[i] = ReadMatrix(reader);
                }
                int vertexCount = reader.ReadInt32();
                var vertices = new Vector3[vertexCount];
                var normals = new Vector3[vertexCount];
                var uvs = new Vector2[vertexCount];
                var weights = new BoneWeight[vertexCount];
                for (int i = 0; i < vertexCount; i++)
                {
                    vertices[i] = ReadVector3(reader);
                }
                for (int i = 0; i < vertexCount; i++)
                {
                    normals[i] = ReadVector3(reader);
                }
                for (int i = 0; i < vertexCount; i++)
                {
                    uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                }
                for (int i = 0; i < vertexCount; i++)
                {
                    weights[i] = new BoneWeight
                    {
                        boneIndex0 = reader.ReadInt32(),
                        boneIndex1 = reader.ReadInt32(),
                        boneIndex2 = reader.ReadInt32(),
                        boneIndex3 = reader.ReadInt32(),
                        weight0 = reader.ReadSingle(),
                        weight1 = reader.ReadSingle(),
                        weight2 = reader.ReadSingle(),
                        weight3 = reader.ReadSingle()
                    };
                }
                int submeshCount = reader.ReadInt32();
                var textures = new string[submeshCount];
                var triangles = new int[submeshCount][];
                for (int s = 0; s < submeshCount; s++)
                {
                    textures[s] = ReadString(reader);
                    triangles[s] = new int[reader.ReadInt32()];
                    for (int i = 0; i < triangles[s].Length; i++)
                    {
                        triangles[s][i] = reader.ReadInt32();
                    }
                }
                var mesh = new Mesh { name = "PulchraHideout", indexFormat = IndexFormat.UInt32 };
                var materials = new Material[submeshCount];
                int shapeCount;
                try
                {
                    shapeCount = Build(folder, reader, mesh, materials, vertices, normals, uvs, weights, bindPoses, textures, triangles);
                }
                catch
                {
                    // A cut-short file or a missing texture: what was made so far is not kept for the next visit.
                    foreach (Material material in materials.Where(m => m != null).Distinct())
                    {
                        DestroyWithTextures(material);
                    }
                    UnityEngine.Object.Destroy(mesh);
                    throw;
                }
                _mesh = mesh;
                _bonePaths = paths;
                _bindPoses = bindPoses;
                _materials = materials;
                Plugin.Log.LogInfo($"Hideout model file: {boneCount} bones, {vertexCount} vertices, {submeshCount} submeshes, {shapeCount} shapes");
            }
            return true;
        }

        public static void DestroyWithTextures(Material material)
        {
            foreach (int id in material.GetTexturePropertyNameIDs())
            {
                Texture texture = material.GetTexture(id);
                if (texture != null)
                {
                    UnityEngine.Object.Destroy(texture);
                }
            }
            UnityEngine.Object.Destroy(material);
        }

        /// <summary>Fills the mesh and its materials, reads the shapes; returns how many shapes there were.</summary>
        private static int Build(string folder, BinaryReader reader, Mesh mesh, Material[] materials, Vector3[] vertices, Vector3[] normals,
            Vector2[] uvs, BoneWeight[] weights, Matrix4x4[] bindPoses, string[] textures, int[][] triangles)
        {
            {
                int vertexCount = vertices.Length;
                int submeshCount = textures.Length;
                mesh.vertices = vertices;
                mesh.normals = normals;
                mesh.uv = uvs;
                mesh.boneWeights = weights;
                mesh.bindposes = bindPoses;
                mesh.subMeshCount = submeshCount;
                var byTexture = new Dictionary<string, Material>();
                for (int s = 0; s < submeshCount; s++)
                {
                    mesh.SetTriangles(triangles[s], s);
                    if (!byTexture.TryGetValue(textures[s], out materials[s]))
                    {
                        materials[s] = byTexture[textures[s]] = CreateMaterial(folder, textures[s]);
                    }
                }
                mesh.RecalculateTangents();
                int shapeCount = reader.ReadInt32();
                for (int s = 0; s < shapeCount; s++)
                {
                    string name = ReadString(reader);
                    var offsets = new Vector3[vertexCount];
                    for (int i = 0; i < vertexCount; i++)
                    {
                        offsets[i] = ReadVector3(reader);
                    }
                    mesh.AddBlendShapeFrame(name, 100f, offsets, null, null);
                }
                // Read now: the mesh is made unreadable below.
                _blink = BlinkShapes.Select(mesh.GetBlendShapeIndex).Where(i => i >= 0).ToArray();
                _shapes = Enumerable.Range(0, mesh.blendShapeCount).ToDictionary(mesh.GetBlendShapeName, i => i);
                mesh.bounds = new Bounds(Vector3.up, BoundsSize);
                mesh.UploadMeshData(true);
                return shapeCount;
            }
        }

        /// <summary>
        /// Her toon look when pulchra_toon.bundle (unity/PulchraToon) is beside the model and its shader runs here: the
        /// colour map, with the ZZZ shadow-threshold and material maps beside it when there are any (X_a.png, X_m.png
        /// for X.png). Otherwise the Standard shader with the colour map alone. With cutout false the colour map's alpha
        /// is not used; otherwise the toon shader cuts out by it (her body and face, whose maps keep alpha for that).
        /// With toonOnlyWithMaps, a map without X_a.png beside it (a thing of the hideout, not of ZZZ) gets the Standard
        /// shader: the toon shader's ambient share lit such things alike in the dark, and its lights reach through walls.
        /// </summary>
        public static Material CreateMaterial(string folder, string file, bool cutout = true, bool toonOnlyWithMaps = false)
        {
            string stem = Path.Combine(folder, Path.GetFileNameWithoutExtension(file));
            Shader toon = toonOnlyWithMaps && !File.Exists(stem + "_a.png") ? null : ToonShader(folder);
            Shader shader = toon ?? Shader.Find("Standard") ?? throw new InvalidOperationException("Standard shader is not available");
            Texture2D colour = LoadTexture(Path.Combine(folder, file), false)
                ?? throw new FileNotFoundException("Hideout texture missing or unreadable", file);
            var material = new Material(shader) { mainTexture = colour, name = file };
            if (toon == null)
            {
                material.SetFloat("_Glossiness", Smoothness);
                material.SetFloat("_Metallic", 0f);
                if (toonOnlyWithMaps && cutout)
                {
                    // Standard's own cutout mode, as its editor sets it (stickers).
                    material.SetFloat("_Mode", 1f);
                    material.SetFloat("_Cutoff", 0.5f);
                    material.EnableKeyword("_ALPHATEST_ON");
                    material.renderQueue = 2450;
                }
                return material;
            }
            if (!cutout)
            {
                material.SetFloat("_Cutoff", 0f);
            }
            Texture2D threshold = LoadTexture(stem + "_a.png", true);
            Texture2D maps = LoadTexture(stem + "_m.png", true);
            if (threshold != null)
            {
                material.SetTexture("_LightMap", threshold);
            }
            if (maps != null)
            {
                material.SetTexture("_MatMap", maps);
            }
            Plugin.Log.LogInfo($"Hideout model: toon material for {file}, threshold map {(threshold != null ? "yes" : "no")}, material map {(maps != null ? "yes" : "no")}");
            return material;
        }

        /// <summary>Null when the file is not there or not an image. Not kept readable: no copy stays in memory.</summary>
        private static Texture2D LoadTexture(string path, bool linear)
        {
            if (!File.Exists(path))
            {
                return null;
            }
            byte[] png = File.ReadAllBytes(path);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { name = Path.GetFileName(path) };
            if (!texture.LoadImage(png, true))
            {
                UnityEngine.Object.Destroy(texture);
                Plugin.Log.LogWarning($"Hideout model: {path} is not a PNG or JPG");
                return null;
            }
            return texture;
        }

        public const string ToonSettingsFile = "hideout_toon.json";

        /// <summary>
        /// The shader's settings from hideout_toon.json beside the model, read on each hideout visit, so they can be
        /// tuned without a rebuild: a number sets a float property ("_Exposure": 0.8), four numbers a colour.
        /// </summary>
        public static void ApplyToonSettings(string folder, Material material)
        {
            string path = Path.Combine(folder, ToonSettingsFile);
            if (!File.Exists(path))
            {
                return;
            }
            try
            {
                var settings = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(path));
                foreach (var property in settings.Properties())
                {
                    if (!material.HasProperty(property.Name))
                    {
                        Plugin.Log.LogWarning($"Hideout model: {ToonSettingsFile}: the toon shader has no {property.Name}");
                        continue;
                    }
                    // One bad value leaves only itself out.
                    try
                    {
                        if (property.Value is Newtonsoft.Json.Linq.JArray colour && colour.Count >= 3)
                        {
                            material.SetColor(property.Name, new Color((float)colour[0], (float)colour[1], (float)colour[2], colour.Count > 3 ? (float)colour[3] : 1f));
                        }
                        else
                        {
                            material.SetFloat(property.Name, (float)property.Value);
                        }
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogWarning($"Hideout model: {ToonSettingsFile}: {property.Name} is not a number or colour: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Hideout model: could not read {path}: {ex.Message}");
            }
        }

        /// <summary>What lights the hideout gives a forward shader: its directional lights and its ambient.</summary>
        private static void LogLighting()
        {
            var directional = UnityEngine.Object.FindObjectsOfType<Light>().Where(l => l.isActiveAndEnabled && l.type == LightType.Directional)
                .Select(l => $"{l.name} intensity {l.intensity:F2} colour {l.color}").ToList();
            Plugin.Log.LogInfo($"Hideout lighting: {directional.Count} directional lights [{string.Join("; ", directional)}], ambient {RenderSettings.ambientMode} "
                + $"{RenderSettings.ambientLight} intensity {RenderSettings.ambientIntensity:F2}, camera {(Camera.main != null ? Camera.main.actualRenderingPath.ToString() : "none")} hdr {(Camera.main != null && Camera.main.allowHDR)}");
        }

        /// <summary>Whether this renderer draws with the toon shader.</summary>
        public static bool UsesToon(Renderer renderer) =>
            _toon != null && renderer.sharedMaterials.Any(m => m != null && m.shader == _toon);

        private static bool _toonTried;
        private static Shader _toon;

        /// <summary>The Pulchra/Toon shader from its bundle, loaded once; null when there is none or it cannot run.</summary>
        private static Shader ToonShader(string folder)
        {
            if (_toonTried)
            {
                return _toon;
            }
            _toonTried = true;
            string path = Path.Combine(folder, ToonBundle);
            if (!File.Exists(path))
            {
                Plugin.Log.LogInfo($"Hideout model: no {path}, Standard materials");
                return null;
            }
            AssetBundle bundle = AssetBundle.LoadFromFile(path);
            Shader shader = bundle != null ? bundle.LoadAllAssets<Shader>().FirstOrDefault() : null;
            // The bundle stays loaded: the shader lives in it.
            if (shader == null || !shader.isSupported)
            {
                Plugin.Log.LogWarning($"Hideout model: {path} has no shader that runs here ({(shader == null ? "none" : shader.name + " not supported")}), Standard materials");
                bundle?.Unload(true);
                return null;
            }
            Plugin.Log.LogInfo($"Hideout model: toon shader {shader.name} from {path}");
            return _toon = shader;
        }

        private static Vector3 ReadVector3(BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

        private static string ReadString(BinaryReader reader) =>
            Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));

        private static Matrix4x4 ReadMatrix(BinaryReader reader)
        {
            var matrix = new Matrix4x4();
            for (int row = 0; row < 4; row++)
            {
                for (int column = 0; column < 4; column++)
                {
                    matrix[row, column] = reader.ReadSingle();
                }
            }
            return matrix;
        }
    }
}
