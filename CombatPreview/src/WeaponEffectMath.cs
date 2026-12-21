using System;
using System.Collections.Generic;
namespace CombatPreview
{
    internal static class WeaponEffectMath
    {
        internal static int Confirmation(int basis, int value, bool positiveOnly)
            => positiveOnly && value <= 0 ? 0 : checked(basis + value);

        internal static double FortificationPass(int chance) => (100 - Math.Min(100, Math.Max(0, chance))) / 100.0;

        internal static bool ConfirmationHits(int die, int attack, long adjustment, int ac)
            => (long)die + attack + adjustment >= ac;

        internal static DamageTerm EnergyDice(string element, int rolls, int sides)
        {
            var kind = Enum.TryParse(element, out DamageKind parsed) ? parsed : DamageKind.Unknown;
            return new DamageTerm(rolls, sides, 0, false) { Kind = kind };
        }

        internal static int Enhancement(int basis, IEnumerable<(int Value, bool Stacks)> normal, int extra)
        {
            int Group(IEnumerable<(int Value, bool Stacks)> source, int initial)
            {
                int highest = initial, stacked = 0;
                foreach (var value in source)
                    if (value.Stacks) stacked = checked(stacked + value.Value); else highest = Math.Max(highest, value.Value);
                return highest >= 5 ? highest : Math.Min(5, checked(highest + stacked));
            }
            return checked(Group(normal, basis) + extra);
        }
        internal static int DefensiveAttackModifier(int propertyBase, int generalRanks, int duelingRanks,
            bool half, int multiplier, int? minimum, int? maximum)
        {
            int penalty = 4 - generalRanks - duelingRanks;
            if (half && penalty > 1) penalty /= 2;
            int modifier = checked((propertyBase + penalty) * multiplier);
            if (minimum.HasValue) modifier = Math.Max(minimum.Value, modifier);
            if (maximum.HasValue) modifier = Math.Min(maximum.Value, modifier);
            return modifier;
        }

        internal static int FavoredStep(int current, bool matches, int bonus) => matches ? Math.Max(current, bonus) : current;

        internal static (long Delta, int BlockingIndex) ReplaceWeaponTraining(IEnumerable<int> existing, int candidate)
        {
            long removed = 0;
            int index = 0;
            foreach (int value in existing)
            {
                if (value >= candidate) return (-removed, index);
                removed += value;
                index++;
            }
            return (candidate - removed, -1);
        }
    }
}
