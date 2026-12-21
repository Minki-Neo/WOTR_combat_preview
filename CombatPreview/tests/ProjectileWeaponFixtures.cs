using System.Collections.Generic;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums.Damage;
using Kingmaker.RuleSystem.Rules.Damage;

namespace Kingmaker.Enums.Damage
{
    internal enum DamageType { Energy }
    internal enum DamageEnergyType { Fire, Cold, Holy }
}

namespace Kingmaker.RuleSystem
{
    internal enum DiceType { Zero, One, D6 = 6 }
    internal static class DiceTypeExtension { internal static int Sides(DiceType type) => (int)type; }
}

namespace Kingmaker.RuleSystem.Rules.Damage
{
    internal sealed class DamageTypeDescription
    {
        internal DamageType Type;
        internal DamageEnergyType Energy;
    }
}

namespace CombatPreview
{
    internal static class DefenseReader
    {
        internal static DamageKind Classify(DamageTypeDescription type) =>
            type != null && System.Enum.TryParse(type.Energy.ToString(), out DamageKind kind) ? kind : DamageKind.Unknown;
    }
}

namespace Kingmaker.UnitLogic.Abilities.Components.Base
{
    internal class AbilityDeliverEffect : Kingmaker.Blueprints.BlueprintComponent { public virtual int Layer => 0; }
    internal class AbilitySelectTarget { }
}

namespace Kingmaker.UnitLogic.Abilities.Components
{
    internal sealed class AbilityEffectRunAction : Kingmaker.Blueprints.BlueprintComponent
    {
        internal Kingmaker.EntitySystem.Stats.SavingThrowType SavingThrowType { get; set; }
        internal ElementsSystem.ActionList Actions { get; set; }
    }
    internal sealed class AbilityDeliverTouch : Base.AbilityDeliverEffect { }
    internal sealed class AbilityDeliverDelay : Base.AbilityDeliverEffect { }
    internal enum TargetType { Enemy, Ally, Any }
    internal sealed class AbilityDeliverAttackWithWeapon : Base.AbilityDeliverEffect { }
    internal sealed class AbilityEffectMiss { }
    internal sealed class AbilityTargetsAround : Base.AbilitySelectTarget
    {
        internal Kingmaker.Utility.Feet SpreadSpeed;
        internal Kingmaker.Utility.Feet AoERadius;
        internal TargetType Targets = TargetType.Any;
        internal bool IncludeDead;
        internal ElementsSystem.ConditionsChecker Conditions = new();
        internal Kingmaker.Utility.Feet GetSpreadSpeed() => SpreadSpeed;
    }
    internal sealed class AbilityDeliverRicochet : Base.AbilityDeliverEffect
    {
        internal int ConfiguredLayer;
        public override int Layer => ConfiguredLayer;
    }
}

namespace Kingmaker.UnitLogic.Mechanics.Actions
{
    internal enum SharedValueChangeType { Div2, Add, Set, SubHD, Div4, Multiply }
    internal sealed class ContextActionChangeSharedValue : ElementsSystem.GameAction
    {
        internal Abilities.AbilitySharedValue SharedValue;
        internal SharedValueChangeType Type;
        internal ContextValue AddValue, SetValue, MultiplyValue;
    }
    internal sealed class ContextActionDealDamage : ElementsSystem.GameAction
    {
        internal bool WriteResultToSharedValue { get; set; }
        internal bool WriteCriticalToSharedValue { get; set; }
        internal Abilities.AbilitySharedValue ResultSharedValue { get; set; }
        internal Abilities.AbilitySharedValue CriticalSharedValue { get; set; }
    }
    internal sealed class ContextActionHealStatDamage : ElementsSystem.GameAction
    {
        internal bool WriteResultToSharedValue { get; set; }
        internal Abilities.AbilitySharedValue ResultSharedValue { get; set; }
    }
    internal sealed class ContextActionSavingThrow : ElementsSystem.GameAction
    {
        internal EntitySystem.Stats.SavingThrowType Type { get; set; }
        internal bool HasCustomDC { get; set; }
        internal bool UseDCFromContextSavingThrow { get; set; }
        internal bool FromBuff { get; set; }
    }
}

namespace Kingmaker.ElementsSystem
{
    internal sealed class ActionList
    {
        internal GameAction[] Actions { get; set; }
    }

    internal class GameAction { }
    internal class Condition { internal bool Not { get; set; } }
    internal class IntEvaluator { }
    internal enum Operation { And, Or }
    internal sealed class ConditionsChecker
    {
        internal Operation Operation { get; set; }
        internal Condition[] Conditions;
        internal bool HasConditions => Conditions?.Length > 0;
    }
}

namespace Kingmaker.Designers.EventConditionActionSystem.Conditions
{
    internal sealed class OrAndLogic : ElementsSystem.Condition
    {
        internal ElementsSystem.ConditionsChecker ConditionsChecker { get; set; }
    }
    internal sealed class IsEqual : ElementsSystem.Condition
    {
        internal ElementsSystem.IntEvaluator FirstValue, SecondValue;
    }
}

namespace Kingmaker.Designers.EventConditionActionSystem.Evaluators
{
    internal sealed class DeliverEffectLayer : ElementsSystem.IntEvaluator { }
    internal sealed class IntConstant : ElementsSystem.IntEvaluator { internal int Value; }
}

namespace Kingmaker.UnitLogic.Mechanics.Conditions
{
    internal sealed class ContextConditionCasterHasFact : ElementsSystem.Condition { internal object Fact { get; set; } }
    internal sealed class ContextConditionHasFact : ElementsSystem.Condition { internal object Fact { get; set; } }
    internal sealed class ContextConditionHasBuffFromCaster : ElementsSystem.Condition { internal object Buff { get; set; } }
    internal sealed class ContextConditionBuffRank : Kingmaker.ElementsSystem.Condition
    {
        internal bool UseFactInsteadBuff;
        internal object Fact, Buff;
        internal Kingmaker.UnitLogic.Mechanics.ContextValue RankValue;
    }

    internal sealed class ContextConditionAlignmentDifference : ElementsSystem.Condition { internal int AlignmentStepDifference { get; set; } }
    internal sealed class ContextConditionAlignment : ElementsSystem.Condition
    {
        internal bool CheckCaster { get; set; }
        internal Enums.AlignmentComponent Alignment { get; set; }
    }
    internal sealed class ContextConditionIsMainTarget : ElementsSystem.Condition { }
    internal sealed class ContextConditionIsAlly : ElementsSystem.Condition { }
}

namespace CombatPreview
{
    internal static class AutomaticDefenseReader
    {
        internal static DefenseProfile ReadSpell(UnitEntityData caster, UnitEntityData target, WeaponTraits traits,
            DamageKind kind, out List<string> notes)
        {
            notes = new List<string>();
            return target.ProjectileDefense;
        }
    }

    internal sealed class SpellEnergyScalingReader
    {
        internal SpellEnergyScalingReader(UnitEntityData caster, UnitEntityData target) { }

        internal double? Read(DamageTypeDescription damage, bool noWeaponContext, double swarm, double durability,
            out int? percent, out double energyVulnerability, out string reason, out Dictionary<string, object>[] sources,
            bool? weaponDamageComponent = null)
        {
            percent = 0;
            energyVulnerability = 1;
            reason = null;
            sources = null;
            return 1;
        }
    }
}

namespace Kingmaker.Blueprints
{
    internal class BlueprintComponent { }
}

namespace Kingmaker.EntitySystem.Stats
{
    internal enum SavingThrowType { Unknown, Fortitude, Reflex, Will }
}
