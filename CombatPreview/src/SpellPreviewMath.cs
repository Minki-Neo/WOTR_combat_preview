using System;
using System.Collections.Generic;
using System.Linq;
namespace CombatPreview
{
    internal static class SpellCastProbability
    {
        static readonly string[] GateKeys = {
            "castResistanceCheck", "castFailureCheck", "castConcentrationCheck", "castInterruptionCheck",
            "castSelfSaveCheck", "castSpellFoolCheck", "castImpededMagicCheck"
        };

        internal static double ReadKnown(Dictionary<string, object> metadata, out bool complete)
        {
            double known = 1;
            complete = true;
            foreach (string key in GateKeys)
            {
                var pass = ReadGate(metadata, key);
                if (pass == 0) { complete = true; return 0; }
                if (pass.HasValue) known *= pass.Value;
                else complete = false;
            }
            return known;
        }

        internal static bool GateResolved(Dictionary<string, object> metadata, string key) => ReadGate(metadata, key).HasValue;

        static double? ReadGate(Dictionary<string, object> metadata, string key)
        {
            if (metadata == null || !metadata.TryGetValue(key, out var data)) return 1;
            return data is Dictionary<string, object> gate && gate.TryGetValue("pass", out var raw)
                && raw is double pass && pass >= 0 && pass <= 1 ? (double?)pass : null;
        }

        internal static double? Weight(double? conditional, double? castPass)
            => castPass == 0 ? 0 : conditional * (castPass ?? 1);
    }

    internal sealed class SpellCastD20State
    {
        Dictionary<string, D20RollLifecycle.FactSlot> slots;
        Dictionary<int, double> surviving;
        Dictionary<int, double> delivery;
        int deliveryMask, work;
        internal IReadOnlyDictionary<string, int> Spent { get; private set; }
        internal int DeliveryStateCount => delivery?.Count ?? 0;
        internal bool MixedDelivery => DeliveryStateCount > 1;
        internal const int DeliveryBranchLimit = 16;

        internal Dictionary<string, D20RollLifecycle.FactSlot> ReadLaunchSlots(D20RollModel model,
            out Dictionary<int, double> weights)
        {
            weights = null;
            if (!MixedDelivery || DeliveryStateCount > DeliveryBranchLimit) return null;
            var launchSlots = D20RollLifecycle.ReadSlots(new[] { model }, slots);
            if (launchSlots == null) return null;
            double total = delivery.Values.Sum();
            weights = delivery.ToDictionary(entry => entry.Key, entry => entry.Value / total);
            return launchSlots;
        }
        internal D20RollModel Apply(D20RollModel model) => model.AfterSpending(Spent);

        internal bool Affects(D20RollModel model) => slots != null &&
            model.Modifiers.Any(modifier => modifier.FactKey != null && slots.ContainsKey(modifier.FactKey));

        internal bool AdvanceSkill(D20RollModel model, int bonus, int dc, out double? pass, bool ignoreFailure = false,
            string successFact = null, int successBonus = 0)
            => Advance(model, bonus, new int?[] { dc }, out pass, D20RollLifecycle.CheckKind.Skill, ignoreFailure, successFact, successBonus);

        internal bool AdvanceSave(D20RollModel model, int bonus, int dc, out double? pass,
            string successFact = null, int successBonus = 0)
            => Advance(model, bonus, new int?[] { dc }, out pass, D20RollLifecycle.CheckKind.Save,
                successFact: successFact, successBonus: successBonus);

        internal bool Advance(D20RollModel model, int bonus, int?[] checks, out double? pass,
            D20RollLifecycle.CheckKind kind = D20RollLifecycle.CheckKind.Threshold, bool ignoreFailure = false,
            string successFact = null, int successBonus = 0)
        {
            pass = null;
            if (model.Modifiers.Any(modifier => D20RollLifecycle.Consumes(modifier) && !modifier.SingleRollComponentSource))
                return false;
            var knownSlots = D20RollLifecycle.ReadSlots(new[] { model }, slots, successFact);
            if (knownSlots == null) return false;
            var incoming = surviving ?? new Dictionary<int, double> { [0] = 1d };
            double before = incoming.Values.Sum();
            var next = D20RollLifecycle.SurvivingChecks(model, bonus, checks, knownSlots, incoming, ref work, kind, ignoreFailure,
                successFact, successBonus);
            if (next == null) return false;
            pass = before > 0 ? DamageMath.NormalizeProbability(next.Values.Sum() / before) : 1d;
            slots = knownSlots;
            surviving = next;
            // The pre-cast save owner is distinct from the delivery's save owner.
            if (successFact != null && kind != D20RollLifecycle.CheckKind.Save)
                deliveryMask |= slots[successFact].Mask;
            foreach (var modifier in model.Modifiers)
                if (D20RollLifecycle.Consumes(modifier) && modifier.RollOnlySourceChecks != D20CheckScope.Concentration)
                    deliveryMask |= slots[modifier.FactKey].Mask;
            return true;
        }

