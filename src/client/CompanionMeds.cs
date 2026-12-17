using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Her treatment of a destroyed limb and of a fracture outside of combat. The game's bots never treat fractures:
    /// their medicine has first aid, a surgical kit and stimulators only, so the splint in her pocket stayed there
    /// (user, 2026-11-28). The bots' surgical kit may only look in the secure container, and a surgical kit holds the
    /// legs still while it works, which the order logic did not: she kept following the player, and the leg stayed
    /// destroyed. Here any of her slots are searched, and she stands while she treats herself
    /// (<see cref="FollowLogic"/> asks <see cref="Busy"/>).
    /// </summary>
    internal static class CompanionMeds
    {
        // The game's own bots give up on their medicine after 30 s.
        private const float BusyLimitSeconds = 30f;
        // From the medicine in hands: after this, hands without it, or no medicine effect on her, mean it is over.
        private const float DrawSeconds = 2f;
        // Putting her gun away before the medicine is in hands.
        private const float HandsLimitSeconds = 6f;
        private const float RetrySeconds = 5f;
        private const float RefusedItemSeconds = 60f;
        public const float HealBelowShare = 0.85f;
        private const float AfterTreatmentSeconds = 2f;
        private static readonly EBodyPart[] Parts =
            { EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm, EBodyPart.LeftLeg, EBodyPart.RightLeg };

        private static readonly List<Meds> _meds = new List<Meds>();
        private static bool _busy;
        private static float _busySince;
        private static float _nextTryAt;
        private static BotOwner _bot;
        private static string _refusedItem;
        private static float _refusedAt = -100f;
        private static int _serial;
        private static float _inHandsAt = -1f;

        /// <summary>What her current treatment is for (null: lost health, or none going on).</summary>
        public static EDamageEffectType? Treating { get; private set; }

        /// <summary>Her hands hold medicine this logic gave her.</summary>
        public static bool Busy
        {
            get
            {
                Watch();
                return _busy;
            }
        }

        /// <summary>
        /// Called every frame by the director, whoever controls her: a treatment SAIN cut short in a fight (it takes her
        /// hands for her gun, and the game then never answers) must not leave her marked busy, with the game's reload
        /// refusing while it thinks she treats herself.
        /// </summary>
        public static void Update() => Watch();

        private static void Watch()
        {
            if (!_busy)
            {
                return;
            }
            Player me = _bot?.GetPlayer;
            string why = null;
            if (me == null || _bot.IsDead)
            {
                why = "she is gone";
            }
            else if (Time.time - _busySince > BusyLimitSeconds)
            {
                why = $"no end after {BusyLimitSeconds:F0} s";
            }
            else if (_inHandsAt < 0f)
            {
                if (Time.time - _busySince > HandsLimitSeconds)
                {
                    why = $"the medicine was not in her hands after {HandsLimitSeconds:F0} s";
                }
            }
            else if (Time.time - _inHandsAt > DrawSeconds)
            {
                if (!(me.HandsController is Player.MedsController))
                {
                    why = $"her hands hold {me.HandsController?.GetType().Name ?? "nothing"}";
                }
                else if (me.HealthController?.FindExistingEffect<IMedEffect>() == null)
                {
                    // The medicine is used up or stopped, and no word came: it would hold it for ever.
                    why = "no medicine effect on her any more";
                }
            }
            if (why != null)
            {
                Plugin.Log.LogInfo($"Meds: treatment over without the game's word after {Time.time - _busySince:F0} s: {why}");
                Finish(_bot, _serial);
            }
        }

        public static void Reset()
        {
            _busy = false;
            Treating = null;
            _nextTryAt = 0f;
            _bot = null;
            _refusedItem = null;
        }

        /// <summary>
        /// Bleeding first, then a destroyed limb, a fracture, and lost health. True when a treatment started. The
        /// game's first aid is not used: it takes only medical kits for bleeding, skips a part near zero (her leg at
        /// 1/73 after the surgical kit stayed so, user 2026-11-28), and its own 30 s timer took her hands back for her
        /// gun in the middle of our surgical kit.
        /// </summary>
        public static bool TryTreat(BotOwner bot)
        {
            if (Busy || Time.time < _nextTryAt || bot.Medecine.Using || VanillaBusy(bot) || bot.WeaponManager.Reload.Reloading)
            {
                return false;
            }
            Player me = bot.GetPlayer;
            IHealthController health = me?.HealthController;
            if (health == null || !health.IsAlive)
            {
                return false;
            }
            _nextTryAt = Time.time + RetrySeconds;
            foreach (EBodyPart part in Parts)
            {
                if (health.FindActiveEffect<IHeavyBleeding>(part) != null && Start(bot, me, part, EDamageEffectType.HeavyBleeding, "heavy bleeding"))
                {
                    return true;
                }
            }
            foreach (EBodyPart part in Parts)
            {
                if (health.FindActiveEffect<ILightBleeding>(part) != null && Start(bot, me, part, EDamageEffectType.LightBleeding, "light bleeding"))
                {
                    return true;
                }
            }
            foreach (EBodyPart part in Parts)
            {
                if (health.IsBodyPartDestroyed(part) && Start(bot, me, part, EDamageEffectType.DestroyedPart, "destroyed"))
                {
                    return true;
                }
            }
            foreach (EBodyPart part in Parts)
            {
                if (health.IsBodyPartBroken(part) && !health.IsBodyPartDestroyed(part) && Start(bot, me, part, EDamageEffectType.Fracture, "fracture"))
                {
                    return true;
                }
            }
            // Lost health: the part with the least of its maximum, with a medical kit.
            EBodyPart? lowest = null;
            float lowestShare = HealBelowShare;
            foreach (EBodyPart part in Parts)
            {
                var value = health.GetBodyPartHealth(part);
                float share = value.Maximum > 0f ? value.Current / value.Maximum : 1f;
                // Not a part still bleeding: she had nothing to stop it with, and its health would only run out again.
                if (!health.IsBodyPartDestroyed(part) && share < lowestShare
                    && health.FindActiveEffect<IHeavyBleeding>(part) == null && health.FindActiveEffect<ILightBleeding>(part) == null)
                {
                    lowest = part;
                    lowestShare = share;
                }
            }
            // One medical kit over the whole body, part after part as the game does from a quick slot: part by part it
            // was taken out again for each, and refused while still in her hands (log, 2026-11-28).
            return lowest.HasValue && Start(bot, me, EBodyPart.Common, null, $"health ({lowest.Value} {lowestShare * 100f:F0} %)");
        }

        /// <summary>The game's own medicine of hers is under way: ours waits, and does not end its busy mark.</summary>
        private static bool VanillaBusy(BotOwner bot) =>
            bot.Medecine.FirstAid.Using || bot.Medecine.SurgicalKit.Using || bot.Medecine.Stimulators.Using;

        /// <summary>She carries something for this (for the health tab's list of what to give her).</summary>
        public static bool Carries(Player her, EDamageEffectType? effect)
        {
            _meds.Clear();
            her.InventoryController.GetAcceptableItemsNonAlloc(BotMedecine.anySlots, _meds);
            foreach (Meds meds in _meds)
            {
                if (Treats(meds, effect) && Enough(meds, effect, 0f) && !(meds.Id == _refusedItem && Time.time - _refusedAt < RefusedItemSeconds))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Health is restored by medical kits; anything else by its effect.</summary>
        private static bool Treats(Meds meds, EDamageEffectType? effect) =>
            meds?.HealthEffectsComponent != null
            && (effect == null ? meds is MedKit : meds.HealthEffectsComponent.AffectsAny(effect.Value));

        /// <summary>
        /// A medical kit spends its resource on the part's lost health first and lifts an effect only if what is left
        /// still covers the effect's cost (<c>MedEffect.Residue</c>): a kit too low would heal the leg and leave the
        /// bleeding, again and again until it is empty.
        /// </summary>
        private static bool Enough(Meds meds, EDamageEffectType? effect, float lostHealth)
        {
            MedKitComponent kit = meds.GetItemComponent<MedKitComponent>();
            if (kit == null)
            {
                return true;
            }
            if (effect == null)
            {
                return kit.HpResource > 0f;
            }
            // Only a medical kit heals health first; a surgical kit's resource is its uses (Surv12 9/9), and a destroyed
            // leg's 110 lost health took it for empty (log, 2026-11-28).
            float spent = meds is MedKit ? lostHealth : 0f;
            return meds.HealthEffectsComponent.DamageEffects.TryGetValue(effect.Value, out var spec) && kit.HpResource - spent >= spec.Cost;
        }

        private static bool Start(BotOwner bot, Player me, EBodyPart part, EDamageEffectType? effect, string what)
        {
            Meds meds = Pick(me, part, effect);
            if (meds == null)
            {
                return false;
            }
            // Still in her hands from the last treatment: next time, once it is put away.
            if (me.HandsController is Player.MedsController held && held.Item == meds)
            {
                return false;
            }
            string name = meds.ShortName.Localized();
            string id = meds.Id;
            Plugin.Log.LogInfo($"Meds: {part} {what}, using {name}");
            _busy = true;
            Treating = effect;
            _busySince = Time.time;
            _inHandsAt = -1f;
            int serial = ++_serial;
            _bot = bot;
            // The game's own checks (reload, grenades, SAIN) take her for busy, as with their own medicine.
            bot.Medecine.Using = true;
            bot.StopMove();
            bot.Sprint(false);
            me.SetInHands(meds, part, meds.GetRandomAnimationVariant(), hands =>
            {
                if (!hands.Succeed)
                {
                    Plugin.Log.LogWarning($"Meds: {name} not taken in hands: {hands.Error}; not tried again for {RefusedItemSeconds:F0} s");
                    _refusedItem = id;
                    _refusedAt = Time.time;
                    Finish(bot, serial);
                    return;
                }
                if (serial == _serial)
                {
                    _inHandsAt = Time.time;
                }
                hands.Value.SetOnUsedCallback(used =>
                {
                    try
                    {
                        Plugin.Log.LogInfo($"Meds: {name} on {part} {(used.Succeed ? "done" : "not done: " + used.Error)}; {State(me.HealthController, part)}");
                    }
                    finally
                    {
                        // Whatever the log does: it threw on Common once, and she stood with the kit in hands (2026-11-28).
                        Finish(bot, serial);
                    }
                });
            });
            return true;
        }

        /// <summary>A part's state for the log; Common (the whole body) has no destroyed or broken state.</summary>
        private static string State(IHealthController health, EBodyPart part)
        {
            if (health == null)
            {
                return "?";
            }
            var value = health.GetBodyPartHealth(part);
            string text = $"{value.Current:F0}/{value.Maximum:F0}";
            if (part != EBodyPart.Common)
            {
                text += $", destroyed {health.IsBodyPartDestroyed(part)}, fracture {health.IsBodyPartBroken(part)}, "
                    + $"bleeding {health.FindActiveEffect<IHeavyBleeding>(part) != null || health.FindActiveEffect<ILightBleeding>(part) != null}";
            }
            return text;
        }

        /// <summary>Not busy any more, and a gun back in her hands. A late word from an earlier treatment is ignored.</summary>
        private static void Finish(BotOwner bot, int serial)
        {
            if (serial != _serial)
            {
                return;
            }
            _busy = false;
            Treating = null;
            _inHandsAt = -1f;
            if (bot == null || bot.IsDead)
            {
                return;
            }
            bot.SetPose(1f);
            if (!VanillaBusy(bot))
            {
                bot.Medecine.Using = false;
            }
            BotWeaponSelector selector = bot.WeaponManager?.Selector;
            if (selector == null)
            {
                return;
            }
            // The selector refuses a change within its pause after the last one, and medicine taken in hands went past
            // it: a kit with uses left stayed in her hands.
            // Her main weapon, not the previous one: that was often the dry gun CompanionWeapons had just put away, and
            // the two swapped guns after every treatment (log, 2026-11-28).
            selector._nextChangeTime = 0f;
            selector.IsWeaponReady = true;
            if (!selector.ChangeToMain())
            {
                selector._nextChangeTime = 0f;
                selector.IsWeaponReady = true;
                selector.TakePrevWeapon();
            }
            // The medicine leaves her hands before the next one is taken: the same kit asked for again while still
            // held is refused.
            _nextTryAt = Mathf.Max(_nextTryAt, Time.time + AfterTreatmentSeconds);
        }

        /// <summary>
        /// The medicine for it in any of her slots. A single-purpose item (bandage, tourniquet, splint) before a
        /// medical kit, and a surgical kit last, so those stay for what only they treat.
        /// </summary>
        private static Meds Pick(Player me, EBodyPart part, EDamageEffectType? effect)
        {
            _meds.Clear();
            me.InventoryController.GetAcceptableItemsNonAlloc(BotMedecine.anySlots, _meds);
            Meds best = null;
            int bestRank = int.MaxValue;
            foreach (Meds meds in _meds)
            {
                float lost = 0f;
                if (part != EBodyPart.Common)
                {
                    var value = me.HealthController.GetBodyPartHealth(part);
                    lost = Mathf.Max(0f, value.Maximum - value.Current);
                }
                if (!Treats(meds, effect) || !Enough(meds, effect, lost) || !me.HealthController.CanApplyItem(meds, part)
                    || (meds.Id == _refusedItem && Time.time - _refusedAt < RefusedItemSeconds))
                {
                    continue;
                }
                int rank = (meds is MedKit ? 1 : 0) + (effect != EDamageEffectType.DestroyedPart && meds.HealthEffectsComponent.AffectsAny(EDamageEffectType.DestroyedPart) ? 2 : 0);
                if (rank < bestRank)
                {
                    best = meds;
                    bestRank = rank;
                }
            }
            return best;
        }
    }
}
