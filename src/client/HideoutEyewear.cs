using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.AssetsManager;
using EFT.CameraControl;
using EFT.InventoryLogic;
using SPT.Reflection.Utils;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// In the hideout she wears the glasses from her gear (Hideout / Show her glasses), placed as in the raid
    /// (<see cref="EyewearFit"/>), on her hideout model's head. Glasses without a place on her are not shown. The model
    /// comes from the game's pool and goes back to it as it was.
    /// </summary>
    internal class HideoutEyewear : MonoBehaviour
    {
        private const float CheckSeconds = 1f;

        private Transform _head;
        private int _layer;
        private GameObject _model;
        private string _wanted;
        private bool _loading;
        private float _nextCheckAt;
        private readonly List<Collider> _disabled = new List<Collider>();
        private readonly Dictionary<GameObject, int> _layers = new Dictionary<GameObject, int>();

        public static HideoutEyewear Attach(GameObject her, Transform head)
        {
            if (head == null)
            {
                Plugin.Log.LogWarning("Hideout glasses: no head bone");
                return null;
            }
            var eyewear = her.AddComponent<HideoutEyewear>();
            eyewear._head = head;
            eyewear._layer = her.GetComponentInChildren<SkinnedMeshRenderer>()?.gameObject.layer ?? her.layer;
            return eyewear;
        }

        private void Update()
        {
            if (_loading || Time.time < _nextCheckAt)
            {
                return;
            }
            _nextCheckAt = Time.time + CheckSeconds;
            Item item = Plugin.HideoutGlasses.Value ? WornGlasses() : null;
            string id = item?.Id.ToString();
            if (id == _wanted)
            {
                return;
            }
            Remove();
            _wanted = id;
            if (item != null)
            {
                Load(item, id);
            }
        }

        private static Item WornGlasses()
        {
            Profile profile = ClientAppUtils.GetMainApp()?.Session?.Profile;
            InventoryEquipment gear = GearProbe.Find(profile?.Inventory);
            return gear?.GetSlot(EquipmentSlot.Eyewear)?.ContainedItem;
        }

        private async void Load(Item item, string id)
        {
            _loading = true;
            GameObject model = null;
            try
            {
                ObjectsFactory factory = Singleton<ObjectsFactory>.Instance;
                await factory.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Local,
                    item.Template.AllResources.ToArray(), JobYieldPriority.General, null, ObjectsFactory.DefaultCancellationToken);
                model = await factory.CreateItemAsync(item, ECameraType.Default, null, false, JobYieldPriority.General, CancellationToken.None);
                // Left the hideout, or she changed glasses, meanwhile.
                if (this == null || _head == null || _wanted != id || model == null)
                {
                    if (model != null)
                    {
                        AssetPoolObject.ReturnToPool(model);
                    }
                    return;
                }
                model.transform.SetParent(_head, false);
                if (!EyewearFit.PlaceInHideout(model))
                {
                    // Kept as wanted: not loaded again until she changes glasses.
                    AssetPoolObject.ReturnToPool(model);
                    Plugin.Log.LogInfo($"Hideout glasses: {item.Template.Name} have no place on her, not shown");
                    return;
                }
                foreach (Collider collider in model.GetComponentsInChildren<Collider>(true).Where(c => c.enabled))
                {
                    collider.enabled = false;
                    _disabled.Add(collider);
                }
                foreach (Transform t in model.GetComponentsInChildren<Transform>(true))
                {
                    _layers[t.gameObject] = t.gameObject.layer;
                    t.gameObject.layer = _layer;
                }
                model.SetActive(true);
                _model = model;
                Plugin.Log.LogInfo($"Hideout glasses: {item.Template.Name} on her");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Hideout glasses could not be shown: {ex.Message}");
                if (model != null && model != _model)
                {
                    AssetPoolObject.ReturnToPool(model);
                }
            }
            finally
            {
                _loading = false;
            }
        }

        /// <summary>The glasses go back to the game's pool as they came. Called before her model is destroyed.</summary>
        public void Remove()
        {
            // A load still running sees this and gives its model back instead of putting it on her.
            _wanted = null;
            if (_model == null)
            {
                _disabled.Clear();
                _layers.Clear();
                return;
            }
            foreach (Collider collider in _disabled.Where(c => c != null))
            {
                collider.enabled = true;
            }
            foreach (KeyValuePair<GameObject, int> pair in _layers.Where(p => p.Key != null))
            {
                pair.Key.layer = pair.Value;
            }
            _disabled.Clear();
            _layers.Clear();
            AssetPoolObject.ReturnToPool(_model);
            _model = null;
        }
    }
}
