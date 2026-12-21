using Kingmaker.Designers.Mechanics.EquipmentEnchants;
using Kingmaker.EntitySystem;

namespace CombatPreview
{
    internal static class WeaponEnchantmentDefense
    {
        const string Stage = "weapon-enchantment-defense";

        // Both observed game handlers match the damage's SourceFact by reference.
        internal static void Apply(EntityFact source, DamageTerm term)
        {
            EffectAudit.Evaluate(Stage);
            foreach (var runtime in source.Components)
            {
                if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is IgnoreResistanceForDamageFromEnchantment rule))
                    continue;
                term.IgnoreReduction |= rule.IgnoreReduction;
                term.IgnoreImmunities |= rule.IgnoreImmunities;
                EffectAudit.Decide(source, rule, Stage, new EffectDecision(rule.IgnoreReduction || rule.IgnoreImmunities
                    ? EffectDisposition.Applied : EffectDisposition.Ineligible));
            }
        }
    }
}
