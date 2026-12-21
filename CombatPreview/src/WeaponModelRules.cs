using System;
using System.Collections.Generic;

namespace CombatPreview
{
    public static class WeaponModelRules
    {
        public static int StrengthDamage(int strengthBonus, bool twoHands)
        { return twoHands && strengthBonus > 0 ? checked(strengthBonus * 3) / 2 : strengthBonus; }
        internal static bool MatchesTargetSize(int target, int required, bool orLarger, bool relative, int actor, int delta)
            => relative ? target - actor == delta : target == required || (orLarger && target > required);

        public static int[] BasicPattern(int bab, bool full, bool natural, int extra, int haste)
        {
            if (!full || natural) return new[] { 0 };
            return CountPattern(1 + extra + haste, Math.Min(3, Math.Max(0, bab - 1) / 5), false);
        }
        public static int[] CountPattern(int mainAttacks, int penalized, bool flawless)
        {
            if (mainAttacks < 1 || mainAttacks > 16 || penalized < 0 || penalized > 8 || mainAttacks + penalized > 24)
                throw new ArgumentOutOfRangeException("attack count");
            var result = new List<int>();
            for (int i = 0; i < mainAttacks; i++) result.Add(0);
            for (int i = 1; i <= penalized; i++) result.Add(flawless ? 0 : i * 5);
            return result.ToArray();
        }

        // Completed game counts store the first iterative in PenalizedAttacks.
        internal static int[] CompletedCountPattern(int mainAttacks, int penalized, bool flawless)
        {
            if (mainAttacks < 0 || mainAttacks > 16 || penalized < 0 || penalized > 8) return null;
            var result = new int[mainAttacks + penalized];
            for (int index = 0; index < penalized; index++) result[mainAttacks + index] = index * (flawless ? 4 : 5);
            return result;
        }

        internal static IEnumerable<(T Weapon, int Penalty)> OrderFullAttack<T>(T primary, int[] main, T secondary,
            int[] offhand, IEnumerable<(T Weapon, int[] Penalties)> limbs)
        {
            for (int index = 0; index < Math.Max(main.Length, offhand.Length); index++)
            {
                if (index < main.Length) yield return (primary, main[index]);
                if (index < offhand.Length) yield return (secondary, offhand[index]);
            }
            foreach (var limb in limbs)
                foreach (var penalty in limb.Penalties) yield return (limb.Weapon, penalty);
        }

        internal static int TwoWeaponAttackPenalty(int rank, bool primary, bool lightOffhand, bool mythic)
            => (rank <= 1 ? primary ? -4 : -8 : mythic ? 0 : -2) - (lightOffhand ? 0 : 2);

        internal static string AttackPacketRejection(bool skipMainDamage, bool maximized, float tacticalCriticalModifier)
        {
            if (skipMainDamage) return "AttackSkipsMainDamage";
            if (maximized) return "AttackMaximizesMainDamage";
            return tacticalCriticalModifier == 1 ? null : "TacticalCriticalDamage";
        }

        internal static string DamageDescriptionRejection(bool evaluatedBonus, bool causedByCheckFail)
        {
            if (evaluatedBonus) return "EvaluatedWeaponDamageBonus";
            return causedByCheckFail ? "ConditionalWeaponDamageDescription" : null;
        }
    }
}
