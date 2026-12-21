using System.Collections.Generic;
using System.Linq;
using State = CombatPreview.D20RollLifecycle.State;

namespace CombatPreview
{
    internal static class D20SaveSequence
    {
        // Native saving throws roll before resolving their stat, but the
        // preliminary test still respects the natural 1 and natural 20 rules.
        internal static bool InitialFailure(int die, int dc) => die != 20 && (die <= 1 || die < dc);
        internal static bool Passes(int die, long extra, int bonus, int dc)
            => die == 20 || die > 1 && (long)die + bonus + extra >= dc;

        internal sealed class Result
        { internal double FirstFailure, BothFailure; internal double? SecondFailureIfReached => FirstFailure > 0 ? (double?)(BothFailure / FirstFailure) : null; }

        internal sealed class History
        {
            internal readonly Dictionary<string, D20RollLifecycle.FactSlot> Slots;
            internal readonly Dictionary<int, double> Weights;
            internal History(Dictionary<string, D20RollLifecycle.FactSlot> slots, Dictionary<int, double> weights)
            { Slots = slots; Weights = weights; }
        }

        internal sealed class Branches
        {
            internal double Failure;
            internal History Passed, Failed;
        }

        internal static Branches Split(D20RollModel model, int bonus, int dc, bool persistent, History incoming, ref int work)
        {
            var slots = D20RollLifecycle.ReadSlots(new[] { model }, incoming?.Slots);
            if (slots == null) return null;
            var states = incoming?.Weights ?? new Dictionary<int, double> { [0] = 1d };
            var passed = new Dictionary<int, double>();
            var failed = new Dictionary<int, double>();
            foreach (var entry in states)
            {
                var outcomes = Save(model, bonus, dc, persistent, entry.Key, slots, ref work);
                if (outcomes == null) return null;
                foreach (var state in outcomes)
                {
                    if (state.P <= 0) continue;
                    var row = state.Failed ? failed : passed;
                    row.TryGetValue(state.Removed, out double previous);
                    row[state.Removed] = previous + entry.Value * state.P;
                }
            }
            double failure = failed.Values.Sum();
            return new Branches { Failure = DamageMath.NormalizeProbability(failure),
                Passed = Normalize(passed, passed.Values.Sum()), Failed = Normalize(failed, failure) };

            History Normalize(Dictionary<int, double> weights, double total)
                => total > 0 ? new History(slots, weights.ToDictionary(entry => entry.Key, entry => entry.Value / total)) : null;
        }

        internal static Result Compute(D20RollModel first, int firstBonus, int firstDc, bool persistent,
            D20RollModel second = null, int secondBonus = 0, int secondDc = 0)
        {
            int work = 0;
            var initial = Split(first, firstBonus, firstDc, persistent, null, ref work);
            if (initial == null) return null;
            var answer = new Result { FirstFailure = initial.Failure };
            if (second != null && initial.Failed != null)
            {
                var later = Split(second, secondBonus, secondDc, persistent, initial.Failed, ref work);
                if (later == null) return null;
                answer.BothFailure = initial.Failure * later.Failure;
            }
            return answer;
        }

        // The first failed save applies the effect and ends this series. Only
        // successful saves can make another depleted state reachable.
        internal static D20RollLifecycle.RepeatedCheck ReadRepeated(D20RollModel model, int bonus, int dc, bool persistent,
            bool separateRollOwners = false)
        {
            if (model?.TracksSaveConsumption != true || model.Modifiers.Any(modifier => D20RollLifecycle.Consumes(modifier) && !modifier.SaveOnlySource
                && !D20RollLifecycle.IsolatedInProjectile(modifier, D20CheckScope.Save, separateRollOwners)))
                return null;
            var slots = D20RollLifecycle.ReadSlots(new[] { model });
            if (slots == null) return null;
            int operations = 0;
            return D20RollLifecycle.ReadRepeated(removed => Save(model, bonus, dc, persistent, removed, slots, ref operations),
                stopOnFailure: true);
        }

        static State[] Save(D20RollModel model, int bonus, int dc, bool persistent,
            int removed, Dictionary<string, D20RollLifecycle.FactSlot> slots, ref int operations)
        {
            var cache = new Dictionary<int, State[]>();
            State[] Roll(int removedNow)
            {
                if (cache.TryGetValue(removedNow, out var known)) return known;
                var states = D20RollLifecycle.RollOutcomes(model, removedNow, slots, die => InitialFailure(die, dc))
                    .Select(outcome => D20RollLifecycle.ResolveSave(outcome.Roll, outcome.Removed, slots, bonus, dc,
                        model.SaveSuccessFact, model.SaveSuccessBonus)).ToArray();
                cache[removedNow] = states;
                return states;
            }

            int used = operations;
            var probabilities = new Dictionary<(int Removed, bool Failed), double>();
            bool Add(State value, double factor)
            {
                if (++used > D20RollLifecycle.WorkLimit) return false;
                var key = (value.Removed, value.Failed);
                probabilities.TryGetValue(key, out double old);
                probabilities[key] = old + value.P * factor;
                return true;
            }
            foreach (var initial in Roll(removed))
            {
                if (!persistent || initial.Failed)
                {
                    if (!Add(initial, 1)) return null;
                }
                else foreach (var repeated in Roll(initial.Removed))
                    if (!Add(repeated, initial.P)) return null;
            }
            operations = used;
            return probabilities.Select(pair => new State { Removed = pair.Key.Removed, Failed = pair.Key.Failed, P = pair.Value }).ToArray();
        }
    }
}
