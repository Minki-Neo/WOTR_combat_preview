using System;
using System.Collections.Generic;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Mechanics.Actions;

namespace CombatPreview
{
    internal sealed class SpellSharedValueState
    {
        readonly Func<AbilitySharedValue, int?> initial;
        Dictionary<AbilitySharedValue, int?> writes;

        internal SpellSharedValueState(Func<AbilitySharedValue, int?> initial) { this.initial = initial; }

        internal int? Read(AbilitySharedValue slot)
            => writes != null && writes.TryGetValue(slot, out var value) ? value : initial(slot);

        internal void Write(AbilitySharedValue slot, int? value)
            => (writes ??= new Dictionary<AbilitySharedValue, int?>())[slot] = value;

        internal SpellSharedValueState Copy() => new SpellSharedValueState(initial) {
            writes = writes == null ? null : new Dictionary<AbilitySharedValue, int?>(writes)
        };

        internal void Apply(ContextActionChangeSharedValue action, Func<ContextValue, int?> value, int targetLevel)
        {
            var slot = action.SharedValue;
            int? current = action.Type == SharedValueChangeType.Set ? null : Read(slot);
            int? next = action.Type switch {
                SharedValueChangeType.Div2 => current / 2,
                SharedValueChangeType.Add => unchecked(current + value(action.AddValue)),
                SharedValueChangeType.Set => value(action.SetValue),
                SharedValueChangeType.SubHD => unchecked(current - targetLevel),
                SharedValueChangeType.Div4 => current / 4,
                SharedValueChangeType.Multiply => unchecked(current * value(action.MultiplyValue)),
                _ => null
            };
            Write(slot, next);
        }

        internal static bool? MeetsHitDice(int level, int? limit, bool inverted = false)
            => !limit.HasValue ? (bool?)null : inverted ? limit.Value <= level : level <= limit.Value;
    }
}