        internal void PrepareDelivery()
        {
            if (surviving == null || surviving.Count == 0 || deliveryMask == 0) return;
            delivery = new Dictionary<int, double>();
            foreach (var history in surviving)
            {
                int mask = history.Key & deliveryMask;
                delivery.TryGetValue(mask, out double weight);
                delivery[mask] = weight + history.Value;
            }
            Spent = ReadSpent(delivery.Keys);
        }

        internal double? AverageSingleRoll(D20RollModel model, Func<D20RollModel, double> probability)
            => AverageSingleRoll(model, (rolls, _) => probability(rolls));

        internal double? AverageSingleRoll(D20RollModel model, Func<D20RollModel, IReadOnlyDictionary<string, int>, double> probability)
        {
            if (!MixedDelivery || DeliveryStateCount > DeliveryBranchLimit) return null;
            double sum = 0, mass = 0;
            foreach (var state in delivery)
            {
                var charged = ReadSpent(new[] { state.Key });
                sum += probability(model.AfterSpending(charged), charged) * state.Value;
                mass += state.Value;
            }
            return DamageMath.NormalizeProbability(sum / mass);
        }

        Dictionary<string, int> ReadSpent(IEnumerable<int> masks)
        {
            var spent = new Dictionary<string, int>();
            foreach (var fact in slots)
            {
                int used = masks.Min(mask => (mask & fact.Value.Mask) >> fact.Value.Shift);
                if (used > 0) spent.Add(fact.Key, used);
            }
            return spent;
        }
    }

    internal static class SpellConcentrationMath
    {
        internal static int ShieldedAllyBonus(int proficiencyGroup) => proficiencyGroup == 6 || proficiencyGroup == 7 ? 6 : 5;

        internal static double? NoReactiveInterruption(double? defensivePass, bool counterstrikePossible)
            => defensivePass == 1 && !counterstrikePossible ? (double?)1 : null;

        internal static bool ConsumesOnlyConcentrationEffects(D20RollModel model)
            => model.Modifiers.Any(D20RollLifecycle.Consumes) &&
                model.Modifiers.Where(D20RollLifecycle.Consumes)
                    .All(modifier => modifier.RollOnlySourceChecks == D20CheckScope.Concentration);

        internal static double? OrderedPass(D20RollModel model, int bonus, int? impededDc, int? conditionDc)
        {
            if (!model.Complete) return null;
            if (!model.ConsumesEffect)
                return (impededDc.HasValue ? model.Resistance(bonus, impededDc.Value) : 1d)
                    * (conditionDc.HasValue ? model.Resistance(bonus, conditionDc.Value) : 1d);
            var slots = D20RollLifecycle.ReadSlots(new[] { model });
            if (slots == null) return null;
            int work = 0;
            var checks = new[] { impededDc, conditionDc }.Where(dc => dc.HasValue).ToArray();
            var surviving = D20RollLifecycle.SurvivingChecks(model, bonus, checks, slots,
                new Dictionary<int, double> { [0] = 1d }, ref work);
            return surviving == null ? (double?)null : DamageMath.NormalizeProbability(surviving.Values.Sum());
        }

        internal static int SpellFoolDifficulty(int commandSpellLevel) => checked(10 + 2 * commandSpellLevel);

        internal static int Difficulty(int effectiveSpellLevel, bool veryDifficult)
            => checked(15 + (veryDifficult ? 2 : 1) * effectiveSpellLevel);
    }

