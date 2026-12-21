using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Blueprints;
using Kingmaker.Blueprints;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Enums;
using Kingmaker.PubSubSystem;
using Kingmaker.RuleSystem.Rules;
using Kingmaker.UnitLogic.Buffs.Blueprints;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class SpellPenetrationPreview
    {
        internal static IEnumerable<Type> SourceTraceHandlers()
        {
            yield return typeof(SpellPenetrationBonus);
            yield return typeof(SpellPenetrationMythicBonus);
            yield return typeof(BindAbilitiesToClass);
            yield return typeof(AlliedSpellcaster);
        }

        internal static bool IsTeamworkHandler(Type type) => type == typeof(AlliedSpellcaster);

        internal static EffectDecision ConcentrationTeamwork(UnitEntityData caster, object component)
        {
            var teamwork = (AlliedSpellcaster)component;
            return NearbyTeamworkReader.Read(caster, teamwork.Radius,
                CombatFields.Read(component, "m_AlliedSpellcasterFact"), out _);
        }

        static bool IsBypassHandler(object component) => component?.GetType() == typeof(IgnoreSpellResistanceForSpells);

        internal static bool? Bypasses(UnitEntityData caster, BlueprintAbility delivery)
        {
            const string stage = "sr-bypass";
            EffectAudit.Evaluate(stage);
            bool bypass = false, unread = false;
            foreach (var runtime in ActiveEffectIndex.Read(caster))
            {
                var component = runtime.SourceBlueprintComponent;
                if (!runtime.IsSubscribedOnEventBus || !IsBypassHandler(component)) continue;
                var rule = (IgnoreSpellResistanceForSpells)component;
                var fact = runtime.Fact;
                bool? listed = null;
                if (!rule.AllSpells && CombatFields.Read(rule, "m_AbilityList") is BlueprintAbilityReference[] references)
                    listed = references.Any(reference => CombatFields.Reference(reference, delivery) ||
                        CombatFields.Reference(reference, delivery?.Parent));

                var decision = AttackEffectRules.SrBypass(rule.AllSpells, listed);
                EffectAudit.Decide(fact, rule, stage, decision);
                if (decision.Status == EffectDisposition.ReadFailed)
                {
                    unread = true;
                    EffectAudit.Skip(fact, rule, stage, "AbilityListUnavailable", "readFailed");
                }
                bypass |= decision.Status == EffectDisposition.Applied;
            }
            return bypass || !unread ? (bool?)bypass : null;
        }

        internal static bool? UsesSkillCheck(UnitEntityData caster, int casterLevel, Dictionary<string, object> metadata,
            out StatType skill)
        {
            var replacement = caster.Get<UnitPartSpellResistanceCheckReplace>();
            skill = replacement?.StatType ?? default;
            if (replacement == null) return false;
            var stat = CombatFields.CachedStat(caster.Stats.GetStat(replacement.StatType));
            int? progressed = null;
            if (stat.HasValue && replacement.Progression != null)
            {
                // CalculateValue uses only the progression parameters and the supplied number.
                try { progressed = replacement.Progression.CalculateValue(stat.Value); }
                catch (ArithmeticException) { }
                catch (ArgumentOutOfRangeException) { }
            }
            bool? selected = AttackEffectRules.UsesSkillForResistance(casterLevel, progressed);
            metadata["resistanceSkillReplacement"] = new Dictionary<string, object> {
                { "stat", replacement.StatType.ToString() }, { "statValue", stat },
                { "selectionValue", progressed }, { "casterLevel", casterLevel }, { "selected", selected }
            };
            if (!selected.HasValue)
                EffectAudit.Skip(null, replacement, "penetration", "UnknownSkillReplacementProgression", "readFailed");
            return selected;
        }

        static bool TryValue(ContextValue value, EntityFact fact, out int amount)
        {
            if (CombatFields.Scalar(value, fact, out amount)) return true;
            var context = fact.MaybeContext;
            if (context == null || value == null) return false;
            // Use the effect's original caster, including buffs granted by another unit.
            var caster = context.MaybeCaster;
            if (caster == null) return false;
            var property = UnitContextValueReader.Read(value, caster);
            if (property.HasValue)
            {
                amount = property.Value;
                return true;
            }
            if (value.ValueType != ContextValueType.CasterBuffRank) return false;
            var blueprint = context.AssociatedBlueprint as BlueprintBuff;
            amount = blueprint == null ? 0 : (caster.Buffs.GetFact(blueprint)?.GetRank() ?? 0) * value.Value;
            return true;
        }

        internal static int Bonus(UnitEntityData caster, BlueprintAbility ability, out bool unsupported, out List<Dictionary<string, object>> sources)
        {
            unsupported = false;
            sources = new List<Dictionary<string, object>>();
            var modifiers = new List<ProjectedModifier>();
            var bestByDescriptor = new Dictionary<ModifierDescriptor, Dictionary<string, object>>();
            const string stage = "penetration";
            EffectAudit.Evaluate(stage);
            var candidates = new List<(EntityFact Fact, object Component, Dictionary<string, object> Row)>();
            foreach (var runtime in ActiveEffectIndex.Read(caster))
            {
                if (!runtime.IsSubscribedOnEventBus) continue;
                var fact = runtime.Fact;
                var component = runtime.SourceBlueprintComponent;
                if (IsBypassHandler(component)) continue;
                if (component is BindAbilitiesToClass binding && component.GetType() == typeof(BindAbilitiesToClass))
                {
                    var references = CombatFields.Read(binding, "m_Abilites") as BlueprintAbilityReference[];
                    if (!binding.FullCasterChecks || (references != null && !references.Any(r => CombatFields.Reference(r, ability)))) continue;
                }
                if (!(component is AlliedSpellcaster) && !(component is SpellPenetrationBonus) &&
                    !(component is SpellPenetrationMythicBonus) && !(component is IInitiatorRulebookHandler<RuleSpellResistanceCheck>)) continue;
                var row = new Dictionary<string, object> {
                    { "fact", CompletedAttackEvidence.Fact(fact) }, { "component", component.GetType().Name }
                };
                sources.Add(row);
                void RecordFailure(string reason, EffectDisposition disposition)
                {
                    row["status"] = reason;
                    row["unresolved"] = true;
                    EffectAudit.Decide(fact, component, stage, new EffectDecision(disposition));
                    EffectAudit.Skip(fact, component, stage, reason,
                        disposition == EffectDisposition.ReadFailed ? "readFailed" : "unsupported");
                }
                int value;
                ModifierDescriptor descriptor;
                if (component.GetType() == typeof(SpellPenetrationBonus))
                {
                    var bonus = (SpellPenetrationBonus)component;
                    descriptor = bonus.Descriptor;
                    row["valueType"] = bonus.Value?.ValueType.ToString();
                    row["property"] = bonus.Value?.Property.ToString();
                    if (bonus.CheckFact && !CombatFields.HasFact(caster, CombatFields.Read(bonus, "m_RequiredFact")))
                    {
                        row["status"] = "RequiredFactAbsent";
                        EffectAudit.Decide(fact, component, stage, new EffectDecision(EffectDisposition.Ineligible));
                        continue;
                    }
                    if (!TryValue(bonus.Value, fact, out value))
                    {
                        RecordFailure("UnknownValue", EffectDisposition.ReadFailed);
                        unsupported = true;
                        continue;
                    }
                }
                else if (component.GetType() == typeof(SpellPenetrationMythicBonus))
                {
                    var greater = CombatFields.Read(component, "m_Greater");
                    if (greater == null)
                    {
                        RecordFailure("GreaterFeatReferenceUnavailable", EffectDisposition.ReadFailed);
                        unsupported = true;
                        continue;
                    }
                    bool hasGreater = CombatFields.HasFact(caster, greater);
                    int mythicRank = caster.Progression.MythicLevel;
                    value = AttackEffectRules.MythicPenetration(mythicRank, hasGreater);
                    descriptor = ModifierDescriptor.UntypedStackable;
                    row["mythicRank"] = mythicRank;
                    row["hasGreaterPenetration"] = hasGreater;
                }
                else if (component.GetType() == typeof(AlliedSpellcaster))
                {
                    var teamwork = (AlliedSpellcaster)component;
                    var decision = NearbyTeamworkReader.Read(caster, teamwork.Radius,
                        CombatFields.Read(component, "m_AlliedSpellcasterFact"), out var ally);
                    row["radiusFeet"] = teamwork.Radius;
                    if (decision.Status == EffectDisposition.ReadFailed)
                    {
                        RecordFailure("TeamworkInputsUnavailable", decision.Status);
                        unsupported = true;
                        continue;
                    }
                    if (decision.Status != EffectDisposition.Applied)
                    {
                        row["status"] = "NoQualifyingTeamworkAlly";
                        EffectAudit.Decide(fact, component, stage, decision);
                        continue;
                    }
                    if (EffectAudit.TraceSources) row["qualifyingAlly"] = BetaIdentity.Id(ally);
                    value = decision.Delta;
                    descriptor = ModifierDescriptor.UntypedStackable;
                }
                else
                {
                    RecordFailure("UnknownHandler", EffectDisposition.Unsupported);
                    unsupported = true;
                    continue;
                }

                bool stacks = descriptor.IsStackable();
                row["descriptor"] = descriptor.ToString();
                row["stackable"] = stacks;
                row["value"] = value;
                if (!stacks && (!bestByDescriptor.TryGetValue(descriptor, out var best) || (int)best["value"] < value))
                    bestByDescriptor[descriptor] = row;
                candidates.Add((fact, component, row));
                modifiers.Add(new ProjectedModifier { Value = value, Descriptor = (int)descriptor, Stacks = stacks });
            }
            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                var modifier = modifiers[i];
                bool applied = modifier.Stacks || ReferenceEquals(bestByDescriptor[(ModifierDescriptor)modifier.Descriptor], candidate.Row);
                candidate.Row["status"] = applied ? "Applied" : "SuppressedByStacking";
                candidate.Row["appliedValue"] = applied ? modifier.Value : 0;
                EffectAudit.Decide(candidate.Fact, candidate.Component, stage,
                    new EffectDecision(applied ? EffectDisposition.Applied : EffectDisposition.Suppressed, applied ? modifier.Value : 0));
            }
            return RuleBonusMath.Sum(modifiers);
        }
    }
}
