using System;
using System.Collections.Generic;
using System.Linq;
using CombatPreview;
using Kingmaker.Blueprints.Items.Weapons;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.Designers.Mechanics.EquipmentEnchants;
using Kingmaker.Items;
using Kingmaker.Blueprints.Items.Ecnchantments;
using Kingmaker.Blueprints.Items.Armors;
using Kingmaker.Blueprints.Classes.Selection;
using Kingmaker.Designers.Mechanics.WeaponEnchants;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Enums;
using Kingmaker.RuleSystem;
using Kingmaker.RuleSystem.Rules;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.Utility;

internal static class ActiveEffectIndexTests
{
    sealed class InitiatorRuntime : EntityFactComponent,
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.Damage.RuleCalculateDamage> { }
    sealed class UnregisteredTargetEffect :
        Kingmaker.PubSubSystem.ITargetRulebookHandler<Kingmaker.RuleSystem.Rules.Damage.RuleCalculateDamage> { }
    sealed class SavingThrowEffect : Kingmaker.PubSubSystem.IInitiatorRulebookHandler<RuleSavingThrow>,
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<RuleRollD20> { }

    internal static void Run()
    {
        var caster = new UnitEntityData();
        var fact = new EntityFact();
        var effect = new DamageBonusAgainstTarget();
        fact.Components.Add(new EntityFactComponent { Fact = fact, SourceBlueprintComponent = effect });
        caster.Facts.Entries.Add(fact);

        using (ScopedReadMemo<UnitEntityData, ActiveEffectIndex>.Begin())
        {
            using (var audit = EffectAudit.Begin(caster, new UnitEntityData(), null, "spell", shareIndex: true))
            {
                ActiveEffectIndex.Read(caster);
                ActiveEffectIndex.Read(caster);
                if ((int)audit.Summary()["discoveredSubscriptions"] != 0 || caster.Facts.Reads != 1)
                    throw new Exception("target-only handlers cannot register when the owner is solely the initiator");
            }

            using (var audit = EffectAudit.Begin(caster, caster, null, "spell", shareIndex: true))
            {
                ActiveEffectIndex.Read(caster);
                EffectAudit.Evaluate("targetDamage");
                var summary = audit.Summary();
                if ((int)summary["unresolvedRegistered"] != 1 || (int)summary["indexedUnits"] != 1 ||
                    (int)summary["discoveredSubscriptions"] != 1 ||
                    caster.Facts.Reads != 1)
                    throw new Exception("shared inputs must be rediscovered for each row and both self-target roles");
                EffectAudit.Decide(fact, effect, "targetDamage", new EffectDecision(EffectDisposition.Applied, 2));
                if ((int)audit.Summary()["unresolvedRegistered"] != 0)
                    throw new Exception("a target decision must resolve discovery in the current row");
            }
        }
        fact.Active = false;
        using (var audit = EffectAudit.Begin(caster, caster, null, "spell", shareIndex: true))
        {
            if (ActiveEffectIndex.Read(caster).Count != 0 || caster.Facts.Reads != 2)
                throw new Exception("new callback must reread the current active facts");
        }
        fact.Active = true;
        fact.Components.Clear();
        fact.Components.Add(new InitiatorRuntime { Fact = fact, SourceBlueprintComponent = effect });
        using (var audit = EffectAudit.Begin(caster, caster, null, "spell"))
        {
            ActiveEffectIndex.Read(caster);
            EffectAudit.Evaluate("targetDamage");
            var summary = audit.Summary();
            if ((int)summary["discoveredSubscriptions"] != 2 || (int)summary["unresolvedRegistered"] != 1 ||
                (int)summary["unregisteredSubscriptions"] != 1)
                throw new Exception("distinct runtime and source directions must survive event deduplication");
        }
        Console.WriteLine("PASS: active effect batch reuse and event subscription directions");
        IndependentParticipantDiscovery();
        DistinctUnregisteredSources();
        NearbyTeamworkFlow();
        SpellSaveEventDcFlow();
        DistinctSaveStagesFlow();
        SharedSaveDcFlow();
        SharedActionFlow();
        SharedPreRolledDamageFlow();
        RandomSharedDamageFlow();
        DistanceDamageFlow();
        WeaponGroupDamageFlow();
        SharedWeaponDamageDisplayFlow();
        WeaponParameterDamageDisplayFlow();
        SpellProjectileDamageDisplayFlow();
        SpellProjectileAttackDisplayFlow();
        SpellProjectileCriticalDisplayFlow();
        ArcherBlastDeliveryFlow();
        EnergyBypassDisplayFlow();
        EnchantedWeaponDefenseBypassFlow();
        WeaponTrainingFlow();
        WeaponGroupAttackFlow();
        EquippedGroupFlow();
        FavoredEnemyFlow();
        AttackAbilityFlow();
        WeaponDamageAbilityFlow();
        FullAttackFlow();
    }

    static void RandomSharedDamageFlow()
    {
        const Kingmaker.UnitLogic.Abilities.AbilitySharedValue slot = Kingmaker.UnitLogic.Abilities.AbilitySharedValue.Damage;
        var initializer = new Kingmaker.UnitLogic.Mechanics.Components.ContextCalculateSharedValue {
            ValueType = slot, Modifier = 1, Value = new Kingmaker.UnitLogic.Mechanics.ContextDiceValue {
                DiceType = DiceType.D6,
                DiceCountValue = new Kingmaker.UnitLogic.Mechanics.ContextValue { Value = 1 },
                BonusValue = new Kingmaker.UnitLogic.Mechanics.ContextValue { Value = 0 }
            }
        };
        var distribution = SpellSharedValueReader.Distribution(slot, new[] { initializer }, false, value => value.Value);
        if (distribution?.Length != 6 || Math.Abs(distribution.Sum(row => row.Value) - 1) > 1e-10)
            throw new Exception("one d6 shared initializer must enumerate all six outcomes");
        var empowered = SpellSharedValueReader.Distribution(slot, new[] { initializer }, true, value => value.Value);
        if (!empowered.Select(row => row.Key).OrderBy(key => key).SequenceEqual(new[] { 1, 3, 4, 6, 7, 9 }))
            throw new Exception("shared Empower must round on each outcome before consuming actions");
        if (SpellSharedValueReader.Distribution(slot, new[] { initializer, initializer }, false, value => value.Value) != null)
            throw new Exception("the random initializer reader must not guess between multiple providers");
        initializer.Value.BonusValue.ValueType = Kingmaker.UnitLogic.Mechanics.ContextValueType.Shared;
        if (SpellSharedValueReader.Distribution(slot, new[] { initializer }, false, value => value.Value) != null)
            throw new Exception("random shared dependencies require a joint initializer model");

        var first = new SpellRollPart { Kind = DamageKind.Fire, FailedFactor = 1, PassedFactor = 1, SharedRoll = -100, SharedDamage = distribution };
        SpellBranchMath.UsePreRolled(first, 0);
        var second = first.WithSharedRoll(-100);
        var parts = new[] { first, second };
        var (ordinary, mean) = SpellBranchMath.Damage(parts, 20, 7, 0, true, false, false);
        if (ordinary == null || !mean.HasValue || Math.Abs(mean.Value - 7) > 1e-10
            || Math.Abs(ordinary.HpLoss - 1.5) > 1e-10 || Math.Abs(ordinary.TemporaryHpLoss - 5.5) > 1e-10)
            throw new Exception("two damage packets must use the same d6 before the HP cap");
        var independent = SpellSequenceMath.Compute(new[] { first, second.WithSharedRoll(-101) }, 1, 1, 1, 1, 20, 7);
        if (independent == null || !(independent.HpLoss < ordinary.HpLoss)
            || SpellSequenceMath.Compute(parts, 2, 1, 1, 1, 20, 7) != null)
            throw new Exception("separate slots and repeated deliveries must preserve their supported correlation scope");

        first.Protections = second.Protections = new[] { new SpellProtection { Order = 0, Remaining = 3, PerHit = 3 } };
        var protectedResult = SpellSequenceMath.Compute(parts, 1, 1, 1, 1, 20, 4);
        if (protectedResult == null || Math.Abs(protectedResult.ExpectedDamage - 25d / 6) > 1e-10
            || Math.Abs(protectedResult.HpLoss - 1.5) > 1e-10 || Math.Abs(protectedResult.TemporaryHpLoss - 16d / 6) > 1e-10)
            throw new Exception("the same roll and shield remainder must reach both damage packets");
        Console.WriteLine("PASS: random shared damage reaches regular and protected health with joint rolls");
    }

    static void SharedPreRolledDamageFlow()
    {
        const Kingmaker.UnitLogic.Abilities.AbilitySharedValue slot = Kingmaker.UnitLogic.Abilities.AbilitySharedValue.Damage;
        var values = new SpellSharedValueState(_ => null);
        values.Write(slot, 13);
        int? captured = SpellBranchMath.PreRolledBase(values.Read(slot), 3, 6, false, false);
        values.Write(slot, 50);
        if (captured != 13 || SpellBranchMath.PreRolledBase(null, 3, 6, false, false).HasValue)
            throw new Exception("pre-rolled damage must read the slot at the action");
        if (SpellBranchMath.PreRolledBase(captured, 3, 6, true, false) != 19
            || SpellBranchMath.PreRolledBase(captured, 3, 6, true, true) != 16
            || SpellBranchMath.PreRolledBase(captured, null, 6, true, false).HasValue
            || SpellBranchMath.PreRolledBase(captured, null, 0, true, false) != 13)
            throw new Exception("pre-rolled damage lost the native bolstered adjustment");

        var failed = Damage(1);
        var saved = Damage(.5);
        if (Math.Abs((failed.Sequence.HpLoss + saved.Sequence.HpLoss) / 2 - 4.5) > 1e-10
            || Math.Abs((failed.Sequence.TemporaryHpLoss + saved.Sequence.TemporaryHpLoss) / 2 - 3) > 1e-10
            || Math.Abs((failed.Mean.Value + saved.Mean.Value) / 2 - 7.5) > 1e-10)
            throw new Exception("pre-rolled damage failed to reach save reduction, energy resistance, or HP");
        Console.WriteLine("PASS: pre-rolled branch damage reaches save, resistance and health");

        (SpellSequenceResult Sequence, double? Mean) Damage(double factor)
        {
            var part = new SpellRollPart { Kind = DamageKind.Fire, Dice = 3, Sides = 6, Bonus = 7,
                FailedFactor = factor, PassedFactor = factor, Empower = true, Maximize = true, Multiplier = 3 };
            SpellBranchMath.UsePreRolled(part, captured.Value);
            var defense = new DefenseProfile();
            defense.Reduction[DamageKind.Fire] = 2;
            part.WithDefense(defense);
            return SpellBranchMath.Damage(new[] { part }, 20, 3, .5, true, false, false);
        }
    }

    static void SharedActionFlow()
    {
        const Kingmaker.UnitLogic.Abilities.AbilitySharedValue dc = Kingmaker.UnitLogic.Abilities.AbilitySharedValue.Damage;
        const Kingmaker.UnitLogic.Abilities.AbilitySharedValue other = Kingmaker.UnitLogic.Abilities.AbilitySharedValue.Duration;
        var initial = new SpellSharedValueState(slot => slot == dc ? 21 : (int?)null);
        var saved = initial.Copy();
        var failed = initial.Copy();
        Apply(saved, Kingmaker.UnitLogic.Mechanics.Actions.SharedValueChangeType.Div2);
        Apply(saved, Kingmaker.UnitLogic.Mechanics.Actions.SharedValueChangeType.Add, 2);
        Apply(failed, Kingmaker.UnitLogic.Mechanics.Actions.SharedValueChangeType.SubHD, targetLevel: 5);
        Apply(failed, Kingmaker.UnitLogic.Mechanics.Actions.SharedValueChangeType.Multiply, 2);
        Apply(failed, Kingmaker.UnitLogic.Mechanics.Actions.SharedValueChangeType.Div4);
        if (initial.Read(dc) != 21 || saved.Read(dc) != 12 || failed.Read(dc) != 8)
            throw new Exception("shared DC operations leaked across branches or changed their ordering");
        var model = new D20RollModel();
        double firstSuccess = 1 - model.PredictedSaveFailure(10, initial.Read(dc).Value, false).Value;
        double nextFailureOnSuccess = model.PredictedSaveFailure(0, saved.Read(dc).Value, false).Value;
        double nextFailureOnFailure = model.PredictedSaveFailure(0, failed.Read(dc).Value, false).Value;
        if (Math.Abs(firstSuccess * nextFailureOnSuccess + (1 - firstSuccess) * nextFailureOnFailure - .45) > 1e-10)
            throw new Exception("branch-local shared values did not reach the second save");
        initial.Write(dc, null);
        Apply(initial, Kingmaker.UnitLogic.Mechanics.Actions.SharedValueChangeType.Add, 100);
        if (initial.Read(dc).HasValue || SpellSharedValueState.MeetsHitDice(3, initial.Read(dc)).HasValue)
            throw new Exception("damage-derived unknown slots must not reuse a stale initializer");
        Apply(initial, Kingmaker.UnitLogic.Mechanics.Actions.SharedValueChangeType.Set, -9);
        Apply(initial, Kingmaker.UnitLogic.Mechanics.Actions.SharedValueChangeType.Div4);
        if (initial.Read(dc) != -2 || initial.Read(other).HasValue)
            throw new Exception("explicit sets must recover known values and truncate toward zero");
        if (SpellSharedValueState.MeetsHitDice(8, 8) != true || SpellSharedValueState.MeetsHitDice(8, 8, true) != true
            || SpellSharedValueState.MeetsHitDice(9, 8) != false || SpellSharedValueState.MeetsHitDice(7, 8, true) != false)
            throw new Exception("game Hit Dice gates include equality in either direction");

        var main = SpellDeliveryContext.DirectArea(true);
        var secondary = SpellDeliveryContext.DirectArea(false);
        var isMain = new Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionIsMainTarget();
        if (main.Read(isMain) != true || secondary.Read(isMain) != false || main.Layer.HasValue || main.HasImpactArea)
            throw new Exception("direct areas use the aimed unit without changing attack-delivery scope");
        Console.WriteLine("PASS: shared spell actions keep branch save DC and Hit Dice scopes");

        void Apply(SpellSharedValueState state, Kingmaker.UnitLogic.Mechanics.Actions.SharedValueChangeType type,
            int operand = 0, int targetLevel = 0)
        {
            var value = new Kingmaker.UnitLogic.Mechanics.ContextValue { Value = operand };
            var action = new Kingmaker.UnitLogic.Mechanics.Actions.ContextActionChangeSharedValue {
                SharedValue = dc, Type = type, AddValue = value, SetValue = value, MultiplyValue = value
            };
            state.Apply(action, input => input.Value, targetLevel);
        }
    }

    static void SharedSaveDcFlow()
    {
        const Kingmaker.UnitLogic.Abilities.AbilitySharedValue dcSlot = Kingmaker.UnitLogic.Abilities.AbilitySharedValue.Damage;
        const Kingmaker.UnitLogic.Abilities.AbilitySharedValue durationSlot = Kingmaker.UnitLogic.Abilities.AbilitySharedValue.Duration;
        var dc = Source(dcSlot, DiceType.One, 7, 14, 1);
        int? Read(Kingmaker.UnitLogic.Abilities.AbilitySharedValue slot, bool? maximize, bool? empower,
            params Kingmaker.UnitLogic.Mechanics.Components.ContextCalculateSharedValue[] sources)
            => SpellSharedValueReader.Read(slot, sources, maximize, empower, value => value.Value);

        int? threshold = Read(dcSlot, null, null, dc);
        if (threshold != 21 || Math.Abs(new D20RollModel().PredictedSaveFailure(10, threshold.Value, false).GetValueOrDefault() - .5) > 1e-10)
            throw new Exception("the deterministic d1 initializer did not reach the nested save DC");
        if (Read(dcSlot, true, true, dc) != 21)
            throw new Exception("the engine does not Empower d1 shared values");
        int countFromClass = SpellDamageMath.Rank(14, "Div2", 0, 0, null, null).Value;
        int bonusFromLowConstitution = SpellDamageMath.Rank(-2, "BonusValue", 0, 10, null, null).Value;
        if (Read(dcSlot, false, false, Source(dcSlot, DiceType.One, countFromClass, bonusFromLowConstitution, 1)) != 15)
            throw new Exception("a Constitution penalty is a valid rank input to the initialized DC");

        var duration = Source(durationSlot, DiceType.One, 1, 0, .5);
        duration.Value.BonusValue.ValueType = Kingmaker.UnitLogic.Mechanics.ContextValueType.Shared;
        duration.Value.BonusValue.ValueShared = dcSlot;
        if (Read(durationSlot, false, false, dc, duration) != 11 || Read(durationSlot, false, false, duration, dc).HasValue)
            throw new Exception("shared dependencies must be read in initializer order");
        if (Read(durationSlot, false, false, dc, duration, Source(dcSlot, DiceType.One, 2, 30, 1)) != 11)
            throw new Exception("a later overwrite changed an already computed slot");
        var random = Source(dcSlot, DiceType.D6, 2, 3, .5);
        if (Read(dcSlot, false, false, random).HasValue || Read(dcSlot, true, true, random) != 11
            || Read(dcSlot, true, null, random).HasValue)
            throw new Exception("random or unknown metamagic became a fixed DC");

        var actions = new Kingmaker.ElementsSystem.ActionList { Actions = new Kingmaker.ElementsSystem.GameAction[] {
            new Kingmaker.UnitLogic.Mechanics.Actions.ContextActionChangeSharedValue { SharedValue = durationSlot }
        } };
        var run = new AbilityEffectRunAction { Actions = actions };
        var components = new Kingmaker.Blueprints.BlueprintComponent[] { run };
        var plan = SpellSaveStages.Read(components);
        if (!plan.PreservesInitialSharedValue(dcSlot) || plan.PreservesInitialSharedValue(durationSlot))
            throw new Exception("shared write invalidated the wrong slot");
        actions.Actions = new[] { new Kingmaker.UnitLogic.Mechanics.Actions.ContextActionDealDamage {
            WriteResultToSharedValue = true, ResultSharedValue = dcSlot
        } };
        if (SpellSaveStages.Read(components).PreservesInitialSharedValue(dcSlot))
            throw new Exception("a damage result can overwrite the initializer before the save");
        Console.WriteLine("PASS: context shared DC uses initializers, dice rules and write tracking");

        Kingmaker.UnitLogic.Mechanics.Components.ContextCalculateSharedValue Source(
            Kingmaker.UnitLogic.Abilities.AbilitySharedValue slot, DiceType kind, int count, int bonus, double scale)
            => new Kingmaker.UnitLogic.Mechanics.Components.ContextCalculateSharedValue {
                ValueType = slot, Modifier = scale, Value = new Kingmaker.UnitLogic.Mechanics.ContextDiceValue {
                    DiceType = kind,
                    DiceCountValue = new Kingmaker.UnitLogic.Mechanics.ContextValue { Value = count },
                    BonusValue = new Kingmaker.UnitLogic.Mechanics.ContextValue { Value = bonus }
                }
            };
    }

