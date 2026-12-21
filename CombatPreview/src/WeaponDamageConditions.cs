using System;
using Kingmaker.Designers.EventConditionActionSystem.Conditions;
using Kingmaker.ElementsSystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Mechanics.Conditions;

namespace CombatPreview
{
    internal static class WeaponDamageConditions
    {
        const int MaximumDepth = 8, MaximumConditions = 64;

        internal static bool? Evaluate(ConditionsChecker checker, UnitEntityData subject, UnitEntityData caster,
            bool allowRankSnapshot = false)
        {
            int remaining = MaximumConditions;
            return Evaluate(checker, subject, caster, allowRankSnapshot, 0, ref remaining);
        }

        static bool? Evaluate(ConditionsChecker checker, UnitEntityData subject, UnitEntityData caster,
            bool allowRankSnapshot, int depth, ref int remaining)
        {
            if (depth >= MaximumDepth) return null;
            var conditions = checker?.Conditions;
            if (conditions == null || conditions.Length == 0) return true;
            int operation = (int)checker.Operation;
            if (conditions.Length > 32 || (operation != 0 && operation != 1)) return null;
            bool unknown = false;
            foreach (var condition in conditions)
            {
                if (condition == null) continue;
                if (remaining-- <= 0) return null;
                bool? result = Read(condition, subject, caster, allowRankSnapshot, depth, ref remaining);
                if (!result.HasValue) { unknown = true; continue; }
                bool passed = condition.Not ? !result.Value : result.Value;
                if (operation == 0 && !passed) return false;
                if (operation == 1 && passed) return true;
            }
            return unknown ? (bool?)null : operation == 0;
        }

        static bool? Read(Condition condition, UnitEntityData subject, UnitEntityData caster,
            bool allowRankSnapshot, int depth, ref int remaining)
        {
            var type = condition.GetType();
            if (type == typeof(ContextConditionCasterHasFact))
                return OwnsFact(caster, CombatFields.Read(condition, "m_Fact"));
            if (type == typeof(ContextConditionHasFact))
                return OwnsFact(subject, CombatFields.Read(condition, "m_Fact"));
            if (type.FullName == "Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionHasBuffFromCaster")
            {
                var reference = CombatFields.Read(condition, "m_Buff");
                if (subject == null || caster == null || !(CombatFields.ReferenceGuid(reference) is Guid id) || id == Guid.Empty)
                    return null;
                bool unknownCaster = false;
                foreach (var fact in subject.Facts.List)
                {
                    if (!CombatFields.Reference(reference, CombatFields.Blueprint(fact))) continue;
                    var owner = fact.MaybeContext?.MaybeCaster;
                    if (ReferenceEquals(owner, caster)) return true;
                    unknownCaster |= owner == null;
                }
                return unknownCaster ? (bool?)null : false;
            }
            if (type == typeof(ContextConditionAlignment) && condition is ContextConditionAlignment alignment)
            {
                var unit = alignment.CheckCaster ? caster : subject;
                return unit == null ? (bool?)null : AlignmentExtension.HasComponent(unit.Alignment.ValueRaw, alignment.Alignment);
            }
            if (type == typeof(ContextConditionAlignmentDifference))
            {
                // This game's handler compares against 2, regardless of its serialized field.
                return subject == null || caster == null ? (bool?)null :
                    AlignmentExtension.GetDifference(subject.Alignment.ValueRaw, caster.Alignment.ValueRaw) >= 2;
            }
            if (type == typeof(ContextConditionBuffRank) && condition is ContextConditionBuffRank rank)
                return allowRankSnapshot ? ReadRank(rank, subject) : null;
            if (type == typeof(OrAndLogic) && condition is OrAndLogic nested && nested.ConditionsChecker != null)
                return Evaluate(nested.ConditionsChecker, subject, caster, allowRankSnapshot, depth + 1, ref remaining);
            return null;
        }

        static bool? ReadRank(ContextConditionBuffRank rule, UnitEntityData subject)
        {
            if (subject == null || rule.RankValue?.ValueType != ContextValueType.Simple) return null;
            object reference = rule.UseFactInsteadBuff ? (object)rule.Fact : rule.Buff;
            if (!(CombatFields.ReferenceGuid(reference) is Guid id) || id == Guid.Empty) return null;
            foreach (var fact in subject.Facts.List)
                if (CombatFields.Reference(reference, CombatFields.Blueprint(fact))) return fact.GetRank() >= rule.RankValue.Value;
            return false;
        }

        internal static bool? OwnsFact(UnitEntityData unit, object reference)
        {
            if (unit == null || !(CombatFields.ReferenceGuid(reference) is Guid id) || id == Guid.Empty) return null;
            // UnitHelper.HasFact uses EntityFactsManager.Get. A matching fact
            // need not be active, and the preview need not load the reference.
            foreach (var fact in unit.Facts.List)
                if (CombatFields.Reference(reference, CombatFields.Blueprint(fact))) return true;
            return false;
        }
    }
}
