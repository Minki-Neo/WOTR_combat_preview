using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints.Items.Weapons;
using Kingmaker.Blueprints.Classes.Selection;
using Kingmaker.Blueprints.Items.Armors;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.Designers.Mechanics.WeaponEnchants;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;
using Kingmaker.Items;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Parts;
using Kingmaker.UnitLogic.ActivatableAbilities.Restrictions;
using Kingmaker.UnitLogic.FactLogic;

namespace CombatPreview
{
    internal static class CriticalConfirmationReader
    {
        const string Stage = "critical-confirmation";

        internal static bool IsCriticalImmunity(object component) => component?.GetType() == typeof(AddImmunityToCriticalHits);

        internal static bool? ThreatsAllowed(UnitEntityData actor, UnitEntityData target, out bool bypassImmunity)
        {
            bypassImmunity = false;
            if (!Kingmaker.Armies.TacticalCombat.TacticalCombatHelper.IsActive && !GameRules.CriticalThreatsAllowed(target)) return false;
            var targetEffects = ActiveEffectIndex.Read(target);
            var immunities = targetEffects.Where(entry => entry.IsSubscribedOnEventBus && IsCriticalImmunity(entry.SourceBlueprintComponent)).ToArray();
            if (immunities.Length == 0) return true;

            bool unresolved = false;
            const string immunityStage = "critical-threat-immunity";
            const string stage = "critical-immunity-bypass";
            EffectAudit.Evaluate(immunityStage);
            EffectAudit.Evaluate(stage);
            bool Check(EntityFact fact, object component, bool? applies)
            {
                var status = applies == true ? EffectDisposition.Applied
                    : applies == false ? EffectDisposition.Ineligible : EffectDisposition.ReadFailed;
                EffectAudit.Decide(fact, component, stage, new EffectDecision(status));
                if (applies.HasValue) return applies.Value;
                unresolved = true;
                EffectAudit.Skip(fact, component, stage, "CriticalImmunityBypassContextUnavailable", "readFailed");
                return false;
            }
            foreach (var entry in ActiveEffectIndex.Read(actor))
            {
                if (!entry.IsSubscribedOnEventBus || entry.SourceBlueprintComponent?.GetType() != typeof(IgnoreCritImmunity)) continue;
                var rule = (IgnoreCritImmunity)entry.SourceBlueprintComponent;
                var reference = CombatFields.Read(rule, "m_CheckedFact");
                bool? applies = !rule.CheckFact ? true : CombatFields.ReferenceGuid(reference).HasValue
                    ? (bool?)(CombatFields.HasFact(target, reference) != rule.Not) : null;
                if (Check(entry.Fact, rule, applies)) bypassImmunity = true;
            }
            foreach (var entry in targetEffects)
            {
                if (!entry.IsSubscribedOnEventBus || entry.SourceBlueprintComponent?.GetType() != typeof(IgnoreTargetCritImmunity)) continue;
                var rule = (IgnoreTargetCritImmunity)entry.SourceBlueprintComponent;
                var source = entry.Fact.MaybeContext?.MaybeCaster;
                bool? applies = !rule.CheckCaster && !rule.CheckCasterFriend ? false : source == null ? (bool?)null
                    : ReferenceEquals(actor, source) ? rule.CheckCaster : rule.CheckCasterFriend && actor.GroupId == source.GroupId;
                if (Check(entry.Fact, rule, applies)) bypassImmunity = true;
            }
            foreach (var immunity in immunities)
                EffectAudit.Decide(immunity.Fact, immunity.SourceBlueprintComponent, immunityStage,
                    new EffectDecision(bypassImmunity ? EffectDisposition.Suppressed
                        : unresolved ? EffectDisposition.ReadFailed : EffectDisposition.Applied));
            return bypassImmunity ? true : unresolved ? (bool?)null : false;
        }