    static void DistinctSaveStagesFlow()
    {
        const SavingThrowType reflex = SavingThrowType.Reflex;
        const SavingThrowType will = SavingThrowType.Will;
        var followUp = new Kingmaker.UnitLogic.Mechanics.Actions.ContextActionSavingThrow { Type = reflex, HasCustomDC = true };
        var run = new AbilityEffectRunAction {
            SavingThrowType = reflex,
            Actions = new Kingmaker.ElementsSystem.ActionList { Actions = new[] { followUp } }
        };
        var components = new Kingmaker.Blueprints.BlueprintComponent[] { run };
        var plan = SpellSaveStages.Read(components);
        if (!plan.IsEntry(reflex) || !plan.HasRepeat(reflex) || !plan.CanUseAbilityDc(reflex) || plan.Direct.Count != 2)
            throw new Exception("the follow-up was merged with the entry saving throw");
        var caster = new UnitEntityData();
        var target = new UnitEntityData();
        var rolls = new D20RollModel();
        double? entryFailure = rolls.PredictedSaveFailure(0, 14, false);
        double? followUpFailure = rolls.PredictedSaveFailure(0, 2, false);
        if (Math.Abs(entryFailure.GetValueOrDefault() - .65) > 1e-10
            || Math.Abs(followUpFailure.GetValueOrDefault() - .05) > 1e-10)
            throw new Exception("distinct Reflex DC fixture disagrees with enumerated d20 outcomes");
        var checks = new List<SpellCheckRecord> {
            new SpellCheckRecord { Kind = "save", Type = "Reflex", Probability = followUpFailure },
            new SpellCheckRecord { Kind = "sr", Status = "NotRequired" },
            new SpellCheckRecord { Kind = "save", Type = "Reflex", Probability = entryFailure, IsEntrySave = plan.IsEntry(reflex),
                SaveTypeMayRepeat = plan.HasRepeat(reflex) }
        };
        var combined = SpellDamageConditions.Create(caster, target, checks, components, false, plan.Direct, false, out var status);
        if (combined != null || status != "UnsupportedDeliveryOrSaveBranches")
            throw new Exception("separate Reflex saves must not share one damage multiplier");
        var direct = SpellDamageConditions.Create(caster, target, checks, components, false, new List<SavingThrowType> { reflex }, false, out _);
        if (direct?.SaveFailure != entryFailure || !Equals(checks[2].Data()["saveStage"], "entry")
            || !Equals(checks[2].Data()["saveTypeMayRepeat"], true))
            throw new Exception("the damage gate or diagnostics lost the actual entry event");
        var display = SpellDisplayEstimate.Read(new Dictionary<string, object> {
            { "directDamageNoAttackRoll", true },
            { "spellDamage", new Dictionary<string, object> {
                { "deliveryCount", 1 },
                { "terms", new List<Dictionary<string, object>> {
                    new Dictionary<string, object> { { "hpDamage", true }, { "halfIfSaved", true }, { "meanPerApplicationRaw", 10d } },
                    new Dictionary<string, object> { { "hpDamage", true }, { "branchCandidate", true }, { "meanPerApplicationRaw", 10d } }
                } }
            } }
        }, checks);
        if (Math.Abs(display.Damage - 8.25) > 1e-10 || display.ConditionalDamageTermsExcluded != 1)
            throw new Exception("the partial display used a follow-up probability for entry damage or included unknown branches");

        followUp.Type = will;
        plan = SpellSaveStages.Read(components);
        if (plan.HasRepeat(reflex) || !plan.CanUseAbilityDc(reflex) || plan.CanUseAbilityDc(will))
            throw new Exception("the follow-up's custom DC leaked to a different saving throw type");
        run.SavingThrowType = SavingThrowType.Unknown;
        plan = SpellSaveStages.Read(components);
        if (plan.IsEntry(will) || plan.CanUseAbilityDc(will))
            throw new Exception("a standalone custom action must not inherit the basic ability DC");
        run.SavingThrowType = reflex;
        followUp.Type = reflex;
        plan = SpellSaveStages.Read(new Kingmaker.Blueprints.BlueprintComponent[] { run, new AbilityEffectRunAction() });
        if (plan.IsEntry(reflex) || plan.CanUseAbilityDc(reflex))
            throw new Exception("a single entry cannot be inferred for multiple effect components");
        Console.WriteLine("PASS: repeated save types preserve distinct entry and action damage gates");
    }

    static void SpellSaveEventDcFlow()
    {
        var caster = new UnitEntityData();
        var other = new UnitEntityData();
        var ode = Add(caster, SavingThrowType.Will, 2);
        var staff = Add(caster, SavingThrowType.Will, 1);
        var robe = Add(caster, SavingThrowType.Fortitude, 2);
        Add(caster, SavingThrowType.Will, 9).Active = false;
        Add(caster, SavingThrowType.Fortitude, 10).Components[0].IsSubscribedOnEventBus = false;
        Add(other, SavingThrowType.Will, 5);

        const int abilityDc = 11;
        using (var audit = EffectAudit.Begin(caster, other, null, "spell"))
        {
            SpellSaveDcReader.ExcludeNonSource(caster, other);
            int will = SpellSaveDcReader.Effective(abilityDc, SpellSaveDcReader.Modifier(caster, SavingThrowType.Will));
            int fortitude = SpellSaveDcReader.Effective(will, SpellSaveDcReader.Modifier(caster, SavingThrowType.Fortitude));
            if (will != 14 || fortitude != 16 || SpellSaveDcReader.Modifier(caster, SavingThrowType.Reflex) != 0 ||
                SpellSaveDcReader.Modifier(other, SavingThrowType.Will) != 5 || SpellSaveDcReader.Modifier(null, SavingThrowType.Will) != 0)
                throw new Exception("saving throw DC ignored source, type, active state, stacking, or parent DC");
            var odds = D20SaveSequence.Compute(new D20RollModel(), 0, will, false, new D20RollModel(), 0, fortitude);
            double loss = SpellDamageMath.ExpectedLethalSaveHpLoss(1, odds.FirstFailure,
                odds.SecondFailureIfReached.Value, 30, 10);
            if (Math.Abs(odds.BothFailure - .4875) > 1e-10 || Math.Abs(loss - 16.25) > 1e-10)
                throw new Exception("event DC failed to reach conditional save odds and expected HP loss");
            if (SpellSaveDcReader.Modifier(caster, SavingThrowType.Will, new[] { (Kingmaker.Blueprints.BlueprintComponent)staff.Components[0].SourceBlueprintComponent }) != 1)
                throw new Exception("projected removal did not override the live bonus");
            if ((int)audit.Summary()["unresolvedRegistered"] != 0)
                throw new Exception("saving throw providers were discovered without an applied or ineligible decision");
        }

        ode.Active = false;
        staff.Components[0].IsSubscribedOnEventBus = false;
        if (SpellSaveDcReader.Modifier(caster, SavingThrowType.Will) != 0 ||
            SpellSaveDcReader.Modifier(caster, SavingThrowType.Fortitude) != 2 || !robe.Active ||
            SpellSaveDcReader.Effective((int?)null, 2).HasValue)
            throw new Exception("another preview reused expired save DC or promoted an unknown base DC");
        Console.WriteLine("PASS: active spell DC providers reach inherited save odds and HP loss");

        EntityFact Add(UnitEntityData owner, SavingThrowType type, int amount)
        {
            var fact = new EntityFact();
            fact.Components.Add(new EntityFactComponent {
                Fact = fact, SourceBlueprintComponent = new IncreaseCastersSavingThrowTypeDC { Type = type, BonusDC = amount }
            });
            owner.Facts.Entries.Add(fact);
            return fact;
        }
    }

    static void IndependentParticipantDiscovery()
    {
        var actor = new UnitEntityData { Body = new EquipmentBody() };
        var target = new UnitEntityData();
        var targetFact = new EntityFact();
        var targetBonus = new DamageBonusAgainstTarget();
        targetFact.Components.Add(new EntityFactComponent { Fact = targetFact, SourceBlueprintComponent = targetBonus });
        targetFact.Components.Add(new EntityFactComponent { Fact = targetFact, SourceBlueprintComponent = new UnregisteredTargetEffect() });
        targetFact.Components.Add(new EntityFactComponent { Fact = targetFact, SourceBlueprintComponent = new SavingThrowEffect() });
        target.Facts.Entries.Add(targetFact);
        var item = new ItemEntity { Id = "equipment" };
        var enchantment = new EntityFact();
        enchantment.Components.Add(new EntityFactComponent { Fact = enchantment, SourceBlueprintComponent = new WeaponGroupDamageBonusEquipment() });
        item.Facts.Add(enchantment);
        actor.Body.Slots.Add(new EquipmentSlot { Active = true, Item = item });

        try
        {
            Main.Settings = new AuditSettings { LocalDiagnostics = true };
            var diagnostic = Main.Diagnostics = new AuditDiagnostics();
            using (var audit = EffectAudit.Begin(actor, target, null, "spell"))
            {
                EffectAudit.Evaluate("targetDamage");
                var summary = audit.Summary();
                if ((bool)summary["diagnosticParticipantSurvey"] || actor.Facts.Reads != 0 || target.Facts.Reads != 0)
                    throw new Exception("standard diagnostics performed the extra participant scan");
            }
            Main.Settings.TraceCombatSources = true;
            using (var audit = EffectAudit.Begin(actor, target, null, "spell"))
            {
                EffectAudit.Evaluate("targetDamage");
                var summary = audit.Summary();
                if (!(bool)summary["diagnosticParticipantSurvey"] || (int)summary["outsideReaderRegistered"] != 2 ||
                    (int)summary["unresolvedRegistered"] != 0 || (int)summary["unregisteredSubscriptions"] != 3 ||
                    (bool)summary["partial"] || actor.Facts.Reads != 1 || target.Facts.Reads != 1)
                    throw new Exception("independent survey did not find unread facts and equipment without downgrading display");
            }
            if (!diagnostic.Events.Any(e => Equals(e["reason"], "UnregisteredSubscription/target") && ReferenceEquals(e["source"], targetFact)) ||
                diagnostic.Events.Count(e => Equals(e["reason"], "RegisteredCandidateOutsideReader")) != 2)
                throw new Exception("independent discovery did not identify source and role in the effect log");
            if (!diagnostic.Events.Any(e => Equals(e["stage"], typeof(RuleSavingThrow).FullName) && Equals(e["reason"], "UnregisteredSubscription/target")) ||
                !diagnostic.Events.Any(e => Equals(e["stage"], typeof(RuleRollD20).FullName) && Equals(e["reason"], "UnregisteredSubscription/target")))
                throw new Exception("saving throw and d20 initiator subscriptions on the spell target were lost");

            using (var audit = EffectAudit.Begin(actor, target, null, "spell"))
            {
                ActiveEffectIndex.Read(target);
                EffectAudit.UseCompletedValue("weapon-group-damage");
                var summary = audit.Summary();
                if ((int)summary["unevaluatedRegistered"] != 1 || (int)summary["outsideReaderRegistered"] != 0 || (bool)summary["partial"])
                    throw new Exception("unvisited stage and completed materialized value were not distinguished from missing decisions");
                EffectAudit.Evaluate("targetDamage");
                summary = audit.Summary();
                if ((int)summary["unresolvedRegistered"] != 1 || !(bool)summary["partial"])
                    throw new Exception("an evaluated stage with an unresolved candidate must still report partial coverage");
            }
        }
        finally
        {
            Main.Settings = null;
            Main.Diagnostics = null;
        }
        Console.WriteLine("PASS: opt-in candidate discovery finds unread target facts and equipped handlers without altering preview quality");
    }

    static void DistinctUnregisteredSources()
    {
        var actor = new UnitEntityData { Body = new EquipmentBody() };
        var target = new UnitEntityData();
        var item = new ItemEntity { Id = "item-with-unsupported-enchantment" };
        var slot = new EquipmentSlot { Active = true, Item = item };
        actor.Body.Slots.Add(slot);
        var feat = AddEffect(new EntityFact());
        // Multiple component instances on one fact represent one diagnostic source.
        feat.Components.Add(new InitiatorRuntime { Fact = feat, SourceBlueprintComponent = new object() });
        var buff = AddEffect(new EntityFact());
        var enchantment = AddEffect(new ItemEnchantment { Owner = item });
        item.Facts.Add(enchantment);
        actor.Facts.Entries.Add(feat);
        actor.Facts.Entries.Add(buff);
        try
        {
            Main.Settings = new AuditSettings { LocalDiagnostics = true, TraceCombatSources = true };
            var diagnostic = Main.Diagnostics = new AuditDiagnostics();
            var samples = Survey();
            if (samples.Length != 3 || !samples.Any(row => ReferenceEquals(row["exampleSource"], feat)) ||
                !samples.Any(row => ReferenceEquals(row["exampleSource"], buff)) ||
                !samples.Any(row => ReferenceEquals(row["exampleSource"], enchantment) && Equals(row["sourceItemInstanceId"], item.Id)))
                throw new Exception("unregistered handler must retain each active fact and owning item");
            if (diagnostic.Events.Count != 3 ||
                !diagnostic.Events.Any(row => ReferenceEquals(row["source"], enchantment) && Equals(row["sourceItemInstanceId"], item.Id)))
                throw new Exception("effect-skipped must include both unit sources and the equipped source once");

            buff.Active = false;
            var replacement = new ItemEntity { Id = "replacement-item" };
            var replacementEnchantment = AddEffect(new ItemEnchantment { Owner = replacement });
            replacement.Facts.Add(replacementEnchantment);
            slot.Item = replacement;
            samples = Survey();
            if (samples.Length != 2 || !samples.Any(row => ReferenceEquals(row["exampleSource"], replacementEnchantment) &&
                Equals(row["sourceItemInstanceId"], replacement.Id)) ||
                samples.Any(row => ReferenceEquals(row["exampleSource"], buff) || ReferenceEquals(row["exampleSource"], enchantment)))
                throw new Exception("fresh preview must report the replacement and active sources");

            for (int i = 0; i < 46; i++) actor.Facts.Entries.Add(AddEffect(new EntityFact()));
            if (Survey().Length != 48) throw new Exception("samples at the budget must still be reported");
            actor.Facts.Entries.Add(AddEffect(new EntityFact()));
            if (Survey(truncated: true).Length != 48) throw new Exception("source budget must bound the payload");

            Main.Settings.TraceCombatSources = false;
            using var audit = EffectAudit.Begin(actor, target, null, "spell");
            ActiveEffectIndex.Read(actor);
            var standard = audit.Summary();
            if (standard.ContainsKey("unregisteredSamples") || (int)standard["unregisteredSubscriptions"] != 1 ||
                (bool)standard["partial"] || (bool)standard["diagnosticParticipantSurvey"])
                throw new Exception("standard diagnostics must keep the count and avoid detailed discovery");
        }
        finally
        {
            Main.Settings = null;
            Main.Diagnostics = null;
        }
        Console.WriteLine("PASS: unregistered subscriptions retain distinct active facts, item ownership, and bounded detailed samples");

        Dictionary<string, object>[] Survey(bool truncated = false)
        {
            using var audit = EffectAudit.Begin(actor, target, null, "spell");
            var summary = audit.Summary();
            if ((int)summary["unregisteredSubscriptions"] != 1 || (bool)summary["partial"] ||
                !Equals(summary["unregisteredSamplesTruncated"], truncated))
                throw new Exception("distinct sources must preserve the handler count and preview quality");
            return (Dictionary<string, object>[])summary["unregisteredSamples"];
        }

        static EntityFact AddEffect(EntityFact fact)
        {
            fact.Components.Add(new InitiatorRuntime { Fact = fact, SourceBlueprintComponent = new object() });
            return fact;
        }
    }

