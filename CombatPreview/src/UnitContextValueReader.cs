using System;
using System.Linq;
using Kingmaker.Assets.UnitLogic.Mechanics.Properties;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Buffs;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Mechanics.Properties;

namespace CombatPreview
{
    internal static class UnitContextValueReader
    {
        // Supply a target only when the caller has identified the action's own target scope.
        internal static int? Read(ContextValue value, UnitEntityData caster, UnitEntityData target = null)
        {
            if (value == null) return null;
            switch (value.ValueType)
            {
                case ContextValueType.Simple: return value.Value;
                case ContextValueType.CasterProperty: return ReadProperty(value.Property, caster);
                case ContextValueType.CasterCustomProperty: return ReadCustom(CombatFields.Read(value, "m_CustomProperty"), caster);
                case ContextValueType.TargetProperty: return ReadProperty(value.Property, target);
                case ContextValueType.TargetCustomProperty: return ReadCustom(CombatFields.Read(value, "m_CustomProperty"), target);
                default: return null;
            }
        }

        internal static bool NeedsUpdatedUnit(ContextValue value, bool casterChanged, bool targetChanged)
        {
            switch (value?.ValueType)
            {
                case ContextValueType.CasterProperty:
                case ContextValueType.CasterCustomProperty:
                    return casterChanged;
                case ContextValueType.TargetProperty:
                case ContextValueType.TargetCustomProperty:
                    return targetChanged;
                default:
                    return false;
            }
        }

        internal static int? ReadProjected(ContextValue value, int? snapshot, UnitEntityData caster, UnitEntityData target,
            ProjectedEffectState casterState, ProjectedEffectState targetState)
        {
            if (!NeedsUpdatedUnit(value, casterState.HasLiveProjectionChanges, targetState.HasLiveProjectionChanges))
                return snapshot;
            if (value.ValueType == ContextValueType.CasterProperty)
                return ReadProperty(value.Property, caster, casterState);
            if (value.ValueType == ContextValueType.TargetProperty)
                return ReadProperty(value.Property, target, targetState);
            var reference = CombatFields.Read(value, "m_CustomProperty");
            return value.ValueType == ContextValueType.CasterCustomProperty
                ? ReadCustom(reference, caster, casterState) : ReadCustom(reference, target, targetState);
        }

        internal static int? ReadCustom(object reference, UnitEntityData unit, ProjectedEffectState state = null)
        {
            int budget = 128;
            return unit == null ? null : ReadCustom(reference, unit, ref budget, 0, state);
        }

        internal static int? MaximumCustom(object[] references, UnitEntityData unit)
        {
            if (unit == null || references == null) return null;
            int budget = 128, maximum = 0;
            foreach (var reference in references)
            {
                var value = ReadCustom(reference, unit, ref budget, 0);
                if (!value.HasValue) return null;
                maximum = Math.Max(maximum, value.Value);
            }
            return maximum;
        }

        static int? ReadCustom(object reference, UnitEntityData unit, ref int budget, int depth, ProjectedEffectState state = null)
        {
            if (state?.Unresolved == true || depth >= 12 || --budget < 0 ||
                LoadedBlueprintReader.Read(reference) is not BlueprintUnitProperty property) return null;
            if (property.OperationOnComponents != BlueprintUnitProperty.MathOperation.Sum &&
                property.OperationOnComponents != BlueprintUnitProperty.MathOperation.Multiply) return null;
            int total = property.BaseValue;
            foreach (var component in property.ComponentsArray)
            {
                if (component is not PropertyValueGetter getter) continue;
                if (--budget < 0) return null;
                int? value = ReadGetter(getter, unit, ref budget, depth, state);
                if (!value.HasValue) return null;
                if (getter.Settings != null)
                {
                    // Apply only transforms the integer with the Blueprint's progression and limits.
                    try { value = getter.Settings.Apply(value.Value); }
                    catch (Exception error) when (error is ArithmeticException || error is NullReferenceException || error is ArgumentException || error is IndexOutOfRangeException)
                    { return null; }
                }
                total = property.OperationOnComponents == BlueprintUnitProperty.MathOperation.Sum
                    ? unchecked(total + value.Value) : unchecked(total * value.Value);
            }
            return total;
        }

