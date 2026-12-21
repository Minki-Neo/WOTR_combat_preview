using System.Collections.Generic;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;
using Kingmaker.UnitLogic.FactLogic;

namespace CombatPreview
{
    internal static class IncomingWeaponPropertyReader
    {
        const string Stage = "incoming-weapon-properties";

        // RulePrepareDamage changes only the first component, and only if physical.
        // These adjustments belong to target mitigation, not attack bonus or weapon damage.
        internal static void Apply(UnitEntityData target, ItemEntityWeapon weapon, WeaponTraits traits, List<string> notes)
        {
            EffectAudit.Evaluate(Stage);
            foreach (var runtime in ActiveEffectIndex.Read(target))
            {
                if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is AddIncomingDamageWeaponProperty rule)) continue;
                var fact = runtime.Fact;
                if (rule.GetType() != typeof(AddIncomingDamageWeaponProperty))
                {
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Unsupported));
                    EffectAudit.Skip(fact, rule, Stage, "DerivedIncomingWeaponProperties");
                    continue;
                }
                if (!traits.PrimaryKind.HasValue || traits.PrimaryKind == DamageKind.Unknown)
                {
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.ReadFailed));
                    EffectAudit.Skip(fact, rule, Stage, "PrimaryWeaponDamageTypeUnknown", "readFailed");
                    continue;
                }
                if (traits.PrimaryKind != DamageKind.Physical ||
                    rule.CheckRange && weapon.Blueprint.IsRanged != rule.IsRanged ||
                    rule.CheckWeaponType && !CombatFields.Reference(CombatFields.Read(rule, "m_WeaponType"), weapon.Blueprint.Type))
                {
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Ineligible));
                    continue;
                }
                // The installed handler ORs alignment and reality only when the
                // requested bits are already present, leaving the masks unchanged.
                bool unknownEnhancement = rule.AddMagic && !traits.Known;
                if (unknownEnhancement)
                {
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.ReadFailed));
                    EffectAudit.Skip(fact, rule, Stage, "PrimaryWeaponEnhancementUnknown", "readFailed");
                }
                int oldMaterial = traits.Materials, oldForm = traits.Form;
                int magic = SupportedCombatRules.ApplyPhysicalDamageProperties(traits, rule.AddMagic && !unknownEnhancement,
                    rule.AddMaterial ? (int)rule.Material : 0, rule.AddForm ? (int)rule.Form : 0);
                bool material = oldMaterial != traits.Materials, form = oldForm != traits.Form;
                if (magic != 0 || material || form)
                {
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Applied, magic));
                    notes.Add(CombatFields.Label(fact) + " · 피격 무기 피해 속성"
                        + (magic != 0 ? " · 마법 강화" : "") + (material ? " · " + rule.Material : "")
                        + (form ? " · " + rule.Form : ""));
                }
                else if (!unknownEnhancement)
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Ineligible));
            }
        }
    }
}
