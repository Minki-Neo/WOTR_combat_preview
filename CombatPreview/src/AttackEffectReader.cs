using System.Collections.Generic;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;
using Kingmaker.RuleSystem;
using Kingmaker.Utility;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    // Read only the selected delivery. Damage belongs to the first component of
    // its packet, after weapon stats, while focus belongs to the base attack.
    internal static class AttackEffectReader
    {
        internal static bool IsDistanceDamage(object c) => c is DistanceDamageBonus;

        internal static int WeaponDamageBonus(UnitEntityData actor, UnitEntityData target, bool ranged,
            int baseBonus, List<string> notes, WeaponDamageTrace trace = null)
            => checked(baseBonus + Active(actor, target, null, ranged, true, notes, trace: trace));

        // Return the applied amount as well as updating the formula, so the
        // caller can remove exactly that amount from disabled later deliveries.
        internal static int ApplyRayBonus(UnitEntityData caster, UnitEntityData target, ref int? bonus,
            List<string> notes)
        {
            if (!bonus.HasValue || caster == null || target == null
                || caster.Get<UnitPartDisableBonusForDamage>()?.DisableAdditionalDamage == true) return 0;
            int value = CombatFields.CachedStat(caster.Stats.AdditionalDamage) ?? 0;
            if (value != 0) notes?.Add("광선 추가 피해 능력치 " + value);
            int extra = value + Active(caster, target, "Ray", true, true, notes);
            bonus += extra;
            return extra;
        }

        static int Accept(object fact, object component, EffectDecision result, List<string> notes)
        {
            EffectAudit.Decide(fact, component, IsDistanceDamage(component) ? "damage" : "attack", result);
            if (result.Status == EffectDisposition.Unsupported || result.Status == EffectDisposition.ReadFailed)
            {
                EffectAudit.Skip(fact, component, "attackEffect", result.Status == EffectDisposition.Unsupported
                    ? "TypedStacking" : "MissingCategoryOrDistance",
                    result.Status == EffectDisposition.Unsupported ? "unsupported" : "readFailed");
                notes?.Add("미확인 " + CombatFields.Label(fact) + " · " + result.Status);
            }
            return result.Delta;
        }

        internal static bool TryAttack(UnitEntityData actor, UnitEntityData target, object fact, object c,
            string category, bool ranged, List<string> notes, out int value, bool included = false)
        {
            value = 0;
            EffectDecision decision;
            if (c is WeaponFocusParametrized focus)
            {
                var param = CombatFields.Read(fact, "<Param>k__BackingField");
                var selected = CombatFields.Read(param, "WeaponCategory")?.ToString();
                bool mythic = selected != null && selected == category &&
                    CombatFields.HasFact(actor, CombatFields.Read(c, "m_MythicFocus"), param);
                decision = AttackEffectRules.Focus(selected, category, mythic, focus.Descriptor == ModifierDescriptor.UntypedStackable, included);
            }
            else if (c is DistanceAttackBonus distance)
                decision = AttackEffectRules.Distance(ranged, target.DistanceTo(actor), distance.Range.Meters,
                    target.Corpulence, actor.Corpulence, distance.AttackBonus,
                    distance.Descriptor == ModifierDescriptor.UntypedStackable, included);
            else return false;
            value = Accept(fact, c, decision, notes);
            return true;
        }

        internal static int Active(UnitEntityData actor, UnitEntityData target, string category, bool ranged,
            bool damage, List<string> notes, bool included = false, WeaponDamageTrace trace = null)
        {
            if (actor == null || target == null) return 0;
            EffectAudit.Evaluate(damage ? "damage" : "attack");
            int total = 0;
            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                var fact = runtime.Fact;
                if (!runtime.IsSubscribedOnEventBus) continue;
                var c = runtime.SourceBlueprintComponent;
                int value;
                if (damage)
                {
                    if (!(c is DistanceDamageBonus bonus)) continue;
                    bool disabled = fact.MaybeContext?.MaybeCaster?.Parts.Get<UnitPartDisableBonusForDamage>()?.DisableAdditionalDamage == true;
                    value = Accept(fact, c, AttackEffectRules.Distance(ranged && !disabled, target.DistanceTo(actor),
                        bonus.Range.Meters, target.Corpulence, actor.Corpulence, bonus.DamageBonus, true, included), notes);
                    if (value != 0) trace?.Add("distance-damage", value, fact, runtime.SourceBlueprintComponentName);
                }
                else if (!TryAttack(actor, target, fact, c, category, ranged, notes, out value, included)) continue;
                total += value;
                if (value != 0) notes?.Add(CombatFields.Label(fact) + (damage ? " · 거리 피해 " : " · 명중 ") + value);
            }
            return total;
        }
    }
}
