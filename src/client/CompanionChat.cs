using System.Collections.Generic;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>Shows what she says and what she has been told, and limits how often each kind of line repeats.</summary>
    internal static class CompanionChat
    {
        public const float MessageLifetimeSeconds = 12f;
        private const int MaxMessages = 6;
        private const string DeathGroup = "death";

        public struct Message
        {
            public string Text;
            public float ShownAt;
        }

        private static readonly List<Message> _messages = new List<Message>();
        private static readonly Dictionary<string, float> _nextAllowedAt = new Dictionary<string, float>();

        public static IReadOnlyList<Message> Messages => _messages;

        /// <summary>Says a line from the group unless that group spoke within the cooldown.</summary>
        public static void Say(string group, float cooldownSeconds, params (string Name, object Value)[] values)
        {
            // Her corpse can still receive events, such as being shot. The dead do not talk.
            if (group != DeathGroup && !Companion.IsAlive)
            {
                return;
            }
            if (_nextAllowedAt.TryGetValue(group, out float allowedAt) && Time.time < allowedAt)
            {
                return;
            }
            string text = CompanionLines.Pick(group, out int index, values);
            if (text == null)
            {
                return;
            }
            _nextAllowedAt[group] = Time.time + cooldownSeconds;
            Add(text);
            // The phrase's own recording when there is one, else any clip of the situation.
            string phraseGroup = $"{group}#{index}";
            string clip = CompanionVoice.Has(phraseGroup)
                ? CompanionVoice.Play(phraseGroup, share: false)
                : CompanionVoice.Play(group, share: false);
            // In Fika the other players see the line and hear it too.
            CoopBridge.Share(text, clip);
            Plugin.Log.LogInfo($"Pulchra says [{group}]: {text}");
        }

        /// <summary>A line the host's game said (Fika): shown here as it is, in the host's language.</summary>
        public static void ShowShared(string text)
        {
            Add(text);
            Plugin.Log.LogInfo($"Pulchra says (from the host): {text}");
        }

        public static void Update()
        {
            _messages.RemoveAll(m => Time.time - m.ShownAt > MessageLifetimeSeconds);
        }

        public static void Reset()
        {
            _messages.Clear();
            _nextAllowedAt.Clear();
            CompanionVoice.Reset();
        }

        private static void Add(string text)
        {
            _messages.Add(new Message { Text = text, ShownAt = Time.time });
            if (_messages.Count > MaxMessages)
            {
                _messages.RemoveAt(0);
            }
        }
    }
}
