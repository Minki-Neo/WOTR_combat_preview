using System;
using System.Collections.Generic;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;
using Kingmaker.Enums;
using Kingmaker.UnitLogic.Buffs.Components;
using Kingmaker.UnitLogic.Mechanics;

namespace CombatPreview
{
    // The game attaches this component to both weapon-stats and damage events.
    internal static class WeaponParameterDamageReader
    {
        const string ActiveStage = "weapon-parameter-damage";
        const string PendingStage = "pending-weapon-parameter-damage";

        internal static bool Handles(object component) => component?.GetType() == typeof(WeaponParametersDamageBonus)
            || component?.GetType() == typeof(WeaponAttackTypeDamageBonus);

        internal static int Add(UnitEntityData actor, ItemEntityWeapon weapon, int bab, bool twoHands,
            int bonus, List<string> notes, WeaponDamageTrace trace)
        {
            EffectAudit.Evaluate("weapon-parameter-damage");
            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                var component = runtime.SourceBlueprintComponent;
                if (!runtime.IsSubscribedOnEventBus || !Handles(component)) continue;
                if (component is WeaponAttackTypeDamageBonus attackType)
                    bonus = AddAttackType(weapon, runtime.Fact, attackType, bonus, notes, trace, pending: false);
                else
                    bonus = AddEffect(actor, weapon, bab, twoHands, runtime.Fact, (WeaponParametersDamageBonus)component, bonus, notes, trace, pending: false);
            }
            return bonus;
        }

        internal static int ProjectPending(UnitEntityData actor, ItemEntityWeapon weapon, int bab, bool twoHands,
            EntityFact source, object component, List<string> notes)
            => component is WeaponAttackTypeDamageBonus attackType
                ? AddAttackType(weapon, source, attackType, 0, notes, null, pending: true)
                : AddEffect(actor, weapon, bab, twoHands, source, (WeaponParametersDamageBonus)component, 0, notes, null, pending: true);

