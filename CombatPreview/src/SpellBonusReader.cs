using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints;
using Kingmaker.UnitLogic.FactLogic;
using Kingmaker.Enums;
using Kingmaker.RuleSystem;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class SpellBonusReader
    {
        internal sealed class DamageSources : List<EntityFactComponent> { }
        static DamageSources ActiveDamageSources(UnitEntityData caster)
        {
            var active = ActiveEffectIndex.Read(caster);
            if (ScopedReadMemo<UnitEntityData, DamageSources>.TryGet(caster, out var sources)) return sources;
            sources = new DamageSources();
            foreach (var runtime in active)
            {
                var fact = runtime.Fact;
                if (!runtime.IsSubscribedOnEventBus) continue;
                var type = runtime.SourceBlueprintComponent?.GetType();
                if (type == typeof(SpecificSpellDamageBonus) || type == typeof(DiceDamageBonusOnSpell) || type == typeof(DraconicBloodlineArcana))
                    sources.Add(runtime);
                else if (!OutgoingDamageReader.Handles(runtime.SourceBlueprintComponent) && !AttackEffectReader.IsDistanceDamage(runtime.SourceBlueprintComponent)
                    && !WeaponParameterDamageReader.Handles(runtime.SourceBlueprintComponent))
                    EffectAudit.Candidate(fact, runtime.SourceBlueprintComponent, "spellDamage");
            }
            ScopedReadMemo<UnitEntityData, DamageSources>.Put(caster, sources);
            return sources;
        }
        internal static int Bonus(AbilityData ability, UnitEntityData caster, int dice, BlueprintComponent[] components,
            int? cl, Metamagic? meta, int? rankBonus, List<string> sources, int[] observedRanks = null)
        {
            if (ability == null || caster == null) return 0;
            const string stage = "spellDamage";
            EffectAudit.Evaluate(stage);
            int bonus = 0;
            foreach (var runtime in ActiveDamageSources(caster))
            {
                var fact = runtime.Fact;
                var component = runtime.SourceBlueprintComponent;
                void Record(EffectDisposition status, int delta = 0) =>
                    EffectAudit.Decide(fact, component, stage, new EffectDecision(status, delta));
                void ReportFailure(string reason)
                {
                    Record(EffectDisposition.ReadFailed);
                    EffectAudit.Skip(fact, component, stage, reason, "readFailed");
                    sources.Add(CombatFields.Label(fact) + ": 주문 피해 보정 판독 실패");
                }
                bool Matches(object references)
                {
                    if (!(references is IEnumerable spells))
                    {
                        ReportFailure("MissingSpellReferences");
                        return false;
                    }
                    if (spells.Cast<object>().Any(spell => CombatFields.Reference(spell, ability.Blueprint))) return true;
                    Record(EffectDisposition.Ineligible);
                    return false;
                }
                int? amount;
                int multiplier = 1;
                if (component?.GetType() == typeof(SpecificSpellDamageBonus))
                {
                    if (!Matches(CombatFields.Read(component, "m_Spell"))) continue;
                    amount = ((SpecificSpellDamageBonus)component).Bonus;
                }
                else if (component?.GetType() == typeof(DiceDamageBonusOnSpell)
                    || component?.GetType() == typeof(DraconicBloodlineArcana))
                {
                    bool useContext;
                    Kingmaker.UnitLogic.Mechanics.ContextValue contextValue;
                    if (component is DiceDamageBonusOnSpell perDie)
                    {
                        if (!Matches(CombatFields.Read(component, "m_Spells"))) continue;
                        useContext = perDie.UseContextBonus; contextValue = perDie.Value;
                    }
                    else
                    {
                        var bloodline = (DraconicBloodlineArcana)component;
                        if (!ability.SpellDescriptor.HasAnyFlag((SpellDescriptor)bloodline.SpellDescriptor)
                            || bloodline.SpellsOnly && !ability.Blueprint.IsSpell || ability.Blueprint.Type == Kingmaker.UnitLogic.Abilities.Blueprints.AbilityType.Physical)
                        {
                            Record(EffectDisposition.Ineligible);
                            continue;
                        }
                        useContext = bloodline.UseContextBonus; contextValue = bloodline.Value;
                    }
                    // Both game handlers use RuleCalculateDamage.Reason.Context:
                    // the damage spell's context, rather than the source fact.
                    amount = useContext
                        ? SpellDamagePreview.Value(contextValue, components, cl, meta, caster, rankBonus, observedRanks) : 1;
                    multiplier = dice;
                }
                else continue;
                if (!AttackEffectRules.TryAddDamage(ref bonus, amount, multiplier, out int value))
                {
                    ReportFailure(amount.HasValue ? "BonusOutOfRange" : "DynamicBonus");
                    continue;
                }
                Record(EffectDisposition.Applied, value);
                sources.Add(CombatFields.Label(fact) + ": 피해 " + value.ToString("+0;-0;0"));
            }
            return bonus;
        }
        internal static int? TargetBonus(UnitEntityData caster, UnitEntityData target, List<string> sources,
            bool weaponDamage = false, bool allowPartial = false)
        {
            if (caster == null || target == null) return 0;
            const string stage = "targetDamage";
            EffectAudit.Evaluate(stage);
            bool disabled = caster.Get<UnitPartDisableBonusForDamage>()?.DisableAdditionalDamage == true;
            int result = 0;
            bool incomplete = false;
            foreach (var runtime in ActiveEffectIndex.Read(target))
            {
                if (!runtime.IsSubscribedOnEventBus ||
                    !(runtime.SourceBlueprintComponent is DamageBonusAgainstTarget rule)) continue;
                var fact = runtime.Fact;
                var owner = fact.MaybeContext?.MaybeCaster;
                if (!AttackEffectRules.TargetDamageApplies(disabled, weaponDamage, rule.ApplyToSpellDamage,
                    rule.CheckCaster, caster == owner, rule.CheckCasterFriend, owner != null && caster.GroupId == owner.GroupId))
                {
                    EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Ineligible));
                    continue;
                }
                if (!CombatFields.Scalar(rule.Value, fact, out int value))
                {
                    incomplete = true;
                    EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.ReadFailed));
                    EffectAudit.Skip(fact, rule, stage, "DynamicBonus", "readFailed");
                    sources.Add(CombatFields.Label(fact) + ": 대상별 피해 보정의 동적 값 미확인");
                    continue;
                }
                result = checked(result + value);
                EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Applied, value));
                sources.Add(CombatFields.Label(fact) + ": 대상별 피해 " + value.ToString("+0;-0;0"));
            }
            var conditionalModifiers = new List<ProjectedModifier>();
            foreach (var runtime in ActiveEffectIndex.Read(caster))
            {
                if (!runtime.IsSubscribedOnEventBus || runtime.SourceBlueprintComponent?.GetType() != typeof(DamageBonusConditional)) continue;
                var rule = (DamageBonusConditional)runtime.SourceBlueprintComponent;
                var fact = runtime.Fact;
                bool? applies = rule.OnlyWeaponDamage && !weaponDamage ? false :
                    WeaponDamageConditions.Evaluate(rule.Conditions, rule.CheckWielder ? caster : target, fact.MaybeContext?.MaybeCaster);
                if (applies == false)
                {
                    EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Ineligible));
                    continue;
                }
                if (!applies.HasValue || !CombatFields.Scalar(rule.Bonus, fact, out int amount))
                {
                    incomplete = true;
                    EffectAudit.Skip(fact, rule, stage, "ConditionalDamageBonusUnavailable", "partial");
                    sources.Add(CombatFields.Label(fact) + ": 조건부 피해 보정 미확인");
                    continue;
                }
                conditionalModifiers.Add(new ProjectedModifier { Value = amount, Descriptor = (int)rule.Descriptor, Stacks = rule.Descriptor.IsStackable() });
                EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Applied, amount));
                sources.Add(CombatFields.Label(fact) + ": 조건부 피해 " + amount.ToString("+0;-0;0"));
            }
            result = checked(result + RuleBonusMath.Sum(conditionalModifiers));
            return incomplete && !allowPartial ? (int?)null : result;
        }
    }
}