    internal static class SpellFailureMath
    {
        internal static long ArcaneChance(int? armor, int? shield, long armorShift, long shieldShift, long universal,
            bool ignoreArmor, bool ignoreShield)
            => (armor.HasValue && !ignoreArmor ? Math.Max(0, armor.Value + armorShift) : 0)
                + (shield.HasValue && !ignoreShield ? Math.Max(0, shield.Value + shieldShift) : 0)
                + Math.Max(0, universal);

        internal static int EquipmentShift(int baseChance, float multiplier, float addition, int rank)
            => checked((int)(((float)baseChance * (multiplier - 1f) + addition) * rank));

        internal static double Pass(long ordinaryChance, long arcaneChance)
            => (100 - Math.Min(100, Math.Max(0, ordinaryChance))) / 100d
                * ((100 - Math.Min(100, Math.Max(0, arcaneChance))) / 100d);
    }

    internal enum SpellResistanceGate { Bypassed, BypassUnknown, ImmunityUnknown, Immune, AllyExcluded, NotRequired, Roll }

    public static class SpellPreviewMath
    {
        // Saves/attacks have natural 1/20 rules; SR caster-level checks do not.
        public static double SaveFailure(int bonus, int dc, bool persistent = false)
        {
            int pass = 0;
            for (int die = 1; die <= 20; die++)
                if (die == 20 || (die != 1 && (long)die + bonus >= dc)) pass++;
            double success = pass / 20.0;
            return 1 - (persistent ? success * success : success);
        }
        internal static bool AttackHits(int die, int bonus, int ac, bool alwaysChance)
            => die == 20 || (die > 1 || alwaysChance) && (long)die + bonus >= ac;

        internal static double RepeatedMiss(double miss, int rerolls) => Math.Pow(miss, 1 + rerolls);

        public static double AttackHit(int bonus, int ac, bool alwaysChance = false)
        {
            int hits = 0;
            for (int die = 1; die <= 20; die++)
                if (AttackHits(die, bonus, ac, alwaysChance)) hits++;
            return hits / 20.0;
        }
        internal static SpellResistanceGate ResistanceGate(bool? bypass, bool? immune, bool rollEnabled, bool allyExcluded)
        {
            if (bypass == true) return SpellResistanceGate.Bypassed;
            if (!bypass.HasValue) return SpellResistanceGate.BypassUnknown;
            if (!immune.HasValue) return SpellResistanceGate.ImmunityUnknown;
            if (immune.Value) return SpellResistanceGate.Immune;
            if (!rollEnabled) return SpellResistanceGate.NotRequired;
            return allyExcluded ? SpellResistanceGate.AllyExcluded : SpellResistanceGate.Roll;
        }

        internal static int ResistanceThreshold(int registered, bool ignoreRegistered, int bonus, int penalty, bool piercing)
            => Math.Max(0, (ignoreRegistered ? 0 : Math.Max(0, registered)) + bonus - penalty - (piercing ? 5 : 0));

        public static double ResistancePass(int penetration, int sr)
        {
            int pass = 0;
            for (int die = 1; die <= 20; die++) if ((long)die + penetration >= sr) pass++;
            return pass / 20.0;
        }
    }
}

namespace CombatPreview
{
    // This only retains game-reported inclusion; it performs no geometry tests.
    public sealed class SpellTargetWindow<T>
    {
        readonly System.Collections.Generic.Dictionary<T, double> entries = new System.Collections.Generic.Dictionary<T, double>();
        object selection, aim;
        public void Observe(object selected, object point, T target, bool included, double now)
        {
            if (!Equals(selection, selected) || !Equals(aim, point)) { entries.Clear(); selection = selected; aim = point; }
            if (!included) { entries.Remove(target); return; }
            if (entries.Count < 128 || entries.ContainsKey(target)) entries[target] = now;
        }
        public T[] Read(object selected, double now)
            => Read(selected, now, out _);

        public T[] Read(object selected, double now, out object point)
        {
            point = null;
            if (!Equals(selection, selected)) return new T[0];
            var result = new System.Collections.Generic.List<T>();
            foreach (var pair in entries) if (now >= pair.Value && now - pair.Value <= .25) result.Add(pair.Key);
            if (result.Count > 0) point = aim;
            return result.ToArray();
        }
        public void Clear() { entries.Clear(); selection = aim = null; }
    }
}
