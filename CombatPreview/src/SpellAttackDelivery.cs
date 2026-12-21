using System.Collections.Generic;
using Kingmaker.RuleSystem;
using Kingmaker.UnitLogic.Abilities.Components;

namespace CombatPreview
{
    internal enum ProjectileAttackGate { NoRoll, UnitRoll, PointWithoutUnit }

    internal readonly struct SpellAttackDelivery
    {
        internal SpellAttackDelivery(AttackType type) { Type = type; }
        internal AttackType Type { get; }
        internal bool Ranged => Type == AttackType.Ranged || Type == AttackType.RangedTouch;
        internal bool Touch => Type == AttackType.Touch || Type == AttackType.RangedTouch;
        internal bool Supported => Touch || Type == AttackType.Ranged;
        internal string DefaultAttribute => Ranged ? "Dexterity" : "Strength";

        // Archer Blast supplies the equipped weapon to the attack rule. Only a
        // ranged-touch projectile changes that rule's defense type to Touch.
        internal static SpellAttackDelivery ArcherBlast(AttackType equipped, AttackType projectile)
            => new SpellAttackDelivery(projectile == AttackType.RangedTouch ? AttackType.Touch : equipped);
        internal static ProjectileAttackGate Gate(bool attackRoll, AbilityProjectileType projectile,
            bool forcedPoint, bool bomb)
        {
            if (!attackRoll || projectile == AbilityProjectileType.Line || projectile == AbilityProjectileType.Cone)
                return ProjectileAttackGate.NoRoll;
            if (!forcedPoint) return ProjectileAttackGate.UnitRoll;
            return bomb ? ProjectileAttackGate.NoRoll : ProjectileAttackGate.PointWithoutUnit;
        }

        internal SpellCheckRecord Estimate(D20RollModel rolls, int bonus, int armor, bool alwaysChance, double? miss,
            string source, out IReadOnlyList<D20.Outcome> outcomes)
        {
            var attack = new AttackRollProjection(bonus, armor, alwaysChance);
            outcomes = rolls.Complete ? attack.Outcomes(rolls) : null;
            var odds = outcomes != null ? attack.Evaluate(outcomes, 21) : default;
            double? hit = outcomes != null ? DamageMath.NormalizeProbability(odds.Hit) : (double?)null;
            return new SpellCheckRecord
            {
                Kind = "attack", Type = Type.ToString(), Status = hit.HasValue ? "Estimated" : "Unavailable",
                Source = source, Reason = "ActiveD20Model", Bonus = bonus, Threshold = armor,
                Probability = hit * (1 - miss.GetValueOrDefault()), AcOnlyProbability = hit, VisibilityMiss = miss,
                NearMissBeforeImages = hit.HasValue ? odds.NearMiss * (1 - miss.GetValueOrDefault()) : (double?)null,
                VisibilitySource = miss.HasValue ? "game-basic-concealment" : null, D20Model = rolls.Data()
            };
        }

        internal static bool RetainSingleProjectileHit(SpellCheckRecord check, D20RollModel rolls, bool singleDelivery,
            bool separateRollOwners = false)
        {
            if (!singleDelivery || !rolls.CanResolveProjectileConsumption(separateRollOwners)
                || !check.Probability.HasValue || !check.VisibilityMiss.HasValue) return false;
            check.Reason = "TrackedSingleProjectileConsumption";
            return true;
        }
    }
}
