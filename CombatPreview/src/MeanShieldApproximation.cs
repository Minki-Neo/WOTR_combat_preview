using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    // Deliberately bounded mean-state approximation. No roll distribution, game
    // objects or mutation of the supplied protection snapshots.
    internal sealed class MeanShieldLedger
    {
        sealed class Pool { internal double Remaining; }
        readonly Dictionary<string, Pool> pools = new Dictionary<string, Pool>();
        double clusteredAbsorbed;
        internal (double Normal, double Critical) Apply(DamageKind kind, double normal, double critical,
            double hit, double crit, IEnumerable<SpellProtection> protections, bool clustered)
        {
            Pool selected = null; double best = 0; int index = 0;
            // A constant wins ties. Unknown registration order is intentionally
            // replaced by this documented approximation rule.
            foreach (var source in protections ?? Array.Empty<SpellProtection>())
            {
                string key = source.Order >= 0 ? "order:" + source.Order : kind + ":unknown:" + source.Remaining + ":" + source.PerHit + ":" + index;
                index++; Pool pool = null;
                double available = source.PerHit;
                if (source.Remaining >= 0)
                {
                    if (!pools.TryGetValue(key, out pool)) pools[key] = pool = new Pool { Remaining = source.Remaining };
                    available = Math.Min(available, pool.Remaining);
                }
                if (clustered && kind == DamageKind.Physical) available = Math.Max(0, available - clusteredAbsorbed);
                if (available > best || available == best && best > 0 && selected != null && pool == null)
                { best = available; selected = pool; }
            }
            double absorbed = (hit - crit) * Math.Min(normal, best) + crit * Math.Min(critical, best);
            if (selected != null) selected.Remaining = Math.Max(0, selected.Remaining - absorbed);
            if (clustered && kind == DamageKind.Physical) clusteredAbsorbed += absorbed;
            return (Math.Max(0, normal - best), Math.Max(0, critical - best));
        }
    }
    internal sealed class MeanWeaponShieldApproximation
    {
        internal const string Assumptions = "평균 피해/평균 보호막 잔량 · 최대 감소 소스 선택(동률 상시 DR 우선) · 소모 분기 상관 생략";
        readonly DefenseProfile profile;
        readonly bool clustered;
        readonly MeanShieldLedger ledger = new MeanShieldLedger();
        internal MeanWeaponShieldApproximation(DefenseProfile profile, bool full)
        { this.profile = profile; clustered = full && profile?.ClusteredPhysicalDR == true; }
        internal MitigatedResult Apply(IList<DamageTerm> terms, int multiplier, double hit, double crit)
            => Apply(terms, terms, multiplier, hit, crit);

        internal MitigatedResult Apply(IList<DamageTerm> terms, IList<DamageTerm> criticalTerms, int multiplier, double hit, double crit)
        {
            if (terms == null || terms.Count == 0 || terms.Count > 64
                || criticalTerms == null || criticalTerms.Count == 0 || criticalTerms.Count > 64) return null;
            var all = ReferenceEquals(terms, criticalTerms) ? terms : terms.Concat(criticalTerms);
            if (profile == null || !(profile.Complete || profile.PoolApproximationAllowed)
                || !(profile.PhysicalPool.HasValue || profile.PhysicalSequenceSources.Any(source => source.Remaining >= 0)
                    || profile.EnergyPools.Count > 0 || profile.EnergySequenceSources.Values.Any(sources => sources.Any(source => source.Remaining >= 0)))
                || all.Any(term => term == null || term.HasDefenseBypass || term.Kind == DamageKind.Unknown || !Enum.IsDefined(typeof(DamageKind), term.Kind)
                    || term.Rolls < 0 || term.Rolls > 100 || term.Sides < 1 || term.Sides > 100)
                || multiplier < 1 || multiplier > 10 || !(hit >= 0 && hit <= 1 && crit >= 0 && crit <= hit)) return null;
            var result = new MitigatedResult { Available = true, Approximate = true,
                Reason = "approximate-shield-mean-state", ApproximationAssumptions = Assumptions };
            bool sharedTerms = ReferenceEquals(terms, criticalTerms);
            var normalByKind = terms.Where(term => !MitigationMath.IsImmune(profile, term)).ToLookup(term => term.Kind);
            var criticalByKind = sharedTerms ? normalByKind : criticalTerms.Where(term => !MitigationMath.IsImmune(profile, term)).ToLookup(term => term.Kind);
            foreach (var kind in normalByKind.Select(group => group.Key).Union(criticalByKind.Select(group => group.Key)))
            {
                int defendedMultiplier = MitigationMath.DamageMultiplier(profile, kind, multiplier);
                double factor = kind == DamageKind.Physical ? profile.PhysicalDecline : 1;
                if (!(factor > 0 && factor <= 1)) return null;
                double BeforeDefense(DamageTerm term, int critical, bool maximum = false)
                    => DamageMath.RawValue(term.Rolls, term.Sides, term.Bonus, term.Multiplies ? critical : 1, profile.CriticalDamageRule, maximum);
                double Raw(IEnumerable<DamageTerm> active, int critical)
                {
                    if (profile.HasIncorporealWeaponMitigation)
                        return active.Sum(term => Math.Max(1, Math.Floor(BeforeDefense(term, critical) * MitigationMath.DamageFactor(profile, term))));
                    double value = active.Sum(term => BeforeDefense(term, critical)) * factor;
                    return Math.Max(kind == DamageKind.Physical && active.Any() ? 1 : 0, factor == 1 ? value : Math.Floor(value));
                }
                int Maximum(IEnumerable<DamageTerm> active, int critical)
                    => profile.HasIncorporealWeaponMitigation
                        ? active.Sum(term => Math.Max(1, (int)Math.Floor(BeforeDefense(term, critical, true) * MitigationMath.DamageFactor(profile, term))))
                        : Math.Max(kind == DamageKind.Physical && active.Any() ? 1 : 0, (int)Math.Ceiling(active.Sum(term => BeforeDefense(term, critical, true)) * factor));
                var sources = SpellProtectionReader.Read(profile, kind)?.ToList() ?? new List<SpellProtection>();
                if (sources.Count == 0)
                {
                    if (kind == DamageKind.Physical && profile.PhysicalPool.HasValue)
                        sources.Add(new SpellProtection { Order = -1, Remaining = profile.PhysicalPool.Value.Remaining, PerHit = profile.PhysicalPool.Value.PerHit });
                    else if (profile.EnergyPools.TryGetValue(kind, out var pool))
                        sources.Add(new SpellProtection { Order = -1, Remaining = pool.Remaining, PerHit = pool.PerHit });
                    int constant = kind == DamageKind.Physical ? profile.Reduction.TryGetValue(kind, out int dr) ? dr : 0
                        : profile.ConstantEnergyResistance.TryGetValue(kind, out int resistance) ? resistance
                        : profile.EnergyPools.ContainsKey(kind) ? 0 : profile.Reduction.TryGetValue(kind, out int value) ? value : 0;
                    if (constant > 0) sources.Add(new SpellProtection { Order = -1, Remaining = -1, PerHit = constant });
                }
                if (sources.Any(source => source.PerHit < 0 || source.Remaining < -1)) return null;
                var normal = normalByKind[kind];
                var critical = criticalByKind[kind];
                var means = ledger.Apply(kind, Raw(normal, 1), Raw(critical, defendedMultiplier), hit, crit, sources, clustered);
                result.Normal.Mean += means.Normal; result.Critical.Mean += means.Critical;
                result.Normal.Max += Maximum(normal, 1); result.Critical.Max += Maximum(critical, defendedMultiplier);
            }
            result.Expected = DamageMath.Expected(hit, crit, result.Normal.Mean, result.Critical.Mean); return result;
        }
    }
    internal static class MeanSpellShieldApproximation
    {
        internal static SpellSequenceResult Compute(SpellRollPart[] parts, int count, double hit, double penetration,
            double failure, long hp, int temporaryHp, int images = 0, double nearMiss = 0, double critical = 0,
            bool allowFixed = false, IReadOnlyList<SpellDeliveryChances> deliveryChances = null)
        {
            bool Probability(double value) => value >= 0 && value <= 1;
            bool Finite(double value) => value >= 0 && !double.IsInfinity(value);
            if (!Probability(critical) || parts == null || parts.Length == 0 || parts.Length > 12 || count < 1 || count > 256 || hp < 0 || temporaryHp < 0
                || images < 0 || images > 64 || !Probability(hit) || !Probability(penetration) || !Probability(failure)
                || !Probability(nearMiss) || hit + nearMiss > 1.000000001
                || deliveryChances != null && deliveryChances.Count != count
                || !allowFixed && !parts.Any(part => part?.Protections?.Any(source => source.Remaining >= 0) == true)
                || parts.Any(part => part == null || part.SharedDamage != null || part.Kind == DamageKind.Unknown || !Enum.IsDefined(typeof(DamageKind), part.Kind) || part.Dice < 0 || part.Dice > 1000
                    || part.Sides < 1 || part.Sides > 1000 || !Finite(part.FailedFactor) || !Finite(part.PassedFactor)
                    || !Finite(part.Vulnerability) || part.Vulnerability <= 0 || part.Protections?.Length > 32
                    || part.Protections?.Any(source => source == null || source.Remaining < -1 || source.PerHit < 0) == true)) return null;
            var ledger = new MeanShieldLedger();
            var mirrors = deliveryChances == null && images > 0 ? new MirrorImageSequence(images) : null;
            var attack = AttackOutcome.FromRoll(hit, nearMiss: nearMiss);
            var omitted = Enumerable.Range(0, parts.Length).Where(i => parts[i].HasPrimaryDamageGate).ToArray();
            if (omitted.Length != 0) parts = parts.Where((_, index) => !omitted.Contains(index)).ToArray();
            var result = new SpellSequenceResult { Approximate = true, OmittedPartIndices = omitted };
            var sourceLists = parts.Select(part => part.Protections?.Length > 0 ? part.Protections
                : new[] { new SpellProtection { Order = -1, Remaining = -1, PerHit = part.Reduction } }).ToArray();
            double hpLeft = hp, temporaryLeft = temporaryHp;
            for (int application = 0; application < count; application++)
            {
                var gates = deliveryChances?[application];
                double hitChance = gates?.Hit ?? hit * (mirrors?.Apply(attack) ?? 1);
                double hitCritical = gates?.Critical ?? hitChance * critical;
                double passed = gates?.Passed ?? hitChance * penetration;
                double passedCritical = gates?.PassedCritical ?? passed * critical;
                double deliveryDamage = 0, criticalDamage = 0, beforeResistance = 0, beforeResistanceCritical = 0;
                for (int partIndex = 0; partIndex < parts.Length; partIndex++)
                {
                    var part = application == 0 ? parts[partIndex] : parts[partIndex].Following();
                    double mean = DamageMath.RawValue(part.Dice, part.Sides, part.Bonus, 1, part.CriticalDamageRule, part.Maximize);
                    double Mean(double saveFactor) => part.Immune || saveFactor == 0 ? 0
                        : part.AfterOutgoingDamage(!part.Empower && !part.Half && saveFactor == 1 && part.Vulnerability == 1 && part.BonusPercent == 0
                            ? Math.Max(1, mean)
                            : SpellDamageMath.HpDamage(mean, (part.Empower ? 1.5 : 1) * (part.Half ? .5 : 1) * saveFactor,
                                part.Vulnerability, part.BonusPercent));
                    double damage = failure * Mean(part.DamageFactor(false)) + (1 - failure) * Mean(part.DamageFactor(true));
                    mean = DamageMath.RawValue(part.Dice, part.Sides, part.Bonus, part.Multiplier, part.CriticalDamageRule, part.Maximize);
                    double boosted = hitCritical == 0 ? damage : failure * Mean(part.DamageFactor(false)) + (1 - failure) * Mean(part.DamageFactor(true));
                    if (!Finite(damage) || !Finite(boosted)) return null;
                    double reach = part.BeforeSpellResistance ? hitChance : passed;
                    double reachCritical = part.BeforeSpellResistance ? hitCritical : passedCritical;
                    var defended = ledger.Apply(part.Kind, damage, boosted, reach, reachCritical, sourceLists[partIndex], false);
                    result.ExpectedDamage += (reach - reachCritical) * defended.Normal + reachCritical * defended.Critical;
                    if (part.BeforeSpellResistance)
                    {
                        beforeResistance += defended.Normal;
                        beforeResistanceCritical += defended.Critical;
                    }
                    deliveryDamage += defended.Normal;
                    criticalDamage += defended.Critical;
                    result.Operations++;
                }
                double Body(double amount) => Math.Min(hpLeft, Math.Max(0, amount - temporaryLeft));
                double Temporary(double amount) => Math.Min(temporaryLeft, amount);
                double passedNormal = passed - passedCritical;
                double resistedCritical = hitCritical - passedCritical;
                double resistedNormal = hitChance - hitCritical - passedNormal;
                double hpLost = passedNormal * Body(deliveryDamage) + passedCritical * Body(criticalDamage)
                    + resistedNormal * Body(beforeResistance) + resistedCritical * Body(beforeResistanceCritical);
                double tempLost = passedNormal * Temporary(deliveryDamage) + passedCritical * Temporary(criticalDamage)
                    + resistedNormal * Temporary(beforeResistance) + resistedCritical * Temporary(beforeResistanceCritical);
                hpLeft = Math.Max(0, hpLeft - hpLost); temporaryLeft = Math.Max(0, temporaryLeft - tempLost);
            }
            result.HpLoss = Math.Min(hp, Math.Max(0, hp - hpLeft));
            result.TemporaryHpLoss = Math.Min(temporaryHp, Math.Max(0, temporaryHp - temporaryLeft));
            return result;
        }
    }
}
