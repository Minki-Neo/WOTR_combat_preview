using System.Collections.Generic;
using Kingmaker.Blueprints.Items.Equipment;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class SpellCastResistanceReader
    {
        internal static bool UsesCastingCommandChecks(AbilityData ability)
        {
            if (!ability.Blueprint.IsSpell) return false;
            var item = ability.SourceItem;
            return item == null || item.Blueprint is BlueprintItemEquipmentUsable usable && usable.Type != UsableItemType.Wand;
        }

        internal static bool Applies(AbilityData ability, UnitEntityData caster)
            => caster.State.HasCondition(UnitCondition.NegatedSpellblight) && UsesCastingCommandChecks(ability);

        internal static bool Append(AbilityData ability, UnitEntityData caster, int? casterLevel,
            Metamagic? meta, Dictionary<string, object> metadata, SpellCastD20State castD20)
        {
            const int penalty = -5;
            var gate = new Dictionary<string, object> {
                { "reason", "NegatedSpellblight" }, { "checkPenalty", penalty }
            };
            metadata["castResistanceCheck"] = gate;
            var delivery = ability.GetDeliverBlueprint(false) ?? ability.Blueprint;
            bool? preventsRoll = SpellPenetrationPreview.Bypasses(caster, delivery);
            int? threshold = SpellResistanceReader.Threshold(ability, caster, caster,
                meta.HasValue && (meta.Value & Metamagic.Piercing) != 0, gate);
            gate["threshold"] = threshold;

            // The command context's main target is the caster, which excludes
            // immunity. Post-roll exemptions do not skip the rule's D20.
            bool cannotBlock = preventsRoll == true || caster.State.Features.PrimalMagicEssence
                || delivery.IgnoreSpellResistanceForAlly || threshold == 0;
            if (SpellResistanceReader.HasTargetResistanceTrigger(caster)) return Partial("CastResistanceTriggerNotProjected");
            if (preventsRoll == true) return Finish(1, "BypassedBeforeRoll");
            if (!preventsRoll.HasValue) return Partial("CastResistanceBypassUnavailable");

            var replacement = caster.Get<UnitPartSpellResistanceCheckReplace>();
            bool? useSkill = replacement == null ? false : casterLevel.HasValue
                ? SpellPenetrationPreview.UsesSkillCheck(caster, casterLevel.Value, gate, out _) : (bool?)null;
            if (!useSkill.HasValue || !cannotBlock && (!casterLevel.HasValue || !threshold.HasValue || !meta.HasValue))
                return Partial("CastResistanceInputsUnavailable");

            int bonus = 0;
            bool incomplete = false;
            if (useSkill.Value || !cannotBlock)
            {
                bonus = SpellPenetrationPreview.Bonus(caster, ability.Blueprint, out incomplete, out var sources);
                gate["penetrationSources"] = sources;
                gate["knownPenetrationBonus"] = bonus;
            }

            if (useSkill.Value)
            {
                if (!threshold.HasValue || !meta.HasValue && threshold != 0)
                    return Partial("CastResistanceSkillDcUnavailable");
                var skill = (Dictionary<string, object>)gate["resistanceSkillReplacement"];
                var check = SpellResistanceSkillReader.ReadCheck(caster, replacement.StatType, threshold.Value,
                    checked(bonus + penalty), incomplete, skill, "cast-resistance", out bool changesLaterRolls,
                    castD20: castD20, beforeDelivery: true, ignoreFailure: cannotBlock);
                gate["check"] = check.Data();
                if (changesLaterRolls || !check.Probability.HasValue) return Partial("CastResistanceSkillStateUnavailable");
                return Finish(cannotBlock ? 1 : check.Probability.Value, cannotBlock ? "RolledWithoutBlocking" : "Estimated");
            }

            var roll = ActiveD20Reader.Read(caster, caster, "sr", ability: ability);
            gate["d20Model"] = roll.Data();
            if (!roll.Complete || incomplete) return Partial("CastResistanceRollUnavailable");
            int penetration = cannotBlock ? 0 : checked(casterLevel.Value + bonus + penalty);
            bool track = roll.ConsumesEffect || castD20?.Affects(roll) == true;
            if (track)
            {
                if (castD20 == null || !castD20.Advance(roll, penetration, new[] { cannotBlock ? null : threshold }, out var pass))
                    return Partial("CastResistanceChangesLaterRolls");
                gate["trackedCastResistanceD20"] = true;
                return Finish(cannotBlock ? 1 : pass.Value, cannotBlock ? "RolledWithoutBlocking" : "Estimated");
            }
            return Finish(cannotBlock ? 1 : roll.Resistance(penetration, threshold.Value),
                cannotBlock ? "RolledWithoutBlocking" : "Estimated");

            bool Finish(double pass, string status)
            {
                gate["status"] = status;
                gate["pass"] = pass;
                return true;
            }

            bool Partial(string reason)
            {
                gate["status"] = "Unavailable";
                gate["reason"] = reason;
                gate["pass"] = cannotBlock ? (double?)1 : null;
                metadata["unresolvedPreDeliveryD20"] = reason;
                EffectAudit.Skip(null, null, "cast-resistance", reason, "partial");
                return false;
            }
        }
    }
}
