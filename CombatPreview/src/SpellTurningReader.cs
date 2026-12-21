using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Abilities;

namespace CombatPreview
{
    internal static class SpellTurningReader
    {
        internal static bool Applies(AbilityData ability, UnitEntityData target, bool mainTarget, out string label)
        {
            label = null;
            const string stage = "spell-turning";
            EffectAudit.Evaluate(stage);
            foreach (var runtime in ActiveEffectIndex.Read(target))
            {
                if (!runtime.IsSubscribedOnEventBus || runtime.SourceBlueprintComponent is not SpellTurning rule) continue;
                var fact = runtime.Fact;
                if (rule.GetType() != typeof(SpellTurning))
                { EffectAudit.Skip(fact, rule, stage, "DerivedSpellTurning", "partial"); continue; }
                var descriptors = CombatFields.Read(rule, "m_SpellDescriptorOnly");
                var selected = CombatFields.Read(rule, "m_SpecificSpellsOnly") as Array;
                if (descriptors is not SpellDescriptorWrapper mask || selected == null)
                { EffectAudit.Skip(fact, rule, stage, "SpellTurningFilterUnavailable", "readFailed"); continue; }
                if (CombatFields.Bool(rule, "m_SpellResistanceOnly") && !ability.SpellResistance
                    || (SpellDescriptor)mask != 0 && !ability.SpellDescriptor.HasAnyFlag(mask)
                    || selected.Length > 0 && !selected.Cast<object>().Any(reference => CombatFields.Reference(reference, ability.Blueprint)))
                { EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Ineligible)); continue; }
                if (!mainTarget)
                { EffectAudit.Skip(fact, rule, stage, "SpellTurningMainTargetUnresolved", "partial"); continue; }
                label = CombatFields.Label(fact);
                EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Applied));
                return true;
            }
            return false;
        }
    }
}