    static void NearbyTeamworkFlow()
    {
        var actor = new UnitEntityData();
        var feature = new Kingmaker.Blueprints.Facts.BlueprintUnitFact();
        var first = new UnitEntityData { Position = 10.Feet().Meters };
        var second = new UnitEntityData { Position = 11.Feet().Meters };
        var hostile = new UnitEntityData { Enemy = true };
        first.Facts.Entries.Add(new EntityFact { Blueprint = feature, Active = false });
        second.Facts.Entries.Add(new EntityFact { Blueprint = feature });
        hostile.Facts.Entries.Add(new EntityFact { Blueprint = feature });
        var areas = Kingmaker.Designers.GameHelper.Units;
        areas.AddRange(new[] { actor, hostile, first, second });
        try
        {
            Check(9, feature, EffectDisposition.Ineligible, 0, null);
            Check(10, feature, EffectDisposition.Applied, 2, first);
            Check(11, feature, EffectDisposition.Applied, 2, first);
            first.Blocked = true;
            Check(11, feature, EffectDisposition.Applied, 2, second);
            second.State.Dead = true;
            Check(11, feature, EffectDisposition.Ineligible, 0, null);
            first.Blocked = false;
            first.State.Features.IsUntargetable = true;
            Check(11, feature, EffectDisposition.Ineligible, 0, null);
            first.State.Features.IsUntargetable = false;
            first.Facts.Entries.Clear();
            Check(11, feature, EffectDisposition.Ineligible, 0, null);
            actor.State.Features.SoloTactics = true;
            Check(11, null, EffectDisposition.Applied, 2, first);
            first.Position = 12.Feet().Meters;
            Check(11, feature, EffectDisposition.Ineligible, 0, null);
            first.Position = 11.Feet().Meters;
            Kingmaker.Designers.GameHelper.Unavailable = true;
            Check(11, feature, EffectDisposition.ReadFailed, 0, null);
            Kingmaker.Designers.GameHelper.Unavailable = false;

            int queries = Kingmaker.Designers.GameHelper.Queries;
            using (NearbyTeamworkReader.Begin())
            {
                Check(11, feature, EffectDisposition.Applied, 2, first);
                Check(11, feature, EffectDisposition.Applied, 2, first);
                if (Kingmaker.Designers.GameHelper.Queries != queries + 1)
                    throw new Exception("multi-target preview must reuse this geometry query only within the batch");
            }
            first.Blocked = true;
            using (NearbyTeamworkReader.Begin())
                Check(11, feature, EffectDisposition.Ineligible, 0, null);
        }
        finally { areas.Clear(); }
        Console.WriteLine("PASS: teamwork inputs reach the SR chance with range, visibility, eligibility and per-batch freshness");

        void Check(int radius, object reference, EffectDisposition expected, int bonus, UnitEntityData ally)
        {
            var actual = NearbyTeamworkReader.Read(actor, radius, reference, out var witness);
            if (actual.Status != expected || actual.Delta != bonus || !ReferenceEquals(witness, ally) ||
                Math.Abs(SpellPreviewMath.ResistancePass(14 + actual.Delta, 27) - (bonus == 2 ? .5 : .4)) > 1e-9)
                throw new Exception("current teamwork eligibility must affect the SR result exactly once");
        }
    }

    static void AttackAbilityFlow()
    {
        var actor = new UnitEntityData();
        actor.AbilityModifiers["Dexterity"] = 6;
        var feat = new EntityFact { Blueprint = new Kingmaker.Blueprints.Facts.BlueprintUnitFact() };
        var replacement = new Kingmaker.UnitLogic.FactLogic.WeaponTrainingAttackStatReplacement {
            ReplacementStat = Kingmaker.EntitySystem.Stats.StatType.Dexterity };
        var component = new EntityFactComponent { Fact = feat, SourceBlueprintComponent = replacement };
        feat.Components.Add(component);
        actor.Facts.Entries.Add(feat);
        var trained = new ItemEntityWeapon();
        var untrained = new ItemEntityWeapon();
        actor.Training.Ranks[trained] = 2;

        void Check(ItemEntityWeapon weapon, int initial, int expected, EffectDisposition status, bool locked = false)
        {
            using var audit = EffectAudit.Begin(actor, null, null, "test");
            int ability = initial;
            foreach (var entry in ActiveEffectIndex.Read(actor))
                if (entry.IsSubscribedOnEventBus)
                    AttackAbilityReader.TryApply(actor, weapon, entry.Fact, entry.SourceBlueprintComponent, ref ability, null, locked);
            var summary = audit.Summary();
            if (ability != expected || (int)summary["unresolvedRegistered"] != 0 ||
                (int)summary["unregisteredSubscriptions"] != 0 || !summary.ContainsKey(status.ToString()))
                throw new Exception("attack ability did not resolve for the selected weapon and current stats");
        }

        Check(trained, 3, 6, EffectDisposition.Applied);
        Check(untrained, 3, 3, EffectDisposition.Ineligible);
        Check(trained, 7, 7, EffectDisposition.Suppressed);
        Check(trained, 3, 3, EffectDisposition.Suppressed, locked: true);
        Check(trained, 6, 6, EffectDisposition.Applied);
        actor.Training.Ranks[trained] = 0;
        Check(trained, 3, 3, EffectDisposition.Ineligible);
        actor.Training.Ranks[trained] = 2;
        if (!AttackAbilityReader.CanUseTrainingForFinesse(actor, trained, feat.Blueprint) ||
            AttackAbilityReader.CanUseTrainingForFinesse(actor, untrained, feat.Blueprint) ||
            AttackAbilityReader.CanUseTrainingForFinesse(actor, trained, new Kingmaker.Blueprints.Facts.BlueprintUnitFact()))
            throw new Exception("training substitution for a finesse condition must require both the fact and the chosen weapon rank");
        actor.AbilityModifiers.Clear();
        Check(trained, 3, 3, EffectDisposition.ReadFailed);

        component.SourceBlueprintComponent = new Kingmaker.UnitLogic.FactLogic.AttackStatReplacement {
            ReplacementStat = Kingmaker.EntitySystem.Stats.StatType.Dexterity,
            SubCategory = Kingmaker.Enums.WeaponSubCategory.Finessable };
        actor.AbilityModifiers["Dexterity"] = 6;
        untrained.Blueprint.Category = Kingmaker.Enums.WeaponCategory.Rapier;
        Check(untrained, 3, 6, EffectDisposition.Applied);
        var type = new WeaponType();
        untrained.Blueprint.Type = type;
        component.SourceBlueprintComponent = new Kingmaker.UnitLogic.FactLogic.AttackStatReplacement {
            ReplacementStat = Kingmaker.EntitySystem.Stats.StatType.Dexterity,
            CheckWeaponTypes = true, WeaponTypes = new[] { type } };
        Check(untrained, 3, 6, EffectDisposition.Applied);
        Check(trained, 3, 3, EffectDisposition.Ineligible);
        Console.WriteLine("PASS: ordinary and training-based attack ability replacement, weapon changes and finesse requirements");
    }

    static void WeaponDamageAbilityFlow()
    {
        var naturalActor = new UnitEntityData { Body = new EquipmentBody() };
        naturalActor.AbilityModifiers["Strength"] = 17;
        var bite = new ItemEntityWeapon { Wielder = naturalActor };
        bite.Blueprint.IsNatural = true;
        naturalActor.Body.PrimaryHand = new EquipmentSlot { Active = true, Item = bite };
        naturalActor.Body.SecondaryHand = new EquipmentSlot { Active = false, Unavailable = true };
        var emptyHand = new ItemEntityWeapon { Wielder = naturalActor, TypeLoaded = false };
        emptyHand.Blueprint.IsNatural = emptyHand.Blueprint.IsUnarmed = true;
        naturalActor.Body.EmptyHandWeapon = emptyHand;
        using (var audit = EffectAudit.Begin(naturalActor, null, bite, "weapon"))
        {
            if (WeaponDamageAbilityReader.Add(naturalActor, bite, 36, false, null) != 61)
                throw new Exception("inactive unreadable hand and cached empty hand must preserve sole-natural Strength x1.5");
        }
        naturalActor.Body.SecondaryHand.Active = true;
        using (var audit = EffectAudit.Begin(naturalActor, null, bite, "weapon"))
        {
            if (WeaponDamageAbilityReader.Add(naturalActor, bite, 36, false, null) != 53 || !(bool)audit.Summary()["partial"])
                throw new Exception("active unknown secondary weapon must retain partial natural damage");
        }

        var actor = new UnitEntityData { Body = new EquipmentBody() };
        actor.AbilityModifiers["Strength"] = 3;
        actor.AbilityModifiers["Dexterity"] = 7;
        var weapon = new ItemEntityWeapon { Wielder = actor };
        weapon.Blueprint.Category = WeaponCategory.Rapier;
        actor.Body.PrimaryHand = new EquipmentSlot { Active = true, Item = weapon };
        actor.Body.Slots.Add(actor.Body.PrimaryHand);
        var tunable = new WeaponTypeDamageStatReplacement { Stat = StatType.Dexterity, Category = WeaponCategory.Rapier };
        var feature = Source(new EntityFact(), tunable);
        actor.Facts.Entries.Add(feature);

        EntityFact Source(EntityFact fact, object component)
        {
            fact.Components.Add(new EntityFactComponent { Fact = fact, SourceBlueprintComponent = component });
            return fact;
        }

        void Check(ItemEntityWeapon selected, int expected, bool twoHands = false, bool partial = false)
        {
            using var audit = EffectAudit.Begin(actor, null, selected, "weapon");
            const int otherFlatDamage = 4;
            int result = WeaponDamageAbilityReader.Add(actor, selected, otherFlatDamage, twoHands, null);
            var damage = new DamageTerm(1, 6, result, true);
            var summary = audit.Summary();
            if (damage.Bonus != expected || (int)summary["unresolvedRegistered"] != 0 || (bool)summary["partial"] != partial)
                throw new Exception($"weapon damage ability failed to reach formula: expected {expected}, got {damage.Bonus}, partial {summary["partial"]}");
        }

        Check(weapon, 11);
        Check(weapon, 11, twoHands: true);
        tunable.TwoHandedBonus = true;
        Check(weapon, 14, twoHands: true);
        tunable.Category = WeaponCategory.Other;
        Check(weapon, 8, twoHands: true);
        feature.Active = false;

        var newWeapon = new ItemEntityWeapon { Wielder = actor };
        var agile = Source(new ItemEnchantment { Owner = newWeapon }, new WeaponDamageStatReplacement { Stat = StatType.Dexterity, RequiresFinesse = true });
        newWeapon.Facts.Add(agile);
        actor.Body.PrimaryHand.Item = newWeapon;
        Check(newWeapon, 7);
        actor.State.Features.WeaponFinesse = true;
        Check(newWeapon, 11, twoHands: true);
        agile.Components[0].IsSubscribedOnEventBus = false;
        Check(newWeapon, 7);
        agile.Components[0].IsSubscribedOnEventBus = true;
        actor.AbilityModifiers["Dexterity"] = 2;
        Check(newWeapon, 7);
        actor.AbilityModifiers["Dexterity"] = 7;

        actor.Body.SecondaryHand = new EquipmentSlot { Active = true, Item = newWeapon };
        actor.Body.Slots.Add(actor.Body.SecondaryHand);
        actor.Body.PrimaryHand.Item = weapon;
        actor.Facts.Entries.Add(Source(new EntityFact(), new TwoWeaponFightingDamagePenalty()));
        Check(newWeapon, 7);
        actor.State.Features.DoubleSlice = true;
        Check(newWeapon, 11);

        var bow = new ItemEntityWeapon { Wielder = actor };
        bow.Blueprint.Category = WeaponCategory.Longbow;
        bow.Blueprint.Type.AttackType = AttackType.Ranged;
        Check(bow, 4);
        actor.AbilityModifiers["Strength"] = -3;
        Check(bow, 1);
        bow.Facts.Add(Source(new ItemEnchantment { Owner = bow }, new WeaponDamageMultiplierStatReplacement { Stat = StatType.Strength, Multiplier = 2 }));
        Check(bow, 1);
        actor.AbilityModifiers["Strength"] = 3;
        Check(bow, 10);

        var amulet = new ItemEntity { Wielder = actor };
        amulet.Facts.Add(Source(new ItemEnchantment { Owner = amulet }, new EquipmentWeaponTypeDamageStatReplacement {
            Stat = StatType.Dexterity, Category = WeaponCategory.Rapier, RequiresFinesse = true }));
        var equipmentSlot = new EquipmentSlot { Active = true, Item = amulet };
        actor.Body.Slots.Add(equipmentSlot);
        Check(weapon, 11);
        equipmentSlot.Item = null;
        Check(weapon, 7);

        var training = Source(new EntityFact(), new Kingmaker.WeaponTrainingDamageBonusStatReplacement { ReplacementStat = StatType.Dexterity });
        actor.Facts.Entries.Add(training);
        Check(weapon, 7);
        actor.Training.Ranks[weapon] = 1;
        Check(weapon, 14, twoHands: true);
        training.Active = false;
        var mythic = Source(new EntityFact(), new AnyWeaponDamageStatReplacement { Stat = StatType.Dexterity,
            OnlyMelee = true, CheckSubCategory = true, SubCategory = WeaponSubCategory.Finessable });
        actor.Facts.Entries.Add(mythic);
        Check(weapon, 14, twoHands: true);
        Check(bow, 10);
        mythic.Active = false;

        amulet.Facts.Clear();
        amulet.Facts.Add(Source(new ItemEnchantment { Owner = amulet }, new NaturalDamageStatReplacement { Stat = StatType.Dexterity }));
        equipmentSlot.Item = amulet;
        weapon.Blueprint.IsNatural = true;
        actor.Body.SecondaryHand.Item = null;
        Check(weapon, 11);
        equipmentSlot.Item = null;
        Check(weapon, 8);
        weapon.Blueprint.IsNatural = false;

        var grace = new Feature { Param = WeaponCategory.Rapier };
        actor.Facts.Entries.Add(Source(grace, new DamageGrace()));
        Check(weapon, 11);
        grace.Param = WeaponCategory.Other;
        Check(weapon, 7);
        grace.Param = WeaponCategory.Rapier;
        actor.AbilityModifiers["Dexterity"] = 2;
        Check(weapon, 7);
        actor.AbilityModifiers["Dexterity"] = 7;
        actor.Body.SecondaryHand.Item = newWeapon;
        Check(weapon, 7);

        var shield = new ItemEntityShield { WeaponComponent = newWeapon };
        var shieldType = new BlueprintShieldType { ProficiencyGroup = ArmorProficiencyGroup.Buckler };
        shield.Blueprint.Armor = new TestArmorBlueprint { Type = shieldType };
        actor.Body.SecondaryHand.Item = shield;
        Check(weapon, 11);
        if (WeaponHandState.MatchesDamageParameters(actor, newWeapon, true, true) != false)
            throw new Exception("carrying a buckler alone does not count as using two weapons");
        shieldType.ProficiencyGroup = ArmorProficiencyGroup.HeavyShield;
        Check(weapon, 7);
        actor.Body.HandsAreEnabled = false;
        Check(weapon, 11);
        actor.Body.HandsAreEnabled = true;
        actor.Body.IsPolymorphed = true;
        Check(weapon, 11);
        actor.Body.IsPolymorphKeepSlots = true;
        Check(weapon, 7);
        actor.Body.IsPolymorphed = false;

        shieldType.ProficiencyGroup = ArmorProficiencyGroup.Buckler;
        string beforeBash = WeaponHandState.Read(actor).Stamp;
        actor.State.Features.ShieldBash = true;
        if (WeaponHandState.Read(actor).Stamp == beforeBash)
            throw new Exception("changing the shield bash toggle must invalidate cached damage");
        actor.State.Features.DoubleSlice = false;
        Check(weapon, 7);
        Check(newWeapon, 7);
        if (WeaponHandState.MatchesDamageParameters(actor, newWeapon, true, true) != true ||
            WeaponHandState.MatchesDamageParameters(actor, weapon, true, true) != false)
            throw new Exception("offhand-only weapon damage selects the shield bash, not the main-hand attack");
        weapon.TypeLoaded = false;
        Check(newWeapon, 11, partial: true);
        weapon.TypeLoaded = true;
        actor.State.Features.DoubleSlice = true;
        Check(newWeapon, 11);
        actor.State.Features.DoubleSlice = false;

        var unarmed = new ItemEntityWeapon { Wielder = actor };
        unarmed.Blueprint.IsNatural = unarmed.Blueprint.IsUnarmed = true;
        actor.Body.EmptyHandWeapon = unarmed;
        actor.Body.PrimaryHand.FakeItem = unarmed;
        Check(newWeapon, 11);
        actor.State.Features.ImprovedUnarmedStrike = true;
        Check(newWeapon, 7);
        actor.Body.PrimaryHand.FakeItem = null;
        actor.State.Features.ShieldBash = false;

        weapon.Blueprint.Double = true;
        weapon.Second = newWeapon;
        actor.Body.SecondaryHand.Item = null;
        actor.Body.SecondaryHand.FakeItem = newWeapon;
        Check(weapon, 7);
        Check(newWeapon, 7);
        if (WeaponHandState.MatchesDamageParameters(actor, newWeapon, true, true) != true)
            throw new Exception("the second weapon of a double weapon can satisfy both damage filters");
        actor.Body.SecondaryHand.FakeItem = null;
        Check(newWeapon, 11);
        weapon.Blueprint.Double = false;

        actor.Body.SecondaryHand.Item = shield;
        shield.Blueprint.Armor = null;
        Check(weapon, 7, partial: true);
        actor.Body.SecondaryHand.Item = null;
        actor.Body.SecondaryHand.Unavailable = true;
        Check(weapon, 7, partial: true);
        using (var audit = EffectAudit.Begin(actor, null, weapon, "weapon"))
        {
            WeaponDamageAbilityReader.Add(actor, weapon, 4, false, null);
            WeaponDamageAbilityReader.UseCompletedValue();
            var summary = audit.Summary();
            if ((bool)summary["partial"] || (int)summary["decisions"] != 0 ||
                !((string[])summary["completedValueStages"]).Contains("weapon-damage-ability"))
                throw new Exception("completed damage must supersede only the unused damage ability estimate");
            EffectAudit.Skip(null, null, "defense", "DefenseUnavailable");
            if (!(bool)audit.Summary()["partial"])
                throw new Exception("completed damage must preserve partial defense status");
        }
        Console.WriteLine("PASS: current feat and gear inputs reach the weapon damage formula, with partial unsupported handling");
    }

