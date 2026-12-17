using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;

namespace PulchraCompanion
{
    /// <summary>
    /// Her own voice, from clips in the plugin's voice folder. voice.json maps each situation to its clips, so both can
    /// change without a rebuild. A situation is not tied to the text she shows for it, except where a phrase has its own
    /// recording: "group#index" (the phrase's place in the lines files) maps to it, and it plays with that phrase.
    /// </summary>
    internal static class CompanionVoice
    {
        private const string DeathGroup = "death";
        private const int HearingDistance = 40;
        public const int EnvelopeRate = 60;

        /// <summary>A clip playing at a point: where it is heard, and how loud she is at each moment of it.</summary>
        public class Speech
        {
            public BetterSource Source;
            public float StartedAt;
            public float Seconds;
            public float[] Envelope;

            public bool Playing => Time.time < StartedAt + Seconds;

            /// <summary>Her loudness now, 0 to 1; 0 once the clip is over.</summary>
            public float Level
            {
                get
                {
                    float t = (Time.time - StartedAt) * EnvelopeRate;
                    if (t < 0f || Envelope == null || Envelope.Length == 0 || !Playing)
                    {
                        return 0f;
                    }
                    int i = Mathf.Min((int)t, Envelope.Length - 1);
                    int j = Mathf.Min(i + 1, Envelope.Length - 1);
                    return Mathf.Lerp(Envelope[i], Envelope[j], t - (int)t);
                }
            }
        }

        /// <summary>
        /// A clip's samples, kept in managed memory. The game calls AudioSettings.Reset as each raid starts
        /// (AudioUtils.ResetAudioBuffer), which empties every clip made before it, so the clip is rebuilt when needed.
        /// </summary>
        private class VoiceClip
        {
            public string Name;
            public float[] Samples;
            public int Frames;
            public int Channels;
            public int Frequency;
            private AudioClip _clip;

            public float Seconds => (float)Frames / Frequency;

            private float[] _envelope;

            /// <summary>Her loudness, 0 to 1 (the loudest moment of the clip is 1), EnvelopeRate times a second.</summary>
            public float[] Envelope
            {
                get
                {
                    if (_envelope != null)
                    {
                        return _envelope;
                    }
                    int window = Mathf.Max(1, Frequency / EnvelopeRate);
                    var envelope = new float[Mathf.Max(1, Frames / window)];
                    float loudest = 0f;
                    for (int w = 0; w < envelope.Length; w++)
                    {
                        double sum = 0;
                        int start = w * window * Channels, end = Mathf.Min(Samples.Length, (w + 1) * window * Channels);
                        for (int i = start; i < end; i++)
                        {
                            sum += Samples[i] * Samples[i];
                        }
                        envelope[w] = end > start ? Mathf.Sqrt((float)(sum / (end - start))) : 0f;
                        loudest = Mathf.Max(loudest, envelope[w]);
                    }
                    for (int w = 0; w < envelope.Length && loudest > 0f; w++)
                    {
                        envelope[w] /= loudest;
                    }
                    return _envelope = envelope;
                }
            }

            public AudioClip Get()
            {
                if (_clip != null && _clip.length > 0f)
                {
                    return _clip;
                }
                if (_clip != null)
                {
                    UnityEngine.Object.Destroy(_clip);
                }
                _clip = AudioClip.Create(Name, Frames, Channels, Frequency, false);
                _clip.SetData(Samples, 0);
                _clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                return _clip;
            }
        }

        private static readonly Dictionary<string, VoiceClip[]> _clips = new Dictionary<string, VoiceClip[]>();
        private static readonly Dictionary<string, float> _nextAllowedAt = new Dictionary<string, float>();
        private static readonly Dictionary<string, VoiceClip> _lastPlayed = new Dictionary<string, VoiceClip>();
        private static BetterSource _playing;
        private static float _speakingUntil;
        // Whose head the sound follows: her bot, or the host's bot as another player's game shows it (Fika).
        private static Player _speaker;

