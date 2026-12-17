using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace PulchraCompanion
{
    /// <summary>
    /// Her gear panel shows her silhouette (the user's ui/silhouette_inventory.png) instead of the human one drawn behind
    /// the equipment slots, both in her gear window and when her gear is opened in a raid. The human silhouette is a picture
    /// in the panel's prefab, not a field, so it is found by its sprite's or object's name. The first time, every picture
    /// under the panel is logged, so a wrong guess shows in the log. Other people's gear gets the original back.
    /// </summary>
    [HarmonyPatch]
    internal static class EquipmentSilhouette
    {
        // Not "body": the armour slot's empty picture is "Bodyarmor" and took her silhouette (user, 2026-11-20).
        private static readonly string[] Hints = { "silhouette", "character", "human", "man_", "figure" };
        private static readonly Dictionary<Image, (Sprite Sprite, bool PreserveAspect)> Originals =
            new Dictionary<Image, (Sprite Sprite, bool PreserveAspect)>();
        private static Sprite _hers;
        private static bool _logged;

        [HarmonyPatch(typeof(EquipmentTab), nameof(EquipmentTab.Show))]
        [HarmonyPostfix]
        private static void Shown(EquipmentTab __instance, InventoryEquipment equipment)
        {
            try
            {
                bool hers = IsHers(equipment);
                List<Image> pictures = __instance.GetComponentsInChildren<Image>(true).ToList();
                LogOnce(pictures);
                foreach (Image gone in Originals.Keys.Where(p => p == null).ToList())
                {
                    Originals.Remove(gone);
                }
                foreach (Image picture in pictures.Where(IsSilhouette))
                {
                    if (hers)
                    {
                        Sprite sprite = HerSprite();
                        if (sprite == null)
                        {
                            return;
                        }
                        if (!Originals.ContainsKey(picture))
                        {
                            Originals[picture] = (picture.sprite, picture.preserveAspect);
                        }
                        picture.sprite = sprite;
                        picture.preserveAspect = true;
                    }
                    else if (Originals.TryGetValue(picture, out var original))
                    {
                        picture.sprite = original.Sprite;
                        picture.preserveAspect = original.PreserveAspect;
                        Originals.Remove(picture);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Equipment silhouette failed: {ex.Message}");
            }
        }

        private static bool IsHers(InventoryEquipment equipment)
        {
            if (equipment == null)
            {
                return false;
            }
            if (CompanionGearScreen.IsOpen && equipment == CompanionGearScreen.Gear)
            {
                return true;
            }
            return Companion.Bot?.GetPlayer?.Inventory?.Equipment == equipment;
        }

        private static bool IsSilhouette(Image picture)
        {
            if (picture == null)
            {
                return false;
            }
            string sprite = (Originals.TryGetValue(picture, out var original) ? original.Sprite : picture.sprite)?.name?.ToLowerInvariant() ?? "";
            string name = picture.name.ToLowerInvariant();
            // A slot's own picture of what goes in it, never the figure behind the slots.
            if (name == "backimage")
            {
                return false;
            }
            return Hints.Any(h => sprite.Contains(h) || name.Contains(h));
        }

        private static Sprite HerSprite()
        {
            if (_hers == null)
            {
                Texture2D texture = UiImages.Get(UiImages.InventorySilhouette);
                if (texture != null)
                {
                    _hers = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f);
                    _hers.name = "pulchra_silhouette";
                }
            }
            return _hers;
        }

        private static void LogOnce(List<Image> pictures)
        {
            if (_logged)
            {
                return;
            }
            _logged = true;
            var text = new StringBuilder($"Equipment silhouette: {pictures.Count} pictures in the gear panel");
            foreach (Image picture in pictures.Where(p => p.sprite != null))
            {
                RectTransform rect = picture.rectTransform;
                text.Append($"\n  {picture.name}: sprite '{picture.sprite.name}', {rect.rect.width:F0}x{rect.rect.height:F0}{(IsSilhouette(picture) ? "  <- silhouette" : "")}");
            }
            Plugin.Log.LogInfo(text.ToString());
        }
    }
}