    static void FullAttackFlow()
    {
        FullAttackReader.Clear();
        var actor = new UnitEntityData { Body = new EquipmentBody(), Distance = 1, View = new() };
        var target = new UnitEntityData { View = new() };
        actor.Stats.Reach.Value = 5;
        var main = new ItemEntityWeapon { Id = "main", Wielder = actor };
        var offhand = new ItemEntityWeapon { Id = "off", Wielder = actor };
        var bite = new ItemEntityWeapon { Id = "bite", Wielder = actor };
        main.Blueprint.AttackRange = 10.Feet();
        offhand.Blueprint.AttackRange = 5.Feet();
        offhand.Blueprint.IsLight = true;
        bite.Blueprint.AttackRange = 5.Feet();
        bite.Blueprint.IsNatural = true;
        actor.Body.PrimaryHand = new EquipmentSlot { Active = true, Item = main };
        actor.Body.SecondaryHand = new EquipmentSlot { Active = true, Item = offhand };
        var limbSlot = new EquipmentSlot { Active = true, Item = bite };
        actor.Body.AdditionalLimbs.Add(limbSlot);
        var handRule = new RuleCalculateAttacksCount { Initiator = actor };
        handRule.Result.PrimaryHand.PenalizedAttacks = 3;
        handRule.Result.PrimaryHand.FlawlessAttacks = true;
        handRule.Result.SecondaryHand.PenalizedAttacks = 2;
        var limbRule = new RuleCalculateAttacksCountLimbs { Initiator = actor };
        limbRule.Slots.Add(limbSlot);
        limbRule.AttacksCounts.Add(new RuleCalculateAttacksCount.AttacksCount { MainAttacks = 2 });
        if (!FullAttackReader.Observe(handRule, 100)) throw new Exception("base iteratives must be read even without bonus attacks");
        var groups = FullAttackReader.Read(actor, target, 105, out var partial);
        if (groups?.Length != 3 || partial != "FullAttackLimbCountsUnavailable" || groups[2].Penalties.Length != 1)
            throw new Exception("both completed hands and provisional natural limb must remain visible before the limb observer");
        FullAttackReader.Observe(limbRule, 110);
        groups = FullAttackReader.Read(actor, target, 115, out partial);
        if (groups?.Length != 3 || partial != null || !groups[0].Penalties.SequenceEqual(new[] { 0, 4, 8 }) ||
            !groups[0].Positions.SequenceEqual(new[] { 0, 2, 4 }) || !groups[1].Positions.SequenceEqual(new[] { 1, 3 }) ||
            !groups[2].Positions.SequenceEqual(new[] { 5, 6 }))
            throw new Exception("completed hand and limb counts must produce the native ordered rows");
        actor.Distance = 2;
        groups = FullAttackReader.Read(actor, target, 120, out partial);
        if (groups?.Length != 1 || groups[0].Weapon != main || groups[0].Positions[1] != 2)
            throw new Exception("shorter weapons must be excluded without reassigning native positions");
        actor.Distance = 1;
        limbSlot.Item = offhand;
        if (FullAttackReader.Read(actor, target, 125, out partial)?.Length != 2 || partial != "FullAttackLimbCountsUnavailable")
            throw new Exception("a changed limb weapon must not reuse the old completed limb count");
        if (FullAttackReader.Read(actor, target, 1700, out partial) != null || partial != "FullAttackHandCountsUnavailable")
            throw new Exception("expired observations must fall back with a plan diagnostic");
        FullAttackReader.Clear();

        var archer = new UnitEntityData { Body = new EquipmentBody(), TestExtraAttacks = 2 };
        archer.Stats.BaseAttackBonus.Value = 20;
        var bow = new ItemEntityWeapon { Id = "bow" };
        bow.Blueprint.Type.AttackType = AttackType.Ranged;
        bow.Blueprint.IsTwoHanded = true;
        archer.Body.PrimaryHand = new EquipmentSlot { Active = true, Item = bow };
        archer.Body.SecondaryHand = new EquipmentSlot { Active = false };
        var inconsistent = new RuleCalculateAttacksCount { Initiator = archer };
        inconsistent.Result.PrimaryHand.MainAttacks = 3;
        inconsistent.Result.PrimaryHand.PenalizedAttacks = 3;
        FullAttackReader.Observe(inconsistent, 100);
        if (!FullAttackReader.ReadPrimaryPattern(archer, bow, 101).SequenceEqual(new[] {0, 0, 0, 5, 10, 15}))
            throw new Exception("a conflicted but fully understood ranged attack pattern keeps the active-rules penalty order");
        inconsistent.Result.PrimaryHand.FlawlessAttacks = true;
        FullAttackReader.Observe(inconsistent, 102);
        if (!FullAttackReader.ReadPrimaryPattern(archer, bow, 103).SequenceEqual(new[] {0, 0, 0, 0, 4, 8}))
            throw new Exception("a distinct native penalty rule must not be overwritten");
        FullAttackReader.Clear();

        var feat = new EntityFact();
        var attackPenalty = new TwoWeaponFightingAttackPenalty();
        feat.Components.Add(new EntityFactComponent { Fact = feat, SourceBlueprintComponent = attackPenalty });
        actor.Facts.Entries.Add(feat);
        void Penalty(ItemEntityWeapon weapon, bool full, int expected)
        {
            using var audit = EffectAudit.Begin(actor, target, weapon, "weapon");
            ActiveEffectIndex.Read(actor);
            if (!TwoWeaponAttackReader.TryRead(actor, weapon, full, feat, attackPenalty, out int value) || value != expected ||
                (int)audit.Summary()["unresolvedRegistered"] != 0)
                throw new Exception($"two-weapon attack penalty expected {expected}, got {value}");
        }
        Penalty(main, true, -4);
        Penalty(offhand, true, -8);
        Penalty(bite, true, 0);
        Penalty(offhand, false, 0);
        feat.Rank = 2;
        Penalty(offhand, true, -2);
        offhand.Blueprint.IsLight = false;
        Penalty(main, true, -4);
        actor.State.Features.EffortlessDualWielding = true;
        actor.Training.Ranks[offhand] = 1;
        Penalty(main, true, -2);
        var mythic = new Kingmaker.Blueprints.Facts.BlueprintUnitFact();
        attackPenalty.MythicBlueprint = mythic;
        actor.Facts.Entries.Add(new EntityFact { Blueprint = mythic });
        Penalty(main, true, 0);
        offhand.IsShield = true;
        actor.State.AdditionalFeatures.ShieldMaster = true;
        feat.Rank = 1;
        Penalty(offhand, true, 0);
        Console.WriteLine("PASS: native hands, natural limbs, reach, stale counts and active two-weapon attack rules");
    }

    static void FavoredEnemyFlow()
    {
        var marker = new Kingmaker.Blueprints.Facts.BlueprintUnitFact();
        var target = new UnitEntityData();
        target.Facts.Entries.Add(new EntityFact { Active = false, Blueprint = marker });
        var actor = new UnitEntityData();
        var giverA = new UnitEntityData();
        var giverB = new UnitEntityData();
        var own = Register(actor, 6);
        Register(actor, 2);
        var first = Register(giverA, 5);
        Register(giverB, 4);
        actor.Master = giverA;
        AddShare(giverA, half: true);
        AddShare(giverA, half: true, pet: true);
        AddShare(giverB, half: false);

        Kingmaker.UnitLogic.Parts.UnitPartFavoredEnemy.FavoredEntry Register(UnitEntityData unit, int bonus)
        {
            var entry = new Kingmaker.UnitLogic.Parts.UnitPartFavoredEnemy.FavoredEntry {
                Source = new EntityFact(), CheckedFeatures = new[] { marker }, Bonus = bonus };
            unit.FavoredEnemies.Entries.Add(entry);
            return entry;
        }

        void AddShare(UnitEntityData giver, bool half, bool pet = false)
        {
            var fact = new EntityFact { MaybeContext = new Kingmaker.UnitLogic.MechanicsContext { MaybeCaster = giver } };
            fact.Components.Add(new EntityFactComponent { Fact = fact,
                SourceBlueprintComponent = new ShareFavoredEnemies { ToPet = pet, Half = half } });
            actor.Facts.Entries.Add(fact);
        }

        void Check(UnitEntityData defender, int expectedAttack, int expectedDamage)
        {
            using var audit = EffectAudit.Begin(actor, defender, null, "test");
            var favored = FavoredEnemyReader.Read(actor, defender);
            favored.Report(null, damage: true);
            var notes = audit.Summary();
            if (favored.Attack != expectedAttack || favored.Damage != expectedDamage ||
                (int)notes["unresolvedRegistered"] != 0 || (int)notes["unregisteredSubscriptions"] != 0)
                throw new Exception("favored enemy did not preserve distinct attack and damage rules");
        }

        Check(target, 6, 12);
        Check(new UnitEntityData(), 0, 0);
        actor.Stats.AdditionalDamage.Modifiers.Add(new Kingmaker.EntitySystem.Stats.Modifier {
            Source = first.Source, ModValue = 2, ModDescriptor = Kingmaker.Enums.ModifierDescriptor.FavoredEnemy });
        Check(target, 6, 10);
        first.Bonus = 15;
        own.Bonus = 1;
        Check(target, 7, 13);
        AddShare(giverA, half: false);
        Check(target, 15, 28);
        Console.WriteLine("PASS: favored enemy selection, shared damage deduplication and provider changes");
    }

    static void EquippedGroupFlow()
    {
        var wearer = new UnitEntityData { Body = new EquipmentBody() };
        var item = new ItemEntity { Id = "armor" };
        var enchantment = new EntityFact();
        var attack = new EntityFactComponent { Fact = enchantment, SourceBlueprintComponentName = "bow-attack",
            SourceBlueprintComponent = new WeaponGroupAttackBonusEquipment {
                WeaponGroup = WeaponFighterGroup.Bows, AttackBonus = 2, Descriptor = Kingmaker.Enums.ModifierDescriptor.UntypedStackable } };
        enchantment.Components.Add(attack);
        enchantment.Components.Add(new EntityFactComponent { Fact = enchantment, SourceBlueprintComponentName = "bow-damage",
            SourceBlueprintComponent = new WeaponGroupDamageBonusEquipment { WeaponGroup = WeaponFighterGroup.Bows, AttackBonus = 2 } });
        item.Facts.Add(enchantment);
        var primarySlot = new EquipmentSlot { Active = true, Item = item };
        var otherSlot = new EquipmentSlot { Active = true, Item = item };
        wearer.Body.Slots.Add(primarySlot);
        wearer.Body.Slots.Add(otherSlot);
        // A shared runtime reference can also appear in the unit fact inventory.
        wearer.Facts.Entries.Add(enchantment);

        string Check(WeaponFighterGroupFlags groups, int expectedAttack, int expectedDamage, int subscriptions)
        {
            using var audit = EffectAudit.Begin(wearer, null, null, "test");
            var modifiers = new List<ProjectedModifier>();
            WeaponGroupAttackReader.Append(wearer, groups, modifiers);
            int damage = WeaponGroupDamageReader.Add(wearer, groups, 10, null);
            var index = EquippedEffectIndex.Read(wearer);
            if (RuleBonusMath.Sum(modifiers) != expectedAttack || damage != expectedDamage)
                throw new Exception("equipment enchantment used the wrong weapon group or was applied twice");
            var summary = audit.Summary();
            if ((int)summary["discoveredSubscriptions"] != subscriptions || (int)summary["unresolvedRegistered"] != 0)
                throw new Exception("equipment effects were not discovered once per runtime component");
            return index.Stamp;
        }

        var equipped = Check(WeaponFighterGroupFlags.Bows, 2, 12, 2);
        Check(WeaponFighterGroupFlags.Close, 0, 10, 2);
        attack.IsSubscribedOnEventBus = false;
        var suppressed = Check(WeaponFighterGroupFlags.Bows, 0, 12, 1);
        if (suppressed == equipped) throw new Exception("subscription change did not invalidate the equipped effect stamp");
        attack.IsSubscribedOnEventBus = true;
        primarySlot.Active = otherSlot.Active = false;
        wearer.Facts.Entries.Clear();
        var unequipped = Check(WeaponFighterGroupFlags.Bows, 0, 10, 0);
        if (unequipped == equipped) throw new Exception("equipment change did not invalidate the stamp");
        primarySlot.Item = new ItemEntity { Id = "replacement-armor" };
        primarySlot.Active = true;
        if (Check(WeaponFighterGroupFlags.Bows, 0, 10, 0) == unequipped)
            throw new Exception("equipped item identity should be included even without enchantments");
        primarySlot.Item = item;
        for (int i = 0; i < 64; i++) wearer.Body.Slots.Add(new EquipmentSlot());
        using (var audit = EffectAudit.Begin(wearer, null, null, "test"))
        {
            int damage = WeaponGroupDamageReader.Add(wearer, WeaponFighterGroupFlags.Bows, 10, null);
            var summary = audit.Summary();
            if (damage != 12 || EquippedEffectIndex.Read(wearer).Complete ||
                !Equals(summary["partial"], true) || !Equals(summary["discoveryIncomplete"], true))
                throw new Exception("equipment discovery limits must preserve known damage and mark the preview partial");
        }
        Console.WriteLine("PASS: equipped group enchantments, duplicate references and equipment invalidation");
    }

    static void WeaponGroupAttackFlow()
    {
        const Kingmaker.Enums.ModifierDescriptor descriptor = Kingmaker.Enums.ModifierDescriptor.Competence;
        var actor = new UnitEntityData();
        var fact = new EntityFact { Rank = 2 };
        var rule = new WeaponGroupAttackBonus { WeaponGroup = WeaponFighterGroup.Close, AttackBonus = 3,
            Descriptor = descriptor, multiplyByContext = true, contextMultiplier = 2 };
        fact.Components.Add(new EntityFactComponent { Fact = fact, SourceBlueprintComponent = rule });
        actor.Facts.Entries.Add(fact);
        int Read(int existing, EffectDisposition status)
        {
            using var audit = EffectAudit.Begin(actor, null, null, "test");
            var modifiers = new List<ProjectedModifier> { new ProjectedModifier { Descriptor = (int)descriptor, Value = existing } };
            WeaponGroupAttackReader.Append(actor, WeaponFighterGroupFlags.Close, modifiers);
            var summary = audit.Summary();
            if (!summary.ContainsKey(status.ToString()) || (int)summary["unresolvedRegistered"] != 0)
                throw new Exception("weapon group attack coverage did not record the expected outcome");
            return RuleBonusMath.Sum(modifiers);
        }
        if (Read(9, EffectDisposition.Applied) != 12 || Read(15, EffectDisposition.Suppressed) != 15)
            throw new Exception("weapon group attack should combine rank and context, then compete with the event modifier");
        rule.contextMultiplier = null;
        if (Read(9, EffectDisposition.ReadFailed) != 9)
            throw new Exception("an unreadable attack effect must preserve the rest of the calculation");
        Console.WriteLine("PASS: weapon group attack context and event modifier stacking");
    }

    static void WeaponTrainingFlow()
    {
        var actor = new UnitEntityData();
        var natural = AddTraining(WeaponFighterGroup.Natural, 2);
        var close = AddTraining(WeaponFighterGroup.Close, 4);
        var stat = actor.Stats.AdditionalDamage;

        EntityFact AddTraining(WeaponFighterGroup group, int rank)
        {
            const Kingmaker.Enums.ModifierDescriptor descriptor = Kingmaker.Enums.ModifierDescriptor.WeaponTraining;
            var fact = new EntityFact { Rank = rank };
            fact.Components.Add(new EntityFactComponent { Fact = fact, SourceBlueprintComponent = new Kingmaker.UnitLogic.FactLogic.WeaponTraining() });
            fact.Components.Add(new EntityFactComponent { Fact = fact, SourceBlueprintComponent = new WeaponGroupAttackBonus {
                WeaponGroup = group, AttackBonus = 1, Descriptor = descriptor } });
            fact.Components.Add(new EntityFactComponent { Fact = fact, SourceBlueprintComponentName = "training-damage",
                SourceBlueprintComponent = new WeaponGroupDamageBonus {
                    WeaponGroup = group, DamageBonus = 1, AdditionalValue = 0, Descriptor = descriptor } });
            actor.Facts.Entries.Add(fact);
            return fact;
        }

        void Check(WeaponFighterGroupFlags group, int baseline, int attack, int damage, EffectDisposition? state = null)
        {
            using var audit = EffectAudit.Begin(actor, null, null, "test");
            var modifiers = new List<ProjectedModifier>();
            WeaponGroupAttackReader.Append(actor, group, modifiers);
            if (RuleBonusMath.Sum(modifiers) != attack || WeaponGroupDamageReader.Add(actor, group, baseline, null) != damage)
                throw new Exception("weapon training did not select the effective group bonus");
            var summary = audit.Summary();
            if ((int)summary["unresolvedRegistered"] != 0 || (int)summary["unregisteredSubscriptions"] != 0 ||
                state.HasValue && !summary.ContainsKey(state.Value.ToString()))
                throw new Exception("weapon training decision was not recorded");
        }

        Check(WeaponFighterGroupFlags.Natural | WeaponFighterGroupFlags.Close, 17, 4, 21, EffectDisposition.Suppressed);
        Check(WeaponFighterGroupFlags.Natural, 17, 2, 19);
        Check(WeaponFighterGroupFlags.Bows, 17, 0, 17, EffectDisposition.Ineligible);
        close.Rank = 2;
        Check(WeaponFighterGroupFlags.Natural | WeaponFighterGroupFlags.Close, 17, 2, 19, EffectDisposition.Suppressed);
        close.Rank = 4;
        stat.Modifiers.Add(new Kingmaker.EntitySystem.Stats.Modifier { Source = natural, SourceComponent = "training-damage",
            ModValue = 2, ModDescriptor = Kingmaker.Enums.ModifierDescriptor.WeaponTraining });
        Check(WeaponFighterGroupFlags.Natural | WeaponFighterGroupFlags.Close, 17, 4, 21);
        Check(WeaponFighterGroupFlags.Natural, 17, 2, 19, EffectDisposition.Included);
        stat.Modifiers.Add(new Kingmaker.EntitySystem.Stats.Modifier { Source = close, SourceComponent = "training-damage",
            ModValue = 4, ModDescriptor = Kingmaker.Enums.ModifierDescriptor.WeaponTraining });
        Check(WeaponFighterGroupFlags.Natural | WeaponFighterGroupFlags.Close, 17, 4, 21, EffectDisposition.Included);
        close.Rank = 5;
        Check(WeaponFighterGroupFlags.Natural | WeaponFighterGroupFlags.Close, 17, 5, 22, EffectDisposition.Applied);
        // Different descriptors can put larger and smaller values in this order.
        stat.Modifiers[0].ModDescriptor = Kingmaker.Enums.ModifierDescriptor.Competence;
        stat.Modifiers[0].ModValue = 7;
        stat.Modifiers[1].ModValue = 1;
        Check(WeaponFighterGroupFlags.Natural | WeaponFighterGroupFlags.Close, 17, 5, 25, EffectDisposition.Suppressed);
        // A descriptor alone cannot identify the original training callback.
        stat.Modifiers[0].Source = new EntityFact();
        stat.Modifiers[0].ModDescriptor = Kingmaker.Enums.ModifierDescriptor.WeaponTraining;
        Check(WeaponFighterGroupFlags.Natural | WeaponFighterGroupFlags.Close, 17, 5, 29, EffectDisposition.Applied);
        Console.WriteLine("PASS: overlapping groups, weapon swaps, rank changes and live training replacement");
    }

