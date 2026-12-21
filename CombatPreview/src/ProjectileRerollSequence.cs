using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    internal struct AttackOutcome
    {
        internal double Miss, NearMiss, Normal, Critical;
        internal double Hit => Normal + Critical;
        internal double Total => Miss + Hit;
        internal static AttackOutcome FromRoll(double hit, double critical = 0, double nearMiss = 0)
            => new AttackOutcome { Miss = 1 - hit, Normal = hit - critical, Critical = critical, NearMiss = nearMiss };

        internal static double BodyShare(int images) => images > 0 ? 1.0 / (images + 1) : 1;

        internal AttackOutcome AgainstImages(int images, out double consumed)
        {
            if (images <= 0)
            {
                consumed = 0;
                return this;
            }
            double targetShare = BodyShare(images);
            double divertedMiss = Math.Min(NearMiss, Miss);
            consumed = divertedMiss + Hit * (1 - targetShare);
            return new AttackOutcome { Miss = Miss - divertedMiss,
                Normal = Normal * targetShare, Critical = Critical * targetShare };
        }

        internal void AddMiss(double chance, bool near)
        {
            Miss += chance;
            if (near) NearMiss += chance;
        }

        internal void AddHit(double chance, double critical)
        {
            Normal += chance - critical;
            Critical += critical;
        }
    }

    // Three probability rows: effect survives this attack, is consumed by it,
    // or was already absent. Each row integrates concealment and confirmation.
    internal sealed class ProjectileRerollSequence
    {
        internal AttackOutcome Retained, Consumed, Absent;
        internal Dictionary<int, Dictionary<int, AttackOutcome>> ByRemoved;
        internal Dictionary<int, double> ArmorHitByRemoved;
        internal Dictionary<string, D20RollLifecycle.FactSlot> FactSlots;
        internal IReadOnlyDictionary<int, double> InitialRemoved;
        internal int AttackInfluenceMask;

        internal static (AttackOutcome Retained, AttackOutcome Spent) ForState(
            ProjectileRerollSequence transition, AttackOutcome independent, bool active)
        {
            if (!active) return (default, transition?.Absent ?? independent);
            return transition == null ? (independent, default) : (transition.Retained, transition.Consumed);
        }
        internal (double Hit, double Critical, double NearMiss) Marginal(ref double active)
        {
            double spent = 1 - active;
            var result = (Hit: active * (Retained.Hit + Consumed.Hit) + spent * Absent.Hit,
                Critical: active * (Retained.Critical + Consumed.Critical) + spent * Absent.Critical,
                NearMiss: active * (Retained.NearMiss + Consumed.NearMiss) + spent * Absent.NearMiss);
            active = DamageMath.NormalizeProbability(active * Retained.Total);
            return result;
        }

        internal static bool CanResolveSimultaneousLaunches(int count) => count > 1 && count <= 32;

        internal bool HasCriticalBranches => ByRemoved == null
            ? Retained.Critical > 0 || Consumed.Critical > 0 || Absent.Critical > 0
            : ByRemoved.Values.Any(row => row.Values.Any(outcome => outcome.Critical > 0));

        int AttackResistanceMask(D20RollLifecycle.RepeatedCheck resistance)
            => ByRemoved == null ? resistance.RemovedByAttack : resistance.SharedAttackMask & AttackInfluenceMask;

        bool AttackEffectsSettledAtBodyHit(D20RollLifecycle.RepeatedCheck resistance)
        {
            int shared = AttackResistanceMask(resistance);
            if (ByRemoved == null) return resistance.SharedAttackMask == 0 && Retained.Hit <= 0;
            if (shared == 0) return resistance.SharedAttackMask != 0;
            int spent = resistance.AllAttackSourcesSpent & shared;
            return ByRemoved.Values.All(row => row.All(branch => branch.Value.Hit <= 0 || (branch.Key & shared) == spent));
        }

        internal bool HasUniformResistanceAtImpact(D20RollLifecycle.RepeatedCheck resistance)
            => resistance.HasUniformPassChance(AttackEffectsSettledAtBodyHit(resistance)
                ? resistance.AllAttackSourcesSpent & AttackResistanceMask(resistance) : 0)
                || ResistancePreservesBodyHitStates(resistance);

        internal bool CanIgnoreLaunchImpactInterleaving(D20RollLifecycle.RepeatedCheck resistance)
            => resistance?.DependsOnAttack == true
                && (AttackEffectsSettledAtBodyHit(resistance)
                    || resistance.DoesNotConsumeAttackEffects() && resistance.HasUniformPassChance()
                    || ResistancePreservesBodyHitStates(resistance));

        bool ResistancePreservesBodyHitStates(D20RollLifecycle.RepeatedCheck resistance)
        {
            if (ByRemoved == null || resistance.SharedAttackMask == 0) return false;
            // An impact may run as soon as one body hit is pending, or after
            // further launches. Follow both hit and miss transitions after
            // each such hit. Until then no resistance roll can change state.
            var afterHit = new HashSet<int>(ByRemoved.Values.SelectMany(row => row)
                .Where(branch => branch.Value.Hit > 0).Select(branch => branch.Key));
            var pending = new Queue<int>(afterHit);
            while (pending.Count != 0)
            {
                if (!ByRemoved.TryGetValue(pending.Dequeue(), out var row)) return false;
                foreach (var branch in row)
                    if (branch.Value.Total > 0 && afterHit.Add(branch.Key)) pending.Enqueue(branch.Key);
            }
            var inputs = new HashSet<int>(afterHit.Select(mask => mask & resistance.SharedAttackMask));
            if (inputs.Count == 0) return true;
            foreach (int input in inputs)
                if (!resistance.ByRemoved.TryGetValue(input, out var row)
                    || row.Any(outcome => outcome.P > 0 && outcome.Removed != input)) return false;
            return resistance.HasUniformPassChance(inputs.Contains);
        }

        internal double MeanHit(int count, int images = 0) => MeanAttack(count, images).Hit;
        internal double MeanCritical(int count) => MeanAttack(count, 0).Critical;

        internal (double Hit, double Critical) MeanAttack(int count, int images)
        {
            if (ByRemoved != null) return MeanIndependentAttacks(count, images);
            double active = 1, hit = 0, critical = 0;
            var mirrors = images > 0 ? new MirrorImageSequence(images) : null;
            for (int shot = 0; shot < count; shot++)
            {
                if (mirrors != null)
                {
                    var landed = mirrors.Apply(this);
                    hit += landed.Hit;
                    critical += landed.Crit;
                }
                else
                {
                    var landed = Marginal(ref active);
                    hit += landed.Hit;
                    critical += landed.Critical;
                }
            }
            return (DamageMath.NormalizeProbability(hit / count), DamageMath.NormalizeProbability(critical / count));
        }

        (double Hit, double Critical) MeanIndependentAttacks(int count, int images)
        {
            var state = new AttackSequenceMarginal(images, InitialRemoved);
            double hit = 0, critical = 0;
            for (int shot = 0; shot < count; shot++)
            {
                var result = state.Advance(this, default);
                hit += result.Hit;
                critical += result.Critical;
            }
            return (DamageMath.NormalizeProbability(hit / count), DamageMath.NormalizeProbability(critical / count));
        }

        internal static ProjectileRerollSequence ReadIndependent(D20RollModel rolls, int bonus, int armor, int edge, bool always,
            int confirmationBonus, int confirmationArmor, bool automatic, int fortification, double visible,
            Dictionary<string, D20RollLifecycle.FactSlot> sharedSlots = null, IEnumerable<int> entering = null,
            IReadOnlyDictionary<int, double> initialRemoved = null)
        {
            var slots = sharedSlots ?? D20RollLifecycle.ReadSlots(new[] { rolls });
            if (slots == null) return null;
            var attack = new AttackRollProjection(bonus, armor, always);
            var rows = new Dictionary<int, Dictionary<int, AttackOutcome>>();
            var armorHits = new Dictionary<int, double>();
            var pending = new Queue<int>(initialRemoved?.Keys ?? entering?.Distinct() ?? new[] { 0 });
            foreach (int removed in pending) rows.Add(removed, null);
            var rolled = new Dictionary<int, (D20.Outcome Roll, int Removed)[]>();
            (D20.Outcome Roll, int Removed)[] Outcomes(int removed)
            {
                if (!rolled.TryGetValue(removed, out var outcomes))
                    rolled[removed] = outcomes = D20RollLifecycle.RollOutcomes(rolls, removed, slots, die => !attack.Hits(die)).ToArray();
                return outcomes;
            }

            int work = 0;
            double fortificationPass = WeaponEffectMath.FortificationPass(fortification);
            while (pending.Count != 0)
            {
                int removed = pending.Dequeue();
                var row = new Dictionary<int, AttackOutcome>();
                rows[removed] = row;
                double armorHit = 0;
                var hidden = new AttackOutcome { Miss = 1 - visible };
                row.Add(removed, hidden);
                foreach (var trial in Outcomes(removed))
                {
                    if (++work > D20RollLifecycle.WorkLimit) return null;
                    bool hits = attack.Hits(trial.Roll.Die, trial.Roll.Bonus);
                    if (hits) armorHit += trial.Roll.P;
                    double chance = trial.Roll.P * visible;
                    if (chance <= 0) continue;
                    int next = trial.Removed;
                    row.TryGetValue(next, out var result);
                    if (!hits)
                    {
                        result.AddMiss(chance, attack.WithinMirrorMissRange(trial.Roll.Die, trial.Roll.Bonus));
                        row[next] = result;
                    }
                    else if (trial.Roll.Die < edge || automatic)
                    {
                        result.AddHit(chance, trial.Roll.Die >= edge ? chance * fortificationPass : 0);
                        row[next] = result;
                    }
                    else foreach (var confirmation in Outcomes(next))
                    {
                        if (++work > D20RollLifecycle.WorkLimit) return null;
                        row.TryGetValue(confirmation.Removed, out var confirmed);
                        double joint = chance * confirmation.Roll.P;
                        bool critical = WeaponEffectMath.ConfirmationHits(confirmation.Roll.Die, bonus,
                            (long)confirmation.Roll.Bonus + confirmationBonus, confirmationArmor);
                        confirmed.AddHit(joint, critical ? joint * fortificationPass : 0);
                        row[confirmation.Removed] = confirmed;
                    }
                }
                armorHits.Add(removed, armorHit);
                if (entering != null) continue;
                foreach (int next in row.Keys)
                    if (!rows.ContainsKey(next))
                    {
                        rows.Add(next, null);
                        pending.Enqueue(next);
                    }
            }
            int attackInfluence = 0;
            foreach (var modifier in rolls.Modifiers)
                if (modifier.FactKey != null && slots.TryGetValue(modifier.FactKey, out var slot))
                    attackInfluence |= slot.Mask;
            return new ProjectileRerollSequence { ByRemoved = rows, ArmorHitByRemoved = armorHits, FactSlots = slots,
                InitialRemoved = initialRemoved, AttackInfluenceMask = attackInfluence };
        }

        internal static ProjectileRerollSequence Read(D20RollModel rolls, int bonus, int armor, int edge, bool always,
            int confirmationBonus, int confirmationArmor, bool automatic, int fortification, double visible)
        {
            var attack = new AttackRollProjection(bonus, armor, always);
            var source = rolls.ReadSingleConsumableAttackFact();
            var remaining = rolls.AttackModifiersAfterConsumption(source?.FactKey);
            return Read(attack.Outcomes(rolls, trackLifecycle: true), attack.OutcomesWithoutConsumption(remaining),
                bonus, armor, edge, always, confirmationBonus, confirmationArmor, automatic, fortification, visible);
        }

        internal static ProjectileRerollSequence Read(IReadOnlyList<D20.Outcome> live, IReadOnlyList<D20.Outcome> depleted,
            int bonus, int armor, int edge, bool always, int confirmationBonus, int confirmationArmor, bool automatic,
            int fortification, double visible)
        {
            var attack = new AttackRollProjection(bonus, armor, always);
            var result = new ProjectileRerollSequence();
            result.Retained.Miss = result.Absent.Miss = 1 - visible;
            double confirmed = 0, spentConfirmed = 0, confirmSpent = 0, depletedConfirmation = 0;
            double fortificationPass = WeaponEffectMath.FortificationPass(fortification);
            bool Confirms(D20.Outcome o) => WeaponEffectMath.ConfirmationHits(
                o.Die, bonus, (long)o.Bonus + confirmationBonus, confirmationArmor);
            foreach (var o in live)
            {
                bool spent = !automatic && o.ConsumedMask != 0;
                if (spent) confirmSpent += o.P;
                if (automatic || Confirms(o))
                {
                    if (spent) spentConfirmed += o.P;
                    else confirmed += o.P;
                }
            }
            foreach (var o in depleted)
                if (automatic || Confirms(o)) depletedConfirmation += o.P;
            depletedConfirmation *= fortificationPass;

            foreach (var o in live)
            {
                double chance = o.P * visible;
                bool spent = o.ConsumedMask != 0;
                if (!attack.Hits(o.Die, o.Bonus))
                {
                    bool near = attack.WithinMirrorMissRange(o.Die, o.Bonus);
                    if (spent) result.Consumed.AddMiss(chance, near);
                    else result.Retained.AddMiss(chance, near);
                }
                else if (o.Die < edge)
                {
                    if (spent) result.Consumed.Normal += chance;
                    else result.Retained.Normal += chance;
                }
                else if (spent)
                    result.Consumed.AddHit(chance, chance * depletedConfirmation);
                else
                {
                    result.Retained.AddHit(chance * (1 - confirmSpent), chance * confirmed * fortificationPass);
                    result.Consumed.AddHit(chance * confirmSpent, chance * spentConfirmed * fortificationPass);
                }
            }
            foreach (var o in depleted)
            {
                double chance = o.P * visible;
                if (attack.Hits(o.Die, o.Bonus))
                    result.Absent.AddHit(chance, o.Die >= edge ? chance * depletedConfirmation : 0);
                else result.Absent.AddMiss(chance, attack.WithinMirrorMissRange(o.Die, o.Bonus));
            }
            return result;
        }
    }

    // Probability mass entering a scheduled attack, including charges that
    // survive a miss and mirror reservations that change later body hits.
    internal sealed class AttackSequenceMarginal
    {
        Dictionary<(int Removed, int Images), double> states;
        internal AttackSequenceMarginal(int images, IReadOnlyDictionary<int, double> initialRemoved = null)
        {
            states = initialRemoved?.ToDictionary(entry => (entry.Key, images), entry => entry.Value)
                ?? new Dictionary<(int Removed, int Images), double> { [(0, images)] = 1 };
        }

        internal IEnumerable<int> RemovedStates => states.Keys.Select(state => state.Removed);
        internal double RemainingMass => DamageMath.NormalizeProbability(states.Values.Sum());

        internal (double ArmorHit, double BeforeHit, double BeforeCritical, double BeforeNearMiss,
            double Hit, double Critical, double ImagesUsed) Advance(
                ProjectileRerollSequence transition, AttackOutcome independent, bool includeHits = true, bool ignoreImages = false)
        {
            var next = new Dictionary<(int Removed, int Images), double>();
            double armorHit = 0, beforeHit = 0, beforeCritical = 0, beforeNearMiss = 0;
            double hit = 0, critical = 0, used = 0;
            foreach (var state in states)
            {
                int removed = state.Key.Removed, images = state.Key.Images;
                double weight = state.Value;
                if (transition?.ByRemoved == null)
                    Apply(removed, independent);
                else
                {
                    armorHit += weight * transition.ArmorHitByRemoved[removed];
                    foreach (var branch in transition.ByRemoved[removed]) Apply(branch.Key, branch.Value);
                }

                void Apply(int nextRemoved, AttackOutcome outcome)
                {
                    beforeHit += weight * outcome.Hit;
                    beforeCritical += weight * outcome.Critical;
                    beforeNearMiss += weight * outcome.NearMiss;
                    var body = outcome.AgainstImages(ignoreImages ? 0 : images, out double reserved);
                    hit += weight * body.Hit;
                    critical += weight * body.Critical;
                    used += weight * reserved;
                    Add((nextRemoved, images), weight * (includeHits ? body.Total : body.Miss));
                    Add((nextRemoved, images - 1), weight * reserved);
                }
            }
            states = next;
            return (armorHit, beforeHit, beforeCritical, beforeNearMiss, hit, critical, used);

            void Add((int Removed, int Images) key, double weight)
            {
                if (weight <= 0) return;
                next.TryGetValue(key, out double previous);
                next[key] = previous + weight;
            }
        }
    }
}
