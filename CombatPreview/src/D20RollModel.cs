using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    internal readonly struct AttackRollProjection
    {
        readonly int bonus, armor;
        readonly bool alwaysChance;

        internal AttackRollProjection(int bonus, int armor, bool alwaysChance)
        {
            this.bonus = bonus;
            this.armor = armor;
            this.alwaysChance = alwaysChance;
        }

        internal bool Hits(int die, int extra = 0) => SpellPreviewMath.AttackHits(die, bonus + extra, armor, alwaysChance);
        internal bool WithinMirrorMissRange(int die, int extra = 0) => (long)armor - bonus - extra - die <= 5;

        internal IReadOnlyList<D20.Outcome> Outcomes(D20RollModel model, bool trackLifecycle = false)
        {
            var attack = this;
            return D20.Outcomes(model.Modifiers, die => !attack.Hits(die), model.AfterRoll, model.ReplaceOneWithMax,
                trackLifecycle: trackLifecycle);
        }

        internal IReadOnlyList<D20.Outcome> OutcomesWithoutConsumption(List<D20Modifier> remaining)
        {
            var attack = this;
            return D20.Outcomes(remaining, die => !attack.Hits(die));
        }

        internal (double Hit, double Threat, double NearMiss) Evaluate(IReadOnlyList<D20.Outcome> outcomes, int edge)
        {
            var attack = this;
            double hit = 0, threat = 0, nearMiss = 0;
            if (outcomes == null)
            {
                for (int die = 1; die <= 20; die++) Add(die, 0, 1);
                return (hit / 20, threat / 20, nearMiss / 20);
            }
            foreach (var outcome in outcomes) Add(outcome.Die, outcome.Bonus, outcome.P);
            return (hit, threat, nearMiss);

            void Add(int die, int extra, double weight)
            {
                if (attack.Hits(die, extra))
                {
                    hit += weight;
                    if (die >= edge) threat += weight;
                }
                else if (attack.WithinMirrorMissRange(die, extra)) nearMiss += weight;
            }
        }

        internal double Confirmation(D20RollModel model, int adjustment, int armorClass)
        {
            var attack = this;
            // ModifyD20 still queries RuleAttackRoll.IsSuccessRoll during
            // confirmation. Only the final confirmation compares critical AC.
            if (model != null) return model.Confirmation(bonus, adjustment, armorClass, die => !attack.Hits(die));
            int confirmed = 0;
            for (int die = 1; die <= 20; die++)
                if (WeaponEffectMath.ConfirmationHits(die, bonus, adjustment, armorClass)) confirmed++;
            return confirmed / 20.0;
        }

        internal static double Critical(double threat, double confirmation, int fortification)
            => threat * confirmation * WeaponEffectMath.FortificationPass(fortification);
    }

    internal sealed class D20RollModel
    {
        internal readonly List<D20Modifier> Modifiers = new List<D20Modifier>();
        internal readonly List<int> AfterRoll = new List<int>();
        internal readonly List<string> Notes = new List<string>();
        internal bool Complete = true;
        internal bool ConsumesEffect;
        internal bool ReplaceOneWithMax;
        internal string SaveSuccessFact;
        internal int SaveSuccessBonus;
        internal bool TracksSaveConsumption => ConsumesEffect || SaveSuccessFact != null;

        internal double? PredictedSaveFailure(int bonus, int dc, bool persistent)
            => !Complete ? null : TracksSaveConsumption
                ? D20SaveSequence.Compute(this, bonus, dc, persistent)?.FirstFailure
                : (double?)SaveFailure(bonus, dc, persistent);

        internal D20RollModel AfterSpending(IReadOnlyDictionary<string, int> spent)
        {
            if (spent == null || !(SaveSuccessFact != null && spent.ContainsKey(SaveSuccessFact))
                && !Modifiers.Any(modifier => modifier.FactKey != null && spent.ContainsKey(modifier.FactKey))) return this;
            bool preserveSaveBonus = SaveSuccessFact != null && !spent.ContainsKey(SaveSuccessFact);
            var projected = new D20RollModel { Complete = Complete, ReplaceOneWithMax = ReplaceOneWithMax,
                SaveSuccessFact = preserveSaveBonus ? SaveSuccessFact : null,
                SaveSuccessBonus = preserveSaveBonus ? SaveSuccessBonus : 0 };
            projected.AfterRoll.AddRange(AfterRoll);
            projected.Notes.AddRange(Notes);
            foreach (var modifier in Modifiers)
            {
                if (modifier.FactKey == null || !spent.TryGetValue(modifier.FactKey, out int used))
                    projected.Modifiers.Add(modifier);
                else if (modifier.Charges > used)
                    projected.Modifiers.Add(modifier.WithCharges(modifier.Charges - used));
            }
            projected.ConsumesEffect = !Complete && ConsumesEffect || projected.Modifiers.Any(D20RollLifecycle.Consumes);
            return projected;
        }

        internal D20Modifier ReadSingleConsumableAttackFact()
        {
            if (!Complete || !ConsumesEffect || AfterRoll.Count != 0 || ReplaceOneWithMax) return null;
            D20Modifier consumable = null;
            foreach (var modifier in Modifiers)
            {
                if (!D20RollLifecycle.Consumes(modifier)) continue;
                if (!modifier.SimpleAttackConsumption || modifier.Charges != 1 || string.IsNullOrEmpty(modifier.FactKey)
                    || consumable != null && modifier.FactKey != consumable.FactKey) return null;
                consumable = modifier;
            }
            return consumable;
        }

        internal List<D20Modifier> AttackModifiersAfterConsumption(string factKey)
            => factKey == null ? null : Modifiers.Where(modifier => modifier.FactKey != factKey).ToList();

        internal bool CanResolveSingleProjectileConsumption => CanResolveProjectileConsumption(separateRollOwners: false);
        internal bool CanResolveProjectileConsumption(bool separateRollOwners)
        {
            var source = ReadSingleConsumableAttackFact();
            return source != null && (source.AttackOnlySource
                || D20RollLifecycle.IsolatedInProjectile(source, D20CheckScope.Attack, separateRollOwners));
        }

        internal bool CanResolveIndependentAttackFacts(bool separateRollOwners, bool allowSharedResistance = false,
            bool allowSingleFact = false)
            => Complete && ConsumesEffect && AfterRoll.Count == 0 && !ReplaceOneWithMax
                && Modifiers.Where(D20RollLifecycle.Consumes).All(modifier => modifier.SimpleAttackConsumption
                    && (modifier.AttackOnlySource || D20RollLifecycle.IsolatedInProjectile(
                        modifier, D20CheckScope.Attack, separateRollOwners)
                        || allowSharedResistance && separateRollOwners && SharesProjectileResistance(modifier)))
                && (allowSingleFact || Modifiers.Any(modifier => D20RollLifecycle.Consumes(modifier) && modifier.Charges > 1)
                    || Modifiers.Where(D20RollLifecycle.Consumes).Select(modifier => modifier.FactKey).Distinct().Skip(1).Any());

        internal static bool SharesProjectileResistance(D20Modifier source)
            => source != null && (source.RollOnlySourceChecks & D20CheckScope.Attack) != 0
                && (source.RollOnlySourceChecks & (D20CheckScope.Resistance | D20CheckScope.Skill)) != 0;

        internal string SharedProjectileAttackResistanceFact()
        {
            var source = ReadSingleConsumableAttackFact();
            return SharesProjectileResistance(source) ? source.FactKey : null;
        }

        internal double Probability(Func<int, bool> failed, Func<int, int, bool> success)
            => Math.Max(0, Math.Min(1, D20.Outcomes(Modifiers, failed, AfterRoll, ReplaceOneWithMax)
                .Where(outcome => success(outcome.Die, outcome.Bonus)).Sum(outcome => outcome.P)));
        internal double Attack(int bonus, int ac, bool alwaysChance)
        {
            var attack = new AttackRollProjection(bonus, ac, alwaysChance);
            return Math.Max(0, Math.Min(1, attack.Evaluate(attack.Outcomes(this), 21).Hit));
        }
        internal double CriticalGivenHit(int bonus, int armor, double hit, int edge, bool alwaysChance,
            int confirmationBonus, int confirmationArmor, bool automatic, int fortification,
            IReadOnlyList<D20.Outcome> outcomes = null)
        {
            if (hit <= 0) return 0;
            var attack = new AttackRollProjection(bonus, armor, alwaysChance);
            double threat = attack.Evaluate(outcomes ?? attack.Outcomes(this), edge).Threat;
            double confirm = automatic ? 1 : attack.Confirmation(this, confirmationBonus, confirmationArmor);
            return Math.Min(1, AttackRollProjection.Critical(threat / hit, confirm, fortification));
        }

        internal double Confirmation(int bonus, int adjustment, int armorClass, Func<int, bool> failed)
            => Probability(failed,
                (die, extra) => WeaponEffectMath.ConfirmationHits(die, bonus, (long)extra + adjustment, armorClass));

        internal double SingleProjectileCriticalGivenHit(int bonus, int armor, double hit, int edge, bool alwaysChance,
            int confirmationBonus, int confirmationArmor, bool automatic, int fortification)
        {
            if (hit <= 0) return 0;
            var sequence = ProjectileRerollSequence.Read(this, bonus, armor, edge, alwaysChance,
                confirmationBonus, confirmationArmor, automatic, fortification, 1);
            return DamageMath.NormalizeProbability((sequence.Retained.Critical + sequence.Consumed.Critical) / hit);
        }

        internal double SaveFailure(int bonus, int dc, bool persistent, int successBonus = 0)
        {
            // The saving throw's stat is read after its D20 is triggered. Its
            // conditional reroll test at this stage has not read that stat yet.
            double success = Probability(die => D20SaveSequence.InitialFailure(die, dc),
                (die, extra) => D20SaveSequence.Passes(die, (long)extra + Math.Max(0, successBonus), bonus, dc));
            return 1 - (persistent ? success * success : success);
        }
        internal double Resistance(int bonus, int sr)
            => Probability(die => true, (die, extra) => (long)die + bonus + extra >= sr);
        internal double SkillResistance(int bonus, int dc, bool take10, int successBonus)
        {
            if (take10 && (long)10 + bonus >= dc) return 1;
            return Probability(die => (long)die + bonus < dc,
                (die, extra) => (long)die + bonus + extra + Math.Max(0, successBonus) >= dc);
        }

        internal Dictionary<string, object> Data() => new Dictionary<string, object> {
            { "complete", Complete }, { "consumesEffect", TracksSaveConsumption }, { "replaceOneWithMax", ReplaceOneWithMax },
            { "saveSuccessFact", SaveSuccessFact }, { "saveSuccessBonus", SaveSuccessBonus }, { "sources", Notes.ToArray() },
            { "modifiers", Modifiers.Select(modifier => new Dictionary<string, object> {
                { "source", modifier.Source }, { "rerolls", modifier.Rerolls }, { "takeBest", modifier.TakeBest },
                { "onlyIfFailed", modifier.OnlyIfFailed }, { "onlyIfSuccess", modifier.OnlyIfSuccess },
                { "chance", modifier.Chance }, { "replace", modifier.Replace }, { "roll", modifier.Roll },
                { "compare", modifier.Compare }, { "compareValue", modifier.CompareValue }, { "saveBonus", modifier.SaveBonus },
                { "saveBonusDescriptor", modifier.SaveBonusDescriptor }, { "saveBonusBaselinePositive", modifier.SaveBonusBaselinePositive },
                { "saveBonusBaselineNegative", modifier.SaveBonusBaselineNegative },
                { "simpleAttackConsumption", modifier.SimpleAttackConsumption }, { "attackOnlySource", modifier.AttackOnlySource },
                { "saveOnlySource", modifier.SaveOnlySource }, { "resistanceOnlySource", modifier.ResistanceOnlySource },
                { "rollOnlySourceChecks", (int)modifier.RollOnlySourceChecks },
                { "factKey", modifier.FactKey }, { "charges", modifier.Charges }, { "consumeWhenApplied", modifier.ConsumeWhenApplied }, { "consumeOn20", modifier.ConsumeOn20 }
            }).ToArray() }, { "afterRollDirections", AfterRoll.ToArray() }
        };
    }
}
