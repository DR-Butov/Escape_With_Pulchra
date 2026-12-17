using System;
using System.Diagnostics;
using System.Linq;
using Comfort.Common;
using Diz.DependencyManager;
using Diz.Resources;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using SPT.Reflection.Utils;

namespace PulchraCompanion
{
    /// <summary>
    /// Keeps the asset bundles of her menu body (her gear's models, the menu body) loaded while the player is in the
    /// menus, so the confirmation screen shows her at once: loading them there took 4.6 s, while the player's own were
    /// already loaded (user, 2026-11-23). Retained again when her visible gear changes, released when a raid or the
    /// hideout loads.
    /// </summary>
    internal static class HerMenuBundles
    {
        private static DependencyGraph<IEasyBundle>.Token _token;
        private static string _key;
        private static bool _loading;

        public static async void Keep()
        {
            if (_loading)
            {
                return;
            }
            try
            {
                Profile profile = ClientAppUtils.GetMainApp()?.Session?.Profile;
                InventoryEquipment gear = GearProbe.Find(profile?.Inventory);
                CustomizationSolver solver = Singleton<CustomizationSolver>.Instantiated ? Singleton<CustomizationSolver>.Instance : null;
                if (profile == null || gear == null || solver == null || !Singleton<IEasyAssets>.Instantiated)
                {
                    return;
                }
                string key = string.Join(",", gear.GetAllVisibleItems().Select(i => i.Prefab?.path).Where(p => !string.IsNullOrEmpty(p)).OrderBy(p => p));
                if (_token != null && key == _key)
                {
                    return;
                }
                _loading = true;
                var visual = new PlayerVisualRepresentation(profile.GetVisualEquipmentState(false).Info, profile.Customization, gear);
                var watch = Stopwatch.StartNew();
                DependencyGraph<IEasyBundle>.Token token = await PlayerModelLoader.LoadBundles(visual, null,
                    ThirdPersonCustomizationFilter.Default.FilterCustomization(visual.Customization), solver);
                // Left the menus meanwhile: not kept.
                if (Singleton<GameWorld>.Instance != null)
                {
                    token.Release();
                    return;
                }
                _token?.Release();
                _token = token;
                _key = key;
                Plugin.Log.LogInfo($"Menu: her body's bundles kept loaded, {watch.ElapsedMilliseconds} ms");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Menu: her body's bundles could not be loaded ahead: {ex.Message}");
            }
            finally
            {
                _loading = false;
            }
        }

        public static void Release()
        {
            if (_token == null)
            {
                return;
            }
            _token.Release();
            _token = null;
            _key = null;
            Plugin.Log.LogInfo("Menu: her body's bundles released for the raid");
        }
    }
}
