using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text;

namespace CombatPreview
{
    internal sealed class SpellProtection
    {
        internal int Order, Remaining, PerHit;
    }
    internal static class ProtectedSpellSequenceMath
    {
        sealed class Outcome { internal int[] Damage; internal double Chance; internal bool Critical, Resisted, AppliesVulnerability; }
        // Immutable numerical input keys, including source order and pool balances.
        // A failed budget result is cached too, so hovering cannot retry the same
        // expensive distribution on every refresh. No game objects are retained.
        static readonly Dictionary<string, SpellSequenceResult> cache = new Dictionary<string, SpellSequenceResult>();
        static readonly Queue<string> cacheOrder = new Queue<string>();
        internal static bool ProtectionIsImpactOrderIndependent(SpellRollPart[] parts)
        {
            var pools = new HashSet<int>();
            foreach (var part in parts)
            {
                int? finitePool = null;
                int activeSources = 0;
                foreach (var source in part.Protections ?? Array.Empty<SpellProtection>())
                {
                    if (source == null || source.PerHit <= 0 || source.Remaining == 0) continue;
                    activeSources++;
                    if (source.Remaining > 0) finitePool = source.Order;
                }
                // A sole pool absorbs min(remaining, raw, per-hit cap).
                // Over deliveries its total is min(initial, sum of capped rolls).
                // Other candidates or sharing the pool between packets within
                // one delivery may change the native damage-event limits.
                if (finitePool.HasValue && (activeSources != 1 || !pools.Add(finitePool.Value))) return false;
            }
            return pools.Count == 0 || parts.All(part => !part.HasPrimaryDamageGate);
        }

