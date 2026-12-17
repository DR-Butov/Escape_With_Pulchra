using System;
using BepInEx;
using EFT;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;
using HarmonyLib;

namespace PulchraCompanion.Fika
{
    /// <summary>
    /// Fika co-op for Escape With Pulchra (user, 2026-11-28): every player has Fika and this mod. She spawns only in the
    /// host's game, as Fika's own bot, and takes orders from the host's player only. The host tells the other games
    /// which body is hers, so they put her model on it, and sends each line she says and each voice clip she plays.
    /// Her raid's end is caught on Fika's game class. Everything else lives in the main mod (CoopBridge).
    /// </summary>
    [BepInPlugin("pulchra.companion.fika", "Escape With Pulchra - Fika", "0.74.4")]
    [BepInDependency("com.fika.core")]
    [BepInDependency("pulchra.companion")]
    public class FikaSupport : BaseUnityPlugin
    {
        private static IFikaNetworkManager _manager;

        private void Awake()
        {
            CoopBridge.FikaLoaded = true;
            CoopBridge.IsHeadless = () => FikaBackendUtils.IsHeadless;
            CoopBridge.IsClient = () => FikaBackendUtils.IsClient;
            CoopBridge.SendHer = SendHer;
            CoopBridge.SendLine = SendLine;
            FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(OnManagerCreated);
            FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerDestroyedEvent>(OnManagerDestroyed);
            new Harmony("pulchra.companion.fika").PatchAll(typeof(FikaSupport).Assembly);
            Logger.LogInfo("Fika support loaded: she spawns with the host, the others see and hear her");
        }

        private static void OnManagerCreated(FikaNetworkManagerCreatedEvent e)
        {
            _manager = e.Manager;
            _manager.RegisterPacket<HerPacket>(packet => CoopBridge.ReceiveHer(packet.ProfileId));
            _manager.RegisterPacket<HerLinePacket>(packet => CoopBridge.ReceiveLine(packet.Text, packet.Clip));
        }

        private static void OnManagerDestroyed(FikaNetworkManagerDestroyedEvent e)
        {
            if (ReferenceEquals(_manager, e.Manager))
            {
                _manager = null;
            }
        }

        // Only the host has her bot, so only the host sends; a server's send goes to every other player.
        private static void SendHer(string profileId)
        {
            if (_manager == null || !FikaBackendUtils.IsServer)
            {
                return;
            }
            var packet = new HerPacket { ProfileId = profileId };
            _manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: true);
        }

        private static void SendLine(string text, string clip)
        {
            if (_manager == null || !FikaBackendUtils.IsServer)
            {
                return;
            }
            var packet = new HerLinePacket { Text = text ?? "", Clip = clip ?? "" };
            _manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: true);
        }
    }

    /// <summary>Which profile is the host's companion.</summary>
    public class HerPacket : INetSerializable
    {
        public string ProfileId;

        public void Serialize(NetDataWriter writer) => writer.Put(ProfileId);

        public void Deserialize(NetDataReader reader) => ProfileId = reader.GetString();
    }

    /// <summary>A line she said (may be empty) and the voice clip played (may be empty), as the host's game chose them.</summary>
    public class HerLinePacket : INetSerializable
    {
        public string Text;
        public string Clip;

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(Text);
            writer.Put(Clip);
        }

        public void Deserialize(NetDataReader reader)
        {
            Text = reader.GetString();
            Clip = reader.GetString();
        }
    }

    /// <summary>Fika's raid ends in its own game class, which never passes LocalGame.Stop: her gear and health are kept here.</summary>
    [HarmonyPatch(typeof(CoopGame), nameof(CoopGame.Stop))]
    internal static class RaidEndPatch
    {
        [HarmonyPrefix]
        private static void Prefix(CoopGame __instance, string profileId, ExitStatus exitStatus)
        {
            try
            {
                CoopBridge.RaidEnding(__instance.Status, profileId, exitStatus);
            }
            catch (Exception ex)
            {
                BepInEx.Logging.Logger.CreateLogSource("Pulchra Fika").LogError($"Her raid end failed: {ex}");
            }
        }
    }

    /// <summary>Other players' bodies have their own late update in Fika, so her proportions are kept on it.</summary>
    [HarmonyPatch(typeof(ObservedPlayer), nameof(ObservedPlayer.LateUpdate))]
    internal static class ObservedBonesPatch
    {
        [HarmonyPrefix]
        private static void Torso(ObservedPlayer __instance) => CoopBridge.ShortenBones(__instance, fingers: false);

        [HarmonyPostfix]
        private static void Fingers(ObservedPlayer __instance) => CoopBridge.ShortenBones(__instance, fingers: true);
    }
}