    static void WeaponGroupDamageFlow()
    {
        var actor = new UnitEntityData();
        var fact = new EntityFact();
        var bonus = new WeaponGroupDamageBonus { WeaponGroup = WeaponFighterGroup.Natural, DamageBonus = 2, AdditionalValue = 0 };
        var runtime = new EntityFactComponent { Fact = fact, SourceBlueprintComponent = bonus, SourceBlueprintComponentName = "group-damage" };
        fact.Components.Add(runtime);
        actor.Facts.Entries.Add(fact);
        var stat = actor.Stats.AdditionalDamage;
        // A different component on the same fact may contribute to a stat.
        stat.Modifiers.Add(new Kingmaker.EntitySystem.Stats.Modifier { Source = fact, SourceComponent = "different-component" });

        void Check(WeaponFighterGroupFlags group, int baseline, int expected, EffectDisposition status)
        {
            using var audit = EffectAudit.Begin(actor, null, null, "test");
            int damage = WeaponGroupDamageReader.Add(actor, group, baseline, null);
            if (damage != expected) throw new Exception("weapon group damage did not reach the weapon formula");
            var coverage = audit.Summary();
            if ((int)coverage["unresolvedRegistered"] != 0 || (int)coverage["unregisteredSubscriptions"] != 0 ||
                !coverage.ContainsKey(status.ToString()))
                throw new Exception("matching weapon group candidate was not resolved");
        }

        Check(WeaponFighterGroupFlags.Natural, 17, 19, EffectDisposition.Applied);
        Check(WeaponFighterGroupFlags.Bows, 17, 17, EffectDisposition.Ineligible);
        fact.Rank = 3;
        bonus.AdditionalValue = 1;
        Check(WeaponFighterGroupFlags.Natural | WeaponFighterGroupFlags.Close, 17, 24, EffectDisposition.Applied);
        stat.Modifiers.Add(new Kingmaker.EntitySystem.Stats.Modifier { Source = fact, SourceComponent = "group-damage", ModValue = 7 });
        Check(WeaponFighterGroupFlags.Natural, 17, 24, EffectDisposition.Included);
        stat.Modifiers[1].ModValue = 3;
        Check(WeaponFighterGroupFlags.Natural, 17, 27, EffectDisposition.Applied);
        stat.Modifiers.RemoveAt(1);
        bonus.AdditionalValue = null;
        Check(WeaponFighterGroupFlags.Natural, 17, 17, EffectDisposition.ReadFailed);
        bonus.AdditionalValue = 0;
        bonus.Descriptor = Kingmaker.Enums.ModifierDescriptor.Competence;
        fact.Rank = 1;
        stat.BaseValue = 1;
        stat.Value = 6;
        stat.Modifiers.Add(new Kingmaker.EntitySystem.Stats.Modifier {
            ModDescriptor = bonus.Descriptor, Source = new EntityFact(), SourceComponent = "competing-damage", ModValue = 5 });
        var changed = new Kingmaker.EntitySystem.Stats.Modifier {
            ModDescriptor = bonus.Descriptor, Source = new EntityFact(), SourceComponent = "weaker-damage", ModValue = 3 };
        stat.Modifiers.Add(changed);
        var original = WeaponGroupDamageReader.DamageStat(actor);
        Check(WeaponFighterGroupFlags.Natural, 17, 28, EffectDisposition.Applied);
        changed.ModValue = 4;
        var revised = WeaponGroupDamageReader.DamageStat(actor);
        if (original.Stamp == revised.Stamp || original.RawTotal != 9 || revised.RawTotal != 10)
            throw new Exception("damage input signature ignored a weaker typed bonus change");
        Check(WeaponFighterGroupFlags.Natural, 17, 29, EffectDisposition.Applied);
        Console.WriteLine("PASS: weapon group damage reaches the formula with rank, context, and source deduplication");
    }

    static void DistanceDamageFlow()
    {
        var actor = new UnitEntityData { Corpulence = .5f };
        var target = new UnitEntityData { Corpulence = 1.5f, Distance = 11 };
        actor.Stats.AdditionalDamage.Value = 2;
        var fact = new EntityFact();
        var effect = new Kingmaker.Designers.Mechanics.Facts.DistanceDamageBonus
            { Range = new Kingmaker.Utility.Feet { Meters = 9 }, DamageBonus = 3 };
        var runtime = new EntityFactComponent { Fact = fact, SourceBlueprintComponent = effect };
        fact.Components.Add(runtime);
        actor.Facts.Entries.Add(fact);

        void Check(bool ranged, int distanceDelta, int rayDelta, bool partial = false)
        {
            using var audit = EffectAudit.Begin(actor, target, null, "test");
            int weapon = AttackEffectReader.WeaponDamageBonus(actor, target, ranged, 5, null);
            int? ray = 5;
            int applied = AttackEffectReader.ApplyRayBonus(actor, target, ref ray, null);
            var weaponMean = DamageMath.Summarize(new[] { new DamageTerm(1, 6, weapon, true) }, 1).Mean;
            var rayMean = SpellDamageMath.Mean(1, 6, ray.Value);
            if (Math.Abs(weaponMean - (8.5 + distanceDelta)) > 1e-8)
                throw new Exception("weapon formula lost the distance damage contribution");
            if (applied != rayDelta || rayMean != 8.5 + rayDelta || ray.Value - applied != 5)
                throw new Exception("ray formula or later-delivery offset lost the distance damage contribution");
            var coverage = audit.Summary();
            if ((int)coverage["unresolvedRegistered"] != 0 || (bool)coverage["partial"] != partial)
                throw new Exception("distance damage candidate was not resolved");
        }

        Check(true, 3, 5);
        Check(false, 0, 5);
        target.Distance = 11.001f;
        Check(true, 0, 2);
        target.Distance = 11;
        runtime.IsSubscribedOnEventBus = false;
        Check(true, 0, 2);
        runtime.IsSubscribedOnEventBus = true;
        fact.Active = false;
        Check(true, 0, 2);
        fact.Active = true;
        effect.DamageBonus = 1;
        Check(true, 1, 3);
        var invalid = new EntityFact();
        invalid.Components.Add(new EntityFactComponent { Fact = invalid,
            SourceBlueprintComponent = new Kingmaker.Designers.Mechanics.Facts.DistanceDamageBonus
                { Range = new Kingmaker.Utility.Feet { Meters = float.NaN }, DamageBonus = 4 } });
        actor.Facts.Entries.Insert(0, invalid);
        Check(true, 1, 3, partial: true);
        invalid.Active = false;
        actor.Parts.Disabled = new Kingmaker.UnitLogic.Parts.UnitPartDisableBonusForDamage { DisableAdditionalDamage = true };
        fact.MaybeContext = new Kingmaker.UnitLogic.MechanicsContext { MaybeCaster = actor };
        Check(true, 0, 0);
        Console.WriteLine("PASS: active distance effects reach weapon and ray damage formulas");
    }

    static void ArcherBlastDeliveryFlow()
    {
        var actor = new UnitEntityData { Body = new EquipmentBody() };
        actor.Kineticist = new Kingmaker.UnitLogic.Class.Kineticist.UnitPartKineticist { ArcherBlast = true };
        var ability = new Kingmaker.UnitLogic.Abilities.AbilityData();
        ability.Blueprint.ComponentsArray = new object[] { new Kingmaker.UnitLogic.Class.Kineticist.AbilityKineticist() };
        var hand = new EquipmentSlot { Active = true };
        actor.Body.PrimaryHand = hand;
        void Check(ItemEntityWeapon bow, AttackType projectile, int attackBonus, int expectedArmor, double expectedDamage)
        {
            hand.Item = bow;
            var weapon = SpellProjectileDamageDelivery.ArcherMainWeapon(actor);
            if (!ReferenceEquals(weapon, bow) || SpellProjectileDamageDelivery.UsesArcherWeapon(ability, actor) != true
                || SpellProjectileDamageDelivery.Eligible(ability, actor) != false)
                throw new Exception("Archer Blast must select the current main weapon and exclude the separate projectile damage bonus");
            var delivery = SpellAttackDelivery.ArcherBlast(weapon.Blueprint.Type.AttackType, projectile);
            var roll = delivery.Estimate(new D20RollModel(), attackBonus, delivery.Touch ? 16 : 25, false, 0, "ArcherBlast", out _);
            var data = new Dictionary<string, object> {
                ["projectileNeedsAttackRoll"] = true,
                ["spellDamage"] = new Dictionary<string, object> {
                    ["deliveryCount"] = 1,
                    ["terms"] = new List<Dictionary<string, object>> {
                        new Dictionary<string, object> { ["hpDamage"] = true, ["meanPerApplicationRaw"] = 20d }
                    }
                }
            };
            var display = SpellDisplayEstimate.Read(data, new[] { roll });
            if (roll.Threshold != expectedArmor || Math.Abs(display.Damage - expectedDamage) > 1e-9)
                throw new Exception("Archer Blast must use the selected bow attack with only the spell's primary damage");
        }
        var first = new ItemEntityWeapon();
        first.Blueprint.Type.AttackType = AttackType.Ranged;
        Check(first, AttackType.Ranged, 10, 25, 6);
        var second = new ItemEntityWeapon();
        second.Blueprint.Type.AttackType = AttackType.Ranged;
        Check(second, AttackType.RangedTouch, 12, 16, 17);
        if (SpellAttackDelivery.ArcherBlast(AttackType.Ranged, AttackType.RangedTouch).Type != AttackType.Touch)
            throw new Exception("Archer Blast uses the game's Touch override for a ranged-touch projectile");
        second.TypeLoaded = false;
        if (SpellProjectileDamageDelivery.ArcherMainWeapon(actor) != null)
            throw new Exception("Archer Blast must withhold an unreadable equipped weapon");
        first.Blueprint.Type.AttackType = AttackType.Melee;
        hand.Item = first;
        if (SpellProjectileDamageDelivery.ArcherMainWeapon(actor) != null ||
            SpellProjectileDamageDelivery.UsesArcherWeapon(ability, actor) != false)
            throw new Exception("Archer Blast activation follows equipped weapon type");
        Console.WriteLine("PASS: Archer Blast equipped weapon gate, touch override and primary spell damage");
    }

