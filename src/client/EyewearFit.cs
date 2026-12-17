using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Her glasses, placed on her head. The game hangs the whole glasses model on the head bone at a fixed pose made for
    /// the EFT man's head, so on her they are hidden, unless eyewear/ holds a file for them (named after their first
    /// nearest-detail mesh, .fit, from tools/read_eyewear_fit.py): then they are shown, moved, turned and scaled as it says.
    /// </summary>
    internal class EyewearFit : MonoBehaviour
    {
        private const string Folder = "eyewear";

        private struct Fit
        {
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;
        }

        // Read once per mesh name; null when there is no usable file.
        private static readonly Dictionary<string, Fit?> Files = new Dictionary<string, Fit?>();

        private PlayerBody _body;
        private readonly HashSet<GameObject> _placed = new HashSet<GameObject>();

        public static void Attach(PlayerBody body)
        {
            if (!body.TryGetComponent(out EyewearFit fit))
            {
                fit = body.gameObject.AddComponent<EyewearFit>();
            }
            fit._body = body;
        }

        public static void RestoreOn(PlayerBody body, GameObject model)
        {
            if (body != null && body.TryGetComponent(out EyewearFit fit))
            {
                fit.Restore(model);
            }
        }

        /// <summary>Whether these glasses have a place on her: only then are they shown.</summary>
        public static bool HasFit(GameObject model) => model != null && Find(model) != null;

        /// <summary>
        /// Her raid model's head bone (where fits are made) as seen from her hideout model's head bone (Bip001 Head): the
        /// two share her face, at 0.909 of the size here. From tools/eyewear_hideout_offset.py; again if a model changes.
        /// </summary>
        private static readonly Matrix4x4 HideoutHead = Matrix4x4.TRS(
            new Vector3(-0.050732f, -0.000001f, 0.004906f),
            new Quaternion(0.0340753f, 0.7062686f, 0.7063021f, -0.0340728f).normalized,
            new Vector3(0.908951f, 0.908951f, 0.908951f));

        /// <summary>Places these glasses under her hideout model's head bone. False when they have no place on her.</summary>
        public static bool PlaceInHideout(GameObject model)
        {
            Fit? found = model != null ? Find(model) : null;
            if (found == null)
            {
                return false;
            }
            Fit fit = found.Value;
            Matrix4x4 local = HideoutHead * Matrix4x4.TRS(fit.Position, fit.Rotation, fit.Scale);
            Transform t = model.transform;
            t.localPosition = local.GetColumn(3);
            t.localRotation = local.rotation;
            t.localScale = local.lossyScale;
            return true;
        }

        // Late: the game places the model when it is put on, in its own update.
        private void LateUpdate()
        {
            if (_body == null || !_body.SlotViews.TryGetByKey(EquipmentSlot.Eyewear, out PlayerBody.SlotView view))
            {
                return;
            }
            GameObject model = view.Model;
            if (model == null)
            {
                return;
            }
            Fit? found = Find(model);
            if (found == null)
            {
                return;
            }
            Fit fit = found.Value;
            Transform t = model.transform;
            if (t.localPosition != fit.Position || t.localRotation != fit.Rotation || t.localScale != fit.Scale)
            {
                t.localPosition = fit.Position;
                t.localRotation = fit.Rotation;
                t.localScale = fit.Scale;
            }
            _placed.Add(model);
        }

        /// <summary>The model goes back to the game's pool, which resets its scale too; done here as well, for a model not yet back.</summary>
        public void Restore(GameObject model)
        {
            if (_placed.Remove(model) && model != null)
            {
                model.transform.localScale = Vector3.one;
            }
        }

        private void OnDestroy()
        {
            foreach (GameObject model in _placed)
            {
                if (model != null)
                {
                    model.transform.localScale = Vector3.one;
                }
            }
            _placed.Clear();
        }

        // A model's glasses never change: what it found is kept by the model's instance.
        private static readonly Dictionary<int, Fit?> ByModel = new Dictionary<int, Fit?>();

        private static Fit? Find(GameObject model)
        {
            int id = model.GetInstanceID();
            if (!ByModel.TryGetValue(id, out Fit? found))
            {
                found = Search(model);
                ByModel[id] = found;
            }
            return found;
        }

        // Named as tools/extract_eyewear.py names the file: the first nearest-detail (LOD0) mesh object, in hierarchy order,
        // by its base mesh. Only that name: a mesh shared with other glasses must not bring their place.
        private static Fit? Search(GameObject model)
        {
            // Burnice's glasses are placed over the Crossbow, so they sit on her by the Crossbow's fit.
            string original = BerniGlasses.OriginalMeshOf(model);
            if (original != null)
            {
                return Get(original);
            }
            foreach (MeshFilter filter in model.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.GetComponent<MeshRenderer>() == null
                    || filter.gameObject.name.IndexOf("lod0", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                CustomItem custom = filter.GetComponents<CustomItem>().FirstOrDefault(c => c._meshFilter == filter)
                    ?? model.GetComponentsInChildren<CustomItem>(true).FirstOrDefault(c => c._meshFilter == filter);
                Mesh mesh = custom != null && custom._data.Base != null ? custom._data.Base : filter.sharedMesh;
                return mesh != null ? Get(mesh.name) : null;
            }
            return null;
        }

        private static Fit? Get(string mesh)
        {
            if (Files.TryGetValue(mesh, out Fit? known))
            {
                return known;
            }
            Fit? made = null;
            string path = Path.Combine(Path.GetDirectoryName(Plugin.ModelFolder), Folder, mesh + ".fit");
            if (File.Exists(path))
            {
                try
                {
                    made = Read(path);
                    Plugin.Log.LogInfo($"Eyewear fit: {mesh} from {path}");
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"Eyewear fit {path} failed: {ex.Message}");
                }
            }
            Files[mesh] = made;
            return made;
        }

        private static Fit Read(string path)
        {
            string[] lines = File.ReadAllLines(path);
            if (lines.Length < 4 || lines[0].Trim() != "EWFIT 1")
            {
                throw new InvalidDataException("not an eyewear fit file of version 1");
            }
            var values = new Dictionary<string, float[]>();
            for (int i = 1; i < lines.Length; i++)
            {
                string[] parts = lines[i].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    continue;
                }
                var numbers = new float[parts.Length - 1];
                for (int k = 1; k < parts.Length; k++)
                {
                    numbers[k - 1] = float.Parse(parts[k], CultureInfo.InvariantCulture);
                }
                values[parts[0]] = numbers;
            }
            float[] p = values["position"], r = values["rotation"], s = values["scale"];
            return new Fit
            {
                Position = new Vector3(p[0], p[1], p[2]),
                Rotation = new Quaternion(r[0], r[1], r[2], r[3]).normalized,
                Scale = new Vector3(s[0], s[1], s[2])
            };
        }
    }
}
