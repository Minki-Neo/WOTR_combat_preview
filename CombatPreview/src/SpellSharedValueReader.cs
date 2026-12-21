using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.RuleSystem;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Mechanics.Components;

namespace CombatPreview
{
    internal static class SpellSharedValueReader
    {
        internal static int? Read(AbilitySharedValue slot, IEnumerable<ContextCalculateSharedValue> sources,
            bool? maximize, bool? empower, Func<ContextValue, int?> read)
        {
            var initialized = new Dictionary<AbilitySharedValue, int?>();
            foreach (var source in sources)
            {
                var formula = source.Value;
                var count = Input(formula?.DiceCountValue);
                var bonus = Input(formula?.BonusValue);
                initialized[source.ValueType] = count.HasValue && bonus.HasValue
                    ? Fixed(count.Value, DiceTypeExtension.Sides(formula.DiceType), bonus.Value, maximize, empower, source.Modifier)
                    : null;
            }
            return initialized.TryGetValue(slot, out var value) ? value : null;

            int? Input(ContextValue input)
            {
                if (input == null) return null;
                if (input.ValueType != ContextValueType.Shared) return read(input);
                return initialized.TryGetValue(input.ValueShared, out var value) ? value : null;
            }
        }

        internal static KeyValuePair<int, double>[] Distribution(AbilitySharedValue slot,
            IEnumerable<ContextCalculateSharedValue> sources, bool empower, Func<ContextValue, int?> read)
        {
            var providers = sources.Where(source => source.ValueType == slot).Take(2).ToArray();
            if (providers.Length != 1) return null;
            var source = providers[0];
            var formula = source.Value;
            if (formula?.DiceCountValue == null || formula.BonusValue == null
                || formula.DiceCountValue.ValueType == ContextValueType.Shared
                || formula.BonusValue.ValueType == ContextValueType.Shared) return null;
            int? count = read(formula.DiceCountValue), bonus = read(formula.BonusValue);
            int sides = DiceTypeExtension.Sides(formula.DiceType);
            if (!(count > 0) || !bonus.HasValue || sides <= 1) return null;
            var probabilities = SpellDamageMath.RollDistribution(count.Value, sides);
            if (probabilities == null) return null;
            var outcomes = new Dictionary<int, double>();
            for (int index = 0; index < probabilities.Length; index++)
            {
                if (probabilities[index] <= 0) continue;
                int? damage = Scale((long)count.Value + index + bonus.Value, sides, empower, source.Modifier);
                if (!damage.HasValue) return null;
                outcomes.TryGetValue(damage.Value, out double previous);
                outcomes[damage.Value] = previous + probabilities[index];
            }
            return outcomes.Count == 0 ? null : outcomes.ToArray();
        }

        static int? Fixed(int count, int sides, int bonus, bool? maximize, bool? empower, double modifier)
        {
            if (count < 0 || sides < 0 || count > 0 && sides > 1 && maximize != true) return null;
            return Scale((long)count * sides + bonus, sides, empower, modifier);
        }

        static int? Scale(long raw, int sides, bool? empower, double modifier)
        {
            if (raw < int.MinValue || raw > int.MaxValue) return null;
            if (sides > 1)
            {
                if (!empower.HasValue && raw / 2 != 0) return null;
                if (empower == true) raw += raw / 2;
                if (raw < int.MinValue || raw > int.MaxValue) return null;
            }
            double scaled = Math.Truncate(raw * modifier);
            return scaled >= int.MinValue && scaled <= int.MaxValue ? (int?)scaled : null;
        }
    }
}
