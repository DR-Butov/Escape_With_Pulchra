using System;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// What Fika co-op needs from this mod, kept free of Fika itself: PulchraCompanion.Fika.dll, loaded only with
    /// Fika, fills the send hooks and calls the receive side. She spawns only in the host's game and takes orders from
    /// the host's player only (user, 2026-11-28); the other players see her model and hear and read her lines.
    /// Without Fika nothing here does anything.
    /// </summary>
    public static class CoopBridge
    {
        private const float ResendSeconds = 5f;

        /// <summary>Set by the Fika module when it loads.</summary>
        public static bool FikaLoaded;
        /// <summary>This game is a Fika headless host: no player of its own, so no companion.</summary>
        public static Func<bool> IsHeadless;
        /// <summary>
        /// This game joined another player's raid. The game's bot game singleton is never released, so after a raid
        /// hosted here (a solo Fika raid too) a client still finds the old one, and must not spawn her from it.
        /// </summary>
        public static Func<bool> IsClient;
        /// <summary>Host to every other player: her profile id, so their games know which body is hers.</summary>
        public static Action<string> SendHer;
        /// <summary>Host to every other player: a line she said (or null) and the voice clip played (or null).</summary>
        public static Action<string, string> SendLine;

        /// <summary>In another player's game: her body there, once found.</summary>
        public static Player RemotePlayer { get; private set; }

        private static string _remoteProfileId;
        private static bool _remoteModelTried;
        private static float _nextResendAt;

        internal static bool Headless => IsHeadless != null && IsHeadless();

        /// <summary>She is not this game's: a Fika client, or a headless host.</summary>
        internal static bool NotHere => Headless || (IsClient != null && IsClient());

        internal static void Share(string text, string clip)
        {
            if (SendLine == null || Companion.Bot == null || (text == null && clip == null))
            {
                return;
            }
            try
            {
                SendLine(text, clip);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Fika: her line was not sent: {ex.Message}");
            }
        }

        /// <summary>Every frame in a raid, from the director.</summary>
        internal static void Update()
        {
            if (!FikaLoaded)
            {
                return;
            }
            // Host: who she is, now and then, so a game that missed it (still loading her, or joined late) learns it;
            // also after her death, for her model on her body.
            BotOwner bot = Companion.Bot;
            if (SendHer != null && bot != null && Time.time >= _nextResendAt)
            {
                _nextResendAt = Time.time + ResendSeconds;
                try
                {
                    SendHer(bot.ProfileId);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"Fika: her id was not sent: {ex.Message}");
                }
            }
            // Another player's game: find her body, and put her model on it once.
            if (_remoteProfileId == null || Companion.Bot != null)
            {
                return;
            }
            // Her voice follows her head here too; on the host the reporter keeps it on her.
            CompanionVoice.Update();
            if (RemotePlayer == null)
            {
                RemotePlayer = Singleton<GameWorld>.Instance?.GetEverExistedPlayerByID(_remoteProfileId);
                if (RemotePlayer == null)
                {
                    return;
                }
                Plugin.Log.LogInfo($"Fika: found the host's companion here, {RemotePlayer.GetType().Name}");
            }
            if (!_remoteModelTried && RemotePlayer.PlayerBody != null)
            {
                _remoteModelTried = true;
                CompanionModel.Apply(RemotePlayer, Plugin.ModelFolder);
            }
        }

        /// <summary>Another player's game: the host says which profile is hers.</summary>
        public static void ReceiveHer(string profileId)
        {
            if (Companion.Bot != null || string.IsNullOrEmpty(profileId) || profileId == _remoteProfileId)
            {
                return;
            }
            Plugin.Log.LogInfo($"Fika: the host's companion is {profileId}");
            _remoteProfileId = profileId;
            RemotePlayer = null;
            _remoteModelTried = false;
        }

        /// <summary>Another player's game: a line she said in the host's game, and its voice.</summary>
        public static void ReceiveLine(string text, string clip)
        {
            if (Companion.Bot != null)
            {
                return;
            }
            if (!string.IsNullOrEmpty(text))
            {
                CompanionChat.ShowShared(text);
            }
            if (!string.IsNullOrEmpty(clip))
            {
                CompanionVoice.PlayShared(clip, RemotePlayer);
            }
        }

        /// <summary>Fika's raid ends through its own game class, not LocalGame: the same end for her.</summary>
        public static void RaidEnding(GameStatus status, string profileId, ExitStatus exitStatus) =>
            CombatLogPatches.OnRaidEnding(status, profileId, exitStatus);

        /// <summary>Fika's other players have their own late update, which never passes Player's.</summary>
        public static void ShortenBones(Player player, bool fingers) => CompanionModel.ShortenBones(player, fingers);

        internal static void Reset()
        {
            _remoteProfileId = null;
            RemotePlayer = null;
            _remoteModelTried = false;
            _nextResendAt = 0f;
        }
    }
}
