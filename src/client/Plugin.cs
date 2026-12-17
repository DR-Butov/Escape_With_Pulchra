using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>Read by name by the configuration manager (F12). Not shown there, but still saved in the file.</summary>
    internal sealed class ConfigurationManagerAttributes
    {
        public bool? Browsable;
    }

    [BepInPlugin("pulchra.companion", "Escape With Pulchra", "0.76.0")]
    [BepInDependency("xyz.drakia.bigbrain")]
    [BepInDependency("me.sol.sain", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.chazut.orbit", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.mpstark.dynamicmaps", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("ekky.raidreview", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("xyz.pit.fireteam", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        // Above SAIN combat (20, 22) and extract (24); FollowLayer steps aside while she is actually fighting.
        // Below SAIN's flashed (85) and avoid-threat (80) reactions.
        private const int FollowLayerPriority = 26;
        private const int FallbackLayerPriority = 19;

        private static readonly List<string> PmcBrains = new List<string> { "PMC", "PmcUsec", "PmcBear" };
        private static readonly List<WildSpawnType> PmcRoles = new List<WildSpawnType> { WildSpawnType.pmcUSEC, WildSpawnType.pmcBEAR };

        internal static ManualLogSource Log;
        internal static ConfigEntry<KeyCode> MenuKey;
        internal static ConfigEntry<float> EngageDistance;
        internal static ConfigEntry<bool> AutoLoot;
        internal static ConfigEntry<bool> TakeAlong;
        internal static ConfigEntry<bool> HideoutGlasses;
        // Fixed since 0.50.0 at the values the user had set.
        internal const float MenuModelBrightness = 1.5f;
        internal const float HitboxScale = 0.85f;
        // Her health panel in her gear window: folded to its title until clicked; remembered until the game closes.
        internal static bool HealthPanelCollapsed = true;
        internal static ConfigEntry<float> VoiceVolume;
        internal static ConfigEntry<bool> RandomGearAfterDeath;
        internal static ConfigEntry<bool> FreeAmmo;
        internal static ConfigEntry<KeyCode> HideoutSpotKey;
        internal static ConfigEntry<KeyCode> HideoutNavMeshKey;
        internal static bool SainLoaded;
        internal static string ModelFolder;
        internal static ConfigEntry<bool> TestEnemyKey;
        internal static ConfigEntry<bool> InvulnerablePlayer;
        internal static ConfigEntry<bool> InvulnerableCompanion;

        private void Awake()
        {
            Log = Logger;

            MenuKey = Config.Bind("Controls", "Order menu key", KeyCode.J, "Opens the order menu. J has no default binding in Tarkov.");
            EngageDistance = Config.Bind("AI", "Engage distance while following", 80f, "While following, she only starts a fight with enemies closer than this many metres, or when she is hit.");
            AutoLoot = Config.Bind("AI", "Search bodies and containers on her own", true, new ConfigDescription("When things are quiet, she searches anything close to both of you. Switched from the order menu.", null, new ConfigurationManagerAttributes { Browsable = false }));
            TakeAlong = Config.Bind("General", "Take her into the raid", true, new ConfigDescription("Switched on the raid's confirmation screen.", null, new ConfigurationManagerAttributes { Browsable = false }));
            TestEnemyKey = Config.Bind("Debug", "Enable test enemy key", false, "F9 spawns a hostile scav near the player, F10 stands her in front of the camera, F11 makes her walk to the player and vault, F6 makes her crouch and walk to the player. For testing.");
            InvulnerablePlayer = Config.Bind("Debug", "Invulnerable player", false, "The player takes no damage. For testing, so a stray bullet does not end the raid.");

            InvulnerableCompanion = Config.Bind("Debug", "Invulnerable companion", false, "She takes no damage. For testing orders without her dying first.");

            VoiceVolume = Config.Bind("Audio", "Voice volume", 1f, new ConfigDescription("Loudness of her voice.", new AcceptableValueRange<float>(0f, 1f)));

            RandomGearAfterDeath = Config.Bind("Gear", "Random gear after her death", false, "After she dies, she gets a new random set instead of an empty gear window.");

            FreeAmmo = Config.Bind("Gear", "Free ammunition", false, "The game tops up her ammunition as it does for other bots, so nothing she fires is used up.");

            HideoutSpotKey = Config.Bind("Hideout", "Spot key", KeyCode.F7, "In the hideout: logs where the player stands and faces, against the nearest built area, and moves her there. For measuring her spots.");
            HideoutNavMeshKey = Config.Bind("Hideout", "Navmesh view key", KeyCode.F8, "In the hideout: shows or hides the navmesh built for her, with her path to the point the player looks at.");
            HideoutGlasses = Config.Bind("Hideout", "Show her glasses", true, "In the hideout: she wears the glasses from her gear, if they have a place on her (eyewear folder, from the eyewear scene).");

            string pluginFolder = Path.GetDirectoryName(Info.Location);
            ModelFolder = Path.Combine(pluginFolder, "model");
            Loc.Init(pluginFolder);
            CompanionLines.Load(pluginFolder);
            StartCoroutine(CompanionVoice.LoadAll(Path.Combine(pluginFolder, "voice")));

            var harmony = new Harmony("pulchra.companion");
            harmony.PatchAll(typeof(HostilityPatches));
            harmony.PatchAll(typeof(CombatLogPatches));
            harmony.PatchAll(typeof(NoExfil));
            harmony.PatchAll(typeof(BerniGlasses));
            harmony.PatchAll(typeof(HideoutPetPatch));
            harmony.PatchAll(typeof(InputPatches));
            harmony.PatchAll(typeof(TestPatches));
            harmony.PatchAll(typeof(NavMeshHold));
            harmony.PatchAll(typeof(VisibilityPatch));
            harmony.PatchAll(typeof(BoneShorteningPatch));
            harmony.PatchAll(typeof(SharedInventoryPatches));
            harmony.PatchAll(typeof(BotVoicePatches));
            harmony.PatchAll(typeof(SituationPatches));
            harmony.PatchAll(typeof(CompanionGearScreen));
            harmony.PatchAll(typeof(InsuranceTabs));
            harmony.PatchAll(typeof(MenuCompanionPreview));
            harmony.PatchAll(typeof(DogtagSkin));
            harmony.PatchAll(typeof(EquipmentSilhouette));
            harmony.PatchAll(typeof(HerInsurance));
            harmony.PatchAll(typeof(CompanionModel.PooledGearPatch));
            OrbitCompat.TryPatch(harmony);
            ModCompat.TryPatch(harmony);
            PitFireTeamCompat.TryPatch(harmony);
            if (BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("me.sol.sain"))
            {
                SainLoaded = true;
                try
                {
                    SainPersonality.Apply(harmony);
                    Log.LogInfo("SAIN patches applied");
                }
                catch (System.Exception ex)
                {
                    // Another version of SAIN: she does without, rather than not at all.
                    Log.LogError($"SAIN patches failed: {ex}");
                }
            }

            BrainManager.AddCustomLayer(typeof(FollowLayer), PmcBrains, FollowLayerPriority, PmcRoles);
            BrainManager.AddCustomLayer(typeof(FollowFallbackLayer), PmcBrains, FallbackLayerPriority, PmcRoles);

            gameObject.AddComponent<CompanionDirector>();
            gameObject.AddComponent<CompanionUi>();
            gameObject.AddComponent<CompanionHealthTab>();
            gameObject.AddComponent<MenuHealthPanel>();
            gameObject.AddComponent<HideoutCompanion>();
            Log.LogInfo("Escape With Pulchra loaded");
        }
    }
}