    static void SpellProjectileCriticalDisplayFlow()
    {
        var actor = new UnitEntityData { TestCriticalBonus = 2 };
        var target = new UnitEntityData { TestCriticalArmor = 2, TestFortification = 50 };
        var weapon = new BlueprintItemWeapon { Category = WeaponCategory.KineticBlast };
        void Effect(object component, WeaponCategory category)
        {
            var fact = new Feature { Param = (Kingmaker.Blueprints.Classes.Selection.FeatureParam)category };
            fact.Components.Add(new EntityFactComponent { Fact = fact, SourceBlueprintComponent = component });
            actor.Facts.Entries.Add(fact);
        }
        Effect(new ImprovedCriticalParametrized(), WeaponCategory.KineticBlast);
        Effect(new ImprovedCriticalMythicParametrized(), WeaponCategory.KineticBlast);
        Effect(new ImprovedCriticalEdgeParametrized(), WeaponCategory.Ray);
        var rolls = new D20RollModel();
        double hit = rolls.Attack(10, 25, false);
        var critical = SpellCriticalReader.Read(actor, target, 0, 0, rolls, 10, 25, hit, weapon);
        if (critical.Edge != 19 || critical.IsRay || critical.Multiplier != 3 || Math.Abs(critical.Critical - .05) > 1e-9)
            throw new Exception("projectile critical category, confirmation AC and fortification must reach the formula");
        var parts = new[] {
            new SpellRollPart { Kind = DamageKind.Physical, Sides = 1, Bonus = 10, Reduction = 2,
                Multiplier = critical.DirectMultiplier(true, false, true), SharedRoll = 0 },
            new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 4,
                Multiplier = critical.DirectMultiplier(true, false, false), SharedRoll = 1 }
        };
        var result = SpellSequenceMath.Compute(parts, 1, hit, 1, 1, 100, 12, critical: critical.Critical);
        var metadata = new Dictionary<string, object> {
            ["spellDamage"] = new Dictionary<string, object> {
                ["projectileCritical"] = new object(),
                ["terms"] = new List<Dictionary<string, object>> { new Dictionary<string, object> { ["hpDamage"] = true } },
                ["sequenceProjection"] = new Dictionary<string, object> {
                    ["expectedDamage"] = result.ExpectedDamage, ["expectedHpLoss"] = result.HpLoss,
                    ["expectedTemporaryHpLoss"] = result.TemporaryHpLoss
                }
            }
        };
        var display = SpellDisplayEstimate.Read(metadata, null);
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 12, display, false, out double? hp, out double? temp);
        if (!hp.HasValue || !temp.HasValue || Math.Abs(display.Damage - 3.9) > 1e-9
            || Math.Abs(hp.Value - .3) > 1e-9 || Math.Abs(temp.Value - 3.6) > 1e-9)
            throw new Exception($"projectile critical must reach damage and HP display: {display.Damage}, {hp}, {temp}");
        var observed = SpellCriticalReader.Read(actor, target, 18, 5, rolls, 10, 25, hit, weapon);
        if (!observed.Observed || observed.Edge != 18 || observed.DirectMultiplier(true, false, true) != 4)
            throw new Exception("observed projectile stats replace modeled values and spell damage caps at four");
        if (observed.DirectMultiplier(true, true, true) != 2 || observed.DirectMultiplier(false, false, true) != 2)
            throw new Exception("spellstrike and damage without an ability use their own multiplier source");
        Console.WriteLine("PASS: non-ray projectile critical profile reaches damage and HP display");
    }

    static void SpellProjectileAttackDisplayFlow()
    {
        void Check(AttackType type, int armor, double expected)
        {
            var delivery = new SpellAttackDelivery(type);
            var roll = delivery.Estimate(new D20RollModel(), 10, delivery.Touch ? 16 : 25,
                true, .2, "fixture", out _);
            var metadata = new Dictionary<string, object> {
                ["projectileNeedsAttackRoll"] = true,
                ["spellDamage"] = new Dictionary<string, object> {
                    ["deliveryCount"] = 1,
                    ["terms"] = new List<Dictionary<string, object>> {
                        new Dictionary<string, object> { ["hpDamage"] = true, ["meanPerApplicationRaw"] = 20d }
                    }
                }
            };
            var display = SpellDisplayEstimate.Read(metadata, new[] { roll });
            if (!delivery.Supported || !delivery.Ranged || roll.Type != type.ToString() || roll.Threshold != armor ||
                Math.Abs(display.Hit - expected) > 1e-9 || Math.Abs(display.Damage - 20 * expected) > 1e-9)
                throw new Exception($"projectile armor selection or displayed chance: {type}, AC {roll.Threshold}, hit {display.Hit}, damage {display.Damage}");
        }

        Check(AttackType.Ranged, 25, .24);
        Check(AttackType.RangedTouch, 16, .6);
        var meleeTouch = new SpellAttackDelivery(AttackType.Touch);
        if (!meleeTouch.Touch || meleeTouch.Ranged || meleeTouch.DefaultAttribute != "Strength"
            || new SpellAttackDelivery(AttackType.Melee).Supported
            || SpellAttackDelivery.Gate(true, AbilityProjectileType.Simple, false, false) != ProjectileAttackGate.UnitRoll
            || SpellAttackDelivery.Gate(false, AbilityProjectileType.Simple, false, false) != ProjectileAttackGate.NoRoll
            || SpellAttackDelivery.Gate(true, AbilityProjectileType.Line, false, false) != ProjectileAttackGate.NoRoll
            || SpellAttackDelivery.Gate(true, AbilityProjectileType.Cone, true, false) != ProjectileAttackGate.NoRoll)
            throw new Exception("projectile roll delivery profile");
        var grid = new AbilityDeliverProjectileOnGrid { LaunchProjectileOnGridLine = true };
        if (SpellProjectileDamageDelivery.LaunchesAtGridPoint(grid))
            throw new Exception("grid line requires the matching targeting component");
        grid.OwnerBlueprint.ComponentsArray = new object[] { new AbilityAffectLineOnGrid() };
        bool point = SpellProjectileDamageDelivery.LaunchesAtGridPoint(grid);
        if (!point || SpellAttackDelivery.Gate(true, AbilityProjectileType.Simple, point, true) != ProjectileAttackGate.NoRoll
            || SpellAttackDelivery.Gate(true, AbilityProjectileType.Simple, point, false) != ProjectileAttackGate.PointWithoutUnit)
            throw new Exception("forced grid point must keep bomb and unavailable unit attack distinct");
        grid.LaunchProjectileOnGridLine = false;
        if (SpellProjectileDamageDelivery.LaunchesAtGridPoint(grid))
            throw new Exception("inactive grid targeting must keep the selected unit");
        Console.WriteLine("PASS: projectile delivery type selects normal or touch AC and reaches displayed chance and damage");
    }

    static void SpellProjectileDamageDisplayFlow()
    {
        var actor = new UnitEntityData { Body = new EquipmentBody() };
        actor.Stats.BaseAttackBonus.Value = 8;
        var fact = new EntityFact { Rank = 3 };
        var effect = new WeaponParametersDamageBonus { DamageBonus = 2, Ranged = true };
        fact.Components.Add(new EntityFactComponent { Fact = fact, SourceBlueprintComponent = effect });
        actor.Facts.Entries.Add(fact);
        var type = new BlueprintWeaponType { AttackType = AttackType.Ranged };
        var reference = new TestLoadedReference { Cached = new BlueprintItemWeapon { Type = type } };
        var ability = new Kingmaker.UnitLogic.Abilities.AbilityData
        {
            Projectile = new Kingmaker.UnitLogic.Abilities.TestProjectile { Weapon = reference }
        };
        void Check(double expected, double temp, double hp, bool ignore = false, bool partial = false)
        {
            using var audit = EffectAudit.Begin(actor, null, ability, "spell");
            var notes = new List<string>();
            bool? Delivery() => SpellProjectileDamageDelivery.Eligible(ability, actor);
            int physical = WeaponParameterDamageReader.AddSpellDamage(actor, DamageKind.Physical, ignore, Delivery, 10, notes);
            int fire = WeaponParameterDamageReader.AddSpellDamage(actor, DamageKind.Fire, false, Delivery, 4, notes);
            var parts = new[] {
                new SpellRollPart { Kind = DamageKind.Physical, Sides = 1, Bonus = physical, Reduction = 4, SharedRoll = 0 },
                new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = fire, SharedRoll = 1 }
            };
            var result = SpellSequenceMath.Compute(parts, 1, 1, 1, 1, 100, 8);
            var metadata = new Dictionary<string, object> { ["directDamageNoAttackRoll"] = true,
                ["spellDamage"] = new Dictionary<string, object> { ["sequenceProjection"] = new Dictionary<string, object>
                {
                    ["expectedDamage"] = result.ExpectedDamage, ["expectedHpLoss"] = result.HpLoss,
                    ["expectedTemporaryHpLoss"] = result.TemporaryHpLoss
                } } };
            var display = SpellDisplayEstimate.Read(metadata, null);
            HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 8, display, false, out double? mainLoss, out double? tempLoss);
            if (display.Damage != expected || mainLoss != hp || tempLoss != temp || fire != 4 ||
                (bool)audit.Summary()["partial"] != partial || notes.Count != (expected == 16 ? 1 : 0))
                throw new Exception($"projectile parameter damage reached display incorrectly: {display.Damage} / {mainLoss} / {tempLoss}, expected {expected} / {hp} / {temp}");
        }

        Check(16, 8, 8);
        type.AttackType = AttackType.RangedTouch;
        Check(10, 8, 2);
        type.AttackType = AttackType.Ranged;
        Check(10, 8, 2, ignore: true);
        reference.Cached = null;
        Check(10, 8, 2, partial: true);
        ability.Projectile = null;
        Check(10, 8, 2);
        ability.Blueprint.ComponentsArray = new object[] { new Kingmaker.UnitLogic.Class.Kineticist.AbilityKineticist() };
        Check(16, 8, 8);
        actor.Kineticist = new Kingmaker.UnitLogic.Class.Kineticist.UnitPartKineticist { ArcherBlast = true };
        var bow = new ItemEntityWeapon();
        bow.Blueprint.Type.AttackType = AttackType.Ranged;
        actor.Body.PrimaryHand = new EquipmentSlot { Active = true, Item = bow };
        Check(10, 8, 2);
        bow.Blueprint.Type.AttackType = AttackType.Melee;
        Check(16, 8, 8);
        effect.UseContextIstead = true;
        Check(10, 8, 2, partial: true);
        effect.ContextDamageBonus = new Kingmaker.UnitLogic.Mechanics.ContextValue { Value = 2 };
        Check(16, 8, 8);
        Console.WriteLine("PASS: projectile parameter damage reaches physical spell damage and displayed HP");
    }

    static void WeaponParameterDamageDisplayFlow()
    {
        var actor = new UnitEntityData { Body = new EquipmentBody() };
        actor.AbilityModifiers["Strength"] = 2;
        var target = new UnitEntityData();
        var weapon = new ItemEntityWeapon { Wielder = actor };
        var effect = new WeaponParametersDamageBonus { DamageBonus = 2, ScaleByBasicAttackBonus = true };
        var fact = new EntityFact { Rank = 1 };
        var runtime = new EntityFactComponent { Fact = fact, SourceBlueprintComponent = effect };
        fact.Components.Add(runtime);
        actor.Facts.Entries.Add(fact);

        void Check(int bab, int delta, int? fallbackAbility, bool completed = false, bool partial = false)
        {
            using var audit = EffectAudit.Begin(actor, target, weapon, "test");
            var trace = new WeaponDamageTrace(0, "weapon-estimate");
            int bonus = WeaponDamageProjection.Read(actor, target, weapon, bab, 0, false, 0, null, fallbackAbility, trace);
            var input = new BetaInput("a", "t", "w", "turn", "sig", bab, 12, 12, 1, 6, bonus, 20, 2, false, true, false);
            if (completed)
            {
                var parts = new[] { new DamageComponentSnapshot(new DamageTerm(1, 6, 2 + delta, true)
                    { Kind = DamageKind.Physical }, false, null) };
                var selected = WeaponDamageProjection.Completed(actor, target, false, parts, 0, 0, 0, null, true);
                trace = selected.Trace;
                input = new NativeCombatValues(12, 20, 2, parts, null)
                    .ApplyProjected(input, null, null, 0, null, selected.WeaponStats, selected.FirstComponent);
                WeaponDamageProjection.UseCompletedWeaponStats();
            }
            var display = BetaModel.ForDisplay(BetaModel.Build(input.WithDamageTrace(trace), "sig"));
            var row = display.Rows.Single();
            double expected = (weapon.Blueprint.IsRanged ? 3.5 : 5.5) + delta;
            if (!row.Normal.HasValue || Math.Abs(row.Normal.Value.Mean - expected) > 1e-9 || (bool)audit.Summary()["partial"] != partial)
                throw new Exception($"weapon parameter damage reached display incorrectly: {row.Normal?.Mean}, expected {expected}");
            var data = display.Input.DamageTrace.Data(display.Input.Components);
            var sources = (Dictionary<string, object>[])data["contributions"];
            if ((long)data["unattributedDelta"] != 0 ||
                sources.Any(e => Equals(e["stage"], "weapon-parameter-damage") && Equals(e["source"], fact)) != (delta != 0 && !completed))
                throw new Exception("weapon parameter trace did not identify the selected formula");
        }

        Check(7, 4, null);
        Check(8, 6, null);
        Check(8, 6, 2);
        Check(8, 6, null, completed: true);
        fact.Rank = 2;
        Check(8, 12, 2);
        weapon.Blueprint.Type.AttackType = AttackType.Ranged;
        Check(8, 0, 2);
        weapon.Blueprint.Type.AttackType = AttackType.Melee;
        actor.Facts.Entries.Remove(fact);
        Check(8, 0, null);
        actor.Facts.Entries.Add(fact);
        effect.UseContextIstead = true;
        Check(8, 0, 2, partial: true);
        Check(8, 6, null, completed: true);
        effect.ContextDamageBonus = new Kingmaker.UnitLogic.Mechanics.ContextValue { Value = 3 };
        Check(8, 18, null);
        if (WeaponParameterDamageReader.ProjectPending(actor, weapon, 8, false, fact, effect, null) != 9)
            throw new Exception("reserved weapon parameter damage must use the new buff rank");
        Console.WriteLine("PASS: active weapon parameter damage reaches normal, fallback and completed display");
    }

    static void SharedWeaponDamageDisplayFlow()
    {
        var actor = new UnitEntityData { Body = new EquipmentBody() };
        var target = new UnitEntityData { Distance = 5 };
        actor.AbilityModifiers["Strength"] = 3;
        var weapon = new ItemEntityWeapon { Wielder = actor };
        weapon.Blueprint.FighterGroup = WeaponFighterGroupFlags.Natural;
        var effect = new WeaponGroupDamageBonus { WeaponGroup = WeaponFighterGroup.Natural, DamageBonus = 2, AdditionalValue = 0 };
        var fact = new EntityFact();
        var component = new EntityFactComponent { Fact = fact, SourceBlueprintComponent = effect, SourceBlueprintComponentName = "group" };
        fact.Components.Add(component);
        actor.Facts.Entries.Add(fact);

        void Check(int expected, bool fallback, int? completedStats = null, bool partial = false, bool energyFirst = false)
        {
            using var audit = EffectAudit.Begin(actor, target, weapon, "test");
            var trace = new WeaponDamageTrace(0, fallback ? "basic-weapon-estimate" : "independent-weapon-estimate");
            int bonus = WeaponDamageProjection.Read(actor, target, weapon, 1, 0, false, 0, null, fallback ? 3 : (int?)null, trace);
            var input = new BetaInput("a", "t", "w", "turn", "sig", 1, 4, 12, 1, 6, bonus, 20, 2, false, true, false);
            if (completedStats.HasValue)
            {
                var parts = new List<DamageComponentSnapshot>();
                if (energyFirst) parts.Add(new DamageComponentSnapshot(new DamageTerm(0, 1, 4, false) { Kind = DamageKind.Fire }, false, null));
                parts.Add(new DamageComponentSnapshot(new DamageTerm(1, 6, completedStats.Value, true) { Kind = DamageKind.Physical }, false, null));
                var native = new NativeCombatValues(4, 20, 2, parts, null);
                var projected = WeaponDamageProjection.Completed(actor, target, weapon.Blueprint.IsRanged, parts, 0, 0, 0, null, true);
                trace = projected.Trace;
                input = native.ApplyProjected(input, null, null, 0, null, projected.WeaponStats, projected.FirstComponent);
                WeaponDamageProjection.UseCompletedWeaponStats();
            }
            var display = BetaModel.ForDisplay(BetaModel.Build(input.WithDamageTrace(trace), "sig"));
            var row = display.Rows.Single();
            if (!row.Normal.HasValue || Math.Abs(row.Normal.Value.Mean - (3.5 + expected + (energyFirst ? 4 : 0))) > 1e-9 ||
                (bool)audit.Summary()["partial"] != partial)
                throw new Exception($"shared weapon display lost group damage: expected {3.5 + expected}, got {row.Normal?.Mean}, fallback {fallback}");

            var evidence = DisplayedCombatEvidence.Capture(new BetaComparison { Preview = display, Row = row });
            var damage = (Dictionary<string, object>)evidence["weaponDamageFormulaTrace"];
            var first = energyFirst ? (Dictionary<string, object>)damage["firstDamageComponent"] : damage;
            var entries = (Dictionary<string, object>[])first["contributions"];
            int physicalBonus = energyFirst ? completedStats.Value : expected;
            if ((long)damage["unattributedDelta"] != 0 || (int)damage["finalBonus"] != physicalBonus ||
                (long)first["unattributedDelta"] != 0 || energyFirst && (int)first["finalBonus"] != 4 + expected - physicalBonus ||
                (int)damage["componentIndex"] != (energyFirst ? 1 : 0) ||
                (int)damage["basis"] != completedStats.GetValueOrDefault() ||
                (completedStats.HasValue && entries.Any(e => Equals(e["stage"], "weapon-group-damage"))) ||
                (completedStats.HasValue && expected > completedStats.Value && !entries.Any(e => Equals(e["stage"], "distance-damage") && (int)e["delta"] == 2)))
                throw new Exception("displayed weapon damage trace does not reconcile to the selected first component");
            if (!completedStats.HasValue && ReferenceEquals(actor.Stats.AdditionalDamage.Modifiers.FirstOrDefault()?.Source, fact) &&
                !entries.Any(e => Equals(e["status"], "included-in-stat") && (int)e["delta"] == 0 && Equals(e["component"], "group")))
                throw new Exception("a weapon group bonus already in the stat must be identified without counting it twice");

            var adjusted = display.Input.WithPreAttackModifiers(0, 2);
            if ((long)adjusted.DamageTrace.Data(adjusted.Components)["unattributedDelta"] != 0 ||
                (long)display.Input.DamageTrace.Data(display.Input.Components)["unattributedDelta"] != 0)
                throw new Exception("a pre-attack bonus must reconcile in the new snapshot and preserve the previous trace");
        }

        Check(5, fallback: false);
        Check(5, fallback: true);
        fact.Rank = 2;
        Check(7, fallback: true);
        weapon.Blueprint.FighterGroup = WeaponFighterGroupFlags.Bows;
        Check(3, fallback: true);
        weapon.Blueprint.FighterGroup = WeaponFighterGroupFlags.Natural;
        actor.Stats.AdditionalDamage.Modifiers.Add(new Kingmaker.EntitySystem.Stats.Modifier {
            Source = fact, SourceComponent = "group", ModValue = 4 });
        Check(7, fallback: false);
        Check(7, fallback: false, completedStats: 7);
        actor.Stats.AdditionalDamage.Modifiers.Clear();
        effect.AdditionalValue = null;
        Check(3, fallback: true, partial: true);
        Check(7, fallback: false, completedStats: 7);
        fact.Active = false;
        weapon.Blueprint.Type.AttackType = Kingmaker.RuleSystem.AttackType.Ranged;
        var distanceFact = new EntityFact();
        distanceFact.Components.Add(new EntityFactComponent { Fact = distanceFact,
            SourceBlueprintComponent = new Kingmaker.Designers.Mechanics.Facts.DistanceDamageBonus
                { Range = new Kingmaker.Utility.Feet { Meters = 10 }, DamageBonus = 2 } });
        actor.Facts.Entries.Add(distanceFact);
        Check(2, fallback: true);
        Check(2, fallback: false, completedStats: 0);
        Check(2, fallback: false, completedStats: 0, energyFirst: true);
        var mixed = new[] {
            new DamageComponentSnapshot(new DamageTerm(0, 1, 4, false) { Kind = DamageKind.Fire }, false, null),
            new DamageComponentSnapshot(new DamageTerm(0, 1, 5, true) { Kind = DamageKind.Physical }, false, null)
        };
        var mixedInput = new BetaInput("a", "t", "w", "turn", "sig", 1, 4, 12, 0, 1, 5, 20, 2, false, true, false, pendingDamage: 2);
        var mixedNative = new NativeCombatValues(4, 20, 2, mixed, null);
        var mixedDefense = new DefenseProfile { Complete = true };
        mixedDefense.Immunities.Add(DamageKind.Fire);
        var mixedAdjustments = WeaponDamageProjection.Completed(actor, target, true, mixed, 1, 3, mixedInput.PendingDamage, null, true);
        mixedInput = mixedNative.ApplyProjected(mixedInput, mixedDefense, null, 0, null, mixedAdjustments.WeaponStats,
            mixedAdjustments.FirstComponent).WithDamageTrace(mixedAdjustments.Trace);
        var mixedRow = BetaModel.Build(mixedInput, "mixed").Rows.Single();
        if (mixedInput.Components[0].Bonus != 9 || mixedInput.Components[1].Bonus != 8 ||
            mixedRow.AfterDefense?.Normal.Mean != 8 || mixedRow.AfterDefense?.Critical.Mean != 16)
            throw new Exception("the first energy component must absorb target and distance damage while physical keeps pending damage");
        var energyOnly = SupportedCombatRules.ProjectWeaponDamage(new[] { mixed[0] }, 0, mixedAdjustments.FirstComponent);
        if (energyOnly[0].Bonus != 9 || energyOnly[0].Kind != DamageKind.Fire)
            throw new Exception("damage-event bonuses must not require a physical component");
        target.Distance = 11;
        Check(0, fallback: false, completedStats: 0);
        Console.WriteLine("PASS: shared weapon projection reaches the damage row across fallback, level change, weapon change and completed stats");
    }

    static void EnchantedWeaponDefenseBypassFlow()
    {
        var fact = new EntityFact();
        var rule = new IgnoreResistanceForDamageFromEnchantment { IgnoreReduction = true };
        var effect = new EntityFactComponent { Fact = fact, SourceBlueprintComponent = rule };
        fact.Components.Add(effect);
        var profile = new DefenseProfile { Complete = true };
        SupportedCombatRules.AddReduction(profile, DamageKind.Fire, 3);
        var plain = new DamageTerm(0, 1, 5, false) { Kind = DamageKind.Fire };
        var marked = new DamageTerm(0, 1, 5, false) { Kind = DamageKind.Fire };
        WeaponEnchantmentDefense.Apply(fact, marked);
        var terms = new[] { plain, marked };
        void Check(double expected)
        {
            var result = MitigationMath.Calculate(terms, 2, 1, 0, profile);
            if (!result.Available || result.Expected != expected)
                throw new Exception($"enchantment defense flag changed the wrong term: expected {expected}, got {result.Expected}");
        }
        Check(7); // 5 - 3 from the ordinary term, and 5 from the tagged term.
        profile.Immunities.Add(DamageKind.Fire);
        Check(0); // Ignoring reduction does not ignore immunity.
        rule.IgnoreReduction = false;
        rule.IgnoreImmunities = true;
        marked.IgnoreReduction = false;
        WeaponEnchantmentDefense.Apply(fact, marked);
        Check(2); // Immunity ignored, resistance still applies to the tagged term.
        rule.IgnoreReduction = true;
        WeaponEnchantmentDefense.Apply(fact, marked);
        Check(5);
        effect.IsSubscribedOnEventBus = false;
        WeaponEnchantmentDefense.Apply(fact, plain);
        Check(5);

        var components = terms.Select(term => new DamageComponentSnapshot(term, false, null)).ToArray();
        var input = new BetaInput("a", "t", "w", "turn", "scope", 1, 4, 12, 0, 1, 5, 20, 2, false, true, true,
            components: components, defense: profile).WithActionAttackFlags(true, false, false);
        var display = BetaModel.Build(input, "fixed");
        var loss = BetaModel.ExactHealthLoss(new[] { display }, 50, 2, out _);
        if (display.Rows.Single().AfterDefense.Expected != 5 || !loss.HasValue || loss.Value.Main != 3 || loss.Value.Temporary != 2)
            throw new Exception("component flags must survive into displayed damage and exact health");

        profile.HasConsumablePool = true;
        profile.EnergyPools[DamageKind.Fire] = (9, 9);
        var shielded = new BetaInput("a", "t", "w", "turn", "shield", 1, 4, 12, 0, 1, 5, 20, 2, false, true, true,
            components: components, defense: profile).WithActionAttackFlags(true, false, false);
        display = BetaModel.ForDisplay(BetaModel.Build(shielded, "shield"));
        if (display.Rows.Single().AfterDefense.Approximate != true || display.Rows.Single().AfterDefense.Expected != 5 ||
            BetaModel.ExactHealthLoss(new[] { display }, 50, 2, out _).HasValue)
            throw new Exception("unmodeled pool state must keep a partial display with known component flags");
        Console.WriteLine("PASS: enchantment defense flags affect only their component in damage, health, and partial pool previews");
    }

    static void EnergyBypassDisplayFlow()
    {
        var caster = new UnitEntityData();
        var target = new UnitEntityData();
        var fact = new EntityFact();
        var effect = new Kingmaker.Designers.Mechanics.Facts.AscendantElement { Element = "Fire" };
        var runtime = new EntityFactComponent { Fact = fact, SourceBlueprintComponent = effect };
        fact.Components.Add(runtime);
        caster.Facts.Entries.Add(fact);

        void Check(string mode, double expected, bool fireBypassed, double penetration = 1, bool partial = false)
        {
            using var audit = EffectAudit.Begin(caster, target, null, "test");
            var sources = EnergyBypassReader.Read(caster);
            var profile = new DefenseProfile { Complete = true };
            if (mode == "complete") SupportedCombatRules.AddCompleteImmunity(profile);
            if (!sources.TryBypass(profile, DamageKind.Fire, out _))
            {
                if (mode == "immune") profile.Immunities.Add(DamageKind.Fire);
                if (mode == "resist") SupportedCombatRules.AddReduction(profile, DamageKind.Fire, 4);
                if (mode == "pool") profile.EnergySequenceSources.Add(DamageKind.Fire,
                    new List<(int, int, int)> { (0, 7, 10) });
            }
            if (!sources.TryBypass(profile, DamageKind.Cold, out _)) SupportedCombatRules.AddReduction(profile, DamageKind.Cold, 2);
            if (!sources.TryBypass(profile, DamageKind.Physical, out _)) SupportedCombatRules.AddReduction(profile, DamageKind.Physical, 3);
            profile = SupportedCombatRules.Copy(profile);
            SpellRollPart Term(DamageKind kind, int group) => new SpellRollPart { Kind = kind, Bonus = 5, Sides = 1,
                PassedFactor = 1, SharedRoll = group }.WithDefense(profile);
            var fire = Term(DamageKind.Fire, 0);
            var result = SpellSequenceMath.Compute(new[] { fire, Term(DamageKind.Cold, 1), Term(DamageKind.Physical, 2) },
                2, 1, penetration, 1, 100, 2);
            var coverage = audit.Summary();
            if (result == null || Math.Abs(result.ExpectedDamage - expected) > 1e-9 ||
                (fire.EnergyBypassSource != null) != fireBypassed || coverage.ContainsKey("Applied") != fireBypassed ||
                (bool)coverage["partial"] != partial)
                throw new Exception($"element bypass missed final spell damage ({mode}): expected {expected}, got {result?.ExpectedDamage}");
        }

        Check("immune", 20, fireBypassed: true);
        Check("resist", 20, fireBypassed: true);
        Check("pool", 20, fireBypassed: true);
        Check("pool", 0, fireBypassed: true, penetration: 0);
        Check("complete", 0, fireBypassed: true);
        runtime.IsSubscribedOnEventBus = false;
        Check("immune", 10, fireBypassed: false);
        Check("resist", 12, fireBypassed: false);
        Check("pool", 13, fireBypassed: false);
        runtime.IsSubscribedOnEventBus = true;
        effect.Element = "Physical";
        Check("immune", 10, fireBypassed: false, partial: true);
        effect.Element = "missing";
        Check("pool", 13, fireBypassed: false, partial: true);
        Console.WriteLine("PASS: active typed bypass reaches the final spell expectation with immunity, resistance, pools, and penetration");
    }
}

