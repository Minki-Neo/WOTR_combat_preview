using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    public enum DamageKind { Unknown, Physical, Fire, Cold, Electricity, Acid, Sonic, PositiveEnergy, NegativeEnergy, Divine, Force, Holy, Unholy, Direct, Magic, Untyped }
    internal readonly struct GhostDamagePacket
    {
        internal readonly int Reality;
        internal readonly bool Precision;
        internal readonly bool? HasWeapon;

        internal GhostDamagePacket(int reality, bool precision, bool? hasWeapon)
        { Reality = reality; Precision = precision; HasWeapon = hasWeapon; }
    }
    [Flags]
    internal enum ClusteredAttackKind { None = 0, Ranged = 1, Unarmed = 2 }
    internal enum CriticalThreatState { Unspecified, Allowed, Suppressed, Unknown }
    // These values must already account for weapon bypass and rule-specific stacking.
    // This DTO never holds game objects and never consumes a live protection pool.
    public sealed class DefenseProfile
    {
        public bool Complete;
        public string Source = "Unavailable";
        public string UnavailableReason = "Automatic defense adapter has not been validated for this game build.";
        public readonly Dictionary<DamageKind, int> Reduction = new Dictionary<DamageKind, int>();
        public readonly HashSet<DamageKind> Immunities = new HashSet<DamageKind>();
        public bool HasConsumablePool;
        internal readonly Dictionary<DamageKind, (int Remaining, int PerHit)> EnergyPools =
            new Dictionary<DamageKind, (int Remaining, int PerHit)>();
        internal readonly Dictionary<DamageKind, List<(int Order, int Remaining, int PerHit)>> EnergySequenceSources =
            new Dictionary<DamageKind, List<(int Order, int Remaining, int PerHit)>>();
        internal readonly HashSet<DamageKind> MultipleEnergyPools = new HashSet<DamageKind>();
        internal readonly Dictionary<DamageKind, string> EnergyBypassSources = new Dictionary<DamageKind, string>();
        internal double IncorporealEnergyFactor = 1, IncorporealPhysicalFactor = 1, IncorporealUnenhancedWeaponFactor = 1;
        internal bool HasIncorporealWeaponMitigation => IncorporealEnergyDivisor || IncorporealPhysicalFactor < 1
            || IncorporealUnenhancedWeaponFactor < 1 || GhostWeaponDefense;
        internal int PrimaryWeaponRealityMask;
        internal int? PrimaryWeaponEnhancementTotal, SpellPhysicalReality;
        internal int? SpellPhysicalEnhancementTotal;
        internal bool GhostDamageDefense;
        internal int? GhostPrimaryWeaponReality;
        internal bool GhostWeaponDefense => GhostDamageDefense && GhostPrimaryWeaponReality.HasValue
            && (GhostPrimaryWeaponReality.Value & SupportedCombatRules.GhostDamageReality) == 0;
        internal bool IncorporealEnergyDivisor => IncorporealEnergyFactor < 1;
        internal double PhysicalDecline = 1;
        internal bool GeneralPhysicalDecline => GeneralPhysicalDeclineFactor < 1;
        internal double GeneralPhysicalDeclineFactor = 1;
        internal readonly Dictionary<DamageKind, int> Hardness = new Dictionary<DamageKind, int>();
        internal readonly Dictionary<DamageKind, double> ObjectDurability = new Dictionary<DamageKind, double>();
        internal int HardnessFor(DamageKind kind) => Hardness.TryGetValue(kind, out int value) ? value : 0;
        internal double DurabilityFor(DamageKind kind) => ObjectDurability.TryGetValue(kind, out double value) ? value : 1;
        internal bool CriticalImmune;
        internal bool CriticalImmunityBypassed;
        internal CriticalDamageMode CriticalDamageRule;
        internal bool CriticalDamageDisabledByDifficulty => CriticalDamageRule == CriticalDamageMode.Off;
        internal CriticalThreatState WeaponCriticalThreats;
        internal bool BlocksCriticalDamage => CriticalImmune && !CriticalImmunityBypassed;
        internal bool SuppressesWeaponCriticalThreats => BlocksCriticalDamage || CriticalDamageDisabledByDifficulty
            || WeaponCriticalThreats == CriticalThreatState.Suppressed;
        internal ClusteredAttackKind ClusteredStart, ClusteredWeapon, ClusteredCarry;
        internal int ClusteredSpent;
        internal bool ClusteredPhysicalDR => ClusteredStart != 0 || (ClusteredCarry & ClusteredWeapon) != 0;
        internal string ClusteredStamp => ClusteredStart + "/" + ClusteredWeapon + "/" + ClusteredCarry + "/" + ClusteredSpent;
        internal bool PoolApproximationAllowed;
        internal bool OrderedPhysicalSourcesKnown, UniformPhysicalSources;
        internal bool OrderedEnergySourcesKnown, EnergyPoolsComplete;
        internal readonly HashSet<DamageKind> OrderedEnergyPoolKinds = new HashSet<DamageKind>();
        internal bool HasEnergyPool => EnergySequenceSources.Values.Any(sources => sources.Any(source => source.Remaining > 0 && source.PerHit > 0));
        internal string EnergySequenceStamp => OrderedEnergySourcesKnown + ":" + string.Join(",", OrderedEnergyPoolKinds.OrderBy(kind => kind))
            + ":" + string.Join(";", EnergySequenceSources.OrderBy(pair => pair.Key)
            .Select(pair => pair.Key + "=" + string.Join(",", pair.Value)));
        internal string PhysicalSequenceStamp => OrderedPhysicalSourcesKnown + ":" + UniformPhysicalSources + ":" + string.Join(",", PhysicalSequenceSources);
        internal readonly Dictionary<DamageKind, int> ConstantEnergyResistance = new Dictionary<DamageKind, int>();
        internal (int Remaining, int PerHit)? PhysicalPool;
        internal readonly List<(int Order, int Remaining, int PerHit)> PhysicalSequenceSources = new List<(int Order, int Remaining, int PerHit)>();
        internal bool HasPhysicalPool => PhysicalPool.HasValue || PhysicalSequenceSources.Any(source => source.Remaining > 0);
    }
    public sealed class MitigatedResult
    {
        public bool Available;
        public string Reason;
        public DamageSummary Normal, Critical;
        public double Expected;
        public bool Approximate;
        public string ApproximationAssumptions;
    }
    public static class MitigationMath
    {
        internal static int ClusteredAbsorption(int damage, int reduction, int alreadyBlocked)
            => Math.Min(damage, Math.Max(0, reduction - alreadyBlocked));

        internal sealed class PhysicalPoolSequence
        {
            readonly int perHit;
            readonly int initialImages;
            double[] normal, critical;
            double[,] remaining, next;

            internal PhysicalPoolSequence(DamageTerm physical, int multiplier, int attacks,
                (int Remaining, int PerHit) pool, int images, double physicalFactor = 1, int alreadyBlocked = 0,
                CriticalDamageMode mode = CriticalDamageMode.Normal)
            {
                perHit = Math.Min(pool.PerHit, pool.Remaining);
                initialImages = images;
                if (perHit < 1 || perHit > 256 || images < 0 || images > 64) return;
                int capacity = Math.Min(pool.Remaining, perHit * attacks);
                if ((long)(capacity + 1) * (perHit + 1) * attacks * (images + 1) > 100000) return;
                normal = SpellDamageMath.PhysicalAbsorption(physical, 1, perHit, physicalFactor);
                critical = SpellDamageMath.PhysicalAbsorption(physical, multiplier, perHit, physicalFactor, mode);
                if (normal == null || critical == null) return;
                remaining = new double[images + 1, capacity + 1];
                next = new double[images + 1, capacity + 1];
                remaining[images, Math.Max(0, capacity - alreadyBlocked)] = 1;
            }

            internal MitigatedResult Apply(MitigatedResult result, double hit, double crit,
                double hitBeforeImages, double critBeforeImages, double nearMiss, bool ignoreImages = false, int? strikeReduction = null)
            {
                if (!result.Available) { remaining = null; return result; }
                if (remaining == null) return new MitigatedResult { Reason = strikeReduction.HasValue
                    ? "응집 공격의 누적 DR 계산 한도 또는 앞선 타격 미확인" : "물리 보호막 계산 한도 초과" };
                Array.Clear(next, 0, next.Length);
                double normalAbsorption = 0, criticalAbsorption = 0, targetWeight = 0;
                int capacity = remaining.GetLength(1) - 1;
                int minimumLeft = capacity, maximumLeft = 0;
                crit = Math.Min(hit, crit);
                critBeforeImages = Math.Min(hitBeforeImages, critBeforeImages);
                var attack = AttackOutcome.FromRoll(hitBeforeImages, critBeforeImages, nearMiss);
                for (int images = 0; images <= initialImages; images++)
                {
                    int appliedImages = ignoreImages ? 0 : images;
                    var bodyRoll = attack.AgainstImages(appliedImages, out double imageRemoved);
                    double targetShare = AttackOutcome.BodyShare(appliedImages);
                    for (int left = 0; left <= capacity; left++)
                    {
                        double weight = remaining[images, left];
                        if (weight <= 0) continue;
                        minimumLeft = Math.Min(minimumLeft, left);
                        maximumLeft = Math.Max(maximumLeft, left);
                        next[images, left] += weight * bodyRoll.Miss;
                        if (images > 0) next[images - 1, left] += weight * imageRemoved;
                        double body = weight * targetShare;
                        targetWeight += body;
                        for (int damage = 0; damage <= perHit; damage++)
                        {
                            int blocked = Blocked(damage, left);
                            normalAbsorption += body * normal[damage] * blocked;
                            criticalAbsorption += body * critical[damage] * blocked;
                            next[images, left - blocked] += weight
                                * (normal[damage] * bodyRoll.Normal + critical[damage] * bodyRoll.Critical);
                        }
                    }
                }
                var previous = remaining;
                remaining = next;
                next = previous;
                result.Normal = Adjust(result.Normal, normal, normalAbsorption / targetWeight);
                result.Critical = Adjust(result.Critical, critical, criticalAbsorption / targetWeight);
                result.Expected = DamageMath.Expected(hit, crit, result.Normal.Mean, result.Critical.Mean);
                result.Reason = "readonly-physical-pool-sequence";
                return result;

                int Blocked(int damage, int left) => strikeReduction.HasValue
                    ? ClusteredAbsorption(damage, strikeReduction.Value, capacity - left) : Math.Min(damage, left);

                DamageSummary Adjust(DamageSummary summary, double[] distribution, double absorption)
                {
                    int minimum = Array.FindIndex(distribution, probability => probability > 0);
                    int maximum = Array.FindLastIndex(distribution, probability => probability > 0);
                    summary.Min -= Blocked(minimum, maximumLeft);
                    summary.Max -= Blocked(maximum, minimumLeft);
                    summary.Mean = Math.Max(0, summary.Mean - absorption);
                    return summary;
                }
            }
            internal void AdvanceImages(double hit, double nearMiss, bool ignoreImages)
            {
                if (remaining == null || initialImages == 0 || ignoreImages) return;
                Array.Clear(next, 0, next.Length);
                var attack = AttackOutcome.FromRoll(hit, nearMiss: nearMiss);
                for (int images = 0; images <= initialImages; images++)
                {
                    attack.AgainstImages(images, out double removed);
                    for (int left = 0; left < remaining.GetLength(1); left++)
                    {
                        double weight = remaining[images, left];
                        next[images, left] += weight * (1 - removed);
                        if (images > 0) next[images - 1, left] += weight * removed;
                    }
                }
                var previous = remaining;
                remaining = next;
                next = previous;
            }
            internal void SetDamage(DamageTerm physical, int multiplier, double physicalFactor = 1,
                CriticalDamageMode mode = CriticalDamageMode.Normal)
            {
                if (remaining == null) return;
                if (physical == null)
                {
                    normal = new double[perHit + 1]; normal[0] = 1;
                    critical = normal;
                }
                else
                {
                    normal = SpellDamageMath.PhysicalAbsorption(physical, 1, perHit, physicalFactor);
                    critical = SpellDamageMath.PhysicalAbsorption(physical, multiplier, perHit, physicalFactor, mode);
                    if (normal == null || critical == null) remaining = null;
                }
            }
            internal void Invalidate() { remaining = null; }
        }

        // Frozen-state, constant DR/resistance only. Same-type dice are combined once
        // per attack. Mixed physical bypass profiles need a different grouping adapter.
        public static MitigatedResult Calculate(IList<DamageTerm> terms, int multiplier,
            double hit, double crit, DefenseProfile defense) => Calculate(terms, terms, multiplier, hit, crit, defense);

        internal static MitigatedResult Calculate(IList<DamageTerm> terms, IList<DamageTerm> criticalTerms, int multiplier,
            double hit, double crit, DefenseProfile defense)
        {
            var result = new MitigatedResult();
            if (defense == null || !defense.Complete)
            { result.Reason = defense == null ? "No defense snapshot" : defense.UnavailableReason; return result; }
            if (defense.HasConsumablePool)
            { result.Reason = "Consumable protection requires sequential-state simulation"; return result; }
            if (terms == null || terms.Count == 0 || criticalTerms == null || criticalTerms.Count == 0)
            { result.Reason = "Unknown or empty damage type"; return result; }
            var all = ReferenceEquals(terms, criticalTerms) ? terms : terms.Concat(criticalTerms);
            if (all.Any(t => t == null || t.Kind == DamageKind.Unknown || !Enum.IsDefined(typeof(DamageKind), t.Kind)))
            { result.Reason = "Unknown or empty damage type"; return result; }
            if (all.Any(term => term.HasDefenseBypass) && HasStatefulProtection(defense))
            { result.Reason = "Component bypass with consumable protection requires sequential-state simulation"; return result; }
            if (multiplier < 1 || multiplier > 10) throw new ArgumentOutOfRangeException("multiplier");
            DamageMath.Expected(hit, crit, 0, 0); // Validate even when every type is immune.
            if (terms.Count > 64 || criticalTerms.Count > 64) throw new InvalidOperationException("Too many damage components");
            foreach (var term in all)
                if (term.Rolls < 0 || term.Rolls > 100 || term.Sides < 1 || term.Sides > 100)
                    throw new ArgumentOutOfRangeException("terms");
            foreach (var pair in defense.Reduction)
                if (pair.Value < 0 || pair.Value > 1000000) throw new ArgumentOutOfRangeException("Reduction");
            result.Normal = Summarize(terms, 1, defense, out bool normalApproximate);
            result.Critical = Summarize(criticalTerms, multiplier, defense, out bool criticalApproximate);
            result.Approximate = normalApproximate || criticalApproximate;
            result.Expected = DamageMath.Expected(hit, crit, result.Normal.Mean, result.Critical.Mean);
            result.Available = true;
            result.Reason = defense.Source;
            return result;
        }
        static DamageSummary Summarize(IList<DamageTerm> terms, int multiplier, DefenseProfile defense, out bool approximate)
        {
            approximate = defense.Hardness.Values.Distinct().Count() > 1 || defense.Hardness.Count > 0 && HasStatefulProtection(defense);
            var sum = new DamageSummary();
            if (defense.Hardness.Count > 0 && !HasStatefulProtection(defense))
            {
                long maximum = terms.Sum(term => Math.Max(1L, (long)term.Rolls * term.Sides + term.Bonus)) * multiplier;
                if (maximum <= 100000)
                {
                    int work = 0;
                    var distribution = BetaModel.WeaponDamageDistribution(terms.ToArray(), multiplier, defense, (int)maximum, ref work);
                    if (distribution != null)
                    {
                        sum.Min = Array.FindIndex(distribution, probability => probability > 0);
                        sum.Max = Array.FindLastIndex(distribution, probability => probability > 0);
                        for (int i = sum.Min; i <= sum.Max; i++) sum.Mean += i * distribution[i];
                        return sum;
                    }
                }
                // Keep the ordinary-defense estimate when the shared distribution is beyond its budget.
                approximate = true;
            }
            foreach (var group in terms.GroupBy(t => t.Kind))
            {
                if (defense.HasIncorporealWeaponMitigation || group.Any(term => term.HasDefenseBypass))
                    foreach (var term in group) Add(new[] { term }, term);
                else Add(group.ToList(), group.First());
            }
            return sum;

            void Add(IList<DamageTerm> packet, DamageTerm term)
            {
                if (IsImmune(defense, term)) return;
                double factor = DamageFactor(defense, term);
                // Physical minimum-one is applied before defense. Energy can fall to zero.
                var summary = DamageMath.SummarizeReduced(packet, DamageMultiplier(defense, term.Kind, multiplier),
                    term.Kind == DamageKind.Physical || defense.HasIncorporealWeaponMitigation ? 1 : 0,
                    Reduction(defense, term.Kind, term.IgnoreReduction), factor, defense.CriticalDamageRule);
                sum.Min = checked(sum.Min + summary.Min); sum.Max = checked(sum.Max + summary.Max);
                sum.Mean += summary.Mean;
            }
        }

        internal static bool IsImmune(DefenseProfile defense, DamageKind kind, bool ignoreImmunities)
            => !ignoreImmunities && defense?.Immunities.Contains(kind) == true;

        internal static int Reduction(DefenseProfile defense, DamageKind kind, bool ignoreReduction)
            => !ignoreReduction && defense != null && defense.Reduction.TryGetValue(kind, out int amount) ? amount : 0;

        internal static bool IsImmune(DefenseProfile defense, DamageTerm term)
            => term != null && (IsImmune(defense, term.Kind, term.IgnoreImmunities) || DamageFactor(defense, term) == 0);

        internal static int DamageMultiplier(DefenseProfile defense, DamageKind kind, int multiplier)
            => defense?.BlocksCriticalDamage == true
                || defense?.GhostWeaponDefense == true && SupportedCombatRules.GhostAffectsKind(kind) ? 1 : multiplier;

        internal static double DamageFactor(DefenseProfile defense, DamageTerm term)
        {
            if (defense == null || term == null) return 1;
            bool physical = term.Kind == DamageKind.Physical;
            double factor = physical ? term.IgnoreImmunities ? defense.GeneralPhysicalDeclineFactor : defense.PhysicalDecline : 1;
            if (!defense.HasIncorporealWeaponMitigation) return factor * defense.DurabilityFor(term.Kind);
            int reality = term.Reality | (term.PrimaryWeaponDamage ? defense.PrimaryWeaponRealityMask : 0);
            int? enhancement = term.PrimaryWeaponDamage
                ? defense.PrimaryWeaponEnhancementTotal ?? term.EnhancementTotal : term.EnhancementTotal;
            if (reality != SupportedCombatRules.GhostDamageReality)
                factor = physical ? Math.Min(factor, enhancement > 0 ? defense.IncorporealPhysicalFactor : defense.IncorporealUnenhancedWeaponFactor)
                    : SupportedCombatRules.IncorporealSpellFactor(defense, term.Kind, false);
            if (!defense.GhostWeaponDefense || !SupportedCombatRules.GhostAffectsKind(term.Kind)
                || term.IgnoreImmunities || defense.EnergyBypassSources.ContainsKey(term.Kind)) return factor * defense.DurabilityFor(term.Kind);
            return term.Precision || physical && enhancement == 0 ? 0 : Math.Min(factor, .5) * defense.DurabilityFor(term.Kind);
        }

        internal static bool HasStatefulProtection(DefenseProfile defense)
            => defense != null && (defense.HasConsumablePool || defense.PhysicalPool.HasValue || defense.EnergyPools.Count > 0 ||
                defense.PhysicalSequenceSources.Any(source => source.Remaining > 0) ||
                defense.EnergySequenceSources.Values.Any(sources => sources.Any(source => source.Remaining > 0)));
    }
}
