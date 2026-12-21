using System;
using System.Linq;
using Kingmaker.Designers;
using Kingmaker.ElementsSystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Mechanics.Conditions;

namespace CombatPreview
{
    internal static class SpellImpactArea
    {
        internal static UnitEntityData[] ReadTargets(AbilityTargetsAround selector, UnitEntityData aimed)
        {
            if (selector == null || aimed == null || CombatFields.Read(selector, "m_IncludeDead") is not bool includeDead)
                return null;
            try
            {
                // Match AbilityTargetsAround.Select's spatial query. Only living,
                // visible units have rows in the combat preview.
                return GameHelper.GetTargetsAround(aimed.EyePosition, selector.AoERadius, checkLOS: true, includeDead: includeDead)
                    .Where(unit => unit.IsVisibleForPlayer && !unit.State.IsDead).ToArray();
            }
            catch (Exception error) when (error is NullReferenceException || error is InvalidOperationException)
            {
                return null;
            }
        }

        internal static bool? Includes(AbilityTargetsAround selector, UnitEntityData caster, UnitEntityData target,
            bool canTargetFriends, bool? selective, Func<ConditionsChecker, bool?> readConditions = null)
        {
            bool enemy = caster.IsEnemy(target);
            switch (selector.Targets)
            {
                case TargetType.Enemy: if (!enemy) return false; break;
                case TargetType.Ally: if (!caster.IsAlly(target)) return false; break;
                case TargetType.Any: break;
                default: return null;
            }
            // The runtime preserves player-faction candidates here even when the
            // blueprint disallows clicking friends as the primary target.
            if (!canTargetFriends && !target.IsPlayerFaction && !caster.CanAttack(target)) return false;
            if (CombatFields.Read(selector, "m_Condition") is not ConditionsChecker conditions) return null;

            bool selectiveApplies = selector.Targets == TargetType.Any && !enemy
                && conditions.Conditions?.Any(condition => condition is ContextConditionIsAlly) != true;
            if (selectiveApplies && selective == true) return false;
            bool? passes = conditions.HasConditions ? readConditions?.Invoke(conditions) : true;
            if (passes == false) return false;
            return selectiveApplies && !selective.HasValue ? null : passes;
        }
    }
}