// Minimal engine stand-ins for running the production cache and audit without Unity.
namespace Kingmaker.EntitySystem
{
    internal class EntityFact
    {
        internal bool Active = true;
        internal int Rank = 1;
        internal Kingmaker.Blueprints.Facts.BlueprintUnitFact Blueprint;
        internal int GetRank() => Rank;
        internal T GetComponent<T>() where T : class => Components.Select(x => x.SourceBlueprintComponent).OfType<T>().FirstOrDefault();
        internal Kingmaker.UnitLogic.MechanicsContext MaybeContext;
        internal readonly List<EntityFactComponent> Components = new List<EntityFactComponent>();
    }

    internal class EntityFactComponent
    {
        internal bool IsSubscribedOnEventBus = true;
        internal EntityFact Fact;
        internal object SourceBlueprintComponent;
        internal string SourceBlueprintComponentName;
    }
}

namespace Kingmaker.EntitySystem.Entities
{
    internal sealed class UnitEntityData
    {
        internal DefenseProfile ProjectileDefense;
        internal int TestExtraAttacks;
        internal float EyePosition;
        internal bool IsVisibleForPlayer = true, IsPlayerFaction, AttackableNeutral;
        internal readonly FactCollection Facts = new FactCollection();
        internal readonly UnitStats Stats = new UnitStats();
        internal readonly TestUnitAlignment Alignment = new();
        internal readonly Kingmaker.UnitLogic.Parts.UnitParts Parts = new Kingmaker.UnitLogic.Parts.UnitParts();
        internal float Corpulence;
        internal float Distance, Position;
        internal bool Enemy, Blocked;
        internal bool IsEnemy(UnitEntityData other) => Enemy != other.Enemy;
        internal bool IsAlly(UnitEntityData other) => !IsEnemy(other) && !other.AttackableNeutral;
        internal bool CanAttack(UnitEntityData other) => IsEnemy(other) || other.AttackableNeutral;
        internal EquipmentBody Body;
        internal List<Kingmaker.UnitLogic.Commands.UnitAttack> Commands;
        internal TestUnitView View;
        internal readonly UnitState State = new();
        internal UnitEntityData Master;
        internal int TestCriticalBonus, TestCriticalArmor, TestFortification;
        internal bool? TestCriticalThreatsAllowed = true;
        internal bool TestCriticalImmunityBypassed;
        internal readonly Kingmaker.UnitLogic.Parts.UnitPartFavoredEnemy FavoredEnemies = new();
        internal readonly Kingmaker.UnitLogic.Parts.UnitPartWeaponTraining Training = new();
        internal readonly Dictionary<string, int> AbilityModifiers = new();
        internal Kingmaker.UnitLogic.Class.Kineticist.UnitPartKineticist Kineticist;
        internal T Get<T>() where T : class => FavoredEnemies as T ?? Training as T ?? Kineticist as T ?? Parts.Get<T>();
    }

    internal sealed class TestUnitView { internal float Corpulence; }
    internal sealed class TestUnitAlignment { internal Kingmaker.Enums.Alignment ValueRaw; }
    internal sealed class UnitStats { internal readonly ModifiableValue AdditionalDamage = new(), Reach = new(), BaseAttackBonus = new(); }
    internal sealed class UnitState { internal bool Dead; internal bool IsDead => Dead; internal readonly MechanicFeatures Features = new(); internal readonly AdditionalFeatures AdditionalFeatures = new(); }
    internal sealed class AdditionalFeatures { internal bool ShieldMaster; }
    internal sealed class MechanicFeatures { internal bool WeaponFinesse, ImprovedUnarmedStrike, DoubleSlice, ShieldBash, PointBlankRange, EffortlessDualWielding, SoloTactics, IsUntargetable;
        internal bool AzataFavorableMagic { get; set; } }

    internal sealed class FactCollection
    {
        internal readonly List<EntityFact> Entries = new List<EntityFact>();
        internal int Reads;
        internal List<EntityFact> List { get { Reads++; return Entries; } }
    }
}

namespace Kingmaker
{
    internal sealed class WeaponTrainingDamageBonusStatReplacement : WeaponStatHandler
    { internal Kingmaker.EntitySystem.Stats.StatType ReplacementStat; }
    internal class WeaponStatHandler : Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateWeaponStats> { }
    internal sealed class Game
    {
        internal static Game Instance => null;
        internal TurnController TurnBasedCombatController => null;
    }

    internal sealed class TurnController { internal object CurrentTurn => null; }
}

namespace Kingmaker.PubSubSystem
{
    internal interface IRulebookHandler<T> { }
    internal interface IInitiatorRulebookHandler<T> : IRulebookHandler<T> { }
    internal interface ITargetRulebookHandler<T> : IRulebookHandler<T> { }
    internal interface IGlobalRulebookHandler<T> : IRulebookHandler<T> { }
}
namespace Kingmaker.RuleSystem.Rules.Damage { internal sealed class RuleCalculateDamage { } }
namespace Kingmaker.RuleSystem.Rules.Damage { internal sealed class RuleDealDamage { } }
namespace Kingmaker.RuleSystem.Rules
{
    internal sealed class RuleCalculateAttacksCount
    {
        internal UnitEntityData Initiator;
        internal readonly ResultData Result = new();
        internal object WeaponFilter, ForcePrimaryAttackWeapon;
        internal bool ForceIterativeNaturalAttacks;
        internal sealed class AttacksCount { internal int MainAttacks, PenalizedAttacks; internal bool FlawlessAttacks; }
        internal sealed class ResultData { internal readonly AttacksCount PrimaryHand = new(), SecondaryHand = new(); }
    }
    internal sealed class RuleCalculateAttacksCountLimbs
    {
        internal UnitEntityData Initiator;
        internal object WeaponFilter, ForcePrimaryAttackWeapon;
        internal readonly List<Kingmaker.Items.Slots.WeaponSlot> Slots = new();
        internal readonly List<RuleCalculateAttacksCount.AttacksCount> AttacksCounts = new();
    }
    internal sealed class RuleCalculateWeaponStats { }
    internal sealed class RuleCalculateAttackBonusWithoutTarget { }
    internal sealed class RuleCalculateAttackBonus { }
    internal sealed class RuleAttackWithWeapon
    {
        internal UnitEntityData Initiator;
        internal ItemEntityWeapon Weapon;
        internal Kingmaker.Items.Slots.WeaponSlot WeaponSlot;
        internal int AttackNumber, AttackBonusPenalty;
    }
    internal sealed class RuleAttackRoll { }
    internal sealed class RuleSavingThrow { }
    internal sealed class RuleRollD20 { }
}
namespace Kingmaker.RuleSystem { internal sealed class RuleReference { } internal enum AttackType { Melee, Touch, Ranged, RangedTouch } }
namespace Kingmaker.Enums
{
    internal enum WeaponRangeType { Melee, Ranged }
    internal static class WeaponRangeTypeHelper
    {
        internal static bool IsSuitableAttackType(this WeaponRangeType type, Kingmaker.RuleSystem.AttackType attack)
            => type == WeaponRangeType.Melee ? (int)attack < 2 : (int)attack >= 2;
    }
    internal enum ModifierDescriptor { None, UntypedStackable, Competence, WeaponTraining, FavoredEnemy }
    internal enum WeaponSubCategory { Finessable }
    internal enum Alignment { Neutral, Lawful, Chaotic, Good, Evil, LawfulGood, ChaoticEvil }
    internal enum AlignmentComponent { Lawful, Chaotic, Good, Evil }
    internal static class AlignmentExtension
    {
        internal static bool HasComponent(Alignment alignment, AlignmentComponent component) => component switch {
            AlignmentComponent.Lawful => Lawfulness(alignment) == 1,
            AlignmentComponent.Chaotic => Lawfulness(alignment) == -1,
            AlignmentComponent.Good => Goodness(alignment) == 1,
            AlignmentComponent.Evil => Goodness(alignment) == -1,
            _ => false
        };
        internal static int GetDifference(Alignment first, Alignment second) =>
            Math.Abs(Lawfulness(first) - Lawfulness(second)) + Math.Abs(Goodness(first) - Goodness(second));
        static int Lawfulness(Alignment alignment) => alignment is Alignment.Lawful or Alignment.LawfulGood ? 1
            : alignment is Alignment.Chaotic or Alignment.ChaoticEvil ? -1 : 0;
        static int Goodness(Alignment alignment) => alignment is Alignment.Good or Alignment.LawfulGood ? 1
            : alignment is Alignment.Evil or Alignment.ChaoticEvil ? -1 : 0;
    }
    internal enum WeaponCategory { Other, Rapier, Longbow, Shortbow, KineticBlast, Ray }
    internal static class WeaponCategoryExtension
    {
        internal static bool HasSubCategory(this WeaponCategory category, WeaponSubCategory subcategory)
            => subcategory == WeaponSubCategory.Finessable && category == WeaponCategory.Rapier;
    }
    internal static class Stacking
    {
        internal static bool IsStackable(this ModifierDescriptor descriptor)
            => descriptor == ModifierDescriptor.None || descriptor == ModifierDescriptor.UntypedStackable;
    }
}
namespace Kingmaker.EntitySystem.Stats
{
    internal enum StatType { Dexterity, Strength }
    internal sealed class ModifiableValue
    {
        internal int BaseValue;
        internal int? Value;
        internal readonly List<Modifier> Modifiers = new();
    }
    internal sealed class Modifier
    {
        internal EntityFact Source;
        internal string SourceComponent;
        internal int ModValue;
        internal Kingmaker.Enums.ModifierDescriptor ModDescriptor;
    }
}
namespace Kingmaker.Blueprints.Items.Weapons
{
    internal sealed class BlueprintWeaponType { internal AttackType AttackType; }
    internal sealed class BlueprintItemWeapon
    {
        internal BlueprintWeaponType Type;
        internal WeaponCategory Category;
        internal int CriticalRollEdge = 20;
        internal int CriticalModifier = 2;
    }
    internal enum WeaponFighterGroup { Natural, Bows, Close }
    [Flags] internal enum WeaponFighterGroupFlags { Natural = 1, Bows = 2, Close = 4 }
    internal static class GroupFlags
    {
        internal static bool Contains(this WeaponFighterGroupFlags flags, WeaponFighterGroup group)
            => ((int)flags & (1 << (int)group)) != 0;
    }
}
namespace Kingmaker.Blueprints.Facts { internal sealed class BlueprintUnitFact { } }
namespace Kingmaker.UnitLogic.FactLogic
{
    internal sealed class ChangeOutgoingDamageType
    {
        internal Kingmaker.RuleSystem.Rules.Damage.DamageTypeDescription Type;
    }
    internal sealed class ShifterGrabTargetBuff { }
    internal sealed class WeaponTraining { }
    internal sealed class AttackStatReplacement :
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateAttackBonusWithoutTarget>
    {
        internal Kingmaker.EntitySystem.Stats.StatType ReplacementStat;
        internal Kingmaker.Enums.WeaponSubCategory SubCategory;
        internal bool CheckWeaponTypes;
        internal object[] WeaponTypes;
    }
    internal sealed class WeaponTrainingAttackStatReplacement :
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateAttackBonusWithoutTarget>
    {
        internal Kingmaker.EntitySystem.Stats.StatType ReplacementStat;
    }
}
namespace Kingmaker.Items
{
    internal class ItemEntity
    {
        internal string Id;
        internal UnitEntityData Wielder;
        internal readonly List<EntityFact> Facts = new();
        public override string ToString() => Id;
    }
    internal sealed class ItemEntityWeapon : ItemEntity
    { internal readonly WeaponBlueprint Blueprint = new(); internal bool ForceSecondary, TypeLoaded = true, IsShield; internal ItemEntityWeapon Second; internal WeaponTraits ProjectileTraits = new(); }
    internal sealed class ItemEntityShield : ItemEntity
    { internal readonly TestShieldBlueprint Blueprint = new(); internal ItemEntityWeapon WeaponComponent; }
    internal sealed class TestShieldBlueprint { internal TestArmorBlueprint Armor; }
    internal sealed class TestArmorBlueprint { internal BlueprintShieldType Type; }
    internal sealed class WeaponBlueprint
    {
        internal Kingmaker.Enums.WeaponCategory Category { get => Type.Category; set => Type.Category = value; }
        internal Kingmaker.Blueprints.Items.Weapons.WeaponFighterGroupFlags FighterGroup;
        internal WeaponType Type = new();
        internal bool IsNatural, IsUnarmed, AlwaysPrimary, Double, IsLight, IsTwoHanded;
        internal Feet AttackRange = 5.Feet();
        internal Kingmaker.RuleSystem.AttackType AttackType => Type.AttackType;
        internal bool IsMelee => Type.AttackType == Kingmaker.RuleSystem.AttackType.Melee;
        internal bool IsRanged => !IsMelee;
    }
    internal sealed class WeaponType { internal Kingmaker.RuleSystem.AttackType AttackType; internal Kingmaker.Enums.WeaponCategory Category; }
    internal sealed class EquipmentBody
    {
        internal readonly List<EquipmentSlot> Slots = new(), AdditionalLimbs = new();
        internal EquipmentSlot PrimaryHand, SecondaryHand;
        internal ItemEntityWeapon EmptyHandWeapon;
        internal bool HandsAreEnabled = true, IsPolymorphed, IsPolymorphKeepSlots;
    }
    internal sealed class EquipmentSlot : Kingmaker.Items.Slots.WeaponSlot { internal bool Active, Unavailable; internal ItemEntity Item, FakeItem; }
}
namespace Kingmaker.Items.Slots { internal class WeaponSlot { } }
namespace Kingmaker.UnitLogic.Commands
{
    internal sealed class UnitAttack
    {
        internal readonly List<AttackHandInfo> Plan = new();
    }
    internal sealed class AttackHandInfo
    {
        internal Kingmaker.Items.Slots.WeaponSlot Hand;
        internal int AttackBonusPenalty;
        internal RuleAttackWithWeapon Rule;
    }
}
namespace Kingmaker.Designers
{
    internal static class GameHelper
    {
        internal static readonly List<UnitEntityData> Units = new();
        internal static int Queries;
        internal static bool Unavailable;
        internal static IEnumerable<UnitEntityData> GetTargetsAround(float point, Feet radius, bool checkLOS, bool includeDead)
        {
            Queries++;
            if (Unavailable) throw new InvalidOperationException();
            return Units.Where(unit => (includeDead || !unit.State.Dead) && !unit.State.Features.IsUntargetable &&
                Math.Abs(unit.Position - point) <= radius.Meters + unit.Corpulence && (!checkLOS || !unit.Blocked));
        }
    }
}