        internal static int Read(UnitEntityData actor, BlueprintItemWeapon blueprint, ItemEntityWeapon item = null)
        {
            EffectAudit.Evaluate(Stage);
            int total = 0;

            void Add(EntityFact fact, object rule, ContextValue amount, int basis, bool positiveOnly)
            {
                if (!CombatFields.Scalar(amount, fact, out int value))
                {
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.ReadFailed));
                    EffectAudit.Skip(fact, rule, Stage, "UnknownConfirmationValue", "readFailed");
                    return;
                }
                if (positiveOnly && value <= 0)
                {
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Ineligible));
                    return;
                }
                int adjustment = WeaponEffectMath.Confirmation(basis, value, positiveOnly);
                total = checked(total + adjustment);
                EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Applied, adjustment));
            }

            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is CriticalConfirmationBonus rule)
                    || rule.GetType() != typeof(CriticalConfirmationBonus)) continue;
                if (rule.CheckWeaponRangeType && (blueprint == null || !rule.Type.IsSuitableWeapon(blueprint)))
                {
                    EffectAudit.Decide(runtime.Fact, rule, Stage, new EffectDecision(EffectDisposition.Ineligible));
                    continue;
                }
                Add(runtime.Fact, rule, rule.Value, rule.Bonus, rule.OnlyPositiveValue);
            }
            if (item != null)
                foreach (var fact in ActiveCombatReader.Enchantments(item))
                    foreach (var runtime in fact.Components)
                        if (runtime.IsSubscribedOnEventBus && runtime.SourceBlueprintComponent is WeaponCriticalConfirmationBonus rule
                            && rule.GetType() == typeof(WeaponCriticalConfirmationBonus))
                            Add(fact, rule, rule.Value, rule.AdditionalBonus, false);
            return total;
        }
        internal static bool Automatic(UnitEntityData actor, UnitEntityData target, BlueprintItemWeapon blueprint,
            ItemEntityWeapon item, out int masteryMultiplier)
        {
            const string stage = "automatic-critical-confirmation";
            const string multiplierStage = "weapon-mastery-multiplier";
            EffectAudit.Evaluate(stage);
            EffectAudit.Evaluate(multiplierStage);
            bool automatic = false;
            masteryMultiplier = 0;

            void Add(EntityFact fact, object component, bool applies)
            {
                automatic |= applies;
                EffectAudit.Decide(fact, component, stage,
                    new EffectDecision(applies ? EffectDisposition.Applied : EffectDisposition.Ineligible));
            }

            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                if (!runtime.IsSubscribedOnEventBus) continue;
                var fact = runtime.Fact;
                var component = runtime.SourceBlueprintComponent;
                switch (component)
                {
                    case InitiatorCritAutoconfirm _:
                        Add(fact, component, true);
                        break;
                    case AutoConfirmCritAgainstFlanked _:
                        Add(fact, component, target.CombatState.IsFlanked);
                        break;
                    case CritAutoconfirmAgainstAlignment alignment:
                        Add(fact, component, target.Descriptor.Alignment.ValueRaw.HasComponent(alignment.EnemyAlignment));
                        break;
                    case WeaponMasteryParametrized _:
                        bool matches = blueprint != null && CombatFields.Read(fact, "<Param>k__BackingField") is FeatureParam param &&
                            param == (FeatureParam)blueprint.Category;
                        if (matches) masteryMultiplier++;
                        Add(fact, component, matches);
                        EffectAudit.Decide(fact, component, multiplierStage,
                            new EffectDecision(matches ? EffectDisposition.Available : EffectDisposition.Ineligible, matches ? 1 : 0));
                        break;
                    case KensaiWeaponMastery kensai:
                        var chosen = LoadedBlueprintReader.Read(CombatFields.Read(kensai, "m_ChosenWeaponBlueprint")) as BlueprintParametrizedFeature;
                        if (chosen == null)
                        {
                            EffectAudit.Decide(fact, component, stage, new EffectDecision(EffectDisposition.ReadFailed));
                            EffectAudit.Skip(fact, component, stage, "ChosenWeaponReferenceUnavailable", "readFailed");
                            break;
                        }
                        Add(fact, component, blueprint != null && KensaiChosenWeapon.CheckWeaponEquipped(actor, chosen) &&
                            KensaiChosenWeapon.GetChosenWeapon(actor, chosen) == blueprint.Category);
                        break;
                }
            }

            foreach (var runtime in ActiveEffectIndex.Read(target))
            {
                if (!runtime.IsSubscribedOnEventBus) continue;
                var fact = runtime.Fact;
                if (runtime.SourceBlueprintComponent is TargetCritAutoconfirm rule) Add(fact, rule, true);
                else if (runtime.SourceBlueprintComponent is TargetCritAutoconfirmFromCaster fromCaster)
                    Add(fact, fromCaster, fact.MaybeContext?.MaybeCaster == actor);
            }

            if (item != null)
                foreach (var fact in ActiveCombatReader.Enchantments(item))
                    foreach (var runtime in fact.Components)
                    {
                        if (!runtime.IsSubscribedOnEventBus) continue;
                        if (runtime.SourceBlueprintComponent is WeaponCritAutoconfirmAgainstAlignment alignment)
                            Add(fact, alignment, target.Descriptor.Alignment.ValueRaw.HasComponent(alignment.EnemyAlignment));
                        else if (runtime.SourceBlueprintComponent is WeaponCritAutoconfirmAgainstSize size)
                            Add(fact, size, target.Blueprint.Size == size.Size);
                    }

            return automatic;
        }

        internal static int Fortification(UnitEntityData target)
            => target.Get<UnitPartFortification>()?.Value ?? 0;

        internal static int ArmorDelta(UnitEntityData actor, UnitEntityData target)
        {
            const string stage = "critical-confirmation-ac";
            EffectAudit.Evaluate(stage);
            var additions = new List<ProjectedModifier>();
            foreach (var runtime in ActiveEffectIndex.Read(target))
            {
                if (!runtime.IsSubscribedOnEventBus) continue;
                var fact = runtime.Fact;
                var component = runtime.SourceBlueprintComponent;
                var descriptor = ModifierDescriptor.None;
                int basis = 0;
                ContextValue amount = null;
                bool rankValue = false, positiveOnly = false, eligible = true;
                if (component is CriticalConfirmationACBonus general)
                {
                    descriptor = general.Descriptor; basis = general.Bonus;
                    amount = general.Value; positiveOnly = general.OnlyPositiveValue;
                }
                else if (component is CriticalConfirmationACBonusAgainstFactOwner conditioned)
                {
                    descriptor = conditioned.Descriptor; basis = conditioned.Bonus;
                    amount = conditioned.Value; positiveOnly = conditioned.OnlyPositiveValue;
                    var required = CombatFields.Read(conditioned, "m_CheckedFact");
                    if (required == null)
                    {
                        EffectAudit.Decide(fact, component, stage, new EffectDecision(EffectDisposition.ReadFailed));
                        EffectAudit.Skip(fact, component, stage, "CheckedFactUnavailable", "readFailed");
                        continue;
                    }
                    eligible = CombatFields.HasFact(actor, required);
                }
                else if (component is CriticalConfirmationACBonusInHeavyArmor armored)
                {
                    descriptor = armored.Descriptor; basis = armored.Bonus; rankValue = true;
                    eligible = RestrictionsHelper.CheckArmor(target, ArmorProficiencyGroup.Heavy);
                }
                else continue;

                void Record(EffectDisposition disposition, int delta = 0)
                    => EffectAudit.Decide(fact, component, stage, new EffectDecision(disposition, delta));
                if (!eligible) { Record(EffectDisposition.Ineligible); continue; }
                bool stacks = descriptor == ModifierDescriptor.None || descriptor == ModifierDescriptor.UntypedStackable;
                if (!stacks && descriptor != ModifierDescriptor.Deflection && descriptor != ModifierDescriptor.Insight)
                {
                    Record(EffectDisposition.Unsupported);
                    EffectAudit.Skip(fact, component, stage, "UnsupportedArmorDescriptor");
                    continue;
                }
                int value;
                if (rankValue) value = checked(basis * fact.GetRank());
                else
                {
                    if (!CombatFields.Scalar(amount, fact, out int contextual))
                    {
                        Record(EffectDisposition.ReadFailed);
                        EffectAudit.Skip(fact, component, stage, "UnknownConfirmationArmorValue", "readFailed");
                        continue;
                    }
                    if (positiveOnly && contextual <= 0) { Record(EffectDisposition.Ineligible); continue; }
                    value = checked(basis + contextual);
                }
                additions.Add(new ProjectedModifier { Descriptor = (int)descriptor, Value = value, Stacks = stacks });
                Record(stacks ? EffectDisposition.Applied : EffectDisposition.Available, value);
            }
            if (additions.Count == 0) return 0;
            var existing = additions.Any(modifier => !modifier.Stacks)
                ? target.Stats.AC.Modifiers.Where(m => m.ModDescriptor == ModifierDescriptor.Deflection ||
                    m.ModDescriptor == ModifierDescriptor.Insight).Select(m => new ProjectedModifier {
                        Descriptor = (int)m.ModDescriptor, Value = m.ModValue, Stacks = false
                    }).ToArray()
                : new ProjectedModifier[0];
            return ProjectedStatMath.Project(0, existing, additions);
        }
    }
}
