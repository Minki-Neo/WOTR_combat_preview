using System.Collections.Generic;
using Kingmaker.Designers.EventConditionActionSystem.Conditions;
using Kingmaker.Designers.EventConditionActionSystem.Evaluators;
using Kingmaker.ElementsSystem;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Abilities.Components.Base;
using Kingmaker.UnitLogic.Mechanics.Conditions;

namespace CombatPreview
{
    internal readonly struct SpellDeliveryContext
    {
        internal readonly int? Layer;
        internal readonly bool? IsMainTarget;
        internal readonly bool HasDependentDelivery;
        internal readonly AbilityTargetsAround ImpactArea;
        internal bool HasImpactArea => ImpactArea != null;

        SpellDeliveryContext(int? layer, bool hasDependentDelivery, AbilityTargetsAround impactArea, bool? isMainTarget)
        {
            Layer = layer;
            IsMainTarget = isMainTarget;
            HasDependentDelivery = hasDependentDelivery;
            ImpactArea = impactArea;
        }

        internal static SpellDeliveryContext DirectProjectile(IEnumerable<object> components, AbilityDeliverProjectile projectile,
            bool selectedUnit, bool canTargetPoint, bool? areaMainTarget = null)
        {
            if (components == null || !selectedUnit || canTargetPoint || projectile?.GetType() != typeof(AbilityDeliverProjectile)
                || projectile.Type != AbilityProjectileType.Simple || projectile.IsHandOfTheApprentice) return default;

            bool foundRoot = false, dependent = false, missEffect = false;
            AbilityTargetsAround area = null;
            foreach (var component in components)
            {
                if (component is AbilitySelectTarget)
                {
                    if (area != null || component.GetType() != typeof(AbilityTargetsAround)
                        || ((AbilityTargetsAround)component).GetSpreadSpeed().Meters > 0) return default;
                    area = (AbilityTargetsAround)component;
                }
                missEffect |= component is AbilityEffectMiss;
                if (!(component is AbilityDeliverEffect delivery)) continue;
                var type = delivery.GetType();
                if (type != typeof(AbilityDeliverProjectile) && type != typeof(AbilityDeliverRicochet)
                    && type != typeof(AbilityDeliverAttackWithWeapon)) return default;

                // ProcessRoutine starts at the first layer-zero delivery.
                if (delivery.Layer != 0) { dependent = true; continue; }
                if (!foundRoot && !ReferenceEquals(delivery, projectile)) return default;
                foundRoot = true;
            }
            return foundRoot && !(area != null && (missEffect || dependent))
                ? new SpellDeliveryContext(projectile.Layer, dependent, area, area != null ? areaMainTarget : true) : default;
        }

        internal static SpellDeliveryContext DirectArea(bool isMainTarget)
            => new SpellDeliveryContext(null, false, null, isMainTarget);

        internal T AttackTarget<T>(T recipient, T aimedUnit) where T : class => HasImpactArea ? aimedUnit : recipient;

        internal bool AppliesWeaponDamageTo(object recipient, object aimedUnit)
            => !HasImpactArea || aimedUnit != null && ReferenceEquals(recipient, aimedUnit);

        internal bool? Read(Condition condition)
        {
            if (condition.GetType() == typeof(ContextConditionIsMainTarget)) return IsMainTarget;
            if (condition.GetType() != typeof(IsEqual) || !Layer.HasValue) return null;
            var comparison = (IsEqual)condition;
            return MatchLayer(comparison.FirstValue, comparison.SecondValue)
                ?? MatchLayer(comparison.SecondValue, comparison.FirstValue);
        }

        bool? MatchLayer(IntEvaluator value, IntEvaluator constant)
            => value?.GetType() == typeof(DeliverEffectLayer) && constant?.GetType() == typeof(IntConstant)
                ? Layer.Value == ((IntConstant)constant).Value : (bool?)null;
    }
}
