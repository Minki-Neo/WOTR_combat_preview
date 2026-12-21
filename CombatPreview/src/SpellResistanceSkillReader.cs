using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.UnitLogic.Buffs.Blueprints;
using Kingmaker.UnitLogic.Mechanics.Components;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.PubSubSystem;
using Kingmaker.RuleSystem.Rules;
using Kingmaker.UnitLogic.Buffs.Components;

namespace CombatPreview
{
    internal static class SpellResistanceSkillReader
    {
        internal static SpellCheckRecord Read(UnitEntityData caster, StatType selectedSkill, int resistance,
            int penetrationBonus, bool penetrationIncomplete, Dictionary<string, object> metadata,
            string sharedAttackFact, bool allowSharedLifecycle, Dictionary<string, D20RollLifecycle.FactSlot> sharedSlots,
            ProjectileRerollSequence attackSequence, SpellCastD20State castD20, bool averageCast, bool trackRepeated)
        {
            var selection = (Dictionary<string, object>)metadata["resistanceSkillReplacement"];
            var check = ReadCheck(caster, selectedSkill, resistance, penetrationBonus, penetrationIncomplete, selection,
                "sr-skill", out _, sharedAttackFact, allowSharedLifecycle, sharedSlots, attackSequence, castD20, averageCast,
                trackRepeated: trackRepeated);
            if (selection.ContainsKey("preDeliveryD20Averaged")) metadata["preDeliveryD20Averaged"] = true;
            return check;
        }

        internal static StatType ResolveSkill(UnitEntityData caster, StatType selectedSkill)
            => selectedSkill == StatType.SkillUseMagicDevice && caster.State.Features.FoolMagicFeature
                ? StatType.SkillPersuasion : selectedSkill;