        static int? ReadGetter(PropertyValueGetter getter, UnitEntityData unit, ref int budget, int depth, ProjectedEffectState state = null)
        {
            switch (getter)
            {
                case SimplePropertyGetter simple:
                    return ReadProperty(simple.Property, unit, state);
                case CustomPropertyGetter nested:
                    return ReadCustom(CombatFields.Read(nested, "m_Property"), unit, ref budget, depth + 1, state);
                case StatValueGetter stat:
                    return ReadStat(unit.Stats.GetStat(stat.Stat), stat.ValueType, state);
                case ClassLevelGetter byClass:
                    var reference = CombatFields.Read(byClass, "m_Class");
                    var archetype = CombatFields.Read(byClass, "m_Archetype");
                    if (!ReadableReference(reference) || archetype != null && !ReadableReference(archetype)) return null;
                    var entry = unit.Progression.Classes.FirstOrDefault(item => CombatFields.Reference(reference, item.CharacterClass));
                    return entry == null || archetype != null && !entry.Archetypes.Any(item => CombatFields.Reference(archetype, item))
                        ? 0 : entry.Level;
                case FactRankGetter byFact:
                    var factReference = CombatFields.Read(byFact, "m_Fact");
                    if (!ReadableReference(factReference)) return null;
                    int liveRank = unit.Facts.List.Where(fact => (fact is Buff || fact is Feature) &&
                        CombatFields.Reference(factReference, CombatFields.Blueprint(fact))).Sum(fact => fact.GetRank());
                    return state == null ? (int?)liveRank : state.FactRank(factReference, liveRank);
                case MaxAttributeBonusGetter _:
                    var values = unit.Stats.Attributes.Select(attribute => ReadStat(attribute, StatValueGetter.ReturnType.Bonus, state)).ToArray();
                    return values.Any(value => !value.HasValue) ? null : values.DefaultIfEmpty(int.MinValue).Max();
                default:
                    return null;
            }
        }

        static bool ReadableReference(object reference) =>
            CombatFields.ReferenceGuid(reference).HasValue || LoadedBlueprintReader.Read(reference) != null;

        static int? ReadStat(ModifiableValue stat, StatValueGetter.ReturnType type, ProjectedEffectState state = null)
        {
            if (state?.Unresolved == true || stat == null) return null;
            switch (type)
            {
                case StatValueGetter.ReturnType.ModifiedValue: return Current();
                case StatValueGetter.ReturnType.BaseValue: return stat.BaseValue;
                case StatValueGetter.ReturnType.Bonus:
                    return stat is ModifiableValueAttributeStat ? Current() / 2 - 5 : 0;
                default: return null;
            }

            int? Current() => state == null ? CombatFields.CachedStat(stat)
                : stat is ModifiableValueAttributeStat attribute ? state.AttributeValue(attribute) : null;
        }

        static int? ReadProperty(UnitProperty property, UnitEntityData unit, ProjectedEffectState state = null)
        {
            if (state?.Unresolved == true || unit == null) return null;
            switch (property)
            {
                case UnitProperty.None: return 0;
                case UnitProperty.Level: return unit.Progression.CharacterLevel;
                case UnitProperty.MythicLevel: return unit.Progression.MythicLevel;
                case UnitProperty.AC: return ReadStat(unit.Stats.AC, StatValueGetter.ReturnType.ModifiedValue, state);
                case UnitProperty.StatStrength: return ReadStat(unit.Stats.Strength, StatValueGetter.ReturnType.ModifiedValue, state);
                case UnitProperty.StatDexterity: return ReadStat(unit.Stats.Dexterity, StatValueGetter.ReturnType.ModifiedValue, state);
                case UnitProperty.StatConstitution: return ReadStat(unit.Stats.Constitution, StatValueGetter.ReturnType.ModifiedValue, state);
                case UnitProperty.StatIntelligence: return ReadStat(unit.Stats.Intelligence, StatValueGetter.ReturnType.ModifiedValue, state);
                case UnitProperty.StatWisdom: return ReadStat(unit.Stats.Wisdom, StatValueGetter.ReturnType.ModifiedValue, state);
                case UnitProperty.StatCharisma: return ReadStat(unit.Stats.Charisma, StatValueGetter.ReturnType.ModifiedValue, state);
                case UnitProperty.StatBonusStrength: return ReadStat(unit.Stats.Strength, StatValueGetter.ReturnType.Bonus, state);
                case UnitProperty.StatBonusDexterity: return ReadStat(unit.Stats.Dexterity, StatValueGetter.ReturnType.Bonus, state);
                case UnitProperty.StatBonusConstitution: return ReadStat(unit.Stats.Constitution, StatValueGetter.ReturnType.Bonus, state);
                case UnitProperty.StatBonusIntelligence: return ReadStat(unit.Stats.Intelligence, StatValueGetter.ReturnType.Bonus, state);
                case UnitProperty.StatBonusWisdom: return ReadStat(unit.Stats.Wisdom, StatValueGetter.ReturnType.Bonus, state);
                case UnitProperty.StatBonusCharisma: return ReadStat(unit.Stats.Charisma, StatValueGetter.ReturnType.Bonus, state);
                default: return null;
            }
        }
    }
}
