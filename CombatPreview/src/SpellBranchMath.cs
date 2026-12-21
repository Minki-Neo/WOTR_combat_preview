using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    internal sealed class BranchContribution
    {
        internal double Weight;
        internal double? Value;
        internal Dictionary<string, bool> UnknownChoices = new Dictionary<string, bool>();
    }
    internal static class SpellBranchMath
    {
        internal static (double Spell, double WeaponOnly) Delivery(double hit, double penetration, bool hasWeaponDamage)
            => (hit * penetration, hasWeaponDamage ? hit * (1 - penetration) : 0);

        internal static int PrependWeaponDamage(List<SpellRollPart> parts, IReadOnlyList<SpellRollPart> weaponParts)
        {
            int count = Math.Min(12 - parts.Count, weaponParts.Count);
            if (count <= 0) return 0;
            int first = Math.Min(-1, parts.Select(part => part.SharedRoll).DefaultIfEmpty(0).Min() - 1);
            parts.InsertRange(0, Enumerable.Range(0, count).Select(index => weaponParts[index].WithSharedRoll(first - index)));
            return count;
        }

        internal static bool MayDepleteProtection(IReadOnlyList<SpellRollPart> weaponParts)
            => weaponParts.Where(part => !part.Immune && part.Protections != null).SelectMany(part =>
                part.Protections.Where(source => source.Remaining > 0).Select(source => (Source: source,
                    Absorption: Math.Min(source.PerHit, SpellDamageMath.HpDamage((long)part.Dice * part.Sides + part.Bonus,
                        part.DamageFactor(false), part.Vulnerability, part.BonusPercent)))))
                .GroupBy(candidate => candidate.Source.Order)
                .Any(group => group.Sum(candidate => candidate.Absorption) >= group.First().Source.Remaining);

        internal static int? PreRolledBase(int? sharedValue, int? configuredDice, int sides, bool? bolstered, bool alreadyHalved)
        {
            if (!sharedValue.HasValue) return null;
            int? rolls = sides == 0 ? 0 : configuredDice;
            if ((bolstered != false && !rolls.HasValue) || (!bolstered.HasValue && rolls != 0)) return null;
            long increment = bolstered == true ? Math.Max(0, rolls.Value) * 2L : 0;
            if (alreadyHalved) increment /= 2;
            long amount = sharedValue.Value + increment;
            return amount >= int.MinValue && amount <= int.MaxValue ? (int?)amount : null;
        }

        internal static void UsePreRolled(SpellRollPart packet, int amount)
        {
            packet.Dice = 0;
            packet.Sides = 1;
            packet.Bonus = amount;
            packet.Empower = packet.Maximize = false;
            packet.Multiplier = 1;
        }

        internal static (SpellSequenceResult Sequence, double? Mean) Damage(SpellRollPart[] parts,
            long hp, int temporaryHp, double critical, bool supported, bool poolOnlyIncomplete, bool allowFixedApproximation)
        {
            int temporary = Math.Max(0, temporaryHp);
            var sequence = parts.Length == 0 || poolOnlyIncomplete ? null
                : SpellSequenceMath.Compute(parts, 1, 1, 1, 1, hp, temporary, critical: critical);
            if (sequence == null && supported && parts.Length > 0)
                sequence = MeanSpellShieldApproximation.Compute(parts, 1, 1, 1, 1, hp, temporary,
                    critical: critical, allowFixed: allowFixedApproximation);
            if (!supported) return (sequence, null);
            if (critical > 0 || parts.Any(part => part.Triggered || part.Protections?.Length > 0))
                return (sequence, sequence?.ExpectedDamage);

            double? mean = 0;
            foreach (var part in parts)
                if (!part.Immune && part.DamageFactor(false) != 0)
                    mean += part.MeanAfterDefense(false);
            return (sequence, mean);
        }

        internal static Dictionary<string, object> Projection(double? hpLoss, double? temporaryHpLoss, double? damage)
            => new Dictionary<string, object> {
                { "expectedHpLoss", hpLoss }, { "expectedTemporaryHpLoss", temporaryHpLoss }, { "expectedDamage", damage }
            };

        // Unknown downstream checks must not hide an upstream guaranteed damage
        // result. A multilinear expectation is constant iff all binary corners
        // agree. This never assigns a guessed probability to an unknown save.
        internal static double? IndependentExpectation(IReadOnlyList<BranchContribution> leaves)
        {
            var keys = leaves.SelectMany(leaf => leaf.UnknownChoices.Keys).Distinct().ToArray();
            if (keys.Length > 8 || leaves.Count > 32) return null;
            double? constant = null;
            for (int mask = 0; mask < 1 << keys.Length; mask++)
            {
                double mean = 0;
                foreach (var leaf in leaves)
                {
                    if (leaf.Weight == 0) continue;
                    bool active = true;
                    for (int bit = 0; bit < keys.Length; bit++)
                        if (leaf.UnknownChoices.TryGetValue(keys[bit], out bool choice)
                            && choice != ((mask & (1 << bit)) != 0)) { active = false; break; }
                    if (!active) continue;
                    if (!leaf.Value.HasValue || double.IsNaN(leaf.Value.Value)) return null;
                    mean += leaf.Weight * leaf.Value.Value;
                }
                if (constant.HasValue && Math.Abs(mean - constant.Value) > 1e-9) return null;
                constant = mean;
            }
            return constant;
        }
    }
}
