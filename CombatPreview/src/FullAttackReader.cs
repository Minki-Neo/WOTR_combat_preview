using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Items;
using Kingmaker.Items.Slots;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.PubSubSystem;
using Kingmaker.RuleSystem.Rules;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.FactLogic;
using Kingmaker.Utility;

namespace CombatPreview
{
    internal static class FullAttackReader
    {
        const int Lifetime = 1500, MaxRows = 48, MaxLimbs = 16;
        sealed class Counts
        {
            internal int[] Main, Offhand;
            internal long HandsAt = -1, LimbsAt = -1;
            internal (WeaponSlot Slot, ItemEntityWeapon Weapon)[] LimbState;
            internal (ItemEntityWeapon Weapon, int[] Penalties)[] Limbs;
        }

        internal sealed class Group
        {
            internal ItemEntityWeapon Weapon;
            internal int[] Penalties, Positions;
            internal bool Partial, OpeningKnown;
            internal int TotalGroups;
        }

        static readonly Dictionary<string, Counts> cache = new Dictionary<string, Counts>();

        static string Key(UnitEntityData actor) => BetaReader.CountStamp(actor, BetaReader.Primary(actor));
        static bool Fresh(long time, long now) => time >= 0 && now >= time && now - time <= Lifetime;
        static int[] Pattern(RuleCalculateAttacksCount.AttacksCount hand) => hand == null ? Array.Empty<int>()
            : WeaponModelRules.CompletedCountPattern(hand.MainAttacks, hand.PenalizedAttacks, hand.FlawlessAttacks);

        static Counts Write(UnitEntityData actor)
        {
            string key = Key(actor);
            if (cache.TryGetValue(key, out var counts)) return counts;
            if (cache.Count >= 32) cache.Clear();
            return cache[key] = new Counts();
        }

        internal static bool Observe(RuleCalculateAttacksCount rule, long now)
        {
            if (rule?.Result == null || rule.WeaponFilter != null || rule.ForcePrimaryAttackWeapon != null || rule.ForceIterativeNaturalAttacks) return false;
            var counts = Write(rule.Initiator);
            counts.Main = Pattern(rule.Result.PrimaryHand);
            counts.Offhand = Pattern(rule.Result.SecondaryHand);
            counts.HandsAt = now;
            return counts.Main != null && counts.Offhand != null;
        }

        // Main/offhand slots follow the two iterators; the native limb observer's
        // ordered slots are matched to the current weapons before reusing counts.
        internal static void Observe(RuleCalculateAttacksCountLimbs rule, long now)
        {
            if (rule.WeaponFilter != null || rule.ForcePrimaryAttackWeapon != null || rule.Slots.Count > MaxLimbs ||
                rule.Slots.Count != rule.AttacksCounts.Count) return;
            var state = LimbState(rule.Initiator);
            if (state == null) return;
            var limbs = new (ItemEntityWeapon Weapon, int[] Penalties)[rule.Slots.Count];
            for (int index = 0; index < limbs.Length; index++)
            {
                var slot = rule.Slots[index];
                var weapon = state.FirstOrDefault(item => ReferenceEquals(item.Slot, slot)).Weapon;
                var pattern = Pattern(rule.AttacksCounts[index]);
                if (weapon == null || pattern == null) return;
                limbs[index] = (weapon, pattern);
            }
            var counts = Write(rule.Initiator);
            counts.LimbState = state;
            counts.Limbs = limbs;
            counts.LimbsAt = now;
        }

        internal static int[] ReadPrimaryPattern(UnitEntityData actor, ItemEntityWeapon selected, long now)
        {
            if (selected != BetaReader.Primary(actor) || !cache.TryGetValue(Key(actor), out var counts)
                || !Fresh(counts.HandsAt, now) || (counts.Main == null || counts.Main.Length == 0) || HasPostRuleModifier(actor)) return null;
            return ReconcilePrimary(actor, selected, counts.Main);
        }

