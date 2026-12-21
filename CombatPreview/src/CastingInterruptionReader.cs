using System.Collections.Generic;
using System.Linq;
using Kingmaker.Armies.TacticalCombat;
using Kingmaker.Blueprints;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.Blueprints.Items.Equipment;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Components.AreaEffects;
using Kingmaker.UnitLogic.Commands.Base;
using Kingmaker.UnitLogic.FactLogic;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class CastingInterruptionReader
    {
        internal static void Append(AbilityData ability, UnitEntityData caster, Metamagic? meta,
            Dictionary<string, object> metadata, SpellCastD20State castD20)
        {
            if (!caster.IsInCombat || !caster.CombatState.IsEngaged || TacticalCombatHelper.IsActive ||
                !ability.ProvokeAttackOfOpportunity || ability.SourceItemUsableBlueprint?.Type == UsableItemType.Potion ||
                ability.RuntimeActionType != UnitCommand.CommandType.Standard) return;

            // These paths return success before the native defensive D20.
            if (!ability.Blueprint.IsSpell || ability.SourceItemUsableBlueprint?.Type == UsableItemType.Wand) return;

            var threats = caster.CombatState.EngagedBy.Where(unit => unit != null && !unit.State.IsDead &&
                unit.CombatState.AttackOfOpportunityCount > 0).ToArray();
            const string stage = "casting-interruption";
            Kingmaker.EntitySystem.EntityFactComponent autoFailSource = null;
            foreach (var entry in ActiveEffectIndex.Read(caster))
            {
                if (!entry.IsSubscribedOnEventBus) continue;
                var component = entry.SourceBlueprintComponent;
                if (component is IgnoreAttacksOfOpportunityForSpellList ignore && Matches(ability, ignore))
                {
                    EffectAudit.Decide(entry.Fact, component, stage, new EffectDecision(EffectDisposition.Applied));
                    return;
                }
                if (component is AutoFailCastingDefensively) autoFailSource = entry;
            }

            bool autoFail = autoFailSource != null;
            if (autoFail)
                EffectAudit.Decide(autoFailSource.Fact, autoFailSource.SourceBlueprintComponent, stage, new EffectDecision(EffectDisposition.Applied));
            bool counterstrike = threats.Any(unit => unit.Get<UnitPartMagus>()?.Counterstrike == true);
            var roll = autoFail ? null : ActiveD20Reader.Read(caster, null, "casting-defensively");
            if (threats.Length == 0 && (roll == null || roll.Complete && !roll.ConsumesEffect)) return;
            double? defensivePass = autoFail ? (double?)0 : null;
            int? dc = null, concentration = null;
            if (!autoFail && meta.HasValue)
            {
                var parameters = SpellParameterReader.Read(ability, caster, meta.Value);
                if (parameters.ConcentrationSpellLevel is int level && parameters.ConcentrationBase is int bonus)
                {
                    dc = SpellConcentrationMath.Difficulty(level, true);
                    concentration = SpellConcentrationReader.ReadBonus(caster, bonus, (reason, fact, component) =>
                        EffectAudit.Skip(fact, component, stage, reason, "partial"));
                    if (concentration.HasValue && roll.Complete)
                        defensivePass = roll.Resistance(concentration.Value, dc.Value);
                }
            }

            bool stateKnown = roll == null || roll.Complete && !roll.ConsumesEffect;
            double? reactivePass = threats.Length == 0 ? 1d :
                SpellConcentrationMath.NoReactiveInterruption(defensivePass, counterstrike);
            if (!stateKnown && roll?.Complete == true && reactivePass == 1 && castD20 != null)
                stateKnown = castD20.Advance(roll, 0, new int?[] { null }, out _);
            double? pass = stateKnown ? reactivePass : null;
            string reason = roll?.Complete == false ? "DefensiveConcentrationRollUnavailable"
                : roll?.ConsumesEffect == true ? "DefensiveConcentrationChangesLaterRolls"
                : "ReactiveDamageAndConcentrationUnknown";
            metadata["castInterruptionCheck"] = new Dictionary<string, object> {
                { "pass", pass }, { "status", pass.HasValue ? "Avoided" : "Unavailable" },
                { "defensivePass", defensivePass }, { "defensiveDc", dc }, { "concentration", concentration },
                { "autoFail", autoFail }, { "counterstrikePossible", counterstrike },
                { "possibleReactions", threats.Length }, { "reactivePass", reactivePass },
                { "d20Model", roll?.Data() }, { "reason", pass.HasValue ? null : reason }
            };
            if (EffectAudit.TraceSources)
                ((Dictionary<string, object>)metadata["castInterruptionCheck"])["possibleReactionSources"] =
                    threats.Select(BetaIdentity.Id).ToArray();
            if (!pass.HasValue)
                EffectAudit.Skip(null, null, stage, reason, "partial");
        }

        static bool Matches(AbilityData ability, IgnoreAttacksOfOpportunityForSpellList rule)
        {
            if (rule.CheckAbilityType && rule.Type != ability.Blueprint.Type) return false;
            if (rule.CheckDescriptor && !ability.SpellDescriptor.HasAnyFlag((SpellDescriptor)rule.SpellDescriptor)) return false;
            if (rule.CheckSchool && !(ability.MagicHackData != null ? ability.MagicHackData.SpellSchool == rule.School
                : ability.Blueprint.ComponentsArray.Any(c => c is SpellComponent spell && spell.School == rule.School))) return false;
            var spells = CombatFields.Read(rule, "m_Abilities") as List<BlueprintAbilityReference>;
            return spells != null && (spells.Count == 0 || spells.Any(reference => CombatFields.Reference(reference, ability.Blueprint)));
        }
    }
}
