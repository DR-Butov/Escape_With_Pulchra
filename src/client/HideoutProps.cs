using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Comfort.Common;
using EFT;
using EFT.Hideout;
using UnityEngine;
using UnityEngine.Rendering;

namespace PulchraCompanion
{
    /// <summary>
    /// Her things lying about the hideout, placed by the user in hideout_anim.blend and written by
    /// tools/export_hideout_props.py into hideout_props.bin. Each is tied to one area at one level and is shown only
    /// while that area is at that level, so an upgrade swaps them. Her ZZZ things (maps with X_a.png beside them) are
    /// drawn with her toon shader and lights when it is there; the rest with Unity's Standard shader, lit by the game
    /// like the hideout around them. No colliders, except a box around the crates by the generator (SolidNames): the
    /// player bumps into them and bullets stop there.
    /// </summary>
    internal class HideoutProps : MonoBehaviour
    {
        public const string PropsFile = "hideout_props.bin";
        private const float CheckSeconds = 2f;

        private class Prop
        {
            public string Name;
            public EAreaType Area;
            public int Level;
            public Mesh Mesh;
            public Material[] Materials;
            public Vector3 Centre;
            public Bounds? Box;   // a solid thing's collider, in its own space turned by BoxYaw
            public float BoxYaw;
        }

        // Things that get a collider: the nitro crates by the generator. Their box ignores hollows in the model.
        private static readonly string[] SolidNames = { "Big_nitro", "Device_Prop_HugeNitroFuel" };

        private static List<Prop> _props;
        private static Material[] _materials;
        private readonly Dictionary<Prop, GameObject> _shown = new Dictionary<Prop, GameObject>();
        private float _nextCheckAt;

        /// <summary>Null when there is no props file or it could not be read (logged).</summary>
        public static HideoutProps Create(string folder)
        {
            if (_props == null)
            {
                _props = Load(folder);
            }
            if (_props.Count == 0)
            {
                return null;
            }
            foreach (Material material in _materials.Where(m => m != null && m.HasProperty("_Ambient")).Distinct())
            {
                HideoutModel.ApplyToonSettings(folder, material);
            }
            return new GameObject("PulchraHideoutProps").AddComponent<HideoutProps>();
        }

        /// <summary>
        /// Gives the Standard shader's cutout parts (stickers, a single sheet) a back side: unlike the toon shader,
        /// Standard draws front faces only, and a sheet facing the wall vanished. Each such part's vertices are copied
        /// with the normal turned and its triangles added again the other way round.
        /// </summary>
        private static void TwoSided(Material[] materials, int[][] triangles, ref Vector3[] vertices, ref Vector3[] normals, ref Vector2[] uvs)
        {
            for (int s = 0; s < triangles.Length; s++)
            {
                if (materials[s] == null || !materials[s].IsKeywordEnabled("_ALPHATEST_ON"))
                {
                    continue;
                }
                int[] front = triangles[s];
                var copies = new Dictionary<int, int>();
                var addedVertices = new List<Vector3>(vertices);
                var addedNormals = new List<Vector3>(normals);
                var addedUvs = new List<Vector2>(uvs);
                var back = new int[front.Length];
                for (int i = 0; i < front.Length; i++)
                {
                    int v = front[i];
                    if (!copies.TryGetValue(v, out int copy))
                    {
                        copy = addedVertices.Count;
                        copies[v] = copy;
                        addedVertices.Add(vertices[v]);
                        addedNormals.Add(-normals[v]);
                        addedUvs.Add(uvs[v]);
                    }
                    back[i] = copy;
                }
                for (int i = 0; i < back.Length; i += 3)
                {
                    (back[i + 1], back[i + 2]) = (back[i + 2], back[i + 1]);
                }
                triangles[s] = front.Concat(back).ToArray();
                vertices = addedVertices.ToArray();
                normals = addedNormals.ToArray();
                uvs = addedUvs.ToArray();
            }
        }

        private void Update()
        {
            if (Time.time < _nextCheckAt)
            {
                return;
            }
            _nextCheckAt = Time.time + CheckSeconds;
            if (!Singleton<HideoutRepresentation>.Instantiated)
            {
                return;
            }
            var levels = new Dictionary<EAreaType, int>();
            foreach (AreaData area in Singleton<HideoutRepresentation>.Instance.AreaDatas)
            {
                if (area?.Template != null)
                {
                    levels[area.Template.Type] = area.CurrentLevel;
                }
            }
            foreach (Prop prop in _props)
            {
                bool wanted = levels.TryGetValue(prop.Area, out int level) && level == prop.Level;
                _shown.TryGetValue(prop, out GameObject shown);
                if (wanted && shown == null)
                {
                    _shown[prop] = Show(prop);
                    Plugin.Log.LogInfo($"Hideout props: {prop.Name} shown, {prop.Area} is at level {prop.Level}");
                }
                else if (!wanted && shown != null)
                {
                    Destroy(shown);
                    _shown.Remove(prop);
                    Plugin.Log.LogInfo($"Hideout props: {prop.Name} taken away, {prop.Area} is at level {(levels.TryGetValue(prop.Area, out level) ? level.ToString() : "none")}");
                }
            }
        }