        public static IEnumerator LoadAll(string folder)
        {
            string mapPath = Path.Combine(folder, "voice.json");
            Dictionary<string, string[]> map;
            try
            {
                map = JsonConvert.DeserializeObject<Dictionary<string, string[]>>(File.ReadAllText(mapPath));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Could not read {mapPath}: {ex.Message}");
                yield break;
            }

            var loaded = new Dictionary<string, VoiceClip>();
            int missing = 0;
            float totalSeconds = 0f;
            foreach (KeyValuePair<string, string[]> group in map)
            {
                var clips = new List<VoiceClip>();
                foreach (string file in group.Value)
                {
                    if (!loaded.TryGetValue(file, out VoiceClip clip))
                    {
                        string path = Path.Combine(folder, file);
                        using (UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, AudioType.OGGVORBIS))
                        {
                            ((DownloadHandlerAudioClip)request.downloadHandler).compressed = false;
                            yield return request.SendWebRequest();
                            if (request.result == UnityWebRequest.Result.Success)
                            {
                                AudioClip downloaded = DownloadHandlerAudioClip.GetContent(request);
                                downloaded.LoadAudioData();
                                while (downloaded.loadState == AudioDataLoadState.Loading)
                                {
                                    yield return null;
                                }
                                clip = ReadSamples(downloaded, file);
                                if (clip != null)
                                {
                                    loaded[file] = clip;
                                    totalSeconds += clip.Seconds;
                                }
                                else
                                {
                                    missing++;
                                    Plugin.Log.LogWarning($"Voice clip is empty: {file}, state {downloaded.loadState}");
                                }
                            }
                            else
                            {
                                missing++;
                                Plugin.Log.LogWarning($"Voice clip not loaded: {file}: {request.error}");
                            }
                        }
                    }
                    if (clip != null)
                    {
                        clips.Add(clip);
                    }
                }
                _clips[group.Key] = clips.ToArray();
            }
            Plugin.Log.LogInfo($"Voice: {loaded.Count} clips, {totalSeconds:F0} s, in {_clips.Count} situations, {missing} failed");
        }

        private static VoiceClip ReadSamples(AudioClip source, string name)
        {
            if (source.samples <= 0 || source.channels <= 0)
            {
                return null;
            }
            var samples = new float[source.samples * source.channels];
            if (!source.GetData(samples, 0))
            {
                return null;
            }
            var clip = new VoiceClip { Name = name, Samples = samples, Frames = source.samples, Channels = source.channels, Frequency = source.frequency };
            UnityEngine.Object.Destroy(source);
            return clip;
        }

        /// <summary>
        /// Plays a clip for the situation, unless she is speaking or it spoke within the cooldown. Death cuts in.
        /// Returns the clip's name, or null when nothing played. In Fika the other players hear it too (share), unless
        /// the caller sends it itself with her line.
        /// </summary>
        public static string Play(string group, float cooldownSeconds = 0f, bool share = true)
        {
            // A phrase's own recording ("death#2") counts as its situation.
            bool isDeath = group == DeathGroup || group.StartsWith(DeathGroup + "#");
            if (!_clips.TryGetValue(group, out VoiceClip[] clips) || clips.Length == 0)
            {
                return null;
            }
            if (!isDeath && (!Companion.IsAlive || (_nextAllowedAt.TryGetValue(group, out float allowedAt) && Time.time < allowedAt)))
            {
                return null;
            }
            Player her = Companion.Bot?.GetPlayer;
            if (her == null || !Singleton<BetterAudio>.Instantiated || (Time.time < _speakingUntil && !isDeath))
            {
                return null;
            }
            _nextAllowedAt[group] = Time.time + cooldownSeconds;
            VoiceClip voice = Pick(group, clips);
            if (!Speak(her, voice, isDeath))
            {
                return null;
            }
            if (share)
            {
                CoopBridge.Share(null, voice.Name);
            }
            return voice.Name;
        }

        /// <summary>Whether voice.json gives the situation (or a phrase, "group#index") any clip that loaded.</summary>
        public static bool Has(string group) => _clips.TryGetValue(group, out VoiceClip[] clips) && clips.Length > 0;

        /// <summary>A clip the host's game chose, by its name, on the host's bot as this game shows it (Fika).</summary>
        public static void PlayShared(string name, Player her)
        {
            VoiceClip voice = null;
            foreach (VoiceClip[] clips in _clips.Values)
            {
                voice = clips.FirstOrDefault(c => c.Name == name);
                if (voice != null)
                {
                    break;
                }
            }
            if (voice == null || her == null || !Singleton<BetterAudio>.Instantiated)
            {
                Plugin.Log.LogInfo($"Pulchra voice from the host: {name} not played (clip {voice != null}, her body {her != null})");
                return;
            }
            // The host already let it play: death cuts in, anything else waits for nothing either.
            Speak(her, voice, cutIn: true);
        }

