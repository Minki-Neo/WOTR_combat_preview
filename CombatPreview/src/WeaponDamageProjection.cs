using System;
using System.Collections.Generic;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;

namespace CombatPreview
{
    internal static class WeaponDamageProjection
    {
        internal static int Read(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon,
            int bab, int otherDamage, bool twoHands, int targetDamage, List<string> notes, int? fallbackAbility = null,
            WeaponDamageTrace trace = null)
        {
            int bonus = fallbackAbility.GetValueOrDefault();
            try { bonus = WeaponDamageAbilityReader.Add(actor, weapon, otherDamage, twoHands, notes); }
            catch (Exception) when (fallbackAbility.HasValue) { ReportFailure("weapon-damage-ability"); }
            trace?.Add("ability-and-weapon", bonus);
            try { bonus = WeaponParameterDamageReader.Add(actor, weapon, bab, twoHands, bonus, notes, trace); }
            catch (Exception) when (fallbackAbility.HasValue) { ReportFailure("weapon-parameter-damage"); }
            try
            {
                bonus = checked(bonus + targetDamage);
                if (targetDamage != 0) trace?.Add("target", targetDamage);
            }
            catch (OverflowException) when (fallbackAbility.HasValue) { ReportFailure("weapon-damage-target-total"); }
            try { bonus = WithDistance(actor, target, weapon.Blueprint.IsRanged, bonus, notes, trace); }
            catch (Exception) when (fallbackAbility.HasValue) { ReportFailure("damage"); }
            try { bonus = WeaponGroupDamageReader.Add(actor, weapon.Blueprint.FighterGroup, bonus, notes, trace); }
            catch (Exception) when (fallbackAbility.HasValue) { ReportFailure("weapon-group-damage"); }
            return bonus;
        }

        static void ReportFailure(string stage) => EffectAudit.Skip(null, null, stage, "FallbackDamageStageFailed", "readFailed");

        // Distance damage modifies the damage event after the completed weapon-stats event.
        internal static int WithDistance(UnitEntityData actor, UnitEntityData target, bool ranged, int bonus, List<string> notes,
            WeaponDamageTrace trace = null)
            => AttackEffectReader.WeaponDamageBonus(actor, target, ranged, bonus, notes, trace);

        internal static (int WeaponStats, int FirstComponent, WeaponDamageTrace Trace) Completed(
            UnitEntityData actor, UnitEntityData target, bool ranged, IReadOnlyList<DamageComponentSnapshot> parts,
            int weaponStatsBonus, int targetBonus, int pendingDamage, List<string> notes, bool traceSources)
        {
            var trace = traceSources ? WeaponDamageTrace.FromCompleted(parts) : null;
            if (weaponStatsBonus != 0) trace?.Add("weapon-stats-target-adjustment", weaponStatsBonus);
            if (pendingDamage != 0) trace?.Add("pending-damage", pendingDamage);
            if (targetBonus != 0) trace?.FirstComponent.Add("target-damage", targetBonus);
            int firstComponent = WithDistance(actor, target, ranged, targetBonus, notes, trace?.FirstComponent);
            return (weaponStatsBonus, firstComponent, trace);
        }

        internal static void UseCompletedWeaponStats()
        {
            WeaponDamageAbilityReader.UseCompletedValue();
            WeaponGroupDamageReader.UseCompletedValue();
            WeaponParameterDamageReader.UseCompletedValue();
        }
    }
}
