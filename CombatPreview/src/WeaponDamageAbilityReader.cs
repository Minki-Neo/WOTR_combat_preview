using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker;
using Kingmaker.Blueprints.Classes.Selection;
using Kingmaker.Blueprints.Items.Ecnchantments;
using Kingmaker.Designers.Mechanics.EquipmentEnchants;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.Designers.Mechanics.WeaponEnchants;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Enums;
using Kingmaker.Items;
using Kingmaker.RuleSystem;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.ActivatableAbilities;
using Kingmaker.UnitLogic.Mechanics.Components;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class WeaponDamageAbilityReader
    {
        const string Stage = "weapon-damage-ability";
        internal static void UseCompletedValue() => EffectAudit.UseCompletedValue(Stage);

        internal static int Add(UnitEntityData actor, ItemEntityWeapon weapon, int flat, bool twoHands, List<string> notes)
        {
            EffectAudit.Evaluate(Stage);
            var bp = weapon.Blueprint;
            StatType? stat = bp.Type.AttackType == AttackType.Melee ? StatType.Strength : (StatType?)null;
            int? bonus = stat.HasValue ? Read(actor, stat.Value, null, null) : null;
            var equipment = EquippedEffectIndex.Read(actor);
            var wielder = WeaponHandState.Wielder(weapon);
            bool natural = bp.IsNatural && !bp.IsUnarmed;
            if (natural && wielder == null)
            {
                var ownedHands = equipment.Hands(actor);
                if (ReferenceEquals(ownedHands.PrimaryWeapon, weapon) || ReferenceEquals(ownedHands.SecondaryWeapon, weapon)
                    || actor.Body?.AdditionalLimbs.Any(limb => ReferenceEquals(BetaReader.SlotItem(limb), weapon)) == true)
                    wielder = actor;
            }
            var hands = !natural || wielder == null ? null : wielder == actor ? equipment.Hands(actor) : WeaponHandState.Read(wielder);
            bool naturalHandsKnown = hands?.NaturalWeaponsComplete == true && hands.NaturalWeaponTypesReady;
            if (natural && !naturalHandsKnown) ReportHandsUnavailable(null, null);
            bool secondary = !bp.AlwaysPrimary && (weapon.ForceSecondary ||
                naturalHandsKnown && (hands.PrimaryManufactured || hands.SecondaryManufactured));
            bool? soleNaturalRead = naturalHandsKnown ? IsSoleNatural(wielder, weapon, hands) : null;
            if (naturalHandsKnown && !soleNaturalRead.HasValue) ReportHandsUnavailable(null, null);
            bool soleNatural = soleNaturalRead == true;
            bool twoHandedReplacement = false;
            float? multiplier = null;
            List<(StatType Stat, int Bonus, bool Forced, bool Grants, float? Scale)> priorCandidates = null;
            var actorEffects = ActiveEffectIndex.Read(actor);
            foreach (var entry in actorEffects)
                if (entry.IsSubscribedOnEventBus) Apply(entry.Fact, entry.SourceBlueprintComponent, false, false);
            foreach (var entry in equipment.Components)
                Apply(entry.Fact, entry.SourceBlueprintComponent, true, false);

            try
            {
                foreach (var fact in ActiveCombatReader.Enchantments(weapon))
                foreach (var runtime in fact.Components)
                    if (wielder != actor || runtime.IsSubscribedOnEventBus)
                        Apply(fact, CombatFields.Component(runtime), false, true);
            }
            catch (NotSupportedException)
            {
                EffectAudit.Skip(null, null, Stage, "SelectedWeaponEnchantmentsUnavailable", "readFailed");
            }

            if (!stat.HasValue && (bp.Category == WeaponCategory.Longbow || bp.Category == WeaponCategory.Shortbow))
                return checked(flat + Math.Min(0, Read(actor, StatType.Strength, null, null).GetValueOrDefault()));
            return Damage(flat);

            int Damage(int basis) => WeaponFallbackMath.WithDamageAttribute(basis, bonus,
                stat == StatType.Strength, stat == StatType.Dexterity, twoHands, soleNatural, secondary,
                twoHandedReplacement, multiplier);

            void Apply(EntityFact fact, object component, bool equipped, bool selected)
            {
                StatType attribute;
                bool matches, force = false, grantAlways = false, grantOnChange = false;
                float? explicitMultiplier = null;
                switch (component)
                {
                    case WeaponDamageMultiplierStatReplacement _ when equipped:
                    case WeaponDamageStatReplacement _ when equipped:
                        if (!(fact is ItemEnchantment other) || other.Owner != weapon)
                            EffectAudit.Decide(fact, component, Stage, new EffectDecision(EffectDisposition.Ineligible));
                        return;
                    case WeaponDamageMultiplierStatReplacement rule when selected:
                        attribute = rule.Stat; matches = true; force = true; explicitMultiplier = rule.Multiplier;
                        break;
                    case WeaponDamageStatReplacement rule when selected:
                        attribute = rule.Stat; matches = wielder != null && (!rule.RequiresFinesse || actor.State.Features.WeaponFinesse);
                        break;
                    case EquipmentWeaponTypeDamageStatReplacement rule when equipped:
                        attribute = rule.Stat;
                        matches = fact is ItemEnchantment enchantment && WeaponHandState.Wielder(enchantment.Owner) == actor
                            && (!rule.RequiresFinesse || actor.State.Features.WeaponFinesse)
                            && (bp.Category == rule.Category || rule.AllNaturalAndUnarmed && bp.IsMelee && (bp.IsNatural || bp.IsUnarmed));
                        break;
                    case NaturalDamageStatReplacement rule when equipped:
                        attribute = rule.Stat; matches = bp.IsNatural; force = true;
                        break;
                    case WeaponTypeDamageStatReplacement rule when !equipped && !selected:
                        attribute = rule.Stat;
                        bool? handAllowed = rule.OnlyOneHanded ? !equipment.Hands(actor).HasSecondaryItem : true;
                        if (!handAllowed.HasValue)
                        {
                            ReportHandsUnavailable(fact, component);
                            return;
                        }
                        grantAlways = rule.TwoHandedBonus && handAllowed.Value;
                        matches = handAllowed.Value && bp.Category == rule.Category;
                        break;
                    case AnyWeaponDamageStatReplacement rule when !equipped && !selected:
                        attribute = rule.Stat;
                        matches = (!rule.OnlyMelee || bp.IsMelee) && (!rule.CheckSubCategory || bp.Category.HasSubCategory(rule.SubCategory))
                            && (!rule.OnlyIfWeaponTrained || Trained(actor, weapon));
                        grantOnChange = true;
                        break;
                    case WeaponTrainingDamageBonusStatReplacement rule when !equipped && !selected:
                        attribute = rule.ReplacementStat; matches = Trained(actor, weapon); grantOnChange = true;
                        break;
                    case TwoWeaponFightingDamagePenalty _ when !equipped && !selected:
                        bool? penalized = equipment.Hands(actor).OffhandPenalty(weapon);
                        if (!penalized.HasValue) ReportHandsUnavailable(fact, component);
                        else if (penalized.Value)
                        {
                            int damage = Damage(0);
                            secondary = true;
                            EffectAudit.Decide(fact, component, Stage, new EffectDecision(EffectDisposition.Applied, Damage(0) - damage));
                        }
                        else EffectAudit.Decide(fact, component, Stage, new EffectDecision(EffectDisposition.Ineligible));
                        return;
                    case DamageGrace _ when !equipped && !selected:
                        attribute = StatType.Dexterity;
                        matches = false;
                        if (fact is Feature feature && feature.Param == (FeatureParam)bp.Type.Category)
                        {
                            bool? allowed = equipment.Hands(actor).AllowsGrace();
                            if (!allowed.HasValue)
                            {
                                ReportHandsUnavailable(fact, component);
                                return;
                            }
                            matches = allowed.Value;
                        }
                        break;
                    case AdditionalStatBonusOnAttackDamage _:
                    case WeaponDamageOverride _:
                    case PowerfulCharge _:
                    case ShiftersFuryItemBuff _:
                        EffectAudit.Skip(fact, component, Stage, "SpecialDamageAbilityConditions");
                        return;
                    default: return;
                }

                int before = Damage(0);
                twoHandedReplacement |= grantAlways;
                int? candidate = matches ? Read(actor, attribute, fact, component) : null;
                if (explicitMultiplier.HasValue && (float.IsInfinity(explicitMultiplier.Value) || float.IsNaN(explicitMultiplier.Value)))
                {
                    EffectAudit.Skip(fact, component, Stage, "InvalidDamageMultiplier", "readFailed");
                    return;
                }
                bool replaces = candidate.HasValue && (force || !bonus.HasValue || candidate.Value > bonus.Value);
                if (candidate.HasValue)
                    InspectOrder(fact, component, attribute, candidate.Value, force, grantOnChange, explicitMultiplier);
                if (replaces)
                {
                    stat = attribute;
                    bonus = candidate;
                    twoHandedReplacement |= grantOnChange;
                    if (explicitMultiplier.HasValue) multiplier = explicitMultiplier;
                }
                int change = Damage(0) - before;
                var status = replaces || change != 0 ? EffectDisposition.Applied : !matches ? EffectDisposition.Ineligible
                    : candidate.HasValue ? EffectDisposition.Suppressed : EffectDisposition.ReadFailed;
                EffectAudit.Decide(fact, component, Stage, new EffectDecision(status, change));
                if (change != 0) notes?.Add(CombatFields.Label(fact) + " · 피해 능력치 " + stat + " " + change.ToString("+0;-0;0"));
            }

            void InspectOrder(EntityFact fact, object component, StatType attribute, int value, bool force, bool grants, float? scale)
            {
                // Candidate order can differ from the engine's subscription order.
                // Keep a supported estimate when competing transitions may not commute.
                if (priorCandidates == null) priorCandidates = new List<(StatType Stat, int Bonus, bool Forced, bool Grants, float? Scale)>();
                if (priorCandidates.Any(p => (force || p.Forced) && (p.Stat != attribute || p.Scale != scale)
                    || twoHands && (grants || p.Grants || p.Bonus == value) && (p.Stat != attribute || p.Grants != grants)))
                    EffectAudit.Skip(fact, component, Stage, "DamageAbilitySubscriptionOrder", "partial");
                priorCandidates.Add((attribute, value, force, grants, scale));
            }
        }

        static bool Trained(UnitEntityData actor, ItemEntityWeapon weapon)
            => actor.Get<UnitPartWeaponTraining>()?.GetWeaponRank(weapon) > 0;

        static void ReportHandsUnavailable(EntityFact fact, object component)
        {
            EffectAudit.Decide(fact, component, Stage, new EffectDecision(EffectDisposition.ReadFailed));
            EffectAudit.Skip(fact, component, Stage, "WeaponHandsUnavailable", "readFailed");
        }

        static bool? IsSoleNatural(UnitEntityData actor, ItemEntityWeapon weapon, WeaponHandState hands)
        {
            var primary = hands.PrimaryWeapon;
            var offhand = hands.SecondaryWeapon;
            bool primaryEmpty = hands.PrimaryNaturalEmpty;
            bool offhandEmpty = hands.SecondaryNaturalEmpty;
            int occupiedLimbs = 0, matchingLimbs = 0;
            foreach (var limb in actor.Body.AdditionalLimbs)
            {
                var item = BetaReader.SlotItemForWeaponRule(limb, out bool complete) as ItemEntityWeapon;
                if (!complete) return null;
                if (item == null) continue;
                occupiedLimbs++;
                if (ReferenceEquals(item, weapon)) matchingLimbs++;
            }
            return occupiedLimbs == 0 && (ReferenceEquals(primary, weapon) && offhandEmpty || ReferenceEquals(offhand, weapon) && primaryEmpty)
                || primaryEmpty && offhandEmpty && matchingLimbs == 1;
        }

        static int? Read(UnitEntityData actor, StatType stat, EntityFact fact, object component)
        {
            try { return BetaReader.AbilityModifier(actor, stat.ToString()); }
            catch (NotSupportedException)
            {
                EffectAudit.Skip(fact, component, Stage, "DamageAbilityUnavailable", "readFailed");
                return null;
            }
        }
    }
}