        internal static SpellSequenceResult Compute(SpellRollPart[] parts, int count, double hit, double penetration,
            double failure, long hp, int temporaryHp, int images, double nearMiss, double critical = 0,
            ProjectileRerollSequence rerolls = null, double[] vulnerabilityAfterFailedSave = null, D20RollLifecycle.RepeatedCheck repeatedSave = null,
            D20RollLifecycle.RepeatedCheck repeatedResistance = null, bool launchBeforeResistance = false)
        {
            var key = new StringBuilder();
            void Add(object value) { key.Append(Convert.ToString(value, CultureInfo.InvariantCulture)); key.Append('|'); }
            Add(count); Add(hit.ToString("R", CultureInfo.InvariantCulture)); Add(penetration.ToString("R", CultureInfo.InvariantCulture));
            Add(failure.ToString("R", CultureInfo.InvariantCulture)); Add(hp); Add(temporaryHp); Add(images);
            Add(nearMiss.ToString("R", CultureInfo.InvariantCulture)); Add(parts.Length); Add(critical.ToString("R", CultureInfo.InvariantCulture));
            Add(rerolls != null); Add(launchBeforeResistance);
            Add(vulnerabilityAfterFailedSave != null);
            if (vulnerabilityAfterFailedSave != null)
                foreach (double factor in vulnerabilityAfterFailedSave) Add(factor.ToString("R", CultureInfo.InvariantCulture));
            AddCheck(repeatedSave);
            AddCheck(repeatedResistance);
            void AddCheck(D20RollLifecycle.RepeatedCheck check)
            {
                Add(check?.ByRemoved.Count ?? 0);
                if (check == null) return;
                Add(check.RemovedByAttack); Add(check.SharedFacts.Length);
                foreach (var source in check.SharedFacts) { Add(source.Mask); Add(source.Spent); }
                foreach (var state in check.ByRemoved.OrderBy(entry => entry.Key))
                {
                    Add(state.Key); Add(state.Value.Length);
                    foreach (var outcome in state.Value)
                    {
                        Add(outcome.Removed); Add(outcome.Failed); Add(outcome.P.ToString("R", CultureInfo.InvariantCulture));
                    }
                }
            }
            void AddAttack(AttackOutcome row)
            {
                Add(row.Miss.ToString("R", CultureInfo.InvariantCulture));
                Add(row.NearMiss.ToString("R", CultureInfo.InvariantCulture));
                Add(row.Normal.ToString("R", CultureInfo.InvariantCulture));
                Add(row.Critical.ToString("R", CultureInfo.InvariantCulture));
            }
            Add(rerolls?.InitialRemoved?.Count ?? 0);
            if (rerolls?.InitialRemoved != null)
                foreach (var initial in rerolls.InitialRemoved.OrderBy(entry => entry.Key))
                {
                    Add(initial.Key); Add(initial.Value.ToString("R", CultureInfo.InvariantCulture));
                }
            Add(rerolls?.ByRemoved?.Count ?? 0);
            if (rerolls?.ByRemoved != null)
                foreach (var state in rerolls.ByRemoved.OrderBy(entry => entry.Key))
                {
                    Add(state.Key); Add(state.Value.Count);
                    foreach (var transition in state.Value.OrderBy(entry => entry.Key))
                    {
                        Add(transition.Key); AddAttack(transition.Value);
                    }
                }
            else if (rerolls != null)
            {
                AddAttack(rerolls.Retained); AddAttack(rerolls.Consumed); AddAttack(rerolls.Absent);
            }
            foreach (var part in parts)
            {
                Add(part.FirstOnly); Add(part.Multiplier); Add(part.CriticalDamageRule); Add(part.Dice); Add(part.Sides); Add(part.Bonus); Add(part.Reduction); Add(part.SharedRoll);
                Add(part.BonusPercent); Add(part.OutgoingDamageFactor.ToString("R", CultureInfo.InvariantCulture)); Add(part.Triggered); Add(part.RequiresPositivePrimary); Add(part.BeforeSpellResistance);
                Add(part.PrimaryComparison); Add(part.PrimaryThreshold);
                Add(part.Maximize); Add(part.Empower); Add(part.Half); Add(part.Immune);
                Add(part.Vulnerability.ToString("R", CultureInfo.InvariantCulture));
                Add(part.DamageFactor(false).ToString("R", CultureInfo.InvariantCulture)); Add(part.DamageFactor(true).ToString("R", CultureInfo.InvariantCulture));
                Add(part.Protections?.Length ?? 0);
                foreach (var source in part.Protections ?? new SpellProtection[0])
                { if (source == null) return null; Add(source.Order); Add(source.Remaining); Add(source.PerHit); }
            }
            string stamp = key.ToString();
            if (cache.TryGetValue(stamp, out var previous)) return Copy(previous);
            var result = ComputeUncached(parts, count, hit, penetration, failure, hp, temporaryHp, images, nearMiss, critical,
                rerolls, vulnerabilityAfterFailedSave, repeatedSave, repeatedResistance, launchBeforeResistance);
            if (cacheOrder.Count >= 32) cache.Remove(cacheOrder.Dequeue());
            cacheOrder.Enqueue(stamp); cache[stamp] = Copy(result);
            return result;
        }
        static SpellSequenceResult Copy(SpellSequenceResult value) => value == null ? null : new SpellSequenceResult {
            HpLoss = value.HpLoss, TemporaryHpLoss = value.TemporaryHpLoss, KillChance = value.KillChance,
            ExpectedDamage = value.ExpectedDamage, MeanTrackedHit = value.MeanTrackedHit, MeanTrackedCritical = value.MeanTrackedCritical,
            MeanTrackedPenetration = value.MeanTrackedPenetration, DeliveryChances = value.DeliveryChances,
            Operations = value.Operations };
        static SpellSequenceResult ComputeUncached(SpellRollPart[] parts, int count, double hit, double penetration,
            double failure, long hp, int temporaryHp, int images, double nearMiss, double critical,
            ProjectileRerollSequence rerolls, double[] vulnerabilityAfterFailedSave, D20RollLifecycle.RepeatedCheck repeatedSave,
            D20RollLifecycle.RepeatedCheck repeatedResistance, bool launchBeforeResistance)
        {
            const int budget = 75000;
            int operations = 0;
            var allSources = parts.SelectMany(part => part.Protections ?? new SpellProtection[0]).ToArray();
            if (allSources.Any(source => source.Order < 0 || source.Remaining < -1 || source.PerHit < 0)) return null;
            var pooled = allSources.Where(source => source.Remaining >= 0).GroupBy(source => source.Order).OrderBy(group => group.Key).ToArray();
            if (pooled.Length > 32 || pooled.Any(group => group.Select(source => source.Remaining).Distinct().Count() != 1)) return null;
            var slots = pooled.Select((group, index) => (group.Key, index)).ToDictionary(pair => pair.Key, pair => pair.index);
            var initial = pooled.Select(group => (int)Math.Min(group.First().Remaining,
                (long)count * parts.Sum(part => (part.Protections ?? new SpellProtection[0]).Where(source => source.Order == group.Key)
                    .Select(source => (long)source.PerHit).DefaultIfEmpty(0).Max()))).ToArray();
            var poolStates = new List<int[]>();
            var poolKeys = new Dictionary<string, int>();
            int Intern(int[] remaining)
            {
                string key = string.Join(",", remaining);
                if (poolKeys.TryGetValue(key, out int id)) return id;
                poolKeys[key] = id = poolStates.Count; poolStates.Add(remaining); return id;
            }
            var outcomes = new List<Outcome>[2, 2];
            bool distinct = count > 1 && parts.Any(p => p.FirstOnly != 0);
            bool mixed = parts.Any(part => part.BeforeSpellResistance);
            foreach (bool later in distinct ? new[] { false, true } : new[] { false })
            foreach (bool vulnerable in vulnerabilityAfterFailedSave != null && (failure > 0 || repeatedSave != null) && count > 1
                ? new[] { false, true } : new[] { false })
            foreach (bool resisted in mixed && (penetration < 1 || repeatedResistance != null) ? new[] { false, true } : new[] { false })
            foreach (bool crit in new[] { false, true })
            foreach (bool saved in new[] { false, true })
            {
                if (resisted && saved) continue;
                if (vulnerable && !saved && !resisted) continue; // The buff is present, so the save is skipped.
                if (repeatedSave != null && saved && !vulnerable) continue;
                double saveWeight = resisted || vulnerable || repeatedSave != null ? 1 : saved ? 1 - failure : failure;
                double resistanceWeight = !mixed || repeatedResistance != null ? 1 : resisted ? 1 - penetration : penetration;
                double probability = saveWeight * resistanceWeight * (rerolls != null ? 1 : crit ? critical : 1 - critical);
                if (probability == 0) continue;
                bool appliesVulnerability = vulnerabilityAfterFailedSave != null && !vulnerable && !resisted && !saved;
                var raw = new List<Outcome> { new Outcome { Damage = new int[parts.Length], Chance = probability, Critical = crit,
                    Resisted = resisted, AppliesVulnerability = appliesVulnerability } };
                var components = later ? parts.Select(p => p.Following()).ToArray() : parts;
                if (crit) components = components.Select(p => p.Critical()).ToArray();
                foreach (var group in components.Select((part, index) => (part, index)).GroupBy(pair => pair.part.SharedRoll))
                {
                    if (resisted && group.All(pair => !pair.part.BeforeSpellResistance)) continue;
                    var first = group.First().part;
                    if (group.Any(pair => !pair.part.SharesRollWith(first)) || !first.ReadRolls(out var rolls)) return null;
                    var next = new Dictionary<string, Outcome>();
                    foreach (var input in raw)
                        for (int roll = 0; roll < rolls.Count; roll++)
                        {
                            if (++operations > budget) return null;
                            if (rolls.Weight(roll) <= 0) continue;
                            var values = (int[])input.Damage.Clone();
                            long sum = rolls.Amount(roll);
                            foreach (var pair in group)
                            {
                                var part = pair.part;
                                double factor = resisted && !part.BeforeSpellResistance ? 0 : part.DamageFactor(saved);
                                double damage = part.Immune || factor == 0 ? 0 : SpellDamageMath.HpDamage(sum + part.Bonus,
                                    (part.Empower ? 1.5 : 1) * (part.Half ? .5 : 1) * factor,
                                    vulnerable ? vulnerabilityAfterFailedSave[pair.index] : part.Vulnerability, part.BonusPercent);
                                damage = part.AfterOutgoingDamage(damage);
                                if (damage > int.MaxValue) return null;
                                values[pair.index] = (int)damage;
                            }
                            string key = string.Join(",", values);
                            if (!next.TryGetValue(key, out var entry)) next[key] = entry = new Outcome { Damage = values, Critical = crit,
                                Resisted = resisted, AppliesVulnerability = appliesVulnerability };
                            entry.Chance += input.Chance * rolls.Weight(roll);
                        }
                    raw = next.Values.ToList();
                }
                var list = outcomes[later ? 1 : 0, vulnerable ? 1 : 0];
                if (list == null) outcomes[later ? 1 : 0, vulnerable ? 1 : 0] = list = new List<Outcome>();
                list.AddRange(raw);
            }
            var transitions = new Dictionary<(int Pool, Outcome Roll), (int Pool, long Damage)>();
            int initialPool = Intern(initial);
            var states = new Dictionary<(int Pool, int Images, long Total, int RemovedAttacks, bool Vulnerable, int RemovedSaves, int RemovedResistance, ulong PendingAttacks), double>();
            if (rerolls?.InitialRemoved != null)
            {
                foreach (var start in rerolls.InitialRemoved)
                    states.Add((initialPool, images, 0, start.Key, false, 0, 0, 0), start.Value);
            }
            else states.Add((initialPool, images, 0, 0, false, 0, 0, 0), 1);
            if (launchBeforeResistance)
            {
                // The first delivery coroutine pass rolls every attack before
                // yielding an impact. Carry that joint result into the impact loop.
                for (int launch = 0; launch < count; launch++)
                {
                    var launched = new Dictionary<(int Pool, int Images, long Total, int RemovedAttacks, bool Vulnerable,
                        int RemovedSaves, int RemovedResistance, ulong PendingAttacks), double>();
                    foreach (var state in states)
                    {
                        if (++operations > D20RollLifecycle.WorkLimit) return null;
                        void Launch(AttackOutcome outcome, int removedAttacks)
                        {
                            var key = state.Key;
                            key.RemovedAttacks = removedAttacks;
                            // Reserving an image removes it from the mechanical
                            // list immediately, before the next attack is rolled.
                            var body = outcome.AgainstImages(key.Images, out double reserved);
                            Add(launched, key, state.Value * body.Miss);
                            if (reserved > 0)
                            {
                                key.Images--;
                                Add(launched, key, state.Value * reserved);
                                key.Images++;
                            }
                            ulong bit = 1UL << (2 * launch);
                            var normal = key;
                            normal.PendingAttacks |= bit;
                            Add(launched, normal, state.Value * body.Normal);
                            key.PendingAttacks |= bit << 1;
                            Add(launched, key, state.Value * body.Critical);
                        }
                        if (rerolls.ByRemoved != null)
                            foreach (var branch in rerolls.ByRemoved[state.Key.RemovedAttacks])
                            {
                                if (++operations > D20RollLifecycle.WorkLimit) return null;
                                Launch(branch.Value, branch.Key);
                            }
                        else
                        {
                            var branch = ProjectileRerollSequence.ForState(rerolls, default, state.Key.RemovedAttacks == 0);
                            Launch(branch.Retained, 0);
                            Launch(branch.Spent, 1);
                        }
                    }
                    states = launched;
                }
            }
            var result = new SpellSequenceResult();
            double resistanceChecks = 0, passedResistanceChecks = 0;
            var deliveryChances = repeatedResistance != null || rerolls != null ? new SpellDeliveryChances[count] : null;
            var independentAttack = AttackOutcome.FromRoll(hit, nearMiss: nearMiss);
            for (int application = 0; application < count; application++)
            {
                var deliveryChancesForShot = new SpellDeliveryChances();
                var next = new Dictionary<(int Pool, int Images, long Total, int RemovedAttacks, bool Vulnerable, int RemovedSaves, int RemovedResistance, ulong PendingAttacks), double>();
                foreach (var state in states)
                {
                    int shift = 2 * application;
                    ulong pendingAttacks = launchBeforeResistance ? state.Key.PendingAttacks & ~(3UL << shift) : 0;
                    double resistance = mixed || repeatedResistance != null ? 1 : penetration;
                    bool Deliver(double normal, double criticalHit, int removedAttacks)
                    {
                        if (normal == 0 && criticalHit == 0) return true;
                        if (repeatedResistance == null)
                            return ApplyDamage(normal, criticalHit, removedAttacks, 0, null);

                        double landed = state.Value * (rerolls != null ? normal + criticalHit : normal);
                        double criticalLanded = state.Value * (rerolls != null ? criticalHit : normal * critical);
                        resistanceChecks += landed;
                        deliveryChancesForShot.Hit += landed;
                        deliveryChancesForShot.Critical += criticalLanded;
                        int removed = repeatedResistance.MergeAttackState(state.Key.RemovedResistance, removedAttacks);
                        foreach (var sr in repeatedResistance.ByRemoved[removed])
                        {
                            if (++operations > budget) return false;
                            if (!sr.Failed)
                            {
                                passedResistanceChecks += landed * sr.P;
                                deliveryChancesForShot.Passed += landed * sr.P;
                                deliveryChancesForShot.PassedCritical += criticalLanded * sr.P;
                            }
                            if (sr.Failed && !mixed)
                                Add(next, (state.Key.Pool, state.Key.Images, state.Key.Total, removedAttacks,
                                    state.Key.Vulnerable, state.Key.RemovedSaves, sr.Removed, pendingAttacks), landed * sr.P);
                            else if (!ApplyDamage(normal * sr.P, criticalHit * sr.P, removedAttacks, sr.Removed, sr.Failed))
                                return false;
                        }
                        return true;
                    }

                    bool ApplyDamage(double normal, double criticalHit, int removedAttacks, int removedResistance, bool? resisted)
                    {
                        var rolls = outcomes[distinct && application > 0 ? 1 : 0, state.Key.Vulnerable ? 1 : 0];
                        foreach (var outcome in rolls)
                        {
                            if (++operations > budget) return false;
                            if (resisted.HasValue && outcome.Resisted != resisted.Value) continue;
                            double delivery = outcome.Critical ? criticalHit : normal;
                            if (delivery == 0) continue;
                            if (!transitions.TryGetValue((state.Key.Pool, outcome), out var transition))
                            {
                                var remaining = (int[])poolStates[state.Key.Pool].Clone();
                                long damage = 0;
                                int primaryDamage = 0;
                                for (int partIndex = 0; partIndex < parts.Length; partIndex++)
                                {
                                    var part = parts[partIndex];
                                    if (!part.AcceptsPrimaryDamage(primaryDamage)) continue;
                                    int raw = outcome.Damage[partIndex], absorbed = 0, selected = -1, best = 0;
                                    var sources = part.Protections;
                                    if (sources == null || sources.Length == 0) absorbed = Math.Min(raw, parts[partIndex].Reduction);
                                    else foreach (var source in sources.OrderBy(source => source.Order))
                                    {
                                        if (++operations > budget) return false;
                                        int available = source.Remaining < 0 ? source.PerHit : Math.Min(source.PerHit, remaining[slots[source.Order]]);
                                        // GetBestAndStackableDR compares full Reduction,
                                        // before ApplyChunkReduction caps it to the roll.
                                        if (available <= best) continue;
                                        best = available; absorbed = Math.Min(raw, available);
                                        selected = source.Remaining < 0 ? -1 : slots[source.Order];
                                    }
                                    if (selected >= 0) remaining[selected] -= absorbed;
                                    int dealt = raw - absorbed;
                                    damage += dealt;
                                    if (!part.Triggered) primaryDamage = dealt;
                                }
                                transition = (Intern(remaining), damage);
                                transitions[(state.Key.Pool, outcome)] = transition;
                            }
                            double chance = state.Value * delivery * outcome.Chance;
                            result.ExpectedDamage += chance * transition.Damage;
                            long total = Math.Min(hp + temporaryHp, state.Key.Total + transition.Damage);
                            if (repeatedSave != null && outcome.AppliesVulnerability)
                            {
                                foreach (var save in repeatedSave.ByRemoved[state.Key.RemovedSaves])
                                {
                                    if (++operations > budget) return false;
                                    Add(next, (transition.Pool, state.Key.Images, total, removedAttacks, save.Failed,
                                        save.Failed ? 0 : save.Removed, removedResistance, pendingAttacks), chance * save.P);
                                }
                            }
                            else Add(next, (transition.Pool, state.Key.Images, total, removedAttacks,
                                state.Key.Vulnerable || outcome.AppliesVulnerability, state.Key.RemovedSaves, removedResistance, pendingAttacks), chance);
                        }
                        return true;
                    }

                    bool Advance(AttackOutcome shot, int removedAttacks)
                    {
                        var body = shot.AgainstImages(launchBeforeResistance ? 0 : state.Key.Images, out double consumed);
                        result.MeanTrackedHit += state.Value * body.Hit;
                        result.MeanTrackedCritical += state.Value * body.Critical;
                        if (repeatedResistance == null)
                        {
                            double landed = state.Value * body.Hit;
                            double criticalLanded = state.Value * body.Critical;
                            deliveryChancesForShot.Hit += landed;
                            deliveryChancesForShot.Critical += criticalLanded;
                            deliveryChancesForShot.Passed += landed * penetration;
                            deliveryChancesForShot.PassedCritical += criticalLanded * penetration;
                        }
                        Add(next, (state.Key.Pool, state.Key.Images, state.Key.Total, removedAttacks, state.Key.Vulnerable, state.Key.RemovedSaves, state.Key.RemovedResistance, pendingAttacks),
                            state.Value * (body.Miss + body.Hit * (1 - resistance)));
                        if (consumed > 0)
                            Add(next, (state.Key.Pool, state.Key.Images - 1, state.Key.Total, removedAttacks, state.Key.Vulnerable, state.Key.RemovedSaves, state.Key.RemovedResistance, pendingAttacks),
                                state.Value * consumed);
                        return Deliver(body.Normal * resistance, body.Critical * resistance, removedAttacks);
                    }

                    if (launchBeforeResistance)
                    {
                        ulong attack = (state.Key.PendingAttacks >> shift) & 3UL;
                        var shot = AttackOutcome.FromRoll(attack == 0 ? 0 : 1, attack == 2 ? 1 : 0);
                        if (!Advance(shot, state.Key.RemovedAttacks)) return null;
                        continue;
                    }

                    if (rerolls?.ByRemoved != null)
                    {
                        foreach (var outcome in rerolls.ByRemoved[state.Key.RemovedAttacks])
                        {
                            if (++operations > budget || outcome.Value.Total > 0 && !Advance(outcome.Value, outcome.Key))
                                return null;
                        }
                        continue;
                    }

                    if (rerolls != null)
                    {
                        var branch = ProjectileRerollSequence.ForState(rerolls, independentAttack, state.Key.RemovedAttacks == 0);
                        if (branch.Retained.Total > 0 && !Advance(branch.Retained, 0) ||
                            branch.Spent.Total > 0 && !Advance(branch.Spent, 1)) return null;
                        continue;
                    }

                    var landing = independentAttack.AgainstImages(state.Key.Images, out double consume);
                    if (repeatedResistance != null)
                    {
                        result.MeanTrackedHit += state.Value * landing.Hit;
                        result.MeanTrackedCritical += state.Value * landing.Hit * critical;
                    }
                    double delivered = landing.Hit * resistance;
                    Add(next, state.Key, state.Value * (landing.Miss + landing.Hit * (1 - resistance)));
                    if (consume > 0) Add(next, (state.Key.Pool, state.Key.Images - 1, state.Key.Total, 0, state.Key.Vulnerable, state.Key.RemovedSaves, state.Key.RemovedResistance, pendingAttacks), state.Value * consume);
                    if (!Deliver(delivered, delivered, 0)) return null;
                }
                if (deliveryChances != null) deliveryChances[application] = deliveryChancesForShot;
                states = next;
            }
            foreach (var state in states)
            {
                result.HpLoss += state.Value * Math.Max(0, state.Key.Total - temporaryHp);
                result.TemporaryHpLoss += state.Value * Math.Min(state.Key.Total, temporaryHp);
                if (state.Key.Total >= hp + temporaryHp) result.KillChance += state.Value;
            }
            result.MeanTrackedHit = DamageMath.NormalizeProbability(result.MeanTrackedHit / count);
            result.MeanTrackedCritical = DamageMath.NormalizeProbability(result.MeanTrackedCritical / count);
            if (resistanceChecks > 0)
                result.MeanTrackedPenetration = DamageMath.NormalizeProbability(passedResistanceChecks / resistanceChecks);
            if (deliveryChances != null) result.DeliveryChances = Array.AsReadOnly(deliveryChances);
            result.Operations = operations;
            return result;
        }
        static void Add(Dictionary<(int Pool, int Images, long Total, int RemovedAttacks, bool Vulnerable, int RemovedSaves, int RemovedResistance, ulong PendingAttacks), double> states,
            (int Pool, int Images, long Total, int RemovedAttacks, bool Vulnerable, int RemovedSaves, int RemovedResistance, ulong PendingAttacks) key, double chance)
        { if (chance <= 0) return; states.TryGetValue(key, out double previous); states[key] = previous + chance; }
    }
}
