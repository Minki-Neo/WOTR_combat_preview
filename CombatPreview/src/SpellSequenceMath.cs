using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    internal enum PrimaryDamageComparison { Equal, Greater, GreaterOrEqual, Less, LessOrEqual }

    internal sealed class SpellRollPart
    {
        internal int Dice, Sides, Bonus, Reduction, SharedRoll, BonusPercent;
        internal KeyValuePair<int, double>[] SharedDamage;
        internal int Multiplier = 1, FirstOnly;
        internal CriticalDamageMode CriticalDamageRule;
        internal string Origin, ActionContext, PrimaryOrigin;
        internal int PrimaryPacket;
        internal string EnergyBypassSource;
        internal object SourceEvidence;
        internal bool Triggered, RequiresPositivePrimary, BeforeSpellResistance;
        internal bool GhostCriticalSuppressed;
        internal PrimaryDamageComparison? PrimaryComparison;
        internal int PrimaryThreshold;
        internal bool HasPrimaryDamageGate => RequiresPositivePrimary || PrimaryComparison.HasValue;

        double defenseFactor = 1;

        internal double DamageFactor(bool saved) => (saved && !BeforeSpellResistance ? PassedFactor : FailedFactor) * defenseFactor;

        internal SpellRollPart WithDefense(DefenseProfile defense, bool ghostDamage = false, GhostDamagePacket? ghostPacket = null)
        {
            CriticalDamageRule = defense.CriticalDamageRule;
            defense.Reduction.TryGetValue(Kind, out Reduction);
            if (!defense.HasConsumablePool) Reduction = checked(Reduction + defense.HardnessFor(Kind));
            defense.EnergyBypassSources.TryGetValue(Kind, out EnergyBypassSource);
            defenseFactor = SupportedCombatRules.SpellDamageDecline(defense, Kind, ghostDamage, ghostPacket);
            if (Multiplier > 1 && ghostPacket.HasValue && SupportedCombatRules.GhostDamageApplies(defense, Kind, ghostPacket.Value))
            { GhostCriticalSuppressed = true; Multiplier = 1; }
            Immune = defense.Immunities.Contains(Kind) || defenseFactor == 0;
            Protections = SpellProtectionReader.Read(defense, Kind);
            return this;
        }

        internal void IgnoreImmunity() { Immune = false; defenseFactor = 1; }

        internal bool AcceptsPrimaryDamage(int actual)
        {
            if (RequiresPositivePrimary && actual <= 0) return false;
            // The comparison receives singles in the game, even for integer damage.
            float value = actual, threshold = PrimaryThreshold;
            switch (PrimaryComparison)
            {
                case PrimaryDamageComparison.Equal: return Math.Abs(value - threshold) < .001f;
                case PrimaryDamageComparison.Greater: return value > threshold;
                case PrimaryDamageComparison.GreaterOrEqual: return value >= threshold;
                case PrimaryDamageComparison.Less: return value < threshold;
                case PrimaryDamageComparison.LessOrEqual: return value <= threshold;
                default: return !PrimaryComparison.HasValue;
            }
        }

        // Each supported direct action is a separate damage event. Place its
        // riders before the next event so consumable defenses see game order.
        internal static int InsertRiders(List<SpellRollPart> parts, DamageKind? required, SpellRollPart template,
            Func<SpellRollPart, SpellRollPart, bool> prepare = null)
        {
            int added = 0, packet = 0;
            int nextGroup = Math.Min(-1, parts.Select(p => p.SharedRoll).DefaultIfEmpty(0).Min() - 1);
            for (int i = 0; i < parts.Count; i++)
            {
                var primary = parts[i];
                if (primary.Triggered) continue;
                packet++;
                if (required.HasValue && primary.Kind != required.Value) continue;
                var rider = (SpellRollPart)template.MemberwiseClone();
                rider.Triggered = true;
                rider.PrimaryOrigin = primary.Origin;
                rider.PrimaryPacket = packet;
                if (prepare != null && !prepare(primary, rider)) continue;
                while (i + 1 < parts.Count && parts[i + 1].Triggered) i++;
                rider.SharedRoll = nextGroup--;
                parts.Insert(++i, rider);
                added++;
            }
            return added;
        }
        internal SpellRollPart WithSharedRoll(int group)
        {
            var copy = (SpellRollPart)MemberwiseClone();
            copy.SharedRoll = group;
            return copy;
        }

        internal SpellRollPart Following()
        {
            if (FirstOnly == 0) return this;
            var copy = (SpellRollPart)MemberwiseClone();
            copy.Bonus -= FirstOnly;
            copy.FirstOnly = 0;
            return copy;
        }
        internal SpellRollPart Critical()
        {
            var copy = (SpellRollPart)MemberwiseClone();
            copy.Dice = checked(Dice * DamageMath.CriticalDiceMultiplier(Multiplier, CriticalDamageRule));
            copy.Bonus = checked(Bonus * DamageMath.CriticalBonusMultiplier(Multiplier, Bonus, CriticalDamageRule));
            return copy;
        }
        internal SpellRollPart WithoutFixedPools()
        {
            if (Protections == null || Protections.Length == 0) return this;
            var copy = (SpellRollPart)MemberwiseClone();
            copy.Reduction = Protections.Max(source => source.PerHit);
            copy.Protections = null;
            return copy;
        }
        internal long MaxRaw => SharedDamage == null ? (long)Dice * Sides : SharedDamage.Max(value => (long)value.Key);
        internal bool SharesRollWith(SpellRollPart other) => Dice == other.Dice && Sides == other.Sides
            && Maximize == other.Maximize && ReferenceEquals(SharedDamage, other.SharedDamage);

        internal bool ReadRolls(out SpellRawRolls rolls)
        {
            var ordinary = SharedDamage != null ? null : Maximize ? new[] { 1.0 } : SpellDamageMath.RollDistribution(Dice, Sides);
            rolls = new SpellRawRolls(Maximize ? (long)Dice * Sides : Dice, ordinary, SharedDamage);
            return rolls.Count > 0;
        }

        internal float OutgoingDamageFactor;
        internal bool TryApplyOutgoingDamage(DamageKind kind, float factor)
        {
            if (Kind != kind || kind == DamageKind.Physical || kind == DamageKind.Unknown
                || !(factor > 0 && factor <= 1) || Immune || Reduction != 0 || defenseFactor != 1
                || Vulnerability != 1 || (Protections?.Length ?? 0) != 0 || Triggered || OutgoingDamageFactor != 0)
                return false;
            OutgoingDamageFactor = factor;
            return true;
        }

        internal double AfterOutgoingDamage(double damage)
        {
            // The native bonus handler adds a minimum-one placeholder before
            // calculating the proportion from the original unreduced packet.
            return OutgoingDamageFactor > 0 && damage > 0
                ? damage + AttackEffectRules.OutgoingDamageBonus(damage, OutgoingDamageFactor)
                : damage;
        }

        internal double? MeanAfterDefense(bool saved)
        {
            double factor = DamageFactor(saved);
            if (Immune || factor == 0) return 0;
            if (OutgoingDamageFactor > 0)
            {
                if (!ReadRolls(out var rolls)) return null;
                double mean = 0;
                for (int i = 0; i < rolls.Count; i++)
                    mean += rolls.Weight(i) * AfterOutgoingDamage(SpellDamageMath.HpDamage(rolls.Amount(i) + Bonus,
                        (Empower ? 1.5 : 1) * (Half ? .5 : 1) * factor, Vulnerability, BonusPercent));
                return mean;
            }
            if (SharedDamage != null)
                return SharedDamage.Sum(sample => sample.Value * Math.Max(0, SpellDamageMath.HpDamage((long)sample.Key + Bonus,
                    (Half ? .5 : 1) * factor, Vulnerability, BonusPercent) - Reduction));
            return SpellDamageMath.MeanHitPoints(Dice, Sides, Bonus, Maximize, Empower, Half, Reduction, factor, Vulnerability, BonusPercent);
        }

        internal DamageKind Kind;
        internal bool Maximize, Empower, Half, Immune;
        internal SpellProtection[] Protections;
        internal double FailedFactor = 1, PassedFactor;
        internal double Vulnerability = 1;
    }

    internal readonly struct SpellRawRolls
    {
        readonly long start;
        readonly double[] ordinary;
        readonly KeyValuePair<int, double>[] shared;

        internal SpellRawRolls(long start, double[] ordinary, KeyValuePair<int, double>[] shared)
        { this.start = start; this.ordinary = ordinary; this.shared = shared; }

        internal int Count => shared?.Length ?? ordinary?.Length ?? 0;
        internal long Amount(int index) => shared == null ? start + index : shared[index].Key;
        internal double Weight(int index) => shared == null ? ordinary[index] : shared[index].Value;
    }

    internal struct SpellDeliveryChances
    {
        internal double Hit, Critical, Passed, PassedCritical;
    }

    internal sealed class SpellSequenceResult
    {
        internal double HpLoss, TemporaryHpLoss, KillChance, ExpectedDamage;
        internal double MeanTrackedHit, MeanTrackedCritical;
        internal double? MeanTrackedPenetration;
        internal IReadOnlyList<SpellDeliveryChances> DeliveryChances;
        internal int Operations;
        internal int[] OmittedPartIndices;
        internal int OmittedConditionalRiders => OmittedPartIndices?.Length ?? 0;
        internal bool Approximate;
    }

    internal static class SpellRiderCoverage
    {
        // Coverage concerns the chosen damage expression, not whether the
        // probabilistic trigger fires on an individual cast.
        internal static void Write(Dictionary<string, object> output, IReadOnlyList<SpellRollPart> parts,
            SpellSequenceResult result, bool selected, bool includeDetails, bool reachable = true, int unread = 0)
        {
            int detected = reachable ? unread : 0, modeled = 0;
            List<Dictionary<string, object>> details = null;
            int conditionalOmissions = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                if (!part.Triggered || !reachable) continue;
                detected++;
                bool omittedByMean = result?.OmittedPartIndices?.Contains(i) == true;
                bool inTotal = selected && result != null && !omittedByMean;
                if (inTotal) modeled++;
                if (omittedByMean && selected) conditionalOmissions++;
                if (!includeDetails) continue;
                (details ??= new List<Dictionary<string, object>>()).Add(new Dictionary<string, object> {
                    { "part", i }, { "source", part.Origin }, { "sourceEvidence", part.SourceEvidence },
                    { "primaryAction", part.PrimaryOrigin }, { "primaryPacket", part.PrimaryPacket },
                    { "status", inTotal ? "modeled" : result == null ? "distribution-unavailable" :
                        !selected ? "not-in-branch-total" : "conditional-mean-omission" }
                });
            }
            output["extraPackets"] = detected;
            output["extrasInTotal"] = modeled > 0;
            output["omittedExtraPackets"] = detected - modeled;
            output["conditionalRidersOmitted"] = conditionalOmissions;
            if (details != null) output["extraPacketSources"] = details.ToArray();
        }
    }

    // Finite distributions with one HP/temporary-HP budget for the entire spell.
    // Shared raw rolls, save outcomes and mirror depletion remain correlated.
    internal static class SpellSequenceMath
    {
        const int Budget = 250000;
        internal static SpellSequenceResult Compute(SpellRollPart[] parts, int applications,
            double hit, double penetration, double failure, long hp, int temporaryHp,
            int images = 0, double nearMiss = 0, double critical = 0, ProjectileRerollSequence rerolls = null,
            double[] vulnerabilityAfterFailedSave = null, D20RollLifecycle.RepeatedCheck repeatedSave = null,
            D20RollLifecycle.RepeatedCheck repeatedResistance = null, bool launchBeforeResistance = false)
        {
            if (!Probability(critical) || parts == null || parts.Length == 0 || parts.Length > 12 || applications < 1 || applications > 32
                || hp < 0 || temporaryHp < 0 || hp > long.MaxValue - temporaryHp || images < 0 || images > 16
                || !Probability(hit) || !Probability(penetration) || !Probability(failure)
                || !Probability(nearMiss) || hit + nearMiss > 1.000000001) return null;
            if (parts.Any(part => part == null || part.Dice < 0 || part.Dice > 1000 || part.Sides < 1 || part.Sides > 1000
                || part.Reduction < 0 || !Finite(part.FailedFactor) || !Finite(part.PassedFactor)
                || !Finite(part.Vulnerability) || part.Vulnerability <= 0)) return null;
            if (applications != 1 && parts.Any(part => part.SharedDamage != null)) return null;
            if (repeatedSave != null && vulnerabilityAfterFailedSave == null) return null;
            if (repeatedResistance?.DependsOnAttack == true && (rerolls == null
                || (rerolls.ByRemoved != null) != (repeatedResistance.SharedAttackMask != 0)
                || applications != 1 && !launchBeforeResistance)) return null;
            if (launchBeforeResistance && (repeatedResistance?.DependsOnAttack != true
                || !ProjectileRerollSequence.CanResolveSimultaneousLaunches(applications)
                || parts.Any(part => part.FirstOnly != 0 || part.BeforeSpellResistance))) return null;
            if (launchBeforeResistance && rerolls.HasCriticalBranches
                && (vulnerabilityAfterFailedSave != null || !rerolls.HasUniformResistanceAtImpact(repeatedResistance)
                    || !ProtectedSpellSequenceMath.ProtectionIsImpactOrderIndependent(parts))) return null;
            if (vulnerabilityAfterFailedSave != null && (vulnerabilityAfterFailedSave.Length != parts.Length
                || parts.Any(part => part.FailedFactor != part.PassedFactor)
                || vulnerabilityAfterFailedSave.Any(factor => !Finite(factor) || factor <= 0))) return null;
            if (hp == 0) return new SpellSequenceResult();
            if ((critical > 0 || rerolls != null) && parts.Any(p => p.Multiplier < 1 || p.Multiplier > 20 ||
                (long)p.Dice * p.Multiplier > int.MaxValue || Math.Abs((long)p.Bonus * p.Multiplier) > int.MaxValue)) return null;
            // Unlimited non-stacking resistances never change between deliveries.
            // Fold the strongest into each component before convolving totals.
            if (parts.Any(p => p.Protections?.Length > 0) &&
                parts.All(p => p.Protections == null || p.Protections.All(v =>
                    v != null && v.Remaining == -1 && v.PerHit >= 0)))
                parts = parts.Select(p => p.WithoutFixedPools()).ToArray();
            if (vulnerabilityAfterFailedSave != null || rerolls != null || repeatedResistance != null
                || parts.Any(part => part.Protections?.Length > 0 || part.HasPrimaryDamageGate || part.BeforeSpellResistance))
                return ProtectedSpellSequenceMath.Compute(parts, applications, hit, penetration, failure, hp, temporaryHp, images,
                    nearMiss, critical, rerolls, vulnerabilityAfterFailedSave, repeatedSave, repeatedResistance, launchBeforeResistance);
            var expanded = critical > 0 ? parts.Select(p => p.Critical()).ToArray() : parts;
            double Largest(SpellRollPart[] group) => group.Sum(part => part.Immune ? 0 : part.AfterOutgoingDamage(Math.Max(0, SpellDamageMath.HpDamage(part.MaxRaw + part.Bonus,
                (part.Empower ? 1.5 : 1) * (part.Half ? .5 : 1) * Math.Max(part.DamageFactor(false), part.DamageFactor(true)), part.Vulnerability, part.BonusPercent) - part.Reduction)));
            double largest = Math.Max(Largest(parts), Largest(expanded));
            bool distinct = applications > 1 && parts.Any(p => p.FirstOnly != 0);
            if (distinct)
            {
                var later = parts.Select(p => p.Following()).ToArray();
                largest = Math.Max(largest, Largest(later));
                if (critical > 0) largest = Math.Max(largest, Largest(later.Select(p => p.Critical()).ToArray()));
            }
            if (double.IsInfinity(largest) || double.IsNaN(largest)) return null;
            long fullCap = hp + temporaryHp;
            double needed = Math.Min(fullCap, largest * applications);
            if (needed > 4096) return null;
            int cap = (int)needed, operations = 0;
            if (hp == 0) return new SpellSequenceResult();
            var damage = new Dictionary<int, double>();
            double meanDamage = 0, expectedDamage = 0;
            // State encodes total absorbed HP+temporary HP and remaining images.
            int stride = cap + 1;
            var state = new Dictionary<int, double> { { images * stride, 1 } };
            var attack = AttackOutcome.FromRoll(hit, nearMiss: nearMiss);
            for (int application = 0; application < applications; application++)
            {
                if (application == 0 || application == 1 && distinct)
                {
                    if (application == 1)
                    {
                        parts = parts.Select(p => p.Following()).ToArray();
                        expanded = critical > 0 ? parts.Select(p => p.Critical()).ToArray() : parts;
                        damage.Clear();
                        meanDamage = 0;
                    }
                    // Mix before convolution so each delivery confirms independently.
                    foreach (bool crit in new[] { false, true })
                    foreach (bool saved in new[] { false, true })
                    {
                        double weight = (crit ? critical : 1 - critical) * (saved ? 1 - failure : failure);
                        if (weight == 0) continue;
                        var group = crit ? expanded : parts;
                        var rolls = Distribution(group, saved, cap, ref operations);
                        if (rolls == null) return null;
                        foreach (var roll in rolls) Add(damage, roll.Key, roll.Value * weight);
                        foreach (var part in group)
                        {
                            var mean = part.MeanAfterDefense(saved);
                            if (!mean.HasValue) return null;
                            meanDamage += weight * mean.Value;
                        }
                    }
                }
                var next = new Dictionary<int, double>();
                foreach (var entry in state)
                {
                    int left = entry.Key / stride, total = entry.Key % stride;
                    var body = attack.AgainstImages(left, out double consume);
                    double realHit = body.Hit;
                    expectedDamage += entry.Value * realHit * penetration * meanDamage;
                    Add(next, entry.Key, entry.Value * (body.Miss + realHit * (1 - penetration)));
                    if (consume > 0) Add(next, (left - 1) * stride + total, entry.Value * consume);
                    foreach (var roll in damage)
                    {
                        if (++operations > Budget) return null;
                        Add(next, left * stride + Math.Min(cap, total + roll.Key),
                            entry.Value * realHit * penetration * roll.Value);
                    }
                }
                state = next;
            }
            var result = new SpellSequenceResult { Operations = operations, ExpectedDamage = expectedDamage };
            foreach (var entry in state)
            {
                int total = entry.Key % stride;
                result.HpLoss += entry.Value * Math.Max(0, total - temporaryHp);
                result.TemporaryHpLoss += entry.Value * Math.Min(total, temporaryHp);
                if (total == fullCap) result.KillChance += entry.Value;
            }
            return result;
        }

        static Dictionary<int, double> Distribution(SpellRollPart[] parts, bool saved, int cap, ref int operations)
        {
            var total = new Dictionary<int, double> { { 0, 1 } };
            foreach (var group in parts.GroupBy(part => part.SharedRoll))
            {
                var first = group.First();
                if (group.Any(part => !part.SharesRollWith(first)
                    || part.Reduction < 0 || !Finite(part.FailedFactor) || !Finite(part.PassedFactor))) return null;
                if (!first.ReadRolls(out var rolls)) return null;
                var outcomes = new Dictionary<int, double>();
                for (int index = 0; index < rolls.Count; index++)
                {
                    long raw = rolls.Amount(index);
                    long sum = 0;
                    foreach (var part in group)
                    {
                        if (++operations > Budget) return null;
                        double factor = part.DamageFactor(saved);
                        if (!part.Immune && factor > 0)
                            sum += (long)Math.Min(cap, part.AfterOutgoingDamage(Math.Max(0, SpellDamageMath.HpDamage(raw + part.Bonus,
                                (part.Empower ? 1.5 : 1) * (part.Half ? .5 : 1) * factor, part.Vulnerability, part.BonusPercent) - part.Reduction)));
                    }
                    Add(outcomes, (int)Math.Min(cap, sum), rolls.Weight(index));
                }
                var next = new Dictionary<int, double>();
                foreach (var entry in total)
                    foreach (var outcome in outcomes)
                    {
                        if (++operations > Budget) return null;
                        Add(next, Math.Min(cap, entry.Key + outcome.Key), entry.Value * outcome.Value);
                    }
                total = next;
            }
            return total;
        }
        static bool Probability(double value) => value >= 0 && value <= 1;
        static bool Finite(double value) => value >= 0 && !double.IsInfinity(value) && !double.IsNaN(value);
        static void Add(Dictionary<int, double> values, int key, double amount)
        {
            if (amount <= 0) return;
            values.TryGetValue(key, out double previous); values[key] = previous + amount;
        }
    }
}
