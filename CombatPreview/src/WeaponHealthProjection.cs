using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    public static partial class BetaModel
    {
        static IEnumerable<(int Group, int Index)> WeaponStrikeOrder(BetaSnapshot[] attacks)
            => InterleavedRows(attacks) ?? attacks.SelectMany((attack, group) =>
                attack.Rows.Select((_, index) => (Group: group, Index: index)));

        internal static double? WeaponAllMissProbability(BetaSnapshot[] attacks)
        {
            bool trackReroll = UsesWeaponReroll(attacks);
            if (trackReroll && !CanTrackWeaponReroll(attacks)) return null;
            int images = attacks.Select(snapshot => snapshot.Input.MirrorImages).DefaultIfEmpty(0).Max();
            if (images > 0 && (!HasKnownWeaponOrder(attacks.Select(snapshot => snapshot.Input).ToArray()) ||
                attacks.Any(snapshot => snapshot.Input.MirrorImages != images || !snapshot.Input.ConcealmentMiss.HasValue)))
                return null;

            if (!trackReroll && images == 0)
            {
                double missAll = 1;
                foreach (var snapshot in attacks)
                foreach (var row in snapshot.Rows)
                {
                    if (!row.RollProbabilityAvailable) return null;
                    missAll *= WeaponHealthOutcome(row).Miss;
                }
                return DamageMath.NormalizeProbability(missAll);
            }

            var independent = UsesIndependentWeaponFacts(attacks) ? new AttackSequenceMarginal(images) : null;
            var state = independent == null ? new MirrorImageSequence(images) : null;
            foreach (var (group, index) in WeaponStrikeOrder(attacks))
            {
                var snapshot = attacks[group];
                var row = snapshot.Rows[index];
                if (!row.RollProbabilityAvailable || images > 0 && !row.BeforeImages.HasValue) return null;
                if (independent != null)
                    independent.Advance(row.RerollTransition, row.BeforeImages ?? WeaponHealthOutcome(row),
                        includeHits: false, ignoreImages: snapshot.Input.AutomaticHit);
                else state.AdvanceAllMiss(row.RerollTransition, row.BeforeImages ?? WeaponHealthOutcome(row), snapshot.Input.AutomaticHit);
            }
            return independent?.RemainingMass ?? state.AllMiss;
        }

        static double[] RerollWeaponHealthDistribution(BetaSnapshot[] attacks, int cap, ref int work)
        {
            var schedule = WeaponStrikeOrder(attacks);
            var damageByWeapon = new (double[] Normal, double[] Critical)[attacks.Length, 2];
            var retained = new double[cap + 1];
            var spent = new double[cap + 1];
            retained[0] = 1;
            foreach (var (group, index) in schedule)
            {
                var snapshot = attacks[group];
                var input = snapshot.Input;
                var row = snapshot.Rows[index];
                bool opening = input.UsesOpeningAttackDamage(row.Index);
                int branch = opening ? 1 : 0;
                if (damageByWeapon[group, branch].Normal == null)
                {
                    damageByWeapon[group, branch] = WeaponHealthDamage(snapshot, opening, cap, ref work);
                    if (damageByWeapon[group, branch].Normal == null || damageByWeapon[group, branch].Critical == null) return null;
                }
                var (onHit, onCrit) = WeaponHealthRowDamage(input, row, damageByWeapon[group, branch], cap, ref work);
                if (onHit == null || onCrit == null) return null;
                var independent = WeaponHealthOutcome(row);
                var transition = row.RerollTransition;
                var nextRetained = new double[cap + 1];
                var nextSpent = new double[cap + 1];
                var active = ProjectileRerollSequence.ForState(transition, independent, active: true);
                var inactive = ProjectileRerollSequence.ForState(transition, independent, active: false);
                if (!AdvanceWeaponHealth(retained, nextRetained, active.Retained, onHit, onCrit, cap, ref work)
                    || !AdvanceWeaponHealth(spent, nextSpent, inactive.Spent, onHit, onCrit, cap, ref work)
                    || !AdvanceWeaponHealth(retained, nextSpent, active.Spent, onHit, onCrit, cap, ref work))
                    return null;
                retained = nextRetained;
                spent = nextSpent;
            }
            for (int i = 0; i <= cap; i++) retained[i] += spent[i];
            return retained;
        }

        static (double[] Normal, double[] Critical) WeaponHealthDamage(BetaSnapshot snapshot, bool openingAttack, int cap, ref int work)
        {
            var input = snapshot.Input;
            var (terms, criticalTerms) = input.DamageTerms(openingAttack);
            var defense = input.DefenseForDamage;
            var normal = WeaponDamageDistribution(terms, 1, defense, cap, ref work, input.OutgoingDamageFactor);
            var critical = snapshot.Rows.Any(row => row.Crit > 0)
                ? WeaponDamageDistribution(criticalTerms, input.Multiplier, defense, cap, ref work, input.OutgoingDamageFactor) : normal;
            return (normal, critical);
        }

        static (double[] Normal, double[] Critical) WeaponHealthRowDamage(BetaInput input, BetaRow row,
            (double[] Normal, double[] Critical) single, int cap, ref int work)
        {
            if (!input.Manyshot || row.Index != 0) return single;
            var (terms, criticalTerms) = input.DamageTerms(input.UsesOpeningAttackDamage(row.Index));
            var extraNormal = AdditionalArrowTerms(terms);
            var defense = input.DefenseForDamage;
            var extraHit = ReferenceEquals(extraNormal, terms) ? single.Normal
                : WeaponDamageDistribution(extraNormal, 1, defense, cap, ref work);
            if (extraHit == null) return (null, null);
            var normal = ConvolveCapped(single.Normal, extraHit, cap, ref work);
            if (row.Crit == 0) return (normal, normal);
            var extraCritical = WeaponDamageDistribution(AdditionalArrowTerms(criticalTerms, input.Multiplier, defense),
                1, defense, cap, ref work);
            return (normal, extraCritical == null ? null : ConvolveCapped(single.Critical, extraCritical, cap, ref work));
        }

        static AttackOutcome WeaponHealthOutcome(BetaRow row)
        {
            double critical = Math.Min(row.Hit, row.Crit);
            return AttackOutcome.FromRoll(row.Hit, critical);
        }

        static bool AdvanceWeaponHealth(double[] source, double[] destination, AttackOutcome chance,
            double[] normal, double[] critical, int cap, ref int work)
        {
            if (chance.Total == 0) return true;
            int last = chance.Hit == 0 ? -1 : Math.Max(Array.FindLastIndex(normal, value => value > 0),
                Array.FindLastIndex(critical, value => value > 0));
            for (int total = 0; total <= cap; total++)
            {
                double weight = source[total];
                if (weight == 0) continue;
                work += last + 2;
                if (work > HealthWorkLimit) return false;
                destination[total] += weight * chance.Miss;
                for (int damage = 0; damage <= last; damage++)
                    destination[Math.Min(cap, total + damage)] += weight * (chance.Normal * normal[damage] + chance.Critical * critical[damage]);
            }
            return true;
        }

        sealed class HealthStrikeDamage
        {
            internal (int Damage, double Chance)[] Other;
            internal StrikeDamageComponent[] Physical;
            internal StrikeDamageComponent[][] Energy;
        }

        sealed class StrikeDamageComponent
        {
            internal (int Damage, double Chance)[] Outcomes;
            internal bool IgnoreReduction;
        }

        static bool HasPhysicalPool(DefenseProfile defense) => defense?.HasPhysicalPool == true;

        static bool HasMultiplePhysicalShields(DefenseProfile defense) => defense != null &&
            defense.PhysicalSequenceSources.Where(source => source.Remaining > 0 && source.PerHit > 0).Skip(1).Any();

        sealed class OrderedPhysicalShield
        {
            const int BitsPerShield = 16, MaxShieldCount = 4;
            internal ulong InitialPools;
            internal (int PerHit, int PoolIndex)[][] Sources;
            internal (int PerHit, int PoolIndex)[][][] EnergySources;
            internal DamageKind[][] EnergyKinds;

            internal static OrderedPhysicalShield Read(BetaSnapshot[] attacks, ClusteredDr cluster, bool includeSinglePhysicalPool = false)
            {
                if (cluster?.Unavailable != null || !attacks.Any(snapshot => snapshot.Input.HasPhysicalProtection || snapshot.Input.HasEnergyProtection)) return null;
                var inputs = attacks.Select(snapshot => snapshot.Input).ToArray();
                if (!HasKnownWeaponOrder(inputs)) return null;
                var defenses = inputs.Select(input => input.DefenseForDamage).ToArray();
                if (cluster?.UsesShield != true && !NeedsJointPhysicalShield(inputs, defenses)
                    && !((includeSinglePhysicalPool || UsesWeaponReroll(attacks) || inputs.Any(input => input.Manyshot)) &&
                        defenses.Any(HasPhysicalPool))
                    && !defenses.Any(defense => HasPhysicalPool(defense) && defense.HasIncorporealWeaponMitigation)) return null;
                if (!CanProjectOrderedPhysical(attacks, allowPooledEnergyGroups: true)) return null;
                for (int i = 0; i < attacks.Length; i++)
                    if (!HasKnownSources(defenses[i], inputs[i])) return null;

                var energyKinds = defenses.Select((defense, index) => inputs[index].Components.Select(component => component.Kind).Distinct()
                    .Where(kind => HasEnergySources(defense, kind)).ToArray()).ToArray();
                var records = defenses.SelectMany((defense, index) =>
                    defense.PhysicalSequenceSources.Select(source => (source.Order, source.Remaining, source.PerHit, Kind: DamageKind.Physical))
                    .Concat(energyKinds[index].SelectMany(kind => defense.EnergySequenceSources[kind]
                        .Select(source => (source.Order, source.Remaining, source.PerHit, Kind: kind))))).Distinct().ToArray();
                // Registration slots identify a source across the initial capture. A missing slot in
                // one weapon's profile represents bypass. Conflicting data cannot identify a pool.
                if (records.Select(source => source.Order).Distinct().Count() != records.Length) return null;
                if (defenses.Any(defense => defense.PhysicalPool is (int remaining, int perHit) &&
                    !defense.PhysicalSequenceSources.Any(source => source.Remaining == remaining && source.PerHit == perHit))) return null;
                var pools = records.Where(source => source.Remaining > 0 && source.PerHit > 0).OrderBy(source => source.Order).ToArray();
                if (pools.Length == 0 || pools.Length > MaxShieldCount || pools.Any(pool => pool.Remaining > ushort.MaxValue)) return null;

                var poolIndices = pools.Select((pool, index) => (pool.Order, index)).ToDictionary(entry => entry.Order, entry => entry.index);
                var plan = new OrderedPhysicalShield {
                    Sources = defenses.Select(defense => ReadSources(defense.PhysicalSequenceSources)).ToArray(),
                    EnergyKinds = energyKinds,
                    EnergySources = defenses.Select((defense, index) => energyKinds[index]
                        .Select(kind => ReadSources(defense.EnergySequenceSources[kind])).ToArray()).ToArray()
                };
                for (int i = 0; i < pools.Length; i++) plan.InitialPools |= (ulong)pools[i].Remaining << (i * BitsPerShield);
                return plan;

                (int PerHit, int PoolIndex)[] ReadSources(IEnumerable<(int Order, int Remaining, int PerHit)> sources)
                    => sources.Where(source => source.Remaining != 0 && source.PerHit > 0).OrderBy(source => source.Order)
                        .Select(source => (source.PerHit, source.Remaining > 0 ? poolIndices[source.Order] : -1)).ToArray();
            }

            static bool HasKnownSources(DefenseProfile defense, BetaInput input)
            {
                if (defense == null || !defense.OrderedPhysicalSourcesKnown ||
                    defense.HasConsumablePool && !(defense.HasEnergyPool && defense.OrderedEnergySourcesKnown) ||
                    defense.HasEnergyPool && !defense.OrderedEnergySourcesKnown ||
                    defense.PhysicalDecline != 1 ||
                    !defense.Complete && !defense.PoolApproximationAllowed) return false;
                var sources = defense.PhysicalSequenceSources;
                if (sources.Count > 32 || sources.Any(source => source.Order < 0 || source.PerHit < 0 || source.PerHit > 256)
                    || sources.Select(source => source.Order).Distinct().Count() != sources.Count) return false;
                if (defense.EnergySequenceSources.Values.Where(energy => energy.Any(source => source.Remaining > 0)).Any(energy =>
                    energy.Count > 32 || energy.Any(source => source.Order < 0 || source.PerHit < 0 || source.PerHit > ushort.MaxValue)
                    || energy.Select(source => source.Order).Distinct().Count() != energy.Count)) return false;
                if (defense.EnergyPools.Any(pool => !defense.EnergySequenceSources.TryGetValue(pool.Key, out var energy) ||
                    !energy.Any(source => source.Remaining == pool.Value.Remaining && source.PerHit == pool.Value.PerHit))) return false;
                int constant = sources.Where(source => source.Remaining < 0).Select(source => source.PerHit).DefaultIfEmpty().Max();
                bool ignoreImmunities = input.Components.Any(component => component.Kind == DamageKind.Physical && component.IgnoreImmunities);
                return MitigationMath.IsImmune(defense, DamageKind.Physical, ignoreImmunities) ||
                    ClusteredDr.PhysicalReduction(defense, ignoreImmunities) == constant;
            }

            internal (int Limit, int PoolIndex) Select(int group, ulong pools)
                => Select(Sources[group], pools);

            internal (int Limit, int PoolIndex) SelectEnergy(int group, int energyGroup, ulong pools)
                => Select(EnergySources[group][energyGroup], pools);

            static (int Limit, int PoolIndex) Select((int PerHit, int PoolIndex)[] sources, ulong pools)
            {
                int best = 0;
                int poolIndex = -1;
                foreach (var source in sources)
                {
                    int amount = source.PoolIndex < 0 ? source.PerHit
                        : Math.Min((ushort)(pools >> (source.PoolIndex * BitsPerShield)), source.PerHit);
                    if (amount <= best) continue;
                    best = amount;
                    poolIndex = source.PoolIndex;
                }
                return (best, poolIndex);
            }

            // The selected source limits the spend to its remaining points, so the subtraction
            // cannot borrow from a neighboring slot in the immutable distribution key.
            internal static ulong Spend(ulong pools, int poolIndex, int amount)
                => poolIndex < 0 ? pools : pools - ((ulong)amount << (poolIndex * BitsPerShield));
        }

        static bool HasEnergySources(DefenseProfile defense, DamageKind kind)
            => defense.EnergySequenceSources.TryGetValue(kind, out var sources) && sources.Any(source => source.Remaining > 0 && source.PerHit > 0);

        static bool UsesSharedPhysicalReduction(BetaInput input)
            => input.UniformPhysicalSources && input.Components[0].Kind == DamageKind.Physical &&
                !input.Components[0].Precision && input.Components.Count(component => component.Kind == DamageKind.Physical) > 1 &&
                !input.Components.Any(component => component.Kind == DamageKind.Physical ? component.HasDefenseBypass : component.Precision);

        static bool CanSeparateWeaponDamage(BetaInput input, DefenseProfile defense, bool allowPooledEnergyGroups = false)
            => !input.Components.GroupBy(component => component.Kind).Any(group => group.Count() > 1
                && !(group.Key == DamageKind.Physical && UsesSharedPhysicalReduction(input))
                && !(allowPooledEnergyGroups && HasEnergySources(defense, group.Key))
                && !group.Any(component => component.HasDefenseBypass)
                && !defense.Immunities.Contains(group.Key)
                && (group.Key == DamageKind.Physical || group.Any(term => term.Bonus < -term.Rolls)
                    || !defense.HasIncorporealWeaponMitigation && defense.Reduction.TryGetValue(group.Key, out int reduction) && reduction > 0));

        static bool NeedsJointPhysicalShield(BetaInput[] inputs, DefenseProfile[] defenses)
            => defenses.Any(defense => defense?.HasEnergyPool == true && defense.OrderedEnergySourcesKnown) || defenses.Any(HasPhysicalPool) &&
                (inputs.Any(input => UsesSharedPhysicalReduction(input) ||
                    input.Components.Any(component => component.HasDefenseBypass && component.Kind == DamageKind.Physical)) ||
                 defenses.Where(defense => defense != null).SelectMany(defense => defense.PhysicalSequenceSources)
                    .Where(source => source.Remaining > 0 && source.PerHit > 0).Distinct().Skip(1).Any());

        static bool UsesWeaponReroll(BetaSnapshot[] attacks)
            => attacks.Any(snapshot => snapshot.Input.AttackRollModel?.ConsumesEffect == true);

        static bool UsesIndependentWeaponFacts(BetaSnapshot[] attacks)
            => attacks.Any(snapshot => snapshot.Rows.Any(row => row.RerollTransition?.ByRemoved != null));

        static Dictionary<string, D20RollLifecycle.FactSlot> ReadIndependentWeaponSlots(BetaInput[] inputs)
        {
            if (!inputs.Any(input => !input.AutomaticHit && input.AttackRollModel?.ConsumesEffect == true)
                || !HasKnownWeaponOrder(inputs) || inputs.Any(input => input.MirrorImages != inputs[0].MirrorImages)) return null;
            var models = inputs.Where(input => !input.AutomaticHit && input.AttackRollModel != null)
                .Select(input => input.AttackRollModel).ToArray();
            if (models.Any(model => model.Modifiers.Any(modifier => D20RollLifecycle.Consumes(modifier)
                && (!modifier.SimpleAttackConsumption || !modifier.AttackOnlySource)))) return null;
            var slots = D20RollLifecycle.ReadSlots(models);
            return slots?.Count >= 2 || slots?.Values.Any(slot => slot.Charges > 1) == true ? slots : null;
        }

        static bool CanTrackWeaponReroll(BetaSnapshot[] attacks)
        {
            if (UsesIndependentWeaponFacts(attacks))
                return ReadIndependentWeaponSlots(attacks.Select(snapshot => snapshot.Input).ToArray()) != null
                    && attacks.All(snapshot => snapshot.Input.AutomaticHit || snapshot.Input.AttackRollModel == null
                        || snapshot.Rows.All(row => row.RerollTransition?.ByRemoved != null));
            return HasSharedWeaponReroll(attacks.Select(snapshot => snapshot.Input).ToArray())
                && attacks.All(snapshot => snapshot.Input.AttackRollModel?.ConsumesEffect != true
                    || snapshot.Rows.All(row => row.RerollTransition != null));
        }

        static bool HasSharedWeaponReroll(BetaInput[] inputs)
        {
            var consuming = inputs.Where(input => input.AttackRollModel?.ConsumesEffect == true).ToArray();
            if (!HasKnownWeaponOrder(inputs) || consuming.Length == 0
                || consuming.Any(input => !input.AttackRollModel.CanResolveSingleProjectileConsumption)) return false;
            var sources = consuming.Select(input => input.AttackRollModel.ReadSingleConsumableAttackFact().FactKey).Distinct().ToArray();
            return sources.Length == 1 && inputs.All(input => input.AttackRollModel?.ConsumesEffect == true
                || input.AttackRollModel?.Modifiers.Any(modifier => modifier.FactKey == sources[0]) != true);
        }

        static bool CanProjectOrderedPhysical(BetaSnapshot[] attacks, bool allowPooledEnergyGroups = false)
            => (!UsesWeaponReroll(attacks) || CanTrackWeaponReroll(attacks))
                && attacks.Select(snapshot => snapshot.Input.MirrorImages).Distinct().Count() == 1 &&
                attacks.All(snapshot => snapshot.Input.DamageKnown &&
                    snapshot.Rows.All(row => row.RollProbabilityAvailable && row.BeforeImages.HasValue) &&
                    snapshot.Input.DefenseForDamage is DefenseProfile defense &&
                    (snapshot.Input.Components.Count(component => component.Kind == DamageKind.Physical) <= 1 ||
                        UsesSharedPhysicalReduction(snapshot.Input)) &&
                    CanSeparateWeaponDamage(snapshot.Input, defense, allowPooledEnergyGroups));

        sealed class FirstHitDamagePlan
        {
            internal readonly Dictionary<string, ulong> Keys = new Dictionary<string, ulong>();
            internal readonly ulong[] GroupMask;
            internal ulong InitiallySpent;
            internal readonly Dictionary<ulong, (int Shift, int Threshold, int Initial)> Cycles =
                new Dictionary<ulong, (int, int, int)>();

            internal ulong Active(ulong mask, ulong state, bool opening)
            {
                ulong active = opening ? mask : mask & ~state;
                foreach (var cycle in Cycles)
                {
                    if ((mask & cycle.Key) == 0) continue;
                    var value = cycle.Value;
                    int rank = (int)((state >> value.Shift) & 7);
                    if (rank >= value.Threshold) active |= cycle.Key;
                    else active &= ~cycle.Key;
                }
                return active;
            }

            internal ulong Advance(ulong state, ulong mask)
            {
                state |= mask;
                foreach (var cycle in Cycles)
                {
                    if ((mask & cycle.Key) == 0) continue;
                    var value = cycle.Value;
                    int rank = (int)((state >> value.Shift) & 7);
                    rank = rank >= value.Threshold ? 0 : rank + 1;
                    state = (state & ~(7UL << value.Shift)) | ((ulong)rank << value.Shift);
                }
                return state;
            }

            internal FirstHitDamagePlan(int groups) { GroupMask = new ulong[groups]; }
        }

        static FirstHitDamagePlan ReadFirstHitDamagePlan(BetaSnapshot[] attacks)
        {
            if (!attacks.Any(snapshot => snapshot.Input.HasFirstHitRiders)) return null;
            if (!HasKnownWeaponOrder(attacks.Select(snapshot => snapshot.Input).ToArray()) ||
                attacks.Any(snapshot => !snapshot.Input.OpeningAttackKnown)) return null;
            var plan = new FirstHitDamagePlan(attacks.Length);
            if (attacks.Any(snapshot => snapshot.Input.Components.Any(component => component.HitCycleThreshold > 0))
                && (attacks.Length != 1 || attacks.Any(snapshot => snapshot.Input.Manyshot))) return null;
            for (int group = 0; group < attacks.Length; group++)
            {
                var input = attacks[group].Input;
                foreach (var part in input.Components)
                {
                    if (part.FirstHitKey == null) continue;
                    if (!plan.Keys.TryGetValue(part.FirstHitKey, out ulong bit))
                    {
                        if (plan.Keys.Count >= 8) return null;
                        bit = 1UL << plan.Keys.Count;
                        plan.Keys.Add(part.FirstHitKey, bit);
                        if (part.HitCycleThreshold > 0)
                        {
                            int shift = 8 + 3 * plan.Cycles.Count;
                            plan.Cycles.Add(bit, (shift, part.HitCycleThreshold, part.HitCycleRank));
                            plan.InitiallySpent |= (ulong)part.HitCycleRank << shift;
                        }
                        else if (part.FirstHitSpent) plan.InitiallySpent |= bit;
                    }
                    else if (part.HitCycleThreshold != 0 || part.FirstHitSpent != ((plan.InitiallySpent & bit) != 0)) return null;
                    plan.GroupMask[group] |= bit;
                }
            }
            return plan;
        }

        static BetaSnapshot[] ProjectPhysicalDefenseRows(BetaSnapshot[] attacks, ClusteredDr cluster)
        {
            var shield = OrderedPhysicalShield.Read(attacks, cluster);
            bool trackReroll = UsesWeaponReroll(attacks);
            bool needsSharedPhysical = attacks.Any(snapshot => UsesSharedPhysicalReduction(snapshot.Input));
            bool hasFirstHitRiders = attacks.Any(snapshot => snapshot.Input.HasFirstHitRiders);
            bool needsCluster = cluster != null && (cluster.NeedsBypassProjection || trackReroll ||
                attacks.Any(snapshot => snapshot.Input.Manyshot));
            if (shield == null && (!needsSharedPhysical && !needsCluster && !hasFirstHitRiders || cluster?.UsesShield == true ||
                cluster?.Unavailable != null || !CanProjectOrderedPhysical(attacks) ||
                attacks.Any(snapshot => !snapshot.Input.DefenseForDamage.Complete || MitigationMath.HasStatefulProtection(snapshot.Input.DefenseForDamage))))
                return PartialFirstHitRows();
            int work = 0;
            var summaries = attacks.Select(snapshot => new MitigatedResult[snapshot.Rows.Count]).ToArray();
            if (OrderedPhysicalHealthDistribution(attacks, cluster, 0, ref work, shield, summaries) == null) return PartialFirstHitRows();
            for (int group = 0; group < attacks.Length; group++)
            for (int index = 0; index < summaries[group].Length; index++)
                attacks[group].Rows[index].AfterDefense = summaries[group][index];
            return attacks;

            BetaSnapshot[] PartialFirstHitRows()
            {
                if (hasFirstHitRiders)
                    foreach (var snapshot in attacks.Where(candidate => candidate.Input.HasFirstHitRiders))
                    foreach (var row in snapshot.Rows.Where(candidate => candidate.AfterDefense?.Available == true))
                    {
                        row.AfterDefense.Approximate = true;
                        row.AfterDefense.ApproximationAssumptions = "첫 명중 추가 피해의 순서 또는 소모 상태 미확인";
                    }
                return attacks;
            }
        }

        static HealthStrikeDamage ClusteredHealthRoll(DamageTerm[] physical, DamageTerm[][] energy, DamageTerm[] other, int multiplier,
            DefenseProfile defense, int cap, int reduction, int[] energyReduction, ref int work)
        {
            var physicalRolls = new StrikeDamageComponent[physical.Length];
            for (int index = 0; index < physical.Length; index++)
            {
                var term = physical[index];
                var raw = SpellDamageMath.PhysicalAbsorption(term,
                    MitigationMath.DamageMultiplier(defense, DamageKind.Physical, multiplier), cap + reduction,
                    MitigationMath.DamageFactor(defense, term), defense.CriticalDamageRule);
                if (raw == null) return null;
                physicalRolls[index] = new StrikeDamageComponent { Outcomes = Outcomes(raw), IgnoreReduction = term.IgnoreReduction };
            }
            var energyRolls = new StrikeDamageComponent[energy.Length][];
            for (int group = 0; group < energy.Length; group++)
            {
                energyRolls[group] = new StrikeDamageComponent[energy[group].Length];
                for (int index = 0; index < energy[group].Length; index++)
                {
                    var term = energy[group][index];
                    int packetMultiplier = MitigationMath.DamageMultiplier(defense, term.Kind, multiplier);
                    double maxRoll = DamageMath.RawValue(term.Rolls, term.Sides, term.Bonus, term.Multiplies ? packetMultiplier : 1,
                        defense.CriticalDamageRule, maximum: true);
                    int floor = defense.HasIncorporealWeaponMitigation ? 1 : 0;
                    var values = SpellDamageMath.CappedDamageDistribution(term, packetMultiplier,
                        (int)Math.Min(cap + energyReduction[group], Math.Max(floor, maxRoll)), floor, 0,
                        MitigationMath.DamageFactor(defense, term), defense.CriticalDamageRule);
                    if (values == null) return null;
                    energyRolls[group][index] = new StrikeDamageComponent { Outcomes = Outcomes(values), IgnoreReduction = term.IgnoreReduction };
                }
            }
            double[] fixedDamage = WeaponDamageDistribution(other, multiplier, defense, cap, ref work);
            return fixedDamage == null ? null : new HealthStrikeDamage {
                Physical = physicalRolls, Energy = energyRolls, Other = Outcomes(fixedDamage) };

            (int Damage, double Chance)[] Outcomes(double[] distribution) => distribution.Select((chance, damage) => (damage, chance))
                .Where(outcome => outcome.chance > 0).ToArray();
        }

        static double[] OrderedPhysicalHealthDistribution(BetaSnapshot[] attacks, ClusteredDr cluster, int cap, ref int work,
            OrderedPhysicalShield shield = null, MitigatedResult[][] summaries = null)
        {
            bool trackReroll = UsesWeaponReroll(attacks);
            bool independentFacts = UsesIndependentWeaponFacts(attacks);
            var firstHits = ReadFirstHitDamagePlan(attacks);
            if (firstHits == null && attacks.Any(snapshot => snapshot.Input.HasFirstHitRiders)) return null;
            var probabilities = new Dictionary<(int Damage, int Blocked, int Images, ulong Pools, int RemovedAttacks, ulong FirstHits), double>
            {
                [(0, cluster?.InitialBlocked ?? 0, attacks[0].Input.MirrorImages, shield?.InitialPools ?? 0, 0, firstHits?.InitiallySpent ?? 0)] = 1
            };
            var schedule = WeaponStrikeOrder(attacks);

            var rolls = new Dictionary<(int Group, bool Opening, ulong Active),
                (HealthStrikeDamage Normal, HealthStrikeDamage Critical, HealthStrikeDamage ExtraNormal, HealthStrikeDamage ExtraCritical,
                    int Reduction, bool Clusters)>();
            bool includesEnergy = shield?.EnergyKinds.Any(kinds => kinds.Length != 0) == true;
            foreach (var (group, index) in schedule)
            {
                var snapshot = attacks[group];
                var input = snapshot.Input;
                var row = snapshot.Rows[index];
                bool opening = input.UsesOpeningAttackDamage(row.Index);
                bool isFirstAttack = input.IsOpeningAttack(row.Index);
                ulong groupFirstHits = firstHits?.GroupMask[group] ?? 0;

                bool ReadRolls(ulong active, ref int operations, out
                    (HealthStrikeDamage Normal, HealthStrikeDamage Critical, HealthStrikeDamage ExtraNormal, HealthStrikeDamage ExtraCritical,
                        int Reduction, bool Clusters) result)
                {
                    var key = (group, opening, active);
                    if (rolls.TryGetValue(key, out result)) return true;
                    var defense = input.DefenseForDamage;
                    var (terms, criticalTerms) = input.DamageTerms(opening, active == 0 ? null :
                        source => (firstHits.Keys[source] & active) != 0);
                    bool clusters = cluster?.Applies(input, defense) == true;
                    bool sharedPhysical = UsesSharedPhysicalReduction(input);
                    var firstPhysical = terms.FirstOrDefault(term => term.Kind == DamageKind.Physical);
                    int dr = clusters || sharedPhysical
                        ? ClusteredDr.PhysicalReduction(defense, firstPhysical?.IgnoreImmunities == true) : 0;
                    bool applyPhysical = shield != null || sharedPhysical || dr > 0;
                    var energyKinds = shield?.EnergyKinds[group] ?? Array.Empty<DamageKind>();
                    int damageBound = cap;
                    if (summaries != null)
                    {
                        if (defense.PhysicalDecline < 0 || defense.PhysicalDecline > 1 || double.IsNaN(defense.PhysicalDecline)) return false;
                        long Upper(DamageTerm[] branch) => branch.Sum(term => Math.Max(1L, (long)term.Rolls * term.Sides +
                            (input.Manyshot ? Math.Max(0, term.Bonus) : term.Bonus)) * (term.Multiplies ? input.Multiplier : 1));
                        long upper = ReferenceEquals(terms, criticalTerms) ? Upper(terms) : Math.Max(Upper(terms), Upper(criticalTerms));
                        if (upper > 2048) return false;
                        damageBound = (int)upper;
                    }
                    int maximumReduction = shield != null ? shield.Select(group, shield.InitialPools).Limit : dr;
                    var maximumEnergyReduction = energyKinds.Select((_, energyGroup) => shield.SelectEnergy(group, energyGroup, shield.InitialPools).Limit).ToArray();
                    var normal = ReadRoll(terms, 1, ref operations);
                    bool reuseNormal = (ReferenceEquals(terms, criticalTerms) && (input.Multiplier == 1 || defense.BlocksCriticalDamage))
                        || summaries == null && !snapshot.Rows.Any(r => r.BeforeImages?.Critical > 0);
                    var critical = reuseNormal ? normal : ReadRoll(criticalTerms, input.Multiplier, ref operations);
                    var extraNormal = input.Manyshot && terms.Any(term => term.Precision)
                        ? ReadRoll(AdditionalArrowTerms(terms), 1, ref operations) : normal;
                    var extraCritical = input.Manyshot && !reuseNormal
                        ? ReadRoll(AdditionalArrowTerms(criticalTerms, input.Multiplier, defense), 1, ref operations) : extraNormal;
                    if (normal == null || critical == null || extraNormal == null || extraCritical == null) return false;
                    result = (normal, critical, extraNormal, extraCritical, dr, clusters);
                    rolls.Add(key, result);
                    return true;

                    HealthStrikeDamage ReadRoll(DamageTerm[] branch, int multiplier, ref int operations)
                    {
                        var physical = applyPhysical ? branch.Where(term => term.Kind == DamageKind.Physical &&
                            !MitigationMath.IsImmune(defense, term)).ToArray() : Array.Empty<DamageTerm>();
                        var energy = energyKinds.Select(kind => branch.Where(term => term.Kind == kind &&
                            !MitigationMath.IsImmune(defense, term)).ToArray()).ToArray();
                        var other = branch.Where(term => !(applyPhysical && term.Kind == DamageKind.Physical) &&
                            !energyKinds.Contains(term.Kind)).ToArray();
                        return ClusteredHealthRoll(physical, energy, other, multiplier, defense, damageBound,
                            maximumReduction, maximumEnergyReduction, ref operations);
                    }
                }

                var unconditioned = row.BeforeImages.Value;
                bool extraArrow = input.Manyshot && row.Index == 0;
                var next = new Dictionary<(int Damage, int Blocked, int Images, ulong Pools, int RemovedAttacks, ulong FirstHits), double>();
                var normalSummary = new DamageSummary { Min = int.MaxValue };
                var criticalSummary = new DamageSummary { Min = int.MaxValue };
                double targetWeight = 0, normalWeight = 0, criticalWeight = 0;
                // Most rows have no first-hit rider. Resolve the common packet
                // once and only look up alternative packets when state differs.
                ulong baseActive = firstHits?.Active(groupFirstHits, probabilities.Keys.FirstOrDefault().FirstHits, isFirstAttack) ?? 0;
                if (!ReadRolls(baseActive, ref work, out var baseDamage)) return null;
                foreach (var entry in probabilities)
                {
                    var path = entry.Key;
                    double weight = entry.Value;
                    if (summaries == null && path.Damage == cap)
                    {
                        Add((cap, 0, 0, 0, 0, 0), weight);
                        continue;
                    }
                    ulong active = firstHits?.Active(groupFirstHits, path.FirstHits, isFirstAttack) ?? 0;
                    var damage = baseDamage;
                    if (active != baseActive && !ReadRolls(active, ref work, out damage)) return null;
                    var (normalRoll, criticalRoll, extraNormalRoll, extraCriticalRoll, reduction, clustersHere) = damage;
                    if (trackReroll)
                    {
                        var transition = row.RerollTransition;
                        if (transition?.ByRemoved != null)
                        {
                            foreach (var outcome in transition.ByRemoved[path.RemovedAttacks])
                                if (++work > HealthWorkLimit || !ApplyRoll(outcome.Value, outcome.Key, ref work)) return null;
                        }
                        else if (independentFacts)
                        {
                            if (!ApplyRoll(unconditioned, path.RemovedAttacks, ref work)) return null;
                        }
                        else
                        {
                            var branch = ProjectileRerollSequence.ForState(transition, unconditioned, active: path.RemovedAttacks == 0);
                            if (!ApplyRoll(branch.Retained, 0, ref work) || !ApplyRoll(branch.Spent, 1, ref work)) return null;
                        }
                        continue;
                    }
                    int images = input.AutomaticHit ? 0 : path.Images;
                    var body = unconditioned.AgainstImages(images, out double imageRemoved);
                    double bodyWeight = AttackOutcome.BodyShare(images) * weight;
                    Add(path, weight * body.Miss);
                    if (imageRemoved > 0) Add((path.Damage, path.Blocked, path.Images - 1, path.Pools, 0, path.FirstHits), weight * imageRemoved);
                    targetWeight += bodyWeight;
                    if (!Landed(normalRoll, extraArrow ? extraNormalRoll : null, body.Normal * weight, bodyWeight, path, reduction, clustersHere, ref normalSummary, ref work) ||
                        !Landed(criticalRoll, extraArrow ? extraCriticalRoll : null, body.Critical * weight, bodyWeight, path, reduction, clustersHere, ref criticalSummary, ref work)) return null;

                    bool ApplyRoll(AttackOutcome outcome, int removedAttacks, ref int operations)
                    {
                        if (outcome.Total == 0) return true;
                        var afterRoll = path;
                        afterRoll.RemovedAttacks = removedAttacks;
                        var againstImages = outcome.AgainstImages(input.AutomaticHit ? 0 : path.Images, out double consumedImage);
                        Add(afterRoll, weight * againstImages.Miss);
                        if (consumedImage > 0)
                            Add((path.Damage, path.Blocked, path.Images - 1, path.Pools, removedAttacks, path.FirstHits), weight * consumedImage);
                        double normal = weight * againstImages.Normal;
                        double critical = weight * againstImages.Critical;
                        normalWeight += normal;
                        criticalWeight += critical;
                        return Landed(normalRoll, extraArrow ? extraNormalRoll : null, normal, normal, afterRoll, reduction, clustersHere, ref normalSummary, ref operations)
                            && Landed(criticalRoll, extraArrow ? extraCriticalRoll : null, critical, critical, afterRoll, reduction, clustersHere, ref criticalSummary, ref operations);
                    }
                }
                probabilities = next;
                if (summaries != null)
                {
                    if (!trackReroll && targetWeight <= 0) return null;
                    double expected = normalSummary.Mean + criticalSummary.Mean;
                    if (trackReroll)
                    {
                        normalSummary = ConditionalDamage(normalSummary, normalWeight);
                        criticalSummary = ConditionalDamage(criticalSummary, criticalWeight);
                    }
                    else
                    {
                        normalSummary.Mean /= targetWeight;
                        criticalSummary.Mean /= targetWeight;
                        expected = DamageMath.Expected(row.Hit, row.Crit, normalSummary.Mean, criticalSummary.Mean);
                    }
                    summaries[group][index] = new MitigatedResult { Available = true, Normal = normalSummary, Critical = criticalSummary,
                        Expected = expected,
                        Reason = firstHits != null ? "readonly-first-hit-damage-sequence"
                            : trackReroll ? "readonly-ordered-reroll-defense-sequence"
                            : includesEnergy ? "readonly-ordered-mixed-shield-sequence"
                            : shield == null && cluster == null ? "readonly-shared-physical-reduction"
                            : shield == null ? "readonly-clustered-physical-DR" : cluster == null
                            ? "readonly-ordered-physical-shield-sequence" : "readonly-clustered-shield-sequence" };
                }

                static DamageSummary ConditionalDamage(DamageSummary summary, double weight)
                {
                    if (weight <= 0) return default;
                    summary.Mean /= weight;
                    return summary;
                }

                void Add((int Damage, int Blocked, int Images, ulong Pools, int RemovedAttacks, ulong FirstHits) path, double chance)
                {
                    if (chance <= 0) return;
                    if (summaries == null && path.Damage == cap) path = (cap, 0, 0, 0, 0, 0);
                    next[path] = next.TryGetValue(path, out double previous) ? previous + chance : chance;
                }
                bool Landed(HealthStrikeDamage roll, HealthStrikeDamage extra, double chance, double body,
                    (int Damage, int Blocked, int Images, ulong Pools, int RemovedAttacks, ulong FirstHits) path,
                    int reduction, bool clustersHere, ref DamageSummary summary, ref int operations)
                {
                    if (chance <= 0 && (trackReroll || summaries == null)) return true;
                    var accumulated = summary;
                    int used = operations;
                    if (!Packet(roll, path.Pools, path.Blocked, 0, 1, extra)) return false;
                    summary = accumulated;
                    operations = used;
                    return true;

                    bool Packet(HealthStrikeDamage packet, ulong initialPools, int initialBlocked, int previousDamage,
                        double previousChance, HealthStrikeDamage nextPacket)
                    {
                        var selected = shield?.Select(group, initialPools) ?? (Limit: reduction, PoolIndex: -1);
                        return NextPhysical(0, 0, previousDamage, previousChance);

                        bool NextPhysical(int index, int absorbed, int damage, double dice)
                        {
                            if (index == packet.Physical.Length)
                                return NextEnergyGroup(0, OrderedPhysicalShield.Spend(initialPools, selected.PoolIndex, absorbed),
                                    damage, dice, initialBlocked + (clustersHere ? absorbed : 0));
                            var component = packet.Physical[index];
                            foreach (var outcome in component.Outcomes)
                            {
                                if (packet.Physical.Length > 1 && ++used > HealthWorkLimit) return false;
                                int blocked = MitigationMath.ClusteredAbsorption(outcome.Damage, selected.Limit - absorbed,
                                    clustersHere ? initialBlocked : 0);
                                int taken = outcome.Damage - (component.IgnoreReduction ? 0 : blocked);
                                if (!NextPhysical(index + 1, absorbed + blocked, damage + taken, dice * outcome.Chance)) return false;
                            }
                            return true;
                        }

                        bool NextEnergyGroup(int energyGroup, ulong pools, int damage, double dice, int blockedPhysical)
                        {
                            if (energyGroup < packet.Energy.Length)
                            {
                                // A separate damage event picks its defense sources from the remaining pools.
                                var source = shield.SelectEnergy(group, energyGroup, initialPools);
                                return NextEnergyTerm(energyGroup, 0, source, 0, pools, damage, dice, blockedPhysical);
                            }
                            foreach (var other in packet.Other)
                            {
                                if (++used > HealthWorkLimit) return false;
                                int landed = damage + other.Damage;
                                double rollChance = dice * other.Chance;
                                if (nextPacket != null)
                                {
                                    if (!Packet(nextPacket, pools, blockedPhysical, landed, rollChance, null)) return false;
                                    continue;
                                }
                                if (summaries != null)
                                {
                                    accumulated.Min = Math.Min(accumulated.Min, landed);
                                    accumulated.Max = Math.Max(accumulated.Max, landed);
                                    accumulated.Mean += body * rollChance * landed;
                                }
                                Add((summaries != null ? 0 : Math.Min(cap, path.Damage + landed), blockedPhysical, path.Images,
                                    pools, path.RemovedAttacks, firstHits?.Advance(path.FirstHits, groupFirstHits) ?? path.FirstHits), chance * rollChance);
                            }
                            return true;
                        }

                        bool NextEnergyTerm(int groupIndex, int index, (int Limit, int PoolIndex) source, int absorbed,
                            ulong pools, int damage, double dice, int blockedPhysical)
                        {
                            if (index == packet.Energy[groupIndex].Length)
                                return NextEnergyGroup(groupIndex + 1, OrderedPhysicalShield.Spend(pools, source.PoolIndex, absorbed), damage, dice, blockedPhysical);
                            var term = packet.Energy[groupIndex][index];
                            foreach (var outcome in term.Outcomes)
                            {
                                if (++used > HealthWorkLimit) return false;
                                int blocked = Math.Min(outcome.Damage, source.Limit - absorbed);
                                int taken = outcome.Damage - (term.IgnoreReduction ? 0 : blocked);
                                if (!NextEnergyTerm(groupIndex, index + 1, source, absorbed + blocked, pools,
                                    damage + taken, dice * outcome.Chance, blockedPhysical)) return false;
                            }
                            return true;
                        }
                    }
                }
            }
            var distribution = new double[cap + 1];
            foreach (var path in probabilities) distribution[path.Key.Damage] += path.Value;
            return distribution;
        }
    }
}