namespace Kingmaker.Designers.Mechanics.EquipmentEnchants
{
    internal sealed class IgnoreResistanceForDamageFromEnchantment :
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<RuleCalculateWeaponStats>
    { internal bool IgnoreReduction, IgnoreImmunities; }
    internal sealed class EquipmentWeaponTypeDamageStatReplacement : WeaponStatHandler
    {
        internal Kingmaker.EntitySystem.Stats.StatType Stat;
        internal Kingmaker.Enums.WeaponCategory Category;
        internal bool RequiresFinesse, AllNaturalAndUnarmed;
    }
    internal sealed class NaturalDamageStatReplacement : WeaponStatHandler { internal Kingmaker.EntitySystem.Stats.StatType Stat; }
    internal sealed class WeaponGroupAttackBonusEquipment :
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateAttackBonusWithoutTarget>
    {
        internal WeaponFighterGroup WeaponGroup;
        internal int AttackBonus;
        internal Kingmaker.Enums.ModifierDescriptor Descriptor;
    }
    internal sealed class WeaponGroupDamageBonusEquipment :
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateWeaponStats>
    {
        internal WeaponFighterGroup WeaponGroup;
        internal int AttackBonus;
    }
}
namespace Kingmaker.Utility
{
    internal struct Feet { internal float Meters; internal int Value; }
    internal static class FeetExtension { internal static Feet Feet(this int value) => new Feet { Value = value, Meters = value * .3048f }; }
    internal static class UnitDistance { internal static float DistanceTo(this UnitEntityData target, UnitEntityData actor) => target.Distance; }
}
namespace Kingmaker.UnitLogic
{
    internal sealed class MechanicsContext { internal UnitEntityData MaybeCaster; }
}
namespace Kingmaker.UnitLogic.Parts
{
    internal sealed class UnitPartWeaponTraining
    {
        internal readonly Dictionary<ItemEntityWeapon, int> Ranks = new();
        internal int GetWeaponRank(ItemEntityWeapon weapon) => Ranks.TryGetValue(weapon, out int rank) ? rank : 0;
    }
    internal sealed class UnitPartDamageGrace { internal bool HasEntry(Kingmaker.Enums.WeaponCategory category) => false; }
    internal sealed class UnitPartFavoredEnemy
    {
        internal readonly List<FavoredEntry> Entries = new();
        internal sealed class FavoredEntry
        {
            internal EntityFact Source;
            internal Kingmaker.Blueprints.Facts.BlueprintUnitFact[] CheckedFeatures;
            internal int Bonus;
        }
    }
    internal sealed class UnitPartDisableBonusForDamage { internal bool DisableAdditionalDamage; }
    internal sealed class UnitParts
    {
        internal UnitPartDisableBonusForDamage Disabled;
        internal T Get<T>() where T : class => Disabled as T;
    }
}
namespace Kingmaker.Designers.Mechanics.Facts
{
    internal sealed class IncreaseCastersSavingThrowTypeDC : Kingmaker.Blueprints.BlueprintComponent,
        Kingmaker.PubSubSystem.IGlobalRulebookHandler<RuleSavingThrow>
    {
        internal SavingThrowType Type;
        internal int BonusDC;
    }
    internal sealed class DamageGrace : WeaponStatHandler { }
    internal sealed class ImprovedCriticalParametrized : Kingmaker.WeaponStatHandler { }
    internal sealed class ImprovedCriticalEdgeParametrized : Kingmaker.WeaponStatHandler { }
    internal sealed class ImprovedCriticalMythicParametrized : Kingmaker.WeaponStatHandler { }
    internal sealed class WeaponParametersDamageBonus : Kingmaker.WeaponStatHandler,
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.Damage.RuleCalculateDamage>
    {
        internal int DamageBonus;
        internal bool UseContextIstead, ScaleByBasicAttackBonus, PowerAttackScaling, Ranged;
        internal Kingmaker.UnitLogic.Mechanics.ContextValue ContextDamageBonus;
    }

    internal sealed class TwoWeaponFightingAttackPenalty : Kingmaker.PubSubSystem.IInitiatorRulebookHandler<RuleCalculateAttackBonusWithoutTarget>
    { internal object MythicBlueprint; }
    internal sealed class TwoWeaponFightingDamagePenalty : WeaponStatHandler { }
    internal sealed class WeaponTypeDamageStatReplacement : WeaponStatHandler
    { internal StatType Stat; internal WeaponCategory Category; internal bool OnlyOneHanded, TwoHandedBonus; }
    internal sealed class AnyWeaponDamageStatReplacement : WeaponStatHandler
    { internal StatType Stat; internal WeaponSubCategory SubCategory; internal bool OnlyMelee, CheckSubCategory, OnlyIfWeaponTrained; }
    internal sealed class ShareFavoredEnemies :
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateAttackBonus>,
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleAttackWithWeapon>,
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleAttackRoll>
    {
        internal bool Half;
        internal bool ToPet;
    }
    internal sealed class WeaponGroupAttackBonus :
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateAttackBonusWithoutTarget>
    {
        internal WeaponFighterGroup WeaponGroup;
        internal int AttackBonus;
        internal Kingmaker.Enums.ModifierDescriptor Descriptor;
        internal bool multiplyByContext;
        internal int? contextMultiplier;
    }

    internal sealed class WeaponGroupDamageBonus :
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateWeaponStats>
    {
        internal WeaponFighterGroup WeaponGroup;
        internal int DamageBonus;
        internal int? AdditionalValue;
        internal Kingmaker.Enums.ModifierDescriptor Descriptor;
    }

    internal sealed class DistanceDamageBonus :
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.Damage.RuleDealDamage>
    {
        internal Kingmaker.Utility.Feet Range;
        internal int DamageBonus;
    }

    internal sealed class AscendantElement :
        Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.Damage.RuleCalculateDamage>
    { internal string Element; }

    internal sealed class DistanceAttackBonus
    {
        internal Kingmaker.Utility.Feet Range => default;
        internal int AttackBonus => 0;
        internal Kingmaker.Enums.ModifierDescriptor Descriptor => default;
    }

    internal sealed class WeaponFocusParametrized { internal Kingmaker.Enums.ModifierDescriptor Descriptor => default; }
}
namespace Kingmaker.Designers.Mechanics.Buffs
{
    internal sealed class BuffExtraAttack : Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateAttacksCount> { }
    internal sealed class BuffExtraAttackWeaponSpecific : Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateAttacksCount> { }
    internal sealed class BuffExtraAttackForFastBombs : Kingmaker.PubSubSystem.IInitiatorRulebookHandler<Kingmaker.RuleSystem.Rules.RuleCalculateAttacksCount> { }
    internal sealed class PowerfulCharge : WeaponStatHandler { }
    internal sealed class DamageBonusAgainstTarget :
        Kingmaker.PubSubSystem.ITargetRulebookHandler<Kingmaker.RuleSystem.Rules.Damage.RuleCalculateDamage> { }
}

namespace Kingmaker.Blueprints.Items.Ecnchantments
{ internal sealed class ItemEnchantment : EntityFact { internal ItemEntity Owner; } }
namespace Kingmaker.Designers.Mechanics.WeaponEnchants
{
    internal sealed class WeaponDamageStatReplacement : WeaponStatHandler { internal StatType Stat; internal bool RequiresFinesse; }
    internal sealed class WeaponDamageMultiplierStatReplacement : WeaponStatHandler { internal StatType Stat; internal float Multiplier; }
}
namespace Kingmaker.UnitLogic.Mechanics.Components
{
    internal sealed class AdditionalStatBonusOnAttackDamage : WeaponStatHandler { }
    internal sealed class WeaponDamageOverride : WeaponStatHandler { }
}
namespace Kingmaker.UnitLogic.ActivatableAbilities { internal sealed class ShiftersFuryItemBuff : WeaponStatHandler { } }
namespace Kingmaker.UnitLogic { internal sealed class Feature : EntityFact { internal FeatureParam Param; } }
namespace Kingmaker.Blueprints.Classes.Selection
{
    internal sealed record FeatureParam(WeaponCategory Category)
    { public static implicit operator FeatureParam(WeaponCategory category) => new FeatureParam(category); }
}
namespace Kingmaker.Blueprints.Items.Armors
{
    internal enum ArmorProficiencyGroup { Buckler, HeavyShield }
    internal sealed class BlueprintShieldType { internal ArmorProficiencyGroup ProficiencyGroup; }
}

namespace Kingmaker.Armies.TacticalCombat { internal static class TacticalCombatHelper { internal static bool IsActive => false; } }
namespace Kingmaker.UnitLogic.Class.Kineticist
{
    internal sealed class AbilityKineticist { }
    internal sealed class UnitPartKineticist { internal bool ArcherBlast; }
}
namespace Kingmaker.UnitLogic.Abilities
{
    internal enum AbilitySharedValue { Damage, Heal, Duration }

    internal sealed class AbilityData
    {
        internal TestProjectile Projectile;
        internal readonly TestAbilityBlueprint Blueprint = new();
        internal TestProjectile GetDeliverProjectileFromDeliverBlueprint(bool tactical) => Projectile;
    }
    internal sealed class TestAbilityBlueprint { internal object[] ComponentsArray = Array.Empty<object>(); }
    internal sealed class TestProjectile : Components.AbilityDeliverProjectile { internal TestLoadedReference Weapon; }
}

namespace Kingmaker.UnitLogic.Abilities.Components
{
    internal class AbilityDeliverProjectile : Base.AbilityDeliverEffect
    {
        internal readonly TestAbilityBlueprint OwnerBlueprint = new();
        internal AbilityProjectileType Type;
        internal bool IsHandOfTheApprentice;
        internal bool UseMaxProjectilesCount;
        internal object[] Projectiles;
        internal float DelayBetweenProjectiles;
    }
    internal sealed class AbilityDeliverProjectileOnGrid : AbilityDeliverProjectile { internal bool LaunchProjectileOnGridLine; }
    internal sealed class AbilityAffectLineOnGrid { }
    internal enum AbilityProjectileType { Simple, Line, Cone }
}

namespace Kingmaker.Enums.Damage
{
    internal static class TestCriticalModifier { internal static int IntValue(this int multiplier) => multiplier; }
}
namespace Kingmaker.UnitLogic.Mechanics
{
    internal enum ContextValueType { Simple, Rank, Shared }
    internal sealed class ContextValue
    {
        internal ContextValueType ValueType = ContextValueType.Simple;
        internal int? Value;
        internal Abilities.AbilitySharedValue ValueShared;
    }
    internal sealed class ContextDiceValue
    {
        internal Kingmaker.RuleSystem.DiceType DiceType;
        internal ContextValue DiceCountValue, BonusValue;
    }
}

namespace Kingmaker.UnitLogic.Mechanics.Components
{
    internal sealed class ContextCalculateSharedValue
    {
        internal Abilities.AbilitySharedValue ValueType;
        internal ContextDiceValue Value;
        internal double Modifier;
    }
}

namespace CombatPreview
{
    internal sealed class TestLoadedReference { internal object Cached; internal readonly Guid Id = Guid.NewGuid(); }
    internal static class LoadedBlueprintReader
    {
        internal static object Read(object reference) => reference is TestLoadedReference cached ? cached.Cached : reference;
    }

    internal static class CombatFields
    {
        internal static Guid? ReferenceGuid(object reference) => (reference as TestLoadedReference)?.Id;
        internal static string Label(object value) => value?.ToString();
        internal static object Read(object value, string field) => field switch {
            "EquipmentSlots" => (value as EquipmentBody)?.Slots,
            "m_Commands" => value as List<Kingmaker.UnitLogic.Commands.UnitAttack>,
            "m_AllAttacks" => (value as Kingmaker.UnitLogic.Commands.UnitAttack)?.Plan,
            "Hand" => (value as Kingmaker.UnitLogic.Commands.AttackHandInfo)?.Hand,
            "AttackBonusPenalty" => (value as Kingmaker.UnitLogic.Commands.AttackHandInfo)?.AttackBonusPenalty,
            "<Rule>k__BackingField" => (value as Kingmaker.UnitLogic.Commands.AttackHandInfo)?.Rule,
            "<Param>k__BackingField" => (value as Feature)?.Param,
            "m_WeaponTypes" => (value as Kingmaker.UnitLogic.FactLogic.AttackStatReplacement)?.WeaponTypes,
            "Element" => (value as Kingmaker.Designers.Mechanics.Facts.AscendantElement)?.Element,
            "m_MythicBlueprint" => (value as TwoWeaponFightingAttackPenalty)?.MythicBlueprint,
            "m_WielderRef" or "m_Proxy" => value as ItemEntity,
            "m_EmptyHandWeapon" => (value as EquipmentBody)?.EmptyHandWeapon,
            "m_Fact" => value is Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionCasterHasFact casterFact
                ? casterFact.Fact : (value as Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionHasFact)?.Fact,
            "m_Buff" => (value as Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionHasBuffFromCaster)?.Buff,
            "m_ArmorComponent" => (value as TestShieldBlueprint)?.Armor,
            "m_Weapon" => (value as Kingmaker.UnitLogic.Abilities.TestProjectile)?.Weapon,
            "m_Projectiles" => (value as AbilityDeliverProjectile)?.Projectiles,
            "m_IncludeDead" => (value as AbilityTargetsAround)?.IncludeDead,
            "m_Condition" => (value as AbilityTargetsAround)?.Conditions,
            "m_Type" => value is BlueprintItemWeapon weapon ? weapon.Type : (value as TestArmorBlueprint)?.Type,
            "<Cached>k__BackingField" => value,
            "<Entity>k__BackingField" => (value as ItemEntity)?.Wielder,
            _ => null
        };
        internal static bool Bool(object value, string field) =>
            field == "m_Active" && value is EquipmentSlot slot && slot.Active ||
            field == "Ranged" && value is WeaponParametersDamageBonus damage && damage.Ranged;
        internal static int Int(object value, string field) => 0;
        internal static int Rank(object value) => (value as EntityFact)?.Rank ?? 1;
        internal static object Component(object value) => (value as EntityFactComponent)?.SourceBlueprintComponent;
        internal static string FactStamp(object value) => value is EntityFact fact ? fact.Active + ":" + fact.Rank : "";
        internal static bool HasFact(UnitEntityData actor, object reference, object parameter = null) => false;
        internal static bool Scalar(Kingmaker.UnitLogic.Mechanics.ContextValue value, object fact, out int amount)
            => Scalar(value?.Value, fact, out amount);
        internal static object Blueprint(object value) => (value as EntityFact)?.Blueprint;
        internal static bool Reference(object reference, object blueprint) =>
            reference != null && blueprint != null && ReferenceEquals(reference is TestLoadedReference loaded ? loaded.Cached : reference, blueprint);
        internal static int? CachedStat(Kingmaker.EntitySystem.Stats.ModifiableValue stat) => stat.Value;
        internal static bool Scalar(int? value, object fact, out int amount)
        {
            amount = value.GetValueOrDefault();
            return value.HasValue;
        }
    }

    internal static class GameRules { internal static bool AlwaysChance(UnitEntityData actor) => false; }
    internal static class CriticalConfirmationReader
    {
        internal static int Read(UnitEntityData actor, BlueprintItemWeapon weapon, ItemEntityWeapon item = null) => actor.TestCriticalBonus;
        internal static int ArmorDelta(UnitEntityData actor, UnitEntityData target) => target.TestCriticalArmor;
        internal static int Fortification(UnitEntityData target) => target.TestFortification;
        internal static bool? ThreatsAllowed(UnitEntityData actor, UnitEntityData target, out bool bypassImmunity)
        { bypassImmunity = target.TestCriticalImmunityBypassed; return target.TestCriticalThreatsAllowed; }
        internal static bool Automatic(UnitEntityData actor, UnitEntityData target, BlueprintItemWeapon weapon,
            ItemEntityWeapon item, out int mastery) { mastery = 0; return false; }
    }

    internal static class Main
    {
        internal static AuditSettings Settings;
        internal static AuditDiagnostics Diagnostics;
    }

    internal sealed class AuditSettings
    {
        internal bool LocalDiagnostics;
        internal bool TraceCombatSources;
    }

    internal sealed class AuditDiagnostics
    {
        internal readonly List<Dictionary<string, object>> Events = new List<Dictionary<string, object>>();
        internal void EffectSkips(DiagnosticContext context, string channel, string signature,
            Func<Dictionary<string, object>[]> events, bool truncated) => Events.AddRange(events());
    }

    internal static class ActiveCombatReader
    {
        internal static IEnumerable<EntityFact> Enchantments(ItemEntity item) => item.Facts.Where(fact => fact.Active);
        internal static WeaponTraits Traits(ItemEntityWeapon weapon, UnitEntityData caster) => weapon.ProjectileTraits;
    }

    internal static class BetaReader
    {
        internal static ItemEntityWeapon Primary(UnitEntityData unit) => SlotItem(unit.Body?.PrimaryHand) as ItemEntityWeapon;
        internal static ItemEntityWeapon Secondary(UnitEntityData unit) => SlotItem(unit.Body?.SecondaryHand) as ItemEntityWeapon;
        internal static ItemEntity SlotItem(object slot) => (slot as EquipmentSlot)?.Item;
        internal static bool WeaponTypeReady(ItemEntityWeapon weapon) => weapon?.TypeLoaded == true;
        internal static int[] ActiveExtraAttackPattern(UnitEntityData unit, ItemEntityWeapon weapon, int bab,
            bool full, out string source, out List<string> reasons)
        {
            source = "fixture"; reasons = new List<string>();
            return WeaponModelRules.BasicPattern(bab, full, weapon.Blueprint.IsNatural, unit.TestExtraAttacks, 0);
        }
        internal static string CountStamp(UnitEntityData unit, ItemEntityWeapon weapon) => unit.GetHashCode() + ":" + (weapon?.Id ?? "none");
        internal static ItemEntity SlotItemForWeaponRule(object slot, out bool complete)
        {
            complete = slot is EquipmentSlot state && !state.Unavailable;
            return complete ? ((EquipmentSlot)slot).FakeItem ?? ((EquipmentSlot)slot).Item : null;
        }
        internal static int AbilityModifier(UnitEntityData unit, string name)
            => unit.AbilityModifiers.TryGetValue(name, out int value) ? value : throw new NotSupportedException();
    }
    internal static class BetaIdentity { internal static string Id(object source) => source?.ToString(); }
    internal static class CompletedAttackEvidence { internal static object Fact(object source) => source; }
}

namespace Kingmaker.UnitLogic.Buffs.Components
{
    internal sealed class WeaponAttackTypeDamageBonus
    {
        internal Kingmaker.Enums.WeaponRangeType Type;
        internal int AttackBonus;
        internal Kingmaker.UnitLogic.Mechanics.ContextValue Value;
    }
}
