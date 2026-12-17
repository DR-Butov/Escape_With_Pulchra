using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Diz.Skinning;
using EFT;
using HarmonyLib;
using EFT.InventoryLogic;
using EFT.Visual;
using UnityEngine;
using UnityEngine.Rendering;

namespace PulchraCompanion
{
    /// <summary>
    /// Replaces her body's look at runtime with a mesh built from a file, skinned to her real EFT skeleton.
    /// Animation, gear attachment and hit detection stay the game's own.
    /// </summary>
    internal static class CompanionModel
    {
        private const string MeshFile = "pulchra.mesh";
        private const float CutoutThreshold = 0.5f;
        private const float Smoothness = 0.15f;
        private const int AlphaTestQueue = 2450;
        private static readonly Vector3 BoundsSize = new Vector3(4f, 4f, 4f);

        private class Submesh
        {
            public string Texture;
            public bool Cutout;
            public int[] Triangles;
        }

        private static Mesh _mesh;
        private static string[] _bonePaths;
        private static Dictionary<string, float> _boneFactors;
        private static Dictionary<string, Vector3> _boneOffsets = new Dictionary<string, Vector3>();
        private static Material[] _materials;
        private static PlayerBody _hiddenBody;
        private static SkinnedMeshRenderer _renderer;
        private static BoneShortener _shortener;
        private static SecondaryMotion _motion;
        private static Matrix4x4[] _bindPoses;
        // Whose body wears her model: her bot, or in Fika on another player's game the host's bot as seen there.
        private static Player _modelPlayer;

        /// <summary>
        /// The game skips arm IK and finger posing for a character whose EFT skins are off screen. Hers are always
        /// off, so her visibility must come from her own renderer or her hands never reach the weapon.
        /// </summary>
        /// <summary>Called around a player's LateUpdate. A corpse keeps its last pose: rag-doll joints own its bones.</summary>
        public static void ShortenBones(Player player, bool fingers)
        {
            if (_shortener != null && player != null && player == _modelPlayer && player.HealthController != null && player.HealthController.IsAlive)
            {
                _shortener.Apply(fingers);
                if (fingers)
                {
                    // Last: hair, coat and tail swing from her final pose of this frame.
                    _motion?.Tick();
                }
            }
        }

        /// <summary>A bone's rest matrix in model space, from the mesh's bind poses; false when the bone is not in it.</summary>
        public static bool TryGetRest(string boneName, out Matrix4x4 rest)
        {
            rest = Matrix4x4.identity;
            if (_bonePaths == null)
            {
                return false;
            }
            for (int i = 0; i < _bonePaths.Length; i++)
            {
                string path = _bonePaths[i];
                if (path == boneName || path.EndsWith("/" + boneName))
                {
                    rest = _bindPoses[i].inverse;
                    return true;
                }
            }
            return false;
        }

        public static bool TryGetVisibility(PlayerBody body, out bool visible)
        {
            visible = false;
            if (body == null || body != _hiddenBody || _renderer == null)
            {
                return false;
            }
            visible = _renderer.isVisible;
            return true;
        }

        /// <summary>Returns true when her look was replaced. On any failure she keeps the normal EFT look.</summary>
        public static bool Apply(BotOwner bot, string folder) => Apply(bot.GetPlayer, folder);

        /// <summary>The same on any player's body: in Fika, on the host's bot as another player's game shows it.</summary>
        public static bool Apply(Player player, string folder)
        {
            try
            {
                if (_mesh == null && !Load(folder))
                {
                    return false;
                }

                PlayerBody body = player.PlayerBody;
                Dictionary<string, Transform> skeleton = body.SkeletonRootJoint.Bones;
                Transform[] bones = FindOrCreateBones(skeleton);
                if (bones == null)
                {
                    return false;
                }

                var holder = new GameObject("PulchraModel");
                holder.layer = body.gameObject.layer;
                holder.transform.SetParent(body.transform, false);
                SkinnedMeshRenderer renderer = holder.AddComponent<SkinnedMeshRenderer>();
                renderer.sharedMesh = _mesh;
                renderer.sharedMaterials = _materials;
                renderer.bones = bones;
                renderer.rootBone = skeleton["Root_Joint/Base HumanPelvis"];
                renderer.updateWhenOffscreen = true;
                renderer.quality = SkinQuality.Bone4;
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.receiveShadows = true;

                ShrinkHitboxes(player);
                _modelPlayer = player;
                _hiddenBody = body;
                _renderer = renderer;
                body.gameObject.AddComponent<OriginalBodyHider>().Init(body);
                BackpackFit.Attach(body);
                EyewearFit.Attach(body);
                _shortener = body.gameObject.AddComponent<BoneShortener>();
                _shortener.Init(skeleton, _boneFactors, _boneOffsets);
                _motion = SecondaryMotion.Attach(body.gameObject, body.transform);
                _motion.ExternalDrive = true;
                _motion.VisibleBy = renderer;
                EyeBlink.Attach(renderer, () => player == null || player.HealthController == null || !player.HealthController.IsAlive);
                Plugin.Log.LogInfo($"Model applied: {_mesh.vertexCount} vertices, {bones.Length} bones, shader {_materials[0].shader.name}");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Model failed, keeping the normal look: {ex}");
                return false;
            }
        }

