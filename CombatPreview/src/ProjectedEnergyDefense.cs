using System;
using System.Linq;
using Kingmaker.Blueprints;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Buffs.Blueprints;
using Kingmaker.UnitLogic.FactLogic;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Mechanics.Components;

namespace CombatPreview
{
    internal readonly struct ProjectedEnergyDefense
    {
        internal readonly DamageKind Kind;
        internal readonly int PerRank, Rank, Order;
        internal readonly int? RemainingPool;
        internal readonly bool Immunity;
        internal readonly string Source;

        internal ProjectedEnergyDefense(DamageKind kind, int perRank, bool immunity, string source,
            int order, int rank = 1, int? remainingPool = null)
        {
            Kind = kind; PerRank = perRank; Immunity = immunity; Source = source;
            Order = order; Rank = rank; RemainingPool = remainingPool;
        }

        internal static bool ChangesDefense(BlueprintComponent component)
        {
            if (Supports(component)) return true;
            var condition = component is AddCondition add ? (UnitCondition?)add.Condition
                : component is AddConditionImmunity immunity ? (UnitCondition?)immunity.Condition : null;
            return condition == UnitCondition.SuppressedEnergyImmunity || condition == UnitCondition.SuppressedEnergyResistance;
        }

        internal static bool Supports(BlueprintComponent component)
        {
            if (component is AddEnergyDamageImmunity immunity)
                return component.GetType() == typeof(AddEnergyDamageImmunity) && !immunity.HealOnDamage;
            if (component is not AddDamageResistanceEnergy energy || energy.IsHardness ||
                energy.HealOnDamage || CombatFields.Bool(energy, "m_IsStackable")) return false;
            var type = component.GetType();
            if (energy.UsePool) return type == typeof(ProtectionFromEnergy);
            return type == typeof(AddDamageResistanceEnergy) || type == typeof(ResistEnergy) || type == typeof(ResistEnergyContext);
        }

        internal static ProjectedEnergyDefense? Read(BlueprintComponent component, BlueprintBuff buff,
            UnitEntityData caster, ProjectedBuffContext context, int order)
        {
            if (component is AddEnergyDamageImmunity immunity)
                return Enum.TryParse(immunity.EnergyType.ToString(), out DamageKind kind) && kind != DamageKind.Unknown
                    ? new ProjectedEnergyDefense(kind, 0, true, buff.Name, order) : (ProjectedEnergyDefense?)null;
            var energy = (AddDamageResistanceEnergy)component;
            if (!Enum.TryParse(energy.Type.ToString(), out DamageKind resistanceKind) || resistanceKind == DamageKind.Unknown) return null;
            if (energy.UsePool)
            {
                // Pool depletion removes the entire buff. Other active components
                // would disappear in the affected roll outcomes too.
                if (buff.ComponentsArray.Any(sibling => !ReferenceEquals(sibling, component) && sibling is not ContextRankConfig
                    && sibling is not Kingmaker.Blueprints.Classes.Spells.SpellDescriptorComponent)) return null;
                int? pool = ReadValue(energy.Pool);
                return pool is int remaining && remaining >= 0 && remaining <= 1000000
                    ? new ProjectedEnergyDefense(resistanceKind, 0, false, buff.Name, order, remainingPool: remaining)
                    : (ProjectedEnergyDefense?)null;
            }
            int? value = ReadValue(energy.Value), multiplier = energy.UseValueMultiplier ? ReadValue(energy.ValueMultiplier) : 1;
            if (!value.HasValue || !multiplier.HasValue) return null;
            int amount = SupportedCombatRules.EnergyResistanceAmount(value.Value, multiplier.Value, 1);
            return amount >= 0 ? new ProjectedEnergyDefense(resistanceKind, amount, false, buff.Name, order) : (ProjectedEnergyDefense?)null;

            int? ReadValue(ContextValue input)
            {
                if (input?.ValueType == ContextValueType.Simple) return input.Value;
                if (input?.ValueType != ContextValueType.Rank) return null;
                var rank = buff.ComponentsArray.OfType<ContextRankConfig>()
                    .Where(config => Equals(CombatFields.Read(config, "m_Type"), input.ValueRank)).Take(2).ToArray();
                if (rank.Length != 1 || CombatFields.Read(rank[0], "m_BaseValueType")?.ToString() != "CasterLevel") return null;
                return SpellDamagePreview.Value(input, buff.ComponentsArray, context.CasterLevel, context.Metamagic, caster, context.RankBonus);
            }
        }
    }
}
