using System.Collections.Generic;
using Kingmaker.Blueprints.Items.Weapons;
using Kingmaker.Designers.Mechanics.EquipmentEnchants;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;

namespace CombatPreview
{
    internal static class WeaponGroupAttackReader
    {
        const string Stage = "weapon-group-attack";

        internal static bool Handles(object component) => component is WeaponGroupAttackBonus;

        internal static void Append(UnitEntityData actor, WeaponFighterGroupFlags groups, List<ProjectedModifier> modifiers,
            List<ProjectedModifier> activeModifiers = null, List<string> notes = null)
        {
            EffectAudit.Evaluate(Stage);
            List<(EntityFactComponent Entry, ProjectedModifier Modifier)> candidates = null;
            void Queue(EntityFactComponent entry, ModifierDescriptor descriptor, int value)
            {
                var modifier = new ProjectedModifier { Descriptor = (int)descriptor, Value = value,
                    Stacks = descriptor.IsStackable() };
                modifiers.Add(modifier);
                activeModifiers?.Add(modifier);
                if (modifier.Stacks) Applied(entry, value, notes);
                else (candidates ??= new List<(EntityFactComponent, ProjectedModifier)>()).Add((entry, modifier));
            }

            foreach (var entry in ActiveEffectIndex.Read(actor))
            {
                if (!entry.IsSubscribedOnEventBus || !(entry.SourceBlueprintComponent is WeaponGroupAttackBonus rule)) continue;
                if (!groups.Contains(rule.WeaponGroup))
                {
                    Decide(entry, EffectDisposition.Ineligible);
                    continue;
                }
                int multiplier = 1;
                if ((rule.multiplyByContext && !CombatFields.Scalar(rule.contextMultiplier, entry.Fact, out multiplier)) ||
                    !AttackEffectRules.TryWeaponGroupValue(rule.AttackBonus, multiplier, 0, out int perRank) ||
                    !AttackEffectRules.TryWeaponGroupValue(perRank, entry.Fact.GetRank(), 0, out int value))
                {
                    Decide(entry, EffectDisposition.ReadFailed);
                    EffectAudit.Skip(entry.Fact, rule, Stage, "UnavailableGroupAttackValue", "readFailed");
                    continue;
                }

                Queue(entry, rule.Descriptor, value);
            }
            foreach (var entry in EquippedEffectIndex.Read(actor).Components)
            {
                if (!(entry.SourceBlueprintComponent is WeaponGroupAttackBonusEquipment rule)) continue;
                if (groups.Contains(rule.WeaponGroup)) Queue(entry, rule.Descriptor, rule.AttackBonus);
                else Decide(entry, EffectDisposition.Ineligible);
            }
            if (candidates == null) return;
            var winners = new Dictionary<int, ProjectedModifier>();
            foreach (var modifier in modifiers)
                if (!modifier.Stacks && (!winners.TryGetValue(modifier.Descriptor, out var previous) || modifier.Value > previous.Value))
                    winners[modifier.Descriptor] = modifier;
            foreach (var candidate in candidates)
                if (ReferenceEquals(winners[candidate.Modifier.Descriptor], candidate.Modifier))
                    Applied(candidate.Entry, candidate.Modifier.Value, notes);
                else Decide(candidate.Entry, EffectDisposition.Suppressed);
        }

        static void Applied(EntityFactComponent entry, int value, List<string> notes)
        {
            Decide(entry, EffectDisposition.Applied, value);
            if (value != 0) notes?.Add(CombatFields.Label(entry.Fact) + " · 무기군 명중 " + value.ToString("+0;-0;0"));
        }

        static void Decide(EntityFactComponent entry, EffectDisposition status, int value = 0)
            => EffectAudit.Decide(entry.Fact, entry.SourceBlueprintComponent, Stage, new EffectDecision(status, value));
    }
}
