using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    internal static class D20RollLifecycle
    {
        internal enum CheckKind { Threshold, Skill, Save }

        internal struct State { internal int Removed; internal bool Failed; internal double P; }

        internal readonly struct FactSlot
        {
            internal readonly int Shift, Width, Charges;
            internal int Mask => ((1 << Width) - 1) << Shift;
            internal int Spent => Charges << Shift;
            internal FactSlot(int shift, int charges)
            {
                Shift = shift;
                Charges = charges;
                Width = 1;
                while (((1 << Width) - 1) < charges) Width++;
            }
        }

        internal sealed class RepeatedCheck
        {
            internal readonly Dictionary<int, State[]> ByRemoved;
            internal readonly int RemovedByAttack, SharedAttackMask, AllAttackSourcesSpent;
            internal readonly FactSlot[] SharedFacts;
            internal bool DependsOnAttack => RemovedByAttack != 0 || SharedAttackMask != 0;
            internal RepeatedCheck(Dictionary<int, State[]> byRemoved, int removedByAttack, FactSlot[] sharedFacts)
            {
                ByRemoved = byRemoved;
                RemovedByAttack = removedByAttack;
                SharedFacts = sharedFacts ?? Array.Empty<FactSlot>();
                SharedAttackMask = SharedFacts.Aggregate(0, (mask, slot) => mask | slot.Mask);
                AllAttackSourcesSpent = SharedFacts.Aggregate(removedByAttack, (mask, slot) => mask | slot.Spent);
            }

            internal int AttackSourceMask => SharedAttackMask | RemovedByAttack;

            internal bool DoesNotConsumeAttackEffects()
            {
                int mask = AttackSourceMask;
                return ByRemoved.All(entry => entry.Value.All(state => (state.Removed & mask) == (entry.Key & mask)));
            }

            internal bool HasUniformPassChance(int requiredRemoved = 0)
                => HasUniformPassChance(mask => (mask & requiredRemoved) == requiredRemoved);

            internal bool HasUniformPassChance(Func<int, bool> includes)
            {
                // Conditional on any history, a common pass chance makes the
                // next check independent of which compatible projectile arrives.
                double? chance = null;
                foreach (var entry in ByRemoved)
                {
                    if (!includes(entry.Key)) continue;
                    double pass = entry.Value.Where(state => !state.Failed).Sum(state => state.P);
                    if (chance.HasValue && Math.Abs(chance.Value - pass) > 1e-12) return false;
                    chance = pass;
                }
                return chance.HasValue;
            }

            internal int MergeAttackState(int resistanceState, int attackState)
            {
                if (SharedAttackMask == 0)
                    return resistanceState | (attackState == 0 ? 0 : RemovedByAttack);
                foreach (var slot in SharedFacts)
                    resistanceState = (resistanceState & ~slot.Mask)
                        | Math.Max(resistanceState & slot.Mask, attackState & slot.Mask);
                return resistanceState;
            }
        }

        internal const int WorkLimit = 50000;

        internal static bool Consumes(D20Modifier modifier) => modifier.ConsumeWhenApplied || modifier.ConsumeOn20;

        // Attack and ordinary SR are caster rolls. The post-hit save is a
        // recipient roll. A pure roll fact cannot be shared across those owners.
        internal static bool IsolatedInProjectile(D20Modifier modifier, D20CheckScope ownCheck, bool separateRollOwners)
        {
            var checks = modifier.RollOnlySourceChecks;
            const D20CheckScope scheduledChecks = D20CheckScope.Attack | D20CheckScope.Save | D20CheckScope.Resistance;
            if (!separateRollOwners || (checks & ownCheck) == 0 || (checks & ~scheduledChecks) != 0) return false;
            var otherCasterCheck = ownCheck == D20CheckScope.Attack ? D20CheckScope.Resistance
                : ownCheck == D20CheckScope.Resistance ? D20CheckScope.Attack : D20CheckScope.None;
            return (checks & otherCasterCheck) == 0;
        }

        internal static Dictionary<string, FactSlot> ReadSlots(D20RollModel[] models, Dictionary<string, FactSlot> entering = null,
            string successFact = null)
        {
            if (models.Any(model => model == null || !model.Complete
                || model.ConsumesEffect && (model.AfterRoll.Count > 0 || model.ReplaceOneWithMax
                    || !model.Modifiers.Any(Consumes)))) return null;
            var slots = entering == null ? new Dictionary<string, FactSlot>() : new Dictionary<string, FactSlot>(entering);
            foreach (var fact in models.SelectMany(model => model.Modifiers).Where(Consumes).GroupBy(modifier => modifier.FactKey))
            {
                int charges = fact.First().Charges;
                if (string.IsNullOrEmpty(fact.Key) || fact.Any(modifier => modifier.Charges != charges)
                    || !TryAppendSlot(slots, fact.Key, charges)) return null;
            }
            foreach (var model in models)
                if (model.SaveSuccessFact != null && !TryAppendSlot(slots, model.SaveSuccessFact, 1)) return null;
            return successFact == null || TryAppendSlot(slots, successFact, 1) ? slots : null;
        }

        static bool TryAppendSlot(Dictionary<string, FactSlot> slots, string key, int charges)
        {
            const int stateBits = 12;
            if (slots.TryGetValue(key, out var existing)) return existing.Charges == charges;
            if (charges < 1 || charges >= 1 << stateBits) return false;
            int shift = slots.Count == 0 ? 0 : slots.Values.Max(slot => slot.Shift + slot.Width);
            var next = new FactSlot(shift, charges);
            if (shift + next.Width > stateBits) return false;
            slots.Add(key, next);
            return true;
        }

        internal static RepeatedCheck ReadRepeated(Func<int, State[]> roll, bool stopOnFailure, int removedByAttack = 0,
            FactSlot[] sharedFacts = null, IEnumerable<int> entering = null)
        {
            var seeds = entering ?? new[] { 0, removedByAttack };
            var states = seeds.Distinct().ToDictionary(mask => mask, _ => (State[])null);
            var pending = new Queue<int>(states.Keys);
            while (pending.Count > 0)
            {
                int removed = pending.Dequeue();
                var outcomes = roll(removed);
                if (outcomes == null) return null;
                states[removed] = outcomes;
                foreach (var state in outcomes)
                    if ((!stopOnFailure || !state.Failed) && !states.ContainsKey(state.Removed))
                    {
                        states[state.Removed] = null;
                        pending.Enqueue(state.Removed);
                    }
            }
            return new RepeatedCheck(states, removedByAttack, sharedFacts);
        }

        internal static IEnumerable<(D20.Outcome Roll, int Removed)> RollOutcomes(D20RollModel model, int removedNow,
            Dictionary<string, FactSlot> slots, Func<int, bool> feedbackFailed)
        {
            var modifiers = model.Modifiers.Where(modifier => modifier.FactKey == null
                || !slots.TryGetValue(modifier.FactKey, out var slot) || (removedNow & slot.Mask) < slot.Spent).ToList();
            var outcomes = D20.Outcomes(modifiers, feedbackFailed,
                model.AfterRoll, model.ReplaceOneWithMax, true);
            foreach (var outcome in outcomes)
            {
                int next = removedNow;
                for (int i = 0; i < modifiers.Count; i++) if ((outcome.ConsumedMask & (1 << i)) != 0)
                {
                    var slot = slots[modifiers[i].FactKey];
                    if ((next & slot.Mask) == (removedNow & slot.Mask)) next += 1 << slot.Shift;
                }
                yield return (outcome, next);
            }
        }

        internal static Dictionary<int, double> SurvivingChecks(D20RollModel model, int bonus, int?[] checks,
            Dictionary<string, FactSlot> slots, Dictionary<int, double> surviving, ref int work, CheckKind kind = CheckKind.Threshold, bool ignoreFailure = false,
            string successFact = null, int successBonus = 0)
        {
            foreach (int? dc in checks)
            {
                var next = new Dictionary<int, double>();
                bool FailedInitialRoll(int die)
                    => !dc.HasValue || (kind == CheckKind.Save ? D20SaveSequence.InitialFailure(die, dc.Value)
                        : kind != CheckKind.Skill || (long)die + bonus < dc.Value);
                bool Passes(D20.Outcome outcome, int bonusApplied)
                    => !dc.HasValue || (long)outcome.Die + bonus + outcome.Bonus + bonusApplied >= dc.Value;
                foreach (var entry in surviving)
                foreach (var outcome in RollOutcomes(model, entry.Key, slots, FailedInitialRoll))
                {
                    if (++work > WorkLimit) return null;
                    if (outcome.Roll.P <= 0) continue;
                    int removed = outcome.Removed;
                    bool passed;
                    if (kind == CheckKind.Save && dc.HasValue)
                    {
                        var save = ResolveSave(outcome.Roll, removed, slots, bonus, dc.Value, successFact, successBonus);
                        removed = save.Removed;
                        passed = !save.Failed;
                    }
                    else
                    {
                        bool rescued = successFact != null && dc.HasValue
                            && UseSuccessBonus(slots[successFact], ref removed, (long)outcome.Roll.Die + bonus + outcome.Roll.Bonus,
                                dc.Value, successBonus);
                        passed = Passes(outcome.Roll, rescued ? successBonus : 0);
                    }
                    if (!ignoreFailure && !passed) continue;
                    next.TryGetValue(removed, out double previous);
                    next[removed] = previous + entry.Value * outcome.Roll.P;
                }
                surviving = next;
            }
            return surviving;
        }

        internal static State ResolveSave(D20.Outcome roll, int removed, Dictionary<string, FactSlot> slots,
            int bonus, int dc, string successFact, int successBonus)
        {
            // The native removal predicate tests the numerical total even on
            // a natural twenty. A natural one never uses the success source.
            bool usesBonus = successFact != null && roll.Die != 1 && UseSuccessBonus(slots[successFact],
                ref removed, (long)roll.Die + roll.Bonus + bonus, dc, successBonus);
            long extra = (long)roll.Bonus + (usesBonus ? successBonus : 0);
            return new State { Removed = removed, Failed = !D20SaveSequence.Passes(roll.Die, extra, bonus, dc), P = roll.P };
        }

        static bool UseSuccessBonus(FactSlot slot, ref int removed, long total, int dc, int amount)
        {
            if ((removed & slot.Mask) != 0 || total >= dc || total + amount < dc) return false;
            removed |= slot.Spent;
            return true;
        }

        internal static State[] Roll(D20RollModel model, int removedNow, Dictionary<string, FactSlot> slots,
            Func<int, bool> feedbackFailed, Func<D20.Outcome, bool> fails)
            => RollOutcomes(model, removedNow, slots, feedbackFailed)
                .Select(outcome => new State { Removed = outcome.Removed, P = outcome.Roll.P, Failed = fails(outcome.Roll) })
                .ToArray();

        internal static RepeatedCheck ReadResistance(D20RollModel model, int penetration, int threshold, bool separateRollOwners = false,
            string sharedAttackFact = null, ProjectileRerollSequence attackSequence = null)
        {
            bool Shared(string key) => key != null && (key == sharedAttackFact || attackSequence?.FactSlots?.ContainsKey(key) == true);
            bool shares = model?.Modifiers.Any(modifier => Shared(modifier.FactKey)) == true;
            if ((!shares && model?.ConsumesEffect != true) || model.Modifiers.Any(modifier => Consumes(modifier)
                && !Shared(modifier.FactKey) && !modifier.ResistanceOnlySource
                && !IsolatedInProjectile(modifier, D20CheckScope.Resistance, separateRollOwners)))
                return null;
            return ReadResistanceChecks(model, shares ? sharedAttackFact : null, shares ? attackSequence : null, _ => true,
                outcome => (long)outcome.Die + penetration + outcome.Bonus < threshold);
        }

        internal static RepeatedCheck ReadSkillResistance(D20RollModel model, int bonus, int dc, int successBonus,
            string sharedAttackFact, ProjectileRerollSequence attackSequence = null, string successFact = null)
        {
            bool Shared(string key) => key != null && (key == sharedAttackFact || attackSequence?.FactSlots?.ContainsKey(key) == true);
            if (model == null || successFact == null && !model.Modifiers.Any(modifier => Shared(modifier.FactKey))
                || model.Modifiers.Any(modifier => Consumes(modifier) && !Shared(modifier.FactKey))) return null;
            return ReadResistanceChecks(model, sharedAttackFact, attackSequence, die => (long)die + bonus < dc,
                outcome => (long)outcome.Die + bonus + outcome.Bonus + (successFact == null ? Math.Max(0, successBonus) : 0) < dc,
                successFact, outcome => (long)outcome.Die + bonus + outcome.Bonus, dc, successBonus);
        }

        static RepeatedCheck ReadResistanceChecks(D20RollModel model, string sharedAttackFact,
            ProjectileRerollSequence attackSequence, Func<int, bool> feedbackFailed, Func<D20.Outcome, bool> fails,
            string successFact = null, Func<D20.Outcome, long> baseTotal = null, int dc = 0, int successBonus = 0)
        {
            var resistanceSlots = ReadSlots(new[] { model }, successFact: successFact);
            if (resistanceSlots == null) return null;
            var slots = resistanceSlots;
            FactSlot[] sharedFacts = null;
            int sharedAttackMask = 0;
            if (attackSequence?.FactSlots != null)
            {
                slots = new Dictionary<string, FactSlot>(attackSequence.FactSlots);
                foreach (var entry in resistanceSlots)
                    if (!TryAppendSlot(slots, entry.Key, entry.Value.Charges)) return null;
                sharedFacts = model.Modifiers.Select(modifier => modifier.FactKey).Concat(new[] { successFact })
                    .Where(key => key != null && attackSequence.FactSlots.ContainsKey(key))
                    .Distinct().Select(key => attackSequence.FactSlots[key]).ToArray();
                sharedAttackMask = sharedFacts.Aggregate(0, (mask, slot) => mask | slot.Mask);
            }

            int removedByAttack = 0;
            if (sharedAttackFact != null)
            {
                if (!TryAppendSlot(slots, sharedAttackFact, 1)) return null;
                removedByAttack = slots[sharedAttackFact].Spent;
            }
            int operations = 0;
            return ReadRepeated(removed =>
            {
                var outcomes = new List<State>();
                foreach (var outcome in RollOutcomes(model, removed, slots, feedbackFailed))
                {
                    if (++operations > WorkLimit) return null;
                    int next = outcome.Removed;
                    bool rescued = successFact != null && UseSuccessBonus(slots[successFact], ref next,
                        baseTotal(outcome.Roll), dc, successBonus);
                    outcomes.Add(new State { Removed = next, Failed = !rescued && fails(outcome.Roll), P = outcome.Roll.P });
                }
                return outcomes.ToArray();
            }, stopOnFailure: false, removedByAttack: removedByAttack, sharedFacts: sharedFacts,
                entering: sharedAttackMask == 0 ? null : attackSequence.ByRemoved.Keys.Select(mask => mask & sharedAttackMask));
        }
    }
}