        static int AddAttackType(ItemEntityWeapon weapon, EntityFact fact, WeaponAttackTypeDamageBonus effect,
            int bonus, List<string> notes, WeaponDamageTrace trace, bool pending)
        {
            string stage = pending ? PendingStage : ActiveStage;
            try
            {
                if (!effect.Type.IsSuitableAttackType(weapon.Blueprint.AttackType))
                {
                    EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.Ineligible));
                    return bonus;
                }
                if ((pending && effect.Value?.ValueType != ContextValueType.Simple)
                    || !CombatFields.Scalar(effect.Value, fact, out int value))
                    throw new NotSupportedException("동적 공격 유형 피해 수치");
                // The native weapon-stats handler uses UntypedStackable even if
                // the serialized descriptor differs.
                int delta = checked(value * effect.AttackBonus * (pending ? 1 : CombatFields.Rank(fact)));
                int total = checked(bonus + delta);
                EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.Applied, delta));
                trace?.Add(stage, delta, fact, effect.GetType().Name);
                if (delta != 0) notes?.Add(CombatFields.Label(fact) + ": 공격 유형 피해 " + delta.ToString("+0;-0;0"));
                return total;
            }
            catch (Exception e) when (e is NotSupportedException || e is ArithmeticException || e is ArgumentOutOfRangeException)
            {
                EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.ReadFailed));
                EffectAudit.Skip(fact, effect, stage, e.Message, "readFailed");
                return bonus;
            }
        }

        internal static void UseCompletedValue() => EffectAudit.UseCompletedValue(ActiveStage);

        internal static int AddSpellDamage(UnitEntityData actor, DamageKind kind, bool ignoresModifiers,
            Func<bool?> eligibleDelivery, int bonus, List<string> notes)
        {
            const string stage = "projectile-parameter-damage";
            EffectAudit.Evaluate(stage);
            if (actor == null) return bonus;
            bool? delivery = null;
            bool checkedDelivery = false;
            int? bab = null;
            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                var component = runtime.SourceBlueprintComponent;
                if (!runtime.IsSubscribedOnEventBus || component?.GetType() != typeof(WeaponParametersDamageBonus)) continue;
                var effect = (WeaponParametersDamageBonus)component;
                var fact = runtime.Fact;
                if (!effect.Ranged || kind != DamageKind.Physical || ignoresModifiers)
                {
                    EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.Ineligible));
                    continue;
                }
                if (!checkedDelivery)
                {
                    delivery = eligibleDelivery();
                    checkedDelivery = true;
                }
                if (delivery == false)
                {
                    EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.Ineligible));
                    continue;
                }
                if (!delivery.HasValue)
                {
                    EffectAudit.Skip(fact, effect, stage, "PhysicalProjectileContextUnavailable", "partial");
                    EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.Unsupported));
                    continue;
                }
                bab ??= CombatFields.CachedStat(actor.Stats.BaseAttackBonus);
                int value = effect.DamageBonus;
                if (!bab.HasValue || effect.UseContextIstead && !CombatFields.Scalar(effect.ContextDamageBonus, fact, out value))
                {
                    EffectAudit.Skip(fact, effect, stage, "SpellDamageContextOrBaseAttackBonusUnavailable", "readFailed");
                    EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.ReadFailed));
                    continue;
                }
                // The damage handler scales with BAB unconditionally and does not read fact rank.
                long delta = (long)value * (1 + bab.Value / 4);
                long total = bonus + delta;
                if (delta < int.MinValue || delta > int.MaxValue || total < int.MinValue || total > int.MaxValue)
                {
                    EffectAudit.Skip(fact, effect, stage, "SpellDamageParameterOverflow", "readFailed");
                    EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.ReadFailed));
                    continue;
                }
                bonus = (int)total;
                EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.Applied, (int)delta));
                if (delta != 0) notes?.Add(CombatFields.Label(fact) + ": 투사체 물리 피해 " + delta.ToString("+0;-0;0"));
            }
            return bonus;
        }

        static int AddEffect(UnitEntityData actor, ItemEntityWeapon weapon, int bab, bool twoHands, EntityFact fact,
            WeaponParametersDamageBonus effect, int bonus, List<string> notes, WeaponDamageTrace trace, bool pending)
        {
            string stage = pending ? PendingStage : ActiveStage;
            try
            {
                if (!MatchesWeapon(effect, actor, weapon, twoHands, true))
                {
                    EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.Ineligible));
                    return bonus;
                }
                int value = effect.DamageBonus;
                if (effect.UseContextIstead &&
                    ((pending && effect.ContextDamageBonus?.ValueType != ContextValueType.Simple) ||
                        !CombatFields.Scalar(effect.ContextDamageBonus, fact, out value)))
                    throw new NotSupportedException("동적 피해 수치");
                bool secondary = weapon == BetaReader.Secondary(actor) || weapon.ForceSecondary;
                bool mythic = CombatFields.HasFact(actor, CombatFields.Read(effect, "m_MythicBlueprint"));
                bool greater = CombatFields.HasFact(actor, CombatFields.Read(effect, "m_GreaterPowerAttackBlueprint"));
                int delta = SupportedCombatRules.DamageModifier(value, bab, pending ? 1 : CombatFields.Rank(fact),
                    effect.ScaleByBasicAttackBonus, effect.PowerAttackScaling, secondary, twoHands, mythic, greater);
                int total = checked(bonus + delta);
                EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.Applied, delta));
                if (delta != 0)
                {
                    trace?.Add(stage, delta, fact, effect.GetType().Name);
                    if (!pending) notes?.Add(CombatFields.Label(fact) + ": 무기 피해 " + delta.ToString("+0;-0;0"));
                }
                return total;
            }
            catch (Exception e) when (e is NotSupportedException || e is OverflowException)
            {
                EffectAudit.Decide(fact, effect, stage, new EffectDecision(EffectDisposition.ReadFailed));
                EffectAudit.Skip(fact, effect, stage, e.Message, "readFailed");
                notes?.Add("미확인 " + CombatFields.Label(fact) + ": " + e.Message);
                return bonus;
            }
        }

        internal static bool MatchesWeapon(object c, UnitEntityData unit, ItemEntityWeapon weapon, bool twoHands, bool damage)
        {
            bool specific = CombatFields.Bool(c, damage ? "OnlySpecificItemBlueprint" : "SpecificWeaponBlueprint");
            if (specific && !damage) return CombatFields.Reference(CombatFields.Read(c, "m_WeaponBlueprint"), weapon.Blueprint);
            if (specific && !CombatFields.Reference(CombatFields.Read(c, "m_WeaponBlueprint"), weapon.Blueprint)) return false;
            if (CombatFields.Bool(c, "OnlyFinessable") && !AttackAbilityReader.Finessable(unit, weapon))
            {
                if (!CombatFields.Bool(c, "CanBeUsedWithFightersFinesse") ||
                    !AttackAbilityReader.CanUseTrainingForFinesse(unit, weapon, CombatFields.Read(c, "m_FightersFinesse"))) return false;
            }
            if (CombatFields.Bool(c, "Ranged") != weapon.Blueprint.IsRanged || (CombatFields.Bool(c, "OnlyTwoHanded") && !weapon.Blueprint.IsTwoHanded)) return false;
            if (CombatFields.Bool(c, "m_checkGripStyle") && CombatFields.Int(c, "m_gripStyle") != (twoHands ? 2 : 1)) return false;
            if (damage)
                return WeaponHandState.MatchesDamageParameters(unit, weapon, CombatFields.Bool(c, "DualWielding"),
                    CombatFields.Bool(c, "OnlyToOffHandBonus")) ?? throw new NotSupportedException("쌍수·보조손 상태를 읽을 수 없습니다.");
            return true;
        }
    }
}
