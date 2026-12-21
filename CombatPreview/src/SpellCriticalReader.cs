using System.Collections.Generic;
using Kingmaker.Blueprints.Items.Weapons;
using Kingmaker.Blueprints.Classes.Selection;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums.Damage;
using Kingmaker.Items;

namespace CombatPreview
{
    internal sealed class SpellCriticalReader
    {
        internal int Edge = 20, Multiplier = 2, BaseMultiplier = 2;
        internal bool Observed, AutomaticConfirmation, IsRay;
        bool ImmunityBypassed;
        internal bool? ThreatsAllowed;
        UnitEntityData attackTarget;
        internal bool BypassesImmunity(UnitEntityData recipient) => ImmunityBypassed && ReferenceEquals(attackTarget, recipient);
        internal double Critical;
        internal ProjectileRerollSequence Rerolls;
        internal int ConfirmationBonus, ConfirmationArmor, FortificationChance;
        internal int DirectMultiplier(bool hasAbility, bool spellstrike, bool canCritical) => canCritical
            ? AttackEffectRules.SpellDamageCriticalMultiplier(hasAbility, spellstrike, BaseMultiplier, Multiplier) : 1;

        internal static SpellCriticalReader Read(UnitEntityData caster, UnitEntityData target, int edge, int multiplier,
            D20RollModel rolls, int ab, int ac, double hit, BlueprintItemWeapon weapon, ItemEntityWeapon item = null,
            bool trackSingleConsumption = false, double? orderedVisibility = null,
            IReadOnlyList<D20.Outcome> attackOutcomes = null, bool trackIndependentFacts = false,
            SpellCastD20State castD20 = null, D20RollModel initialRolls = null, bool trackLegacySequence = true)
        {
            int baseEdge = weapon.CriticalRollEdge, baseMultiplier = weapon.CriticalModifier.IntValue();
            var critical = new SpellCriticalReader { Edge = baseEdge, Multiplier = baseMultiplier, BaseMultiplier = baseMultiplier,
                IsRay = weapon.Category.ToString() == "Ray", attackTarget = target };
            const string stage = "projectile-critical-stats";
            EffectAudit.Evaluate(stage);
            int extraEdge = 0;
            bool doubleEdge = false;
            bool observed = edge >= 1 && edge <= 20 && multiplier >= 2;
            foreach (var runtime in ActiveEffectIndex.Read(caster))
            {
                if (!runtime.IsSubscribedOnEventBus) continue;
                var component = runtime.SourceBlueprintComponent;
                if (!(component is ImprovedCriticalParametrized || component is ImprovedCriticalEdgeParametrized
                    || component is ImprovedCriticalMythicParametrized)) continue;
                var fact = runtime.Fact;
                void Record(EffectDisposition disposition, int delta = 0)
                    => EffectAudit.Decide(fact, component, stage, new EffectDecision(disposition, delta));
                if (!(CombatFields.Read(fact, "<Param>k__BackingField") is FeatureParam parameter))
                {
                    if (observed) { Record(EffectDisposition.Available); continue; }
                    Record(EffectDisposition.ReadFailed);
                    EffectAudit.Skip(fact, component, stage, "ProjectileCriticalCategoryUnavailable", "readFailed");
                    continue;
                }
                if (parameter != (FeatureParam)weapon.Category) { Record(EffectDisposition.Ineligible); continue; }
                if (observed) { Record(EffectDisposition.Included); continue; }
                if (component is ImprovedCriticalParametrized)
                {
                    Record(doubleEdge ? EffectDisposition.Suppressed : EffectDisposition.Applied, doubleEdge ? 0 : 21 - baseEdge);
                    doubleEdge = true;
                }
                else if (component is ImprovedCriticalEdgeParametrized) { extraEdge++; Record(EffectDisposition.Applied, 1); }
                else { critical.Multiplier++; Record(EffectDisposition.Applied, 1); }
            }
            critical.AutomaticConfirmation = CriticalConfirmationReader.Automatic(caster, target, weapon, item, out int masteryMultiplier);
            critical.Multiplier += masteryMultiplier;
            critical.Edge = AttackEffectRules.CriticalEdge(baseEdge, doubleEdge, extraEdge);
            if (observed)
            {
                critical.Edge = edge;
                critical.Multiplier = multiplier;
                critical.Observed = true;
            }

            critical.ThreatsAllowed = CriticalConfirmationReader.ThreatsAllowed(caster, target, out critical.ImmunityBypassed);
            critical.ConfirmationArmor = ac;
            if (critical.ThreatsAllowed != false)
            {
                critical.ConfirmationBonus = CriticalConfirmationReader.Read(caster, weapon, item);
                critical.ConfirmationArmor = checked(ac + CriticalConfirmationReader.ArmorDelta(caster, target));
                critical.FortificationChance = CriticalConfirmationReader.Fortification(target);
            }
            bool alwaysChance = GameRules.AlwaysChance(caster);
            if (orderedVisibility.HasValue && critical.ThreatsAllowed.HasValue)
            {
                int threat = critical.ThreatsAllowed.Value ? critical.Edge : 21;
                if (castD20 != null && castD20.ReadLaunchSlots(initialRolls, out var weights) is { } slots)
                    critical.Rerolls = ProjectileRerollSequence.ReadIndependent(initialRolls, ab, ac, threat, alwaysChance,
                        critical.ConfirmationBonus, critical.ConfirmationArmor, critical.AutomaticConfirmation,
                        critical.FortificationChance, orderedVisibility.Value, slots, initialRemoved: weights);
                if (critical.Rerolls == null && trackIndependentFacts)
                    critical.Rerolls = ProjectileRerollSequence.ReadIndependent(rolls, ab, ac, threat, alwaysChance, critical.ConfirmationBonus,
                        critical.ConfirmationArmor, critical.AutomaticConfirmation, critical.FortificationChance, orderedVisibility.Value);
                if (critical.Rerolls == null && trackLegacySequence && !trackIndependentFacts)
                    critical.Rerolls = ProjectileRerollSequence.Read(rolls, ab, ac, threat, alwaysChance, critical.ConfirmationBonus,
                        critical.ConfirmationArmor, critical.AutomaticConfirmation, critical.FortificationChance, orderedVisibility.Value);
            }
            if (critical.ThreatsAllowed == false) return critical;
            critical.Critical = trackSingleConsumption
                ? rolls.SingleProjectileCriticalGivenHit(ab, ac, hit, critical.Edge, alwaysChance,
                    critical.ConfirmationBonus, critical.ConfirmationArmor, critical.AutomaticConfirmation, critical.FortificationChance)
                : rolls.CriticalGivenHit(ab, ac, hit, critical.Edge, alwaysChance,
                    critical.ConfirmationBonus, critical.ConfirmationArmor, critical.AutomaticConfirmation, critical.FortificationChance, attackOutcomes);
            return critical;
        }

    }
}