        /// <summary>
        /// Her model on a menu player's body (the confirmation screen), as in raid: the EFT body, headgear and armour
        /// hidden, backpack and weapon shown, the skeleton shortened to her proportions after the menu's breathing
        /// animation each frame. Its own materials, less glossy and darker, since the menu's lights are made for the
        /// game's shaders. Leaves the raid's state alone. Returns the model's object, or null.
        /// </summary>
        public static GameObject ApplyToMenuBody(PlayerBody body, string folder)
        {
            try
            {
                if (_mesh == null && !Load(folder))
                {
                    return null;
                }
                Dictionary<string, Transform> skeleton = body.SkeletonRootJoint.Bones;
                Transform[] bones = FindOrCreateBones(skeleton);
                if (bones == null)
                {
                    return null;
                }
                var holder = new GameObject("PulchraMenuModel");
                holder.layer = body.gameObject.layer;
                holder.transform.SetParent(body.transform, false);
                SkinnedMeshRenderer renderer = holder.AddComponent<SkinnedMeshRenderer>();
                renderer.sharedMesh = _mesh;
                renderer.sharedMaterials = MenuMaterials();
                renderer.bones = bones;
                renderer.rootBone = skeleton["Root_Joint/Base HumanPelvis"];
                renderer.updateWhenOffscreen = true;
                renderer.quality = SkinQuality.Bone4;
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.receiveShadows = true;
                body.gameObject.AddComponent<OriginalBodyHider>().Init(body);
                BackpackFit.Attach(body);
                EyewearFit.Attach(body);
                var shortener = body.gameObject.AddComponent<BoneShortener>();
                shortener.Init(skeleton, _boneFactors, _boneOffsets);
                body.gameObject.AddComponent<MenuShortenerDriver>().Shortener = shortener;
                SecondaryMotion.Attach(body.gameObject, body.transform);
                EyeBlink.Attach(renderer, null);
                return holder;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Menu model failed: {ex}");
                return null;
            }
        }

        private const float MenuGloss = 0.1f;
        private static Material[] _menuMaterials;
        private static float _menuMaterialsBrightness = -1f;

        /// <summary>Rebuilt when the brightness setting changes, so it can be tuned with F12 between visits.</summary>
        private static Material[] MenuMaterials()
        {
            float brightness = Plugin.MenuModelBrightness;
            if (_menuMaterials != null && Mathf.Approximately(brightness, _menuMaterialsBrightness))
            {
                return _menuMaterials;
            }
            _menuMaterialsBrightness = brightness;
            _menuMaterials = new Material[_materials.Length];
            for (int i = 0; i < _materials.Length; i++)
            {
                var material = new Material(_materials[i]);
                if (material.HasProperty("_Glossiness"))
                {
                    material.SetFloat("_Glossiness", MenuGloss);
                }
                if (material.HasProperty("_Color"))
                {
                    Color c = material.color;
                    material.color = new Color(c.r * brightness, c.g * brightness, c.b * brightness, c.a);
                }
                _menuMaterials[i] = material;
            }
            return _menuMaterials;
        }

        /// <summary>In the menu no player patch shortens the bones: this does it after the animation each frame.</summary>
        private class MenuShortenerDriver : MonoBehaviour
        {
            public BoneShortener Shortener;

            private void LateUpdate()
            {
                if (Shortener != null)
                {
                    Shortener.Apply(false);
                    Shortener.Apply(true);
                }
            }
        }

