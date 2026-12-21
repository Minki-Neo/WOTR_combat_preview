using System.Collections.Generic;
using Kingmaker.Blueprints;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;

namespace CombatPreview
{
    internal static class SpellSaveDcReader
    {
        const string Stage = "save-event-dc";

        internal static void ExcludeNonSource(UnitEntityData source, UnitEntityData target)
        {
            if (target == null || ReferenceEquals(source, target)) return;
            foreach (var entry in ActiveEffectIndex.Read(target))
                if (entry.IsSubscribedOnEventBus && entry.SourceBlueprintComponent is IncreaseCastersSavingThrowTypeDC rule)
                    EffectAudit.Decide(entry.Fact, rule, Stage, new EffectDecision(EffectDisposition.Ineligible));
        }

        internal static int Modifier(UnitEntityData source, SavingThrowType type,
            IEnumerable<BlueprintComponent> projected = null)
        {
            if (source == null || type == SavingThrowType.Unknown) return 0;
            EffectAudit.Evaluate(Stage);
            int total = 0;
            if (projected != null)
            {
                foreach (var component in projected)
                    if (component is IncreaseCastersSavingThrowTypeDC rule && rule.Type == type)
                        total = unchecked(total + rule.BonusDC);
                return total;
            }
            foreach (var entry in ActiveEffectIndex.Read(source))
            {
                if (!entry.IsSubscribedOnEventBus || !(entry.SourceBlueprintComponent is IncreaseCastersSavingThrowTypeDC rule))
                    continue;
                bool matches = rule.Type == type;
                EffectAudit.Decide(entry.Fact, rule, Stage, new EffectDecision(
                    matches ? EffectDisposition.Applied : EffectDisposition.Ineligible, matches ? rule.BonusDC : 0));
                if (matches) total = unchecked(total + rule.BonusDC);
            }
            return total;
        }

        // An inherited DC is the parent's final rule DC and can receive a new event modifier.
        internal static int Effective(int baseDc, int modifier) => unchecked(baseDc + modifier);
        internal static int? Effective(int? baseDc, int modifier)
            => baseDc.HasValue ? Effective(baseDc.Value, modifier) : (int?)null;
    }
}
