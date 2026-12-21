using System;
using System.Collections.Generic;
using Kingmaker.Armies.TacticalCombat;
using Kingmaker.Blueprints.Items.Weapons;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;
using Kingmaker.Items.Slots;
using Kingmaker.RuleSystem;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Class.Kineticist;

namespace CombatPreview
{
    internal static class SpellProjectileDamageDelivery
    {
        internal static bool? Eligible(AbilityData ability, UnitEntityData caster)
        {
            if (ability?.Blueprint.ComponentsArray == null) return null;
            if (IsKineticist(ability)) return !CanUseArcherBlast(caster);

            // The audited helper only selects a component from the current delivery blueprint.
            var delivery = Projectile(ability);
            var reference = CombatFields.Read(delivery, "m_Weapon");
            var type = WeaponType(LoadedBlueprintReader.Read(reference) as BlueprintItemWeapon);
            if (type != null) return type.AttackType == AttackType.Ranged;
            return CombatFields.ReferenceGuid(reference).HasValue ? (bool?)null : false;
        }

        internal static AbilityDeliverProjectile Projectile(AbilityData ability)
            => ability.GetDeliverProjectileFromDeliverBlueprint(TacticalCombatHelper.IsActive);

        internal readonly struct Plan
        {
            internal readonly int? Count;
            internal readonly string Label;
            internal readonly AbilityDeliverProjectile Projectile;
            internal readonly string CountUnavailableReason;

            internal Plan(AbilityDeliverProjectile projectile, int? count, string label, string countUnavailableReason = null)
            {
                Projectile = projectile;
                Count = count;
                Label = label;
                CountUnavailableReason = countUnavailableReason;
            }

            internal bool IsSimple => Projectile?.GetType() == typeof(AbilityDeliverProjectile)
                && Projectile.Type == AbilityProjectileType.Simple;

            internal bool MatchesSimple(AbilityDeliverProjectile selected) => IsSimple && ReferenceEquals(Projectile, selected);
        }

        internal static Plan Resolve(IEnumerable<object> components, Func<AbilityDeliverProjectile, int?> rank)
        {
            AbilityDeliverProjectile projectile = null;
            foreach (var component in components)
            {
                if (!(component is AbilityDeliverProjectile delivery)) continue;
                if (projectile != null) return new Plan(null, null, "발사체", "MultipleProjectileDeliveryComponents");
                projectile = delivery;
            }
            if (projectile == null) return new Plan(null, 1, "직접 효과");
            if (projectile.Type != AbilityProjectileType.Simple) return new Plan(projectile, 1, "범위 효과 (대상별)");
            var references = CombatFields.Read(projectile, "m_Projectiles") as Array;
            if (references == null) return new Plan(projectile, null, "발사체", "ProjectileReferencesUnavailable");
            int? count = SpellDamageMath.Projectiles(references.Length,
                projectile.UseMaxProjectilesCount, projectile.UseMaxProjectilesCount ? rank(projectile) : null);
            string reason = count.HasValue ? null : references.Length > 256 ? "ProjectileCountBudget" : "ProjectileRankUnavailable";
            return new Plan(projectile, count, "발사체", reason);
        }

        internal static bool UniformProjectileSequence(AbilityDeliverProjectile projectile)
        {
            if (projectile?.GetType() != typeof(AbilityDeliverProjectile) || projectile.Type != AbilityProjectileType.Simple
                || !(projectile.DelayBetweenProjectiles >= 0)
                || CombatFields.ReferenceGuid(CombatFields.Read(projectile, "m_ControlledProjectileHolderBuff")).HasValue
                || CombatFields.Read(projectile, "m_Projectiles") is not Array { Length: > 1 } references) return false;
            var first = CombatFields.ReferenceGuid(references.GetValue(0));
            if (!first.HasValue) return false;
            for (int index = 1; index < references.Length; index++)
                if (CombatFields.ReferenceGuid(references.GetValue(index)) != first) return false;
            return true;
        }

        internal static bool LaunchesAtGridPoint(AbilityDeliverProjectile projectile)
        {
            if (projectile is not AbilityDeliverProjectileOnGrid grid || !grid.LaunchProjectileOnGridLine
                || grid.OwnerBlueprint?.ComponentsArray == null) return false;
            foreach (var component in grid.OwnerBlueprint.ComponentsArray)
                if (component is AbilityAffectLineOnGrid) return true;
            return false;
        }

        internal static bool? UsesArcherWeapon(AbilityData ability, UnitEntityData caster)
        {
            if (ability?.Blueprint.ComponentsArray == null) return null;
            return IsKineticist(ability) ? CanUseArcherBlast(caster) : false;
        }

        internal static ItemEntityWeapon ArcherMainWeapon(UnitEntityData caster)
        {
            var body = caster?.Body;
            if (body == null) return null;
            var empty = CombatFields.Read(body, "m_EmptyHandWeapon") as ItemEntityWeapon;
            var weapon = ReadWeapon(body.PrimaryHand, empty, out bool known, out _);
            return known && weapon?.Blueprint.IsRanged == true ? weapon : null;
        }

        static bool IsKineticist(AbilityData ability)
        {
            foreach (var component in ability.Blueprint.ComponentsArray)
                if (component is AbilityKineticist) return true;
            return false;
        }

        internal static BlueprintWeaponType WeaponType(BlueprintItemWeapon weapon)
            => LoadedBlueprintReader.Read(CombatFields.Read(weapon, "m_Type")) as BlueprintWeaponType;

        static bool? CanUseArcherBlast(UnitEntityData actor)
        {
            if (actor == null) return null;
            var part = actor.Get<UnitPartKineticist>();
            if (part == null || !part.ArcherBlast) return false;
            var body = actor.Body;
            if (body == null) return null;
            var empty = CombatFields.Read(body, "m_EmptyHandWeapon") as ItemEntityWeapon;
            bool unarmedStrike = actor.State.Features.ImprovedUnarmedStrike;
            var primary = ReadWeapon(body.PrimaryHand, empty, out bool known, out bool hasItem);
            if (!known) return null;
            if (hasItem && SelectsWeapon(primary, unarmedStrike))
                return primary.Blueprint.IsRanged;
            // GetFirstWeapon skips the off hand if MaybeWeapon is two-handed.
            if (primary?.Blueprint.IsTwoHanded != true)
            {
                var secondary = ReadWeapon(body.SecondaryHand, empty, out known, out hasItem);
                if (!known) return null;
                if (hasItem && SelectsWeapon(secondary, unarmedStrike))
                    return secondary.Blueprint.IsRanged;
            }
            foreach (var slot in body.AdditionalLimbs)
            {
                var limb = ReadWeapon(slot, empty, out known, out hasItem);
                if (!known) return null;
                if (hasItem && SelectsWeapon(limb, unarmedStrike)) return limb.Blueprint.IsRanged;
            }
            return false;
        }

        static bool SelectsWeapon(ItemEntityWeapon weapon, bool unarmedStrike)
            => weapon != null && (!weapon.Blueprint.IsUnarmed || unarmedStrike);

        static ItemEntityWeapon ReadWeapon(WeaponSlot slot, ItemEntityWeapon empty, out bool known, out bool hasItem)
        {
            var item = BetaReader.SlotItemForWeaponRule(slot, out known);
            hasItem = item != null;
            var weapon = hasItem && CombatFields.Bool(slot, "m_Active") ? item as ItemEntityWeapon : empty;
            if (weapon != null) known &= BetaReader.WeaponTypeReady(weapon);
            return weapon;
        }
    }
}