        internal static SpellCheckRecord ReadCheck(UnitEntityData caster, StatType selectedSkill, int threshold, int extraBonus,
            bool inputsIncomplete, Dictionary<string, object> selection, string stage, out bool changesLaterRolls,
            string sharedAttackFact = null, bool allowSharedLifecycle = false, Dictionary<string, D20RollLifecycle.FactSlot> sharedSlots = null,
            ProjectileRerollSequence attackSequence = null, SpellCastD20State castD20 = null, bool averageCast = false,
            bool beforeDelivery = false, bool ignoreFailure = false, bool trackRepeated = false)
        {
            var skill = ResolveSkill(caster, selectedSkill);
            var stat = caster.Stats.GetStat(skill);
            int? value = CombatFields.CachedStat(stat);
            bool attribute = stat is ModifiableValueAttributeStat;
            // RuleSkillCheck.UpdateValues refreshes StatValue after RecalculateFromProgression.
            if (attribute && value.HasValue) value = value.Value / 2 - 5;
            int? dc = null;
            int difficultyAdjustment = 0;
            try { dc = RuleSkillCheck.AdjustDCByDifficulty(threshold, out difficultyAdjustment, false); }
            catch (NullReferenceException) { }
            EffectAudit.Evaluate(stage);
            bool complete = dc.HasValue && value.HasValue;
            if (!complete) EffectAudit.Skip(null, null, stage, "SkillStatOrDifficultyUnavailable", "readFailed");

            bool take10 = false;
            int? successBonus = null;
            string successFact = null;
            var effects = ActiveEffectIndex.Read(caster).Concat(EquippedEffectIndex.Read(caster).Components).Distinct();
            foreach (var runtime in effects)
            {
                if (!runtime.IsSubscribedOnEventBus) continue;
                var part = runtime.SourceBlueprintComponent;
                var type = part?.GetType();
                if (type == typeof(Take10ForSuccess))
                {
                    var rule = (Take10ForSuccess)part;
                    bool matches = rule.Skill == skill && (skill != StatType.SkillUseMagicDevice || rule.AnyType);
                    take10 |= matches;
                    EffectAudit.Decide(runtime.Fact, part, stage,
                        new EffectDecision(matches ? EffectDisposition.Applied : EffectDisposition.Ineligible));
                    continue;
                }
                if (type == typeof(SkillSuccessIfBonus))
                {
                    if (runtime.Fact.MaybeContext == null)
                    {
                        EffectAudit.Decide(runtime.Fact, part, stage, new EffectDecision(EffectDisposition.Ineligible));
                        continue;
                    }
                    if (!successBonus.HasValue && CombatFields.Scalar(((SkillSuccessIfBonus)part).Value, runtime.Fact, out int amount))
                    {
                        successBonus = amount;
                        if (amount > 0 && CombatFields.Blueprint(runtime.Fact) is BlueprintBuff blueprint
                            && blueprint.ComponentsArray.Count(c => c is SkillSuccessIfBonus) == 1
                            && blueprint.ComponentsArray.All(c => c is SkillSuccessIfBonus || c is ContextRankConfig || c is SpellDescriptorComponent))
                            successFact = BetaIdentity.Id(runtime.Fact);
                        EffectAudit.Decide(runtime.Fact, part, stage, new EffectDecision(EffectDisposition.Applied, amount));
                        continue;
                    }
                }
                bool skillHandler = runtime is IInitiatorRulebookHandler<RuleSkillCheck> || part is IInitiatorRulebookHandler<RuleSkillCheck>;
                if (!skillHandler || type == typeof(CraftBonus) || type == typeof(TrapPerceptionBonus) ||
                    !attribute && (type == typeof(BuffAbilityRollsBonus) || type == typeof(NegativeLevelComponent))) continue;
                complete = false;
                EffectAudit.Decide(runtime.Fact, part, stage, new EffectDecision(EffectDisposition.Unsupported));
                EffectAudit.Skip(runtime.Fact, part ?? (object)runtime, stage, "UnhandledSkillCheckHandler");
            }

            // The installed global Knowledge World handler modifies skills for party members.
            var party = CombatFields.Read(Kingmaker.Game.Instance?.Player, "m_PartyAndPets") as List<UnitEntityData>;
            if (party?.Contains(caster) == true)
                foreach (var member in party)
                    foreach (var runtime in ActiveEffectIndex.Read(member))
                        if (runtime.IsSubscribedOnEventBus &&
                            runtime.SourceBlueprintComponent?.GetType() == typeof(TricksterKnowledgeWorldSkillBonus))
                        {
                            complete = false;
                            EffectAudit.Skip(runtime.Fact, runtime.SourceBlueprintComponent, stage, "PartySkillStatModifierUnmodeled");
                        }

            int? total = value.HasValue ? checked(value.Value + extraBonus) : (int?)null;
            bool fixedSuccess = take10 && total.HasValue && dc.HasValue && (long)10 + total.Value >= dc.Value;
            var model = fixedSuccess && !inputsIncomplete ? new D20RollModel() : ActiveD20Reader.ReadSkill(caster, skill);
            bool known = complete && !inputsIncomplete && model.Complete;
            int AvailableBonus(IReadOnlyDictionary<string, int> spent)
                => successFact != null && spent?.ContainsKey(successFact) == true ? 0 : successBonus.GetValueOrDefault();
            double Probability(D20RollModel rolls, IReadOnlyDictionary<string, int> spent)
                => rolls.SkillResistance(total.Value, dc.Value, take10, AvailableBonus(spent));
            bool bonusMayBeConsumed = successBonus.GetValueOrDefault() > 0 && !fixedSuccess;
            bool trackCastSkill = beforeDelivery && castD20 != null && !fixedSuccess
                && (model.ConsumesEffect || castD20.Affects(model) || successFact != null);
            double? stagePass = null;
            bool trackedCastSkill = trackCastSkill && known && (!bonusMayBeConsumed || successFact != null)
                && castD20.AdvanceSkill(model, total.Value, dc.Value, out stagePass, ignoreFailure, successFact, successBonus.GetValueOrDefault());
            double? average = averageCast && known ? castD20.AverageSingleRoll(model, Probability) : null;
            var projectedSpent = !beforeDelivery && attackSequence?.InitialRemoved == null ? castD20?.Spent : null;
            if (projectedSpent != null) model = castD20.Apply(model);
            if (!model.Complete) EffectAudit.Skip(null, null, stage, "SkillD20ModifiersUnavailable");
            double? chance = known ? stagePass ?? average ?? Probability(model, projectedSpent) : null;
            int projectedBonus = AvailableBonus(projectedSpent);
            if (fixedSuccess || projectedBonus <= 0) successFact = null;
            if (trackedCastSkill) selection["trackedCastSkillD20"] = true;
            if (average.HasValue) selection["preDeliveryD20Averaged"] = true;
            bool sharesGroup = !fixedSuccess && sharedSlots != null &&
                (successFact != null && sharedSlots.ContainsKey(successFact) || model.Modifiers.Any(modifier =>
                    modifier.FactKey != null && sharedSlots.ContainsKey(modifier.FactKey)));
            bool sharesAttack = sharesGroup || sharedAttackFact != null && !fixedSuccess
                && model.Modifiers.Any(modifier => modifier.FactKey == sharedAttackFact);
            var repeated = (sharesAttack ? allowSharedLifecycle : trackRepeated && successFact != null)
                && chance.HasValue && (projectedBonus <= 0 || successFact != null)
                && (!sharesGroup || attackSequence?.ByRemoved != null)
                ? D20RollLifecycle.ReadSkillResistance(model, total.Value, dc.Value, projectedBonus,
                    sharesAttack ? sharedAttackFact : null, sharesGroup ? attackSequence : null, successFact)
                : null;
            bool unresolvedShared = sharesAttack && repeated == null;
            if (unresolvedShared)
            {
                chance = null;
                EffectAudit.Skip(null, null, stage, "SharedProjectileSkillResistanceLifecycleUnavailable", "partial");
            }
            changesLaterRolls = !trackedCastSkill && (model.ConsumesEffect || bonusMayBeConsumed || trackCastSkill);
            selection["effectiveStat"] = skill.ToString();
            selection["finalStatValue"] = value;
            selection["difficultyDCAdjustment"] = dc.HasValue ? (int?)difficultyAdjustment : null;
            selection["adjustedDC"] = dc;
            selection["take10Eligible"] = take10;
            selection["take10"] = fixedSuccess && complete && !inputsIncomplete;
            selection["successBonus"] = projectedBonus;
            var modelData = model.Data();
            modelData["consumesEffect"] = model.ConsumesEffect || projectedBonus > 0 && !fixedSuccess;
            if (EffectAudit.TraceSources && successFact != null) selection["successBonusFact"] = successFact;
            return new SpellCheckRecord {
                Kind = "sr", Type = skill.ToString(), Status = chance.HasValue ? "Estimated" : "Unavailable",
                Source = "ReadOnlySkillResistance", Reason = inputsIncomplete ? "SomePenetrationModifiersUnavailable" :
                    unresolvedShared ? "SharedProjectileSkillResistanceLifecycleUnavailable" :
                    chance.HasValue ? "SkillReplacementWithSupportedBonuses" : "SkillReplacementProbabilityUnavailable",
                Probability = chance, Bonus = total, Threshold = dc, D20Model = modelData, RepeatedResistance = repeated,
                UnresolvedSharedAttackResistance = unresolvedShared
            };
        }
    }
}