        private static bool Speak(Player her, VoiceClip voice, bool cutIn)
        {
            if (cutIn && Time.time < _speakingUntil && _playing != null)
            {
                _playing.Stop();
            }
            AudioClip clip = voice.Get();
            _playing = Singleton<BetterAudio>.Instance.PlayAtPoint(her.PlayerBones.Head.Original.position, clip,
                BetterAudio.AudioSourceGroupType.Speech, HearingDistance, Plugin.VoiceVolume.Value);
            if (_playing != null)
            {
                _speakingUntil = Time.time + clip.length;
                _speaker = her;
            }
            Plugin.Log.LogInfo($"Pulchra voice: {clip.name}, {clip.length:F1} s, {clip.loadState}, played={_playing != null}");
            return _playing != null;
        }

        /// <summary>Plays a clip at a point, for the hideout where she is no bot. No cooldown. Null when nothing plays.</summary>
        public static Speech PlayAt(string group, Vector3 position)
        {
            if (!_clips.TryGetValue(group, out VoiceClip[] clips) || clips.Length == 0 || !Singleton<BetterAudio>.Instantiated)
            {
                Plugin.Log.LogInfo($"Pulchra voice [{group}] at a point: no clips or no BetterAudio ({Singleton<BetterAudio>.Instantiated})");
                return null;
            }
            VoiceClip voice = Pick(group, clips);
            AudioClip clip = voice.Get();
            var source = Singleton<BetterAudio>.Instance.PlayAtPoint(position, clip, BetterAudio.AudioSourceGroupType.Speech, HearingDistance, Plugin.VoiceVolume.Value);
            Plugin.Log.LogInfo($"Pulchra voice [{group}] at a point: {clip.name}, {clip.length:F1} s, played={source != null}");
            return source == null ? null : new Speech { Source = source, StartedAt = Time.time, Seconds = clip.length, Envelope = voice.Envelope };
        }

        /// <summary>Keeps the sound on her while she walks. The game's sound pool reclaims the source after the clip.</summary>
        public static void Update()
        {
            if (_playing == null)
            {
                return;
            }
            Player her = _speaker;
            if (Time.time >= _speakingUntil || her == null)
            {
                _playing = null;
                return;
            }
            _playing.Position = her.PlayerBones.Head.Original.position;
        }

        public static void Reset()
        {
            if (_playing != null && Time.time < _speakingUntil)
            {
                _playing.Stop();
            }
            _playing = null;
            _speaker = null;
            _speakingUntil = 0f;
            _nextAllowedAt.Clear();
            _lastPlayed.Clear();
        }

        /// <summary>Never the same clip twice in a row, when there is a choice.</summary>
        private static VoiceClip Pick(string group, VoiceClip[] clips)
        {
            _lastPlayed.TryGetValue(group, out VoiceClip last);
            VoiceClip clip;
            do
            {
                clip = clips[UnityEngine.Random.Range(0, clips.Length)];
            }
            while (clips.Length > 1 && clip == last);
            _lastPlayed[group] = clip;
            return clip;
        }
    }

    /// <summary>Silences the bot voice the game gives her, breathing and pain included: she has her own.</summary>
    [HarmonyPatch]
    internal static class BotVoicePatches
    {
        private static bool IsHers(BaseSpeaker speaker) => speaker != null
            && (Companion.Bot?.GetPlayer?.Speaker == speaker || CoopBridge.RemotePlayer?.Speaker == speaker);

        [HarmonyPatch(typeof(BaseSpeaker), nameof(BaseSpeaker.Play))]
        [HarmonyPrefix]
        private static bool Play(BaseSpeaker __instance) => !IsHers(__instance);

        [HarmonyPatch(typeof(BaseSpeaker), nameof(BaseSpeaker.Queue))]
        [HarmonyPrefix]
        private static bool Queue(BaseSpeaker __instance) => !IsHers(__instance);

        [HarmonyPatch(typeof(BaseSpeaker), nameof(BaseSpeaker.PlayExternal))]
        [HarmonyPrefix]
        private static bool PlayExternal(BaseSpeaker __instance) => !IsHers(__instance);
    }
}