        /// <summary>
        /// Her bones on the EFT skeleton. Her own bones (tail, ears) are not on it: each is made under its parent at the
        /// rest offset the bind poses give, so until something animates it the mesh moves with the parent as before.
        /// Returns null when a bone is missing and cannot be made.
        /// </summary>
        private static Transform[] FindOrCreateBones(Dictionary<string, Transform> skeleton)
        {
            var bones = new Transform[_bonePaths.Length];
            var index = new Dictionary<string, int>();
            for (int i = 0; i < _bonePaths.Length; i++)
            {
                index[_bonePaths[i]] = i;
            }
            int created = 0;
            foreach (int i in Enumerable.Range(0, _bonePaths.Length).OrderBy(i => _bonePaths[i].Count(c => c == '/')))
            {
                string path = _bonePaths[i];
                if (skeleton.TryGetValue(path, out bones[i]))
                {
                    continue;
                }
                int slash = path.LastIndexOf('/');
                if (slash < 0 || !index.TryGetValue(path.Substring(0, slash), out int parent) || bones[parent] == null)
                {
                    Plugin.Log.LogError($"Model: no bone {path} on her skeleton; keeping the normal look");
                    return null;
                }
                string name = path.Substring(slash + 1);
                // A body the game reuses may still hold the bones made last time.
                Transform bone = bones[parent].Find(name);
                if (bone == null)
                {
                    bone = new GameObject(name).transform;
                    bone.SetParent(bones[parent], false);
                }
                Matrix4x4 local = _bindPoses[parent] * _bindPoses[i].inverse;
                bone.localPosition = local.GetColumn(3);
                bone.localRotation = local.rotation;
                bone.localScale = Vector3.one;
                bones[i] = bone;
                created++;
            }
            if (created > 0)
            {
                Plugin.Log.LogInfo($"Model: made {created} bones of her own");
            }
            return bones;
        }

        /// <summary>
        /// Her limbs and torso are narrower than the EFT man the colliders were sized for. The head is left alone:
        /// her anime head is larger than his.
        /// </summary>
        private static void ShrinkHitboxes(Player player)
        {
            float scale = Plugin.HitboxScale;
            int changed = 0;
            foreach (BodyPartCollider part in player.GetComponentsInChildren<BodyPartCollider>(true))
            {
                if (part.name.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }
                switch (part.GetComponent<Collider>())
                {
                    case BoxCollider box:
                        box.size *= scale;
                        changed++;
                        break;
                    case CapsuleCollider capsule:
                        capsule.radius *= scale;
                        capsule.height *= scale;
                        changed++;
                        break;
                    case SphereCollider sphere:
                        sphere.radius *= scale;
                        changed++;
                        break;
                }
            }
            Plugin.Log.LogInfo($"Hitboxes scaled by {scale}: {changed} colliders");
        }

        /// <summary>Her gear model is about to go back to the game's pool: the next to wear it must not wear it unseen.</summary>
        [HarmonyPatch(typeof(PlayerBody.SlotView), nameof(PlayerBody.SlotView.DestroyCurrentModel))]
        internal static class PooledGearPatch
        {
            [HarmonyPrefix]
            private static void Restore(PlayerBody ____playerBody, GameObject ____model)
            {
                if (____playerBody != null && ____model != null && ____playerBody.TryGetComponent(out OriginalBodyHider hider))
                {
                    hider.Restore(____model);
                }
                if (____model != null)
                {
                    BackpackFit.RestoreOn(____playerBody, ____model);
                    EyewearFit.RestoreOn(____playerBody, ____model);
                }
            }
        }

        private static bool _loadFailed;

