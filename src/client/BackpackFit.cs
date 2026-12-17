using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Diz.Skinning;
using EFT;
using EFT.InventoryLogic;
using EFT.Visual;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Her backpack with straps fitted to her body. The game picks one of four meshes by what she wears (her armour and rig
    /// are only hidden), each made for the EFT man. A backpack with a file in backpacks/ (its bare-body mesh's name, .fit,
    /// from tools/read_backpack_fit.py) gets that mesh, moved, whatever she wears, on her alone, for every level of detail
    /// skinned to the same bones. Backpacks without a file stay as they are. Her armband likewise: the game gives it the
    /// mesh made for the jacket worn (ArmBandView); a jacket's mesh with a file (bondage_bear_Telnik.fit) is given instead.
    /// </summary>
    internal class BackpackFit : MonoBehaviour
    {
        private const string Folder = "backpacks";

        // Made once per mesh name; null when there is no usable file.
        private static readonly Dictionary<string, Mesh> Fitted = new Dictionary<string, Mesh>();

        private PlayerBody _body;
        private readonly Dictionary<SkinnedMeshRenderer, Mesh> _originals = new Dictionary<SkinnedMeshRenderer, Mesh>();
        private GameObject _armbandModel;
        private ArmBandView _armband;
        private Mesh _armbandFitted;

        public static void Attach(PlayerBody body)
        {
            if (!body.TryGetComponent(out BackpackFit fit))
            {
                fit = body.gameObject.AddComponent<BackpackFit>();
            }
            fit._body = body;
        }

        public static void RestoreOn(PlayerBody body, GameObject model)
        {
            if (body != null && body.TryGetComponent(out BackpackFit fit))
            {
                fit.Restore(model);
            }
        }

        // Late: the game sets the mesh when what she wears changes, in its own update.
        private void LateUpdate()
        {
            if (_body == null)
            {
                return;
            }
            FitArmband();
            if (!_body.SlotViews.TryGetByKey(EquipmentSlot.Backpack, out PlayerBody.SlotView view))
            {
                return;
            }
            GameObject model = view.Model;
            if (model == null)
            {
                return;
            }
            BackpackSkin[] skins = model.GetComponentsInChildren<BackpackSkin>(true);
            if (skins.Length == 0)
            {
                return;
            }
            BackpackSkin source = skins.FirstOrDefault(s => s.Data.Body != null && Get(s.Data.Body) != null);
            if (source == null)
            {
                return;
            }
            Mesh fitted = Get(source.Data.Body);
            foreach (BackpackSkin skin in skins)
            {
                SkinnedMeshRenderer renderer = skin.SkinnedMeshRenderer;
                if (renderer == null || renderer.sharedMesh == fitted || !SameBones(skin, source))
                {
                    continue;
                }
                if (!_originals.ContainsKey(renderer))
                {
                    _originals[renderer] = renderer.sharedMesh;
                }
                renderer.sharedMesh = fitted;
            }
        }

        /// <summary>
        /// Her armband: a jacket's mesh that has a fit file, fitted, on each level of detail skinned to the same bones (as
        /// for a backpack, one fitted mesh serves them all). Which mesh is worked out once per armband model.
        /// </summary>
        private void FitArmband()
        {
            if (!_body.SlotViews.TryGetByKey(EquipmentSlot.ArmBand, out PlayerBody.SlotView view) || view.Model == null)
            {
                _armbandModel = null;
                return;
            }
            if (view.Model != _armbandModel)
            {
                _armbandModel = view.Model;
                _armband = _armbandModel.GetComponentInChildren<ArmBandView>(true);
                _armbandFitted = null;
                if (_armband?._main != null && _armband._customizationIdPair != null)
                {
                    foreach (ArmBandView.MeshCustomizationIdPair pair in _armband._customizationIdPair)
                    {
                        Mesh mesh = pair?.Meshes != null && pair.Meshes.Length > 0 ? pair.Meshes[0] : null;
                        if (mesh != null && (_armbandFitted = Get(mesh)) != null)
                        {
                            break;
                        }
                    }
                }
            }
            if (_armbandFitted == null || _armband == null)
            {
                return;
            }
            string[] bones = _armband._main.Length > 0 ? _armband._main[0]?._bonePaths : null;
            foreach (Skin skin in _armband._main)
            {
                SkinnedMeshRenderer renderer = skin?.SkinnedMeshRenderer;
                if (renderer == null || renderer.sharedMesh == _armbandFitted
                    || (bones != null && skin._bonePaths != null && !skin._bonePaths.SequenceEqual(bones)))
                {
                    continue;
                }
                if (!_originals.ContainsKey(renderer))
                {
                    _originals[renderer] = renderer.sharedMesh;
                }
                renderer.sharedMesh = _armbandFitted;
            }
        }

        private static bool SameBones(BackpackSkin skin, BackpackSkin source) =>
            skin == source || (skin.Skin?._bonePaths != null && source.Skin?._bonePaths != null
                && skin.Skin._bonePaths.SequenceEqual(source.Skin._bonePaths));

        /// <summary>The model goes back to the game's pool: whoever wears it next gets the game's mesh.</summary>
        public void Restore(GameObject model)
        {
            foreach (SkinnedMeshRenderer renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (_originals.TryGetValue(renderer, out Mesh original))
                {
                    _originals.Remove(renderer);
                    if (renderer.sharedMesh != null && Fitted.ContainsValue(renderer.sharedMesh))
                    {
                        renderer.sharedMesh = original;
                    }
                }
            }
        }

        private void OnDestroy()
        {
            foreach (KeyValuePair<SkinnedMeshRenderer, Mesh> pair in _originals)
            {
                if (pair.Key != null && pair.Key.sharedMesh != null && Fitted.ContainsValue(pair.Key.sharedMesh))
                {
                    pair.Key.sharedMesh = pair.Value;
                }
            }
            _originals.Clear();
        }

        private static Mesh Get(Mesh body)
        {
            if (Fitted.TryGetValue(body.name, out Mesh known))
            {
                return known;
            }
            Mesh made = null;
            string path = Path.Combine(Path.GetDirectoryName(Plugin.ModelFolder), Folder, body.name + ".fit");
            if (File.Exists(path))
            {
                try
                {
                    made = Make(body, path);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"Backpack fit {path} failed: {ex.Message}");
                }
            }
            Fitted[body.name] = made;
            return made;
        }

        private static Mesh Make(Mesh body, string path)
        {
            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                if (new string(reader.ReadChars(4)) != "PBFT")
                {
                    throw new InvalidDataException("not a backpack fit file");
                }
                // 1: new positions for a mesh the game can read; 2: a whole mesh, for one it cannot (mod backpacks).
                int version = reader.ReadInt32();
                if (version != 1 && version != 2)
                {
                    throw new InvalidDataException($"backpack fit file of version {version}, 1 or 2 expected");
                }
                string name = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
                int count = reader.ReadInt32();
                if (name != body.name || count != body.vertexCount)
                {
                    throw new InvalidDataException($"made for {name} with {count} vertices, the game has {body.name} with {body.vertexCount}");
                }
                if (version == 1 && !body.isReadable)
                {
                    throw new InvalidDataException("the game's mesh is not readable, and the file does not hold the whole mesh");
                }
                var positions = new Vector3[count];
                var normals = new Vector3[count];
                for (int i = 0; i < count; i++)
                {
                    positions[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                }
                for (int i = 0; i < count; i++)
                {
                    normals[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                }
                Mesh mesh = version == 1 ? Instantiate(body) : ReadWhole(reader, body, positions);
                mesh.name = body.name + " (her fit)";
                mesh.vertices = positions;
                mesh.normals = normals;
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                Plugin.Log.LogInfo($"Backpack fit: {body.name}, {count} vertices{(version == 2 ? ", whole mesh" : "")} from {path}");
                return mesh;
            }
        }

        /// <summary>
        /// The rest of a version 2 file: the mesh the game would not let us read, as extracted from its bundle
        /// (tools/extract_backpack.py, read_backpack_fit.py). Its submeshes must match the game's for its materials.
        /// </summary>
        private static Mesh ReadWhole(BinaryReader reader, Mesh body, Vector3[] positions)
        {
            int count = positions.Length;
            var mesh = new Mesh { indexFormat = count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            mesh.vertices = positions;
            mesh.uv = ReadVector2s(reader, count);
            if (reader.ReadInt32() == 1)
            {
                mesh.uv2 = ReadVector2s(reader, count);
            }
            var indices = new int[count * 4];
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = reader.ReadInt32();
            }
            var weights = new BoneWeight[count];
            for (int i = 0; i < count; i++)
            {
                weights[i] = new BoneWeight
                {
                    boneIndex0 = indices[i * 4], weight0 = reader.ReadSingle(),
                    boneIndex1 = indices[i * 4 + 1], weight1 = reader.ReadSingle(),
                    boneIndex2 = indices[i * 4 + 2], weight2 = reader.ReadSingle(),
                    boneIndex3 = indices[i * 4 + 3], weight3 = reader.ReadSingle(),
                };
            }
            var binds = new Matrix4x4[reader.ReadInt32()];
            for (int b = 0; b < binds.Length; b++)
            {
                var m = new Matrix4x4();
                for (int row = 0; row < 4; row++)
                {
                    for (int column = 0; column < 4; column++)
                    {
                        m[row, column] = reader.ReadSingle();
                    }
                }
                binds[b] = m;
            }
            int submeshes = reader.ReadInt32();
            if (submeshes != body.subMeshCount)
            {
                throw new InvalidDataException($"{submeshes} submeshes, the game's mesh has {body.subMeshCount}");
            }
            mesh.subMeshCount = submeshes;
            for (int s = 0; s < submeshes; s++)
            {
                var triangles = new int[reader.ReadInt32()];
                for (int i = 0; i < triangles.Length; i++)
                {
                    triangles[i] = reader.ReadInt32();
                }
                mesh.SetTriangles(triangles, s, false);
            }
            mesh.boneWeights = weights;
            mesh.bindposes = binds;
            return mesh;
        }

        private static Vector2[] ReadVector2s(BinaryReader reader, int count)
        {
            var values = new Vector2[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            }
            return values;
        }
    }
}