        static int[] ReconcilePrimary(UnitEntityData actor, ItemEntityWeapon weapon, int[] observed)
        {
            if (observed.Any(penalty => penalty % 5 != 0) || weapon == null || !BetaReader.WeaponTypeReady(weapon) || !weapon.Blueprint.IsRanged
                || weapon.Blueprint.IsNatural || !CombatFields.CachedStat(actor.Stats.BaseAttackBonus).HasValue) return observed;
            var hands = EquippedEffectIndex.Read(actor).Hands(actor);
            if (hands.HasDistinctSecondary || !hands.Complete && !weapon.Blueprint.IsTwoHanded) return observed;
            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is IInitiatorRulebookHandler<RuleCalculateAttacksCount>)) continue;
                var component = runtime.SourceBlueprintComponent;
                // Fast bombs are enabled only by the FastBombsContext. This
                // calculation is for the normal equipped weapon attack.
                if (!(component is BuffExtraAttack) && !(component is BuffExtraAttackWeaponSpecific)
                    && !(component is BuffExtraAttackForFastBombs)) return observed;
            }
            int bab = CombatFields.CachedStat(actor.Stats.BaseAttackBonus).Value;
            if (bab > 20) return observed;
            int[] predicted = BetaReader.ActiveExtraAttackPattern(actor, weapon, bab, true, out _, out _);
            if (observed.Length != predicted.Length || observed.SequenceEqual(predicted)) return observed;
            EffectAudit.Skip(null, null, "full-attack-order", "ObservedAttackPenaltyPatternConflictsWithActiveRules", "partial");
            return predicted;
        }

        static bool HasPostRuleModifier(UnitEntityData actor) => ActiveEffectIndex.Read(actor)
            .Any(entry => entry.IsSubscribedOnEventBus && entry.SourceBlueprintComponent is ShifterGrabTargetBuff);

        internal static Group[] Read(UnitEntityData actor, UnitEntityData target, long now, out string partial)
        {
            partial = null;
            var hands = EquippedEffectIndex.Read(actor).Hands(actor);
            if (HasPostRuleModifier(actor))
            {
                partial = "PostRuleAttackCountChange";
                return null;
            }
            if (!hands.Complete || !cache.TryGetValue(Key(actor), out var counts) || !Fresh(counts.HandsAt, now) ||
                counts.Main == null || counts.Offhand == null || counts.Main.Length > 0 && hands.PrimaryWeapon == null ||
                counts.Offhand.Length > 0 && hands.SecondaryWeapon == null)
            {
                if (!hands.Complete || hands.HasDistinctSecondary || actor.Body?.AdditionalLimbs.Count > 0)
                    partial = "FullAttackHandCountsUnavailable";
                return null;
            }

            var currentLimbs = LimbState(actor);
            var limbs = Array.Empty<(ItemEntityWeapon Weapon, int[] Penalties)>();
            if (currentLimbs == null || currentLimbs.Length != 0)
            {
                if (currentLimbs != null && Fresh(counts.LimbsAt, now) && currentLimbs.SequenceEqual(counts.LimbState))
                    limbs = counts.Limbs;
                else
                {
                    partial = "FullAttackLimbCountsUnavailable";
                    if (currentLimbs != null)
                        limbs = currentLimbs.Where(item => item.Weapon != null && BetaReader.WeaponTypeReady(item.Weapon) && item.Weapon.Blueprint.IsNatural)
                            .Select(item => (item.Weapon, new[] { 0 })).ToArray();
                }
            }

            var reconciledMain = ReconcilePrimary(actor, hands.PrimaryWeapon, counts.Main);
            if (!ReferenceEquals(reconciledMain, counts.Main) && partial == null)
                partial = "ObservedAttackPenaltyPatternConflictsWithActiveRules";
            var ordered = WeaponModelRules.OrderFullAttack(hands.PrimaryWeapon, reconciledMain, hands.SecondaryWeapon, counts.Offhand, limbs)
                .Take(MaxRows + 1).ToArray();
            if (ordered.Length > MaxRows) { partial = "FullAttackRowLimit"; return null; }
            var groups = new List<Group>();
            foreach (var weaponRows in ordered.Select((strike, position) => (strike.Weapon, strike.Penalty, position)).GroupBy(strike => strike.Weapon))
            {
                if (weaponRows.Count() > 24) { partial = "FullAttackWeaponRowLimit"; return null; }
                var weapon = weaponRows.Key;
                bool? inRange = InRange(actor, target, weapon);
                if (inRange == false) continue;
                if (!inRange.HasValue && partial == null) partial = "FullAttackWeaponReachUnavailable";
                groups.Add(new Group { Weapon = weapon, Penalties = weaponRows.Select(row => row.Penalty).ToArray(),
                    Positions = weaponRows.Select(row => row.position).ToArray() });
            }
            bool openingKnown = partial == null && groups.Any(group => group.Positions[0] == 0);
            foreach (var group in groups)
            {
                group.Partial = partial != null;
                group.OpeningKnown = openingKnown;
                group.TotalGroups = groups.Count;
            }
            return groups.ToArray();
        }

        static bool? InRange(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon)
        {
            if (!BetaReader.WeaponTypeReady(weapon) || actor.View == null || target.View == null) return null;
            int feet = weapon.Blueprint.AttackRange.Value;
            var wielder = WeaponHandState.Wielder(weapon);
            if (wielder != null)
            {
                if (wielder.State.Features.PointBlankRange) feet = Math.Min(feet, 30);
                int? reach = CombatFields.CachedStat(wielder.Stats.Reach);
                if (!reach.HasValue) return null;
                feet += Math.Max(0, reach.Value - 5);
            }
            float distance = actor.DistanceTo(target);
            float approach = feet.Feet().Meters + actor.View.Corpulence + target.View.Corpulence + .001f;
            return float.IsNaN(distance) || float.IsNaN(approach) || float.IsInfinity(distance) || float.IsInfinity(approach)
                ? (bool?)null : distance <= approach;
        }

        static (WeaponSlot Slot, ItemEntityWeapon Weapon)[] LimbState(UnitEntityData actor)
        {
            var slots = actor.Body?.AdditionalLimbs;
            if (slots == null || slots.Count > MaxLimbs) return null;
            var result = new List<(WeaponSlot Slot, ItemEntityWeapon Weapon)>();
            var empty = CombatFields.Read(actor.Body, "m_EmptyHandWeapon") as ItemEntityWeapon;
            foreach (var slot in slots)
            {
                var item = BetaReader.SlotItemForWeaponRule(slot, out bool complete);
                if (!complete) return null;
                if (item != null && (CombatFields.Bool(slot, "m_Active") ? item as ItemEntityWeapon : empty) is ItemEntityWeapon weapon)
                    result.Add((slot, weapon));
            }
            return result.ToArray();
        }

        internal static void Clear() => cache.Clear();
    }
}