        private GameObject Show(Prop prop)
        {
            var shown = new GameObject(prop.Name);
            shown.transform.SetParent(transform, false);
            shown.transform.position = prop.Centre;
            shown.AddComponent<MeshFilter>().sharedMesh = prop.Mesh;
            MeshRenderer renderer = shown.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = prop.Materials;
            renderer.shadowCastingMode = ShadowCastingMode.On;
            renderer.receiveShadows = true;
            if (HideoutModel.UsesToon(renderer))
            {
                HideoutLights.Attach(shown, renderer, 0f);
            }
            if (prop.Box.HasValue)
            {
                // One box for walking into (LowPolyCollider) and one for bullets (HighPolyCollider), as the game's own things.
                foreach (int layer in new[] { LayersMaskController.LowPolyColliderLayer, LayerMask.NameToLayer("HighPolyCollider") })
                {
                    var solid = new GameObject(prop.Name + "_collider") { layer = layer };
                    solid.transform.SetParent(shown.transform, false);
                    solid.transform.localRotation = Quaternion.Euler(0f, prop.BoxYaw, 0f);
                    var box = solid.AddComponent<BoxCollider>();
                    box.center = prop.Box.Value.center;
                    box.size = prop.Box.Value.size;
                }
            }
            return shown;
        }

        private static List<Prop> Load(string folder)
        {
            var props = new List<Prop>();
            string path = Path.Combine(folder, PropsFile);
            if (!File.Exists(path))
            {
                Plugin.Log.LogInfo($"Hideout props: no {path}");
                return props;
            }
            var made = new List<UnityEngine.Object>();
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(path)))
                {
                    if (new string(reader.ReadChars(4)) != "PLPR" || reader.ReadInt32() != 1)
                    {
                        Plugin.Log.LogError("Hideout props file has an unknown format");
                        return props;
                    }
                    int materialCount = reader.ReadInt32();
                    var materials = new Material[materialCount];
                    for (int i = 0; i < materialCount; i++)
                    {
                        string file = ReadString(reader);
                        bool cutout = reader.ReadInt32() == 1;
                        materials[i] = HideoutModel.CreateMaterial(folder, file, cutout, toonOnlyWithMaps: true);
                        made.Add(materials[i]);
                    }
                    int propCount = reader.ReadInt32();
                    for (int p = 0; p < propCount; p++)
                    {
                        string name = ReadString(reader);
                        string area = ReadString(reader);
                        int level = reader.ReadInt32();
                        int vertexCount = reader.ReadInt32();
                        var vertices = new Vector3[vertexCount];
                        var normals = new Vector3[vertexCount];
                        var uvs = new Vector2[vertexCount];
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
                        int submeshCount = reader.ReadInt32();
                        var propMaterials = new Material[submeshCount];
                        var triangles = new int[submeshCount][];
                        for (int s = 0; s < submeshCount; s++)
                        {
                            propMaterials[s] = materials[reader.ReadInt32()];
                            triangles[s] = new int[reader.ReadInt32()];
                            for (int i = 0; i < triangles[s].Length; i++)
                            {
                                triangles[s][i] = reader.ReadInt32();
                            }
                        }
                        if (!Enum.TryParse(area, out EAreaType type))
                        {
                            Plugin.Log.LogWarning($"Hideout props: {name} is for {area}, which is no hideout area; left out");
                            continue;
                        }
                        // Around its own centre, so its lights are judged where it is.
                        var bounds = new Bounds(vertexCount > 0 ? vertices[0] : Vector3.zero, Vector3.zero);
                        foreach (Vector3 vertex in vertices)
                        {
                            bounds.Encapsulate(vertex);
                        }
                        Vector3 centre = bounds.center;
                        for (int i = 0; i < vertexCount; i++)
                        {
                            vertices[i] -= centre;
                        }
                        TwoSided(propMaterials, triangles, ref vertices, ref normals, ref uvs);
                        var mesh = new Mesh { name = "PulchraProp_" + name, indexFormat = IndexFormat.UInt32 };
                        made.Add(mesh);
                        mesh.vertices = vertices;
                        mesh.normals = normals;
                        mesh.uv = uvs;
                        mesh.subMeshCount = submeshCount;
                        for (int s = 0; s < submeshCount; s++)
                        {
                            mesh.SetTriangles(triangles[s], s);
                        }
                        mesh.RecalculateBounds();
                        mesh.UploadMeshData(true);
                        var prop = new Prop { Name = name, Area = type, Level = level, Mesh = mesh, Materials = propMaterials, Centre = centre };
                        if (vertices.Length > 0 && SolidNames.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
                        {
                            prop.Box = UprightBox(vertices, out prop.BoxYaw);
                        }
                        props.Add(prop);
                    }
                    _materials = materials;
                }
                Plugin.Log.LogInfo($"Hideout props file: {props.Count} props, {_materials.Length} materials: "
                    + string.Join(", ", props.Select(p => $"{p.Name} ({p.Area} {p.Level})")));
                return props;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Hideout props: could not read {path}: {ex.Message}");
                foreach (UnityEngine.Object thing in made)
                {
                    if (thing is Material material)
                    {
                        HideoutModel.DestroyWithTextures(material);
                    }
                    else
                    {
                        Destroy(thing);
                    }
                }
                return new List<Prop>();
            }
        }

        /// <summary>
        /// The smallest box around the vertices that stands upright, turned about the vertical by yaw (a crate placed
        /// at an angle): the yaw tried in whole degrees over a quarter turn, the box in that turned space.
        /// </summary>
        private static Bounds UprightBox(Vector3[] vertices, out float yaw)
        {
            Bounds best = default;
            float bestArea = float.MaxValue;
            yaw = 0f;
            for (int degrees = 0; degrees < 90; degrees++)
            {
                Quaternion undo = Quaternion.Euler(0f, -degrees, 0f);
                var box = new Bounds(undo * vertices[0], Vector3.zero);
                foreach (Vector3 vertex in vertices)
                {
                    box.Encapsulate(undo * vertex);
                }
                float area = box.size.x * box.size.z;
                if (area < bestArea)
                {
                    bestArea = area;
                    best = box;
                    yaw = degrees;
                }
            }
            return best;
        }

        private static Vector3 ReadVector3(BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

        private static string ReadString(BinaryReader reader) =>
            Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
    }
}