        /// <summary>
        /// Reads her model file ahead, in the main menu, so the confirmation screen and the raid do not wait for it
        /// (it was read only when the confirmation screen showed her, user 2026-11-23).
        /// </summary>
        public static void Preload(string folder)
        {
            if (_mesh != null)
            {
                return;
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            bool loaded = Load(folder);
            Plugin.Log.LogInfo($"Model preloaded in the menu: {(loaded ? "yes" : "no")}, {watch.ElapsedMilliseconds} ms");
        }

        /// <summary>A broken file is tried once: every try would leave its textures behind.</summary>
        private static bool Load(string folder)
        {
            if (_loadFailed)
            {
                return false;
            }
            try
            {
                return Read(folder);
            }
            catch (Exception ex)
            {
                _loadFailed = true;
                Plugin.Log.LogError($"Model could not be read: {ex}");
                return false;
            }
        }

        private static bool Read(string folder)
        {
            string path = Path.Combine(folder, MeshFile);
            if (!File.Exists(path))
            {
                Plugin.Log.LogWarning($"Model file not found: {path}");
                return false;
            }

            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                // Version 3 adds bones of her own, which need no change in reading; version 4 adds blend shapes at the end.
                int version;
                if (new string(reader.ReadChars(4)) != "PLCH" || (version = reader.ReadInt32()) < 2 || version > 5)
                {
                    Plugin.Log.LogError("Model file has an unknown format");
                    return false;
                }

                int vertexCount = reader.ReadInt32();
                int boneCount = reader.ReadInt32();
                _bonePaths = new string[boneCount];
                var bindPoses = new Matrix4x4[boneCount];
                for (int i = 0; i < boneCount; i++)
                {
                    _bonePaths[i] = ReadString(reader);
                    bindPoses[i] = ReadMatrix(reader);
                }

                _boneFactors = new Dictionary<string, float>();
                int factorCount = reader.ReadInt32();
                for (int i = 0; i < factorCount; i++)
                {
                    string bonePath = ReadString(reader);
                    _boneFactors[bonePath] = reader.ReadSingle();
                }

                // Version 5: joints the user moved (the hideout rig), as offsets of each bone's place under its parent.
                _boneOffsets = new Dictionary<string, Vector3>();
                int offsetCount = version >= 5 ? reader.ReadInt32() : 0;
                for (int i = 0; i < offsetCount; i++)
                {
                    string bonePath = ReadString(reader);
                    _boneOffsets[bonePath] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                }

                var vertices = new Vector3[vertexCount];
                var normals = new Vector3[vertexCount];
                var uvs = new Vector2[vertexCount];
                var weights = new BoneWeight[vertexCount];
                for (int i = 0; i < vertexCount; i++)
                {
                    vertices[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                }
                for (int i = 0; i < vertexCount; i++)
                {
                    normals[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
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

                var submeshes = new Submesh[reader.ReadInt32()];
                for (int s = 0; s < submeshes.Length; s++)
                {
                    var submesh = new Submesh { Texture = ReadString(reader), Cutout = reader.ReadInt32() == 1 };
                    submesh.Triangles = new int[reader.ReadInt32()];
                    for (int i = 0; i < submesh.Triangles.Length; i++)
                    {
                        submesh.Triangles[i] = reader.ReadInt32();
                    }
                    submeshes[s] = submesh;
                }

                var shapes = new List<KeyValuePair<string, Vector3[]>>();
                int shapeCount = version >= 4 ? reader.ReadInt32() : 0;
                for (int s = 0; s < shapeCount; s++)
                {
                    string shapeName = ReadString(reader);
                    var offsets = new Vector3[vertexCount];
                    for (int i = 0; i < vertexCount; i++)
                    {
                        offsets[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    }
                    shapes.Add(new KeyValuePair<string, Vector3[]>(shapeName, offsets));
                }

                var mesh = new Mesh { name = "Pulchra", indexFormat = IndexFormat.UInt32 };
                mesh.vertices = vertices;
                mesh.normals = normals;
                mesh.uv = uvs;
                mesh.boneWeights = weights;
                mesh.bindposes = bindPoses;
                _bindPoses = bindPoses;
                mesh.subMeshCount = submeshes.Length;
                _materials = new Material[submeshes.Length];
                for (int s = 0; s < submeshes.Length; s++)
                {
                    mesh.SetTriangles(submeshes[s].Triangles, s);
                    _materials[s] = CreateMaterial(folder, submeshes[s]);
                }
                mesh.RecalculateTangents();
                foreach (KeyValuePair<string, Vector3[]> shape in shapes)
                {
                    mesh.AddBlendShapeFrame(shape.Key, 100f, shape.Value, null, null);
                }
                // Read now: the mesh is made unreadable below.
                EyeBlink.ShapeIndex = mesh.GetBlendShapeIndex(EyeBlink.ShapeName);
                mesh.bounds = new Bounds(Vector3.zero, BoundsSize);
                mesh.UploadMeshData(true);
                Plugin.Log.LogInfo($"Model file version {version}: {shapes.Count} blend shapes{(EyeBlink.ShapeIndex >= 0 ? ", she blinks" : ", no blink shape")}");
                _mesh = mesh;
            }
            return true;
        }

        private static Material CreateMaterial(string folder, Submesh submesh)
        {
            Shader shader = Shader.Find("Standard");
            if (shader == null)
            {
                throw new InvalidOperationException("Standard shader is not available");
            }
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            if (!texture.LoadImage(File.ReadAllBytes(Path.Combine(folder, submesh.Texture)), true))
            {
                Plugin.Log.LogWarning($"Model texture {submesh.Texture} is not a picture");
            }
            texture.name = submesh.Texture;

            var material = new Material(shader) { mainTexture = texture };
            material.SetFloat("_Glossiness", Smoothness);
            material.SetFloat("_Metallic", 0f);
            if (submesh.Cutout)
            {
                material.SetFloat("_Mode", 1f);
                material.SetFloat("_Cutoff", CutoutThreshold);
                material.EnableKeyword("_ALPHATEST_ON");
                material.renderQueue = AlphaTestQueue;
            }
            return material;
        }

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

        /// <summary>
        /// Shrinks her skeleton to the model's size around her player's LateUpdate, which places the weapon and solves
        /// arm IK. The torso goes first, so the weapon and arms are placed for her real shoulder height. The fingers go
        /// last, after hand posing has set their rotations. All of it runs before Unity's skinning.
        /// Animation may rewrite a bone's position, so each bone remembers what was last written to tell a fresh pose
        /// from its own.
        /// </summary>
        private class BoneShortener : MonoBehaviour
        {
            private class Entry
            {
                public Transform Bone;
                public float Factor;
                public Vector3 Offset;
                public Vector3 Original;
                public Vector3 Written;
                public bool IsFinger;
            }

            private readonly List<Entry> _entries = new List<Entry>();

            public void Init(Dictionary<string, Transform> skeleton, Dictionary<string, float> factors, Dictionary<string, Vector3> offsets)
            {
                foreach (string path in factors.Keys.Union(offsets.Keys))
                {
                    if (skeleton.TryGetValue(path, out Transform bone))
                    {
                        _entries.Add(new Entry
                        {
                            Bone = bone,
                            Factor = factors.TryGetValue(path, out float factor) ? factor : 1f,
                            Offset = offsets.TryGetValue(path, out Vector3 offset) ? offset : Vector3.zero,
                            Original = bone.localPosition,
                            Written = bone.localPosition,
                            IsFinger = path.Contains("Digit")
                        });
                    }
                    else
                    {
                        Plugin.Log.LogWarning($"Model: cannot shorten missing bone {path}");
                    }
                }
                if (offsets.Count > 0)
                {
                    Plugin.Log.LogInfo($"Model: {offsets.Count} joints moved as in the hideout rig");
                }
            }

            public void Apply(bool fingers)
            {
                foreach (Entry entry in _entries)
                {
                    if (entry.Bone == null || entry.IsFinger != fingers)
                    {
                        continue;
                    }
                    Vector3 current = entry.Bone.localPosition;
                    if (current != entry.Written)
                    {
                        entry.Original = current;
                    }
                    entry.Written = entry.Original * entry.Factor + entry.Offset;
                    entry.Bone.localPosition = entry.Written;
                }
            }
        }

        /// <summary>
        /// Keeps the EFT skins and the worn gear invisible. The game can switch skins back on and creates gear
        /// models asynchronously, so this repeats. Gear stays worn: armour still protects her and can be looted.
        /// </summary>
        private class OriginalBodyHider : MonoBehaviour
        {
            private const float IntervalSeconds = 0.5f;

            private static readonly EquipmentSlot[] HiddenGear =
            {
                EquipmentSlot.Headwear,
                EquipmentSlot.Eyewear,
                EquipmentSlot.FaceCover,
                EquipmentSlot.Earpiece,
                EquipmentSlot.ArmorVest,
                EquipmentSlot.TacticalVest
            };

            private PlayerBody _body;
            private float _nextAt;
            private readonly HashSet<Renderer> _hidden = new HashSet<Renderer>();

            /// <summary>Gear models are pooled and come back as they were left: what was hidden here must be shown before it goes.</summary>
            public void Restore(GameObject model)
            {
                foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
                {
                    if (_hidden.Remove(renderer))
                    {
                        renderer.enabled = true;
                    }
                }
            }

            public void Init(PlayerBody body)
            {
                _body = body;
                HideAll();
            }

            private void Update()
            {
                if (Time.time >= _nextAt)
                {
                    _nextAt = Time.time + IntervalSeconds;
                    HideAll();
                }
            }

            private void HideAll()
            {
                foreach (LoddedSkin skin in _body.BodySkins.Values)
                {
                    if (skin != null)
                    {
                        skin.EnableRenderers(false);
                    }
                }
                foreach (EquipmentSlot slot in HiddenGear)
                {
                    if (!_body.SlotViews.TryGetByKey(slot, out PlayerBody.SlotView view))
                    {
                        continue;
                    }
                    if (slot == EquipmentSlot.Eyewear && EyewearFit.HasFit(view.Model))
                    {
                        continue; // placed on her head
                    }
                    foreach (Renderer renderer in view.Renderers)
                    {
                        if (renderer != null && renderer.enabled)
                        {
                            _hidden.Add(renderer);
                            renderer.enabled = false;
                        }
                    }
                }
            }
        }
    }
}
