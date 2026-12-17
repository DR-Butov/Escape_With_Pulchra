using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>Who the companion and her player are in the current raid.</summary>
    internal static class Companion
    {
        /// <summary>Her bot's nickname, in the current language. Both languages' names identify her (SainPersonality).</summary>
        public static string Nickname => Loc.Name;
        public static readonly string[] Nicknames = { "Пульхра", "Pulchra" };

        private const float DefendSeconds = 20f;

        public static float DefendUntil { get; private set; }
        public static IPlayer Attacker { get; private set; }

        public static BotOwner Bot;
        public static BotsGroup Group;
        public static Player MainPlayer;

        public static bool IsBot(string profileId) => Bot != null && Bot.ProfileId == profileId;

        /// <summary>Her profile, known before her bot: other mods see her player registered before it has one.</summary>
        public static string ProfileId;

        /// <summary>
        /// A human player besides the main one: in Fika, the host's friends. They are hers too, whoever hits whom
        /// (user, 2026-11-28). Without Fika there are none.
        /// </summary>
        public static bool IsOtherHuman(IPlayer person) =>
            CoopBridge.FikaLoaded && person != null && !person.IsAI && person.ProfileId != MainPlayer?.ProfileId;

        public static bool IsHerProfile(string profileId) => profileId != null && (profileId == ProfileId || IsBot(profileId));

        public static bool IsAlive =>
            Bot != null && !Bot.IsDead && Bot.GetPlayer != null && Bot.GetPlayer.HealthController.IsAlive;

        public static bool IsGroup(BotsGroup group) =>
            group?._initialBot != null && IsBot(group._initialBot.ProfileId);

        // IsPlayerEnemy can roll dice on every call ("chanced" enemies): one answer per group for the raid.
        private static readonly Dictionary<BotsGroup, bool> Rolled = new Dictionary<BotsGroup, bool>();

        /// <summary>Set while she is told of an enemy that is certain: then faction rules do not matter.</summary>
        public static bool Forced { get; private set; }

        private static void ForceEnemy(IPlayer enemy)
        {
            Forced = true;
            try
            {
                Group.AddEnemy(enemy, EBotEnemyCause.initial);
            }
            finally
            {
                Forced = false;
            }
        }

        /// <summary>The first answer a group's dice gave about the player.</summary>
        public static void RememberRoll(BotsGroup group, bool hostile)
        {
            if (!Rolled.ContainsKey(group))
            {
                Rolled[group] = hostile;
            }
        }

        /// <summary>Someone hit her: she may fight back whoever it is, also one who leaves the player alone.</summary>
        public static void SheWasHitBy(IPlayer attacker)
        {
            if (IsAlive && Group != null && attacker != null && !PitFireTeamCompat.IsTeammate(attacker.ProfileId) && attacker.ProfileId != MainPlayer?.ProfileId && !IsBot(attacker.ProfileId)
                && !IsOtherHuman(attacker)
                && attacker.HealthController?.IsAlive == true && !Group.Enemies.ContainsKey(attacker))
            {
                ForceEnemy(attacker);
            }
        }

        /// <summary>Whether a group is the player's enemy: it has him on its list, or its faction rules say so.</summary>
        public static bool HostileToPlayer(BotsGroup group)
        {
            if (group == null || MainPlayer == null || PitFireTeamCompat.IsTeam(group))
            {
                return false;
            }
            if (group.Enemies.ContainsKey(MainPlayer))
            {
                return true;
            }
            if (group.Neutrals.ContainsKey(MainPlayer))
            {
                return false;
            }
            if (!Rolled.TryGetValue(group, out bool hostile))
            {
                Rolled[group] = hostile = group.IsPlayerEnemy(MainPlayer);
            }
            return hostile;
        }

        /// <summary>A group has just taken the player for an enemy (he shot at neutrals, say): now they are hers too.</summary>
        public static void GroupTurnedOnPlayer(BotsGroup group)
        {
            if (Group == null || Bot == null || group == null || group == Group)
            {
                return;
            }
            foreach (BotOwner member in group._members.ToArray())
            {
                if (member?.GetPlayer != null && !Group.Enemies.ContainsKey(member.GetPlayer))
                {
                    MirrorPlayerHostility(member, group);
                }
            }
        }

        /// <summary>Whoever is hostile to the player and she become mutual enemies: vanilla bot-vs-bot rules do not guarantee it.</summary>
        public static void MirrorPlayerHostility(BotOwner other, BotsGroup otherGroup)
        {
            if (Group == null || MainPlayer == null || other == null || other == Bot || otherGroup == null || otherGroup == Group)
            {
                return;
            }
            if (!HostileToPlayer(otherGroup))
            {
                return;
            }
            otherGroup.AddEnemy(Bot.GetPlayer, EBotEnemyCause.initial);
            ForceEnemy(other.GetPlayer);
        }

        /// <summary>Someone opened fire on the player: she learns who and where, and FollowLayer lets her fight them.</summary>
        public static void PlayerAttackedBy(IPlayer attacker)
        {
            if (!IsAlive || Group == null || attacker == null || attacker.ProfileId == MainPlayer?.ProfileId || IsBot(attacker.ProfileId) || IsOtherHuman(attacker)
                || PitFireTeamCompat.IsTeammate(attacker.ProfileId) || attacker.HealthController?.IsAlive != true)
            {
                return;
            }
            bool newAttack = Time.time >= DefendUntil;
            DefendUntil = Time.time + DefendSeconds;
            // A sniper far off does not take her off someone close.
            bool keepsCloser = !newAttack && Attacker?.HealthController?.IsAlive == true
                && Vector3.Distance(Bot.Position, Attacker.Position) <= FollowLayer.DefendDistance
                && Vector3.Distance(Bot.Position, attacker.Position) > FollowLayer.DefendDistance;
            if (!keepsCloser)
            {
                Attacker = attacker;
            }
            ForceEnemy(attacker);
            Group.ReportAboutEnemy(attacker, EEnemyPartVisibleType.Sence, Bot);
            if (newAttack)
            {
                Plugin.Log.LogInfo($"Player under fire from {attacker.Profile?.Nickname}, {Vector3.Distance(Bot.Position, attacker.Position):F0} m from her");
            }
        }

        public static void ForgetAttacker(IPlayer person)
        {
            if (Attacker != null && Attacker.ProfileId == person.ProfileId)
            {
                Attacker = null;
                DefendUntil = 0f;
            }
        }

        public static void Reset()
        {
            Rolled.Clear();
            DefendUntil = 0f;
            Attacker = null;
            Bot = null;
            ProfileId = null;
            Group = null;
            MainPlayer = null;
        }
    }
}
