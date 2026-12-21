using System;
using CombatPreview;
using Kingmaker.Blueprints.Facts;
using Kingmaker.Designers.EventConditionActionSystem.Conditions;
using Kingmaker.ElementsSystem;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;
using Kingmaker.UnitLogic.Mechanics.Conditions;

internal static class AttackEffectTests
{
    internal static void Run()
    {
        if (!AttackEffectRules.TargetFactAttackApplies(true, false, true) ||
            AttackEffectRules.TargetFactAttackApplies(true, false, false) ||
            AttackEffectRules.TargetFactAttackApplies(false, false, true) ||
            !AttackEffectRules.TargetFactAttackApplies(false, true, false) ||
            AttackEffectRules.TargetFactAttackApplies(true, true, true) ||
            !AttackEffectRules.TryWeaponGroupValue(1, 2, 3, out int factBonus) || factBonus != 5)
            throw new Exception("target-fact predicate, item/weapon gate and ranked context bonus");
        VerifyWeaponDamageConditions();
        VerifyCasterOwnedBuffCondition();
        VerifySpellOutgoingDamage();
        VerifyRankedAttackTypeDamage();
        VerifyTargetFactAndAlignmentDamage();
        VerifyOutgoingDamageConversion();
        VerifyTargetBuffRankDamage();
        VerifyOutgoingDamageBonusUsesSameRoll();
        const string trigger = "Kingmaker.UnitLogic.Mechanics.Components.AddOutgoingDamageTrigger";
        const string deal = "Kingmaker.RuleSystem.Rules.Damage.RuleDealDamage";
        if (System.Linq.Enumerable.Single(RegisteredStages.For(trigger, deal)) != "outgoingDamage" ||
            RegisteredStages.For(trigger, "Other.RuleDealDamage").Length != 0 ||
            RegisteredStages.For(trigger, "Kingmaker.RuleSystem.Rules.Damage.RuleCalculateDamage").Length != 0 ||
            RegisteredStages.For("Other.AddOutgoingDamageTrigger", deal).Length != 0)
            throw new Exception("registration must match both full names");
        const string targetRule = "Kingmaker.Designers.Mechanics.Buffs.DamageBonusAgainstTarget";
        const string calculate = "Kingmaker.RuleSystem.Rules.Damage.RuleCalculateDamage";
        if (RegisteredStages.For(targetRule, calculate).Length != 0 ||
            System.Linq.Enumerable.Single(RegisteredStages.For(targetRule, calculate, "target")) != "targetDamage")
            throw new Exception("target subscriptions must be discovered on the target");
        if (!AttackEffectRules.TargetDamageApplies(false, true, false, true, true, false, false) ||
            !AttackEffectRules.TargetDamageApplies(false, false, true, false, false, true, true) ||
             AttackEffectRules.TargetDamageApplies(false, false, false, true, true, false, false) ||
             AttackEffectRules.TargetDamageApplies(false, true, true, false, true, true, true) ||
             AttackEffectRules.TargetDamageApplies(true, true, true, true, true, true, true))
            throw new Exception("target damage eligibility");
        int damageSubtotal = 3;
        if (AttackEffectRules.TryAddDamage(ref damageSubtotal, null, 12, out _) ||
            AttackEffectRules.TryAddDamage(ref damageSubtotal, int.MaxValue, 2, out _) ||
            damageSubtotal != 3 ||
            !AttackEffectRules.TryAddDamage(ref damageSubtotal, 1, 15, out int damageDelta) ||
            damageDelta != 15 || damageSubtotal != 18)
            throw new Exception("unresolved spell bonus must preserve known damage and later bonuses");
        if (AttackEffectRules.MythicPenetration(5, false) != 2 ||
            AttackEffectRules.MythicPenetration(5, true) != 5 ||
            AttackEffectRules.MythicPenetration(1, false) != 0)
            throw new Exception("mythic spell penetration rank and greater feat");
        if (AttackEffectRules.SrBypass(true, null).Status != EffectDisposition.Applied ||
            AttackEffectRules.SrBypass(false, true).Status != EffectDisposition.Applied ||
            AttackEffectRules.SrBypass(false, false).Status != EffectDisposition.Ineligible ||
            AttackEffectRules.SrBypass(false, null).Status != EffectDisposition.ReadFailed)
            throw new Exception("resistance bypass must distinguish all spells, list mismatch and missing list");
        if (AttackEffectRules.UsesSkillForResistance(15, 16) != true ||
            AttackEffectRules.UsesSkillForResistance(15, 15) != false ||
            AttackEffectRules.UsesSkillForResistance(15, 14) != false ||
            AttackEffectRules.UsesSkillForResistance(15, null).HasValue)
            throw new Exception("resistance skill replacement must exceed caster level");
        if (!AttackEffectRules.MatchesDescriptorMask(7, 3) ||
            AttackEffectRules.MatchesDescriptorMask(1, 3) ||
            !AttackEffectRules.MatchesDescriptorMask(1, 0))
            throw new Exception("outgoing damage descriptor filter requires every selected flag");
        if (AttackEffectRules.SpellDamageCriticalMultiplier(true, false, 2, 3) != 3 ||
            AttackEffectRules.SpellDamageCriticalMultiplier(false, false, 2, 3) != 2 ||
            AttackEffectRules.SpellDamageCriticalMultiplier(true, true, 4, 3) != 2)
            throw new Exception("rider critical multiplier follows the action context");
        if (AttackEffectRules.CriticalEdge(20, true, 0) != 19 ||
            AttackEffectRules.CriticalEdge(19, true, 1) != 16)
            throw new Exception("critical range doubles from the weapon blueprint range");
        var ledger = new RuleDecisions();
        object fact = new object(), effect = new object();
        ledger.Discover(fact, effect, "attack");
        ledger.Discover(fact, effect, "attack");
        ledger.Discover(fact, effect, "damage");
        ledger.Record(fact, effect, "damage", new EffectDecision(EffectDisposition.Ineligible));
        if (System.Linq.Enumerable.Single(ledger.Missing).Stage != "attack") throw new Exception("silent omission");
        ledger.Record(fact, effect, "attack", new EffectDecision(EffectDisposition.Included));
        ledger.Discover(fact, effect, "attack");
        if (System.Linq.Enumerable.Any(ledger.Missing) || ledger.Values.Count != 2) throw new Exception("duplicate discovery");
        ledger.Record(fact, effect, "attack", new EffectDecision(EffectDisposition.Ineligible));
        ledger.Record(fact, effect, "attack", new EffectDecision(EffectDisposition.Included));
        if (ledger.Values.Count != 3) throw new Exception("mixed outcomes overwritten or duplicated");
        int n = 0;
        void Check(EffectDecision d, EffectDisposition status, int delta)
        {
            if (d.Status != status || d.Delta != delta) throw new Exception("attack rule mismatch " + n);
            n++;
        }
        foreach (var category in new[] { "Ray", "Longbow", "UnseenCategory" })
        {
            Check(AttackEffectRules.Focus(category, category, false, true), EffectDisposition.Applied, 1);
            Check(AttackEffectRules.Focus(category, category, true, true), EffectDisposition.Applied, 2);
            Check(AttackEffectRules.Focus(category, "Other", true, true), EffectDisposition.Ineligible, 0);
            Check(AttackEffectRules.Focus(category, category, true, true, true), EffectDisposition.Included, 0);
            Check(AttackEffectRules.Focus(category, category, false, false), EffectDisposition.Unsupported, 0);
        }
        Check(AttackEffectRules.Focus(null, "Ray", true, true), EffectDisposition.ReadFailed, 0);
        Check(AttackEffectRules.Distance(true, 11, 9, .5f, 1.5f, 3, true), EffectDisposition.Applied, 3);
        Check(AttackEffectRules.Distance(true, 11.001f, 9, .5f, 1.5f, 3, true), EffectDisposition.Ineligible, 0);
        Check(AttackEffectRules.Distance(false, 1, 9, 0, 0, 1, true), EffectDisposition.Ineligible, 0);
        Check(AttackEffectRules.Distance(true, 1, 9, 0, 0, 1, true, true), EffectDisposition.Included, 0);
        Check(AttackEffectRules.Distance(true, float.NaN, 9, 0, 0, 1, true), EffectDisposition.ReadFailed, 0);
        Console.WriteLine("PASS: " + n + " shared attack rule decisions");
    }
    static void VerifyRankedAttackTypeDamage()
    {
        var actor = new UnitEntityData();
        var weapon = new Kingmaker.Items.ItemEntityWeapon();
        var fact = new EntityFact { Rank = 2 };
        var rule = new Kingmaker.UnitLogic.Buffs.Components.WeaponAttackTypeDamageBonus {
            Type = WeaponRangeType.Melee, AttackBonus = 1,
            Value = new Kingmaker.UnitLogic.Mechanics.ContextValue { Value = 2 }
        };
        fact.Components.Add(new EntityFactComponent { Fact = fact, SourceBlueprintComponent = rule });
        actor.Facts.Entries.Add(fact);
        var notes = new System.Collections.Generic.List<string>();
        if (WeaponParameterDamageReader.Add(actor, weapon, 20, false, 10, notes, null) != 14)
            throw new Exception("live attack-type context and rank");
        weapon.Blueprint.Type.AttackType = Kingmaker.RuleSystem.AttackType.Ranged;
        if (WeaponParameterDamageReader.Add(actor, weapon, 20, false, 10, notes, null) != 10)
            throw new Exception("attack-type damage does not affect incompatible weapons");
    }

    static void VerifyCasterOwnedBuffCondition()
    {
        var caster = new UnitEntityData();
        var target = new UnitEntityData();
        var another = new UnitEntityData();
        var mark = new BlueprintUnitFact();
        var check = new ConditionsChecker { Conditions = new Condition[] {
            new ContextConditionHasBuffFromCaster { Buff = new TestLoadedReference { Cached = mark } }
        }};
        if (WeaponDamageConditions.Evaluate(check, target, caster) != false)
            throw new Exception("absent source mark");
        var fact = new EntityFact { Blueprint = mark,
            MaybeContext = new Kingmaker.UnitLogic.MechanicsContext { MaybeCaster = another } };
        target.Facts.Entries.Add(fact);
        if (WeaponDamageConditions.Evaluate(check, target, caster) != false)
            throw new Exception("another caster's mark cannot qualify");
        fact.MaybeContext.MaybeCaster = caster;
        if (WeaponDamageConditions.Evaluate(check, target, caster) != true)
            throw new Exception("owned target mark must qualify");
        fact.MaybeContext = null;
        if (WeaponDamageConditions.Evaluate(check, target, caster).HasValue)
            throw new Exception("unread mark owner must be unknown");
        var modifiers = new[] {
            new ProjectedModifier { Descriptor = 1, Value = 2 },
            new ProjectedModifier { Descriptor = 1, Value = 4 },
            new ProjectedModifier { Descriptor = 2, Value = 2, Stacks = true }
        };
        if (RuleBonusMath.Sum(modifiers) != 6)
            throw new Exception("highest insight and independent stacking modifier");
    }

    static void VerifySpellOutgoingDamage()
    {
        var spell = new SpellRollPart { Kind = DamageKind.Holy, Dice = 1, Sides = 4, PassedFactor = 1 };
        if (!spell.TryApplyOutgoingDamage(DamageKind.Holy, .5f))
            throw new Exception("ordinary unmitigated direct spell should support ratio");
        var result = SpellSequenceMath.Compute(new[] {spell}, 1, 1, 1, 1, 4, 2);
        if (result == null || Math.Abs(result.ExpectedDamage - 4.25) > 1e-9
            || Math.Abs(result.HpLoss - 2.25) > 1e-9 || Math.Abs(result.TemporaryHpLoss - 2) > 1e-9
            || Math.Abs(spell.MeanAfterDefense(false).Value - 4.25) > 1e-9)
            throw new Exception("spell ratio, same roll, bounded HP");
        var fixedDamage = new SpellRollPart { Kind = DamageKind.Holy, Dice = 0, Sides = 1, Bonus = 759, PassedFactor = 1 };
        if (!fixedDamage.TryApplyOutgoingDamage(DamageKind.Holy, .5f) || fixedDamage.MeanAfterDefense(false) != 1139)
            throw new Exception("native placeholder and rounding regression");
        var defense = new DefenseProfile { Complete = true };
        defense.Reduction[DamageKind.Holy] = 1;
        if (new SpellRollPart { Kind = DamageKind.Holy }.WithDefense(defense).TryApplyOutgoingDamage(DamageKind.Holy, .5f)
            || new SpellRollPart { Kind = DamageKind.Fire }.TryApplyOutgoingDamage(DamageKind.Holy, .5f))
            throw new Exception("unmodeled mitigation or different typed bonus is partial");
    }

    static void VerifyWeaponDamageConditions()
    {
        var actor = new UnitEntityData();
        var caster = new UnitEntityData();
        var target = new UnitEntityData();
        var wildShape = new BlueprintUnitFact();
        var element = new BlueprintUnitFact();
        var wildShapeRef = new TestLoadedReference { Cached = wildShape };
        var elementRef = new TestLoadedReference { Cached = element };
        actor.Facts.Entries.Add(new EntityFact { Blueprint = wildShape });
        actor.Facts.Entries.Add(new EntityFact { Blueprint = element });
        var boosted = new ConditionsChecker { Operation = Operation.And, Conditions = new Condition[] {
            new ContextConditionCasterHasFact { Fact = wildShapeRef },
            new ContextConditionCasterHasFact { Fact = elementRef }
        }};
        var normal = new ConditionsChecker { Operation = Operation.Or, Conditions = new Condition[] {
            new ContextConditionCasterHasFact { Fact = wildShapeRef, Not = true },
            new ContextConditionCasterHasFact { Fact = elementRef, Not = true }
        }};
        foreach (bool ownsWildShape in new[] {false, true})
        foreach (bool ownsElement in new[] {false, true})
        {
            caster.Facts.Entries.Clear();
            if (ownsWildShape) caster.Facts.Entries.Add(new EntityFact { Blueprint = wildShape, Active = false });
            if (ownsElement) caster.Facts.Entries.Add(new EntityFact { Blueprint = element });
            bool useD8 = ownsWildShape && ownsElement;
            if (WeaponDamageConditions.Evaluate(boosted, actor, caster) != useD8 ||
                WeaponDamageConditions.Evaluate(normal, actor, caster) != !useD8)
                throw new Exception("Elemental damage branches use owning caster facts and never add both dice sizes");
        }

        var lawful = new ConditionsChecker { Conditions = new Condition[] {
            new ContextConditionAlignment { Alignment = AlignmentComponent.Lawful }
        }};
        caster.Alignment.ValueRaw = Alignment.Lawful;
        if (WeaponDamageConditions.Evaluate(lawful, target, caster) != false)
            throw new Exception("Target alignment must not be borrowed from the caster");
        target.Alignment.ValueRaw = Alignment.Lawful;
        if (WeaponDamageConditions.Evaluate(lawful, target, caster) != true ||
            WeaponDamageConditions.Evaluate(boosted, actor, null) != null ||
            WeaponDamageConditions.Evaluate(new ConditionsChecker { Conditions = new Condition[] {new Condition()} }, target, caster) != null)
            throw new Exception("Known target alignment and unknown context must reach distinct outcomes");

        var mixed = new ConditionsChecker { Operation = Operation.Or, Conditions = new Condition[] {
            new Condition(), new ContextConditionAlignment { Alignment = AlignmentComponent.Lawful }
        }};
        if (WeaponDamageConditions.Evaluate(mixed, target, caster) != true)
            throw new Exception("A known true OR arm resolves the unsupported arm without guessing its value");

        var input = new BetaInput("actor", "target", "weapon", "turn", "conditions",
            6, 0, 11, 0, 1, 10, 20, 1, false, true, false, defense: new DefenseProfile { Complete = true });
        foreach (var alignment in new[] { Alignment.Lawful, Alignment.Neutral })
        {
            target.Alignment.ValueRaw = alignment;
            var additions = new System.Collections.Generic.List<DamageComponentSnapshot>();
            if (WeaponDamageConditions.Evaluate(lawful, target, caster) == true)
                additions.Add(new DamageComponentSnapshot(new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Holy }, false, null));
            var row = BetaModel.Build(input.WithPreparedDamage(additions), "blessing").Rows[0];
            double expected = alignment == Alignment.Lawful ? 13.5 : 10;
            if (Math.Abs(row.AfterDefense.Normal.Mean - expected) > 1e-9)
                throw new Exception("Lawful-target condition must affect the final conditional damage");
        }
    }
    static void VerifyOutgoingDamageBonusUsesSameRoll()
    {
        var defense = new DefenseProfile { Complete = true };
        var input = new BetaInput("actor", "target", "weapon", "turn", "ratio",
            6, 0, 11, 1, 4, 0, 20, 2, false, true, false,
            components: new[] { new DamageComponentSnapshot(new DamageTerm(1, 4, 0, true) {
                Kind = DamageKind.Holy, PrimaryWeaponDamage = true }, false, null) }, defense: defense)
            .WithConcealment(0, "ratio", 0, true).WithActionAttackFlags(true, false, true);
        var amplified = input.WithOutgoingDamageBonus(DamageKind.Holy, .5f);
        var preview = BetaModel.Build(amplified, "ratio");
        var row = preview.Rows[0].AfterDefense.Normal;
        // Core d4 rolls 1, 2, 3, 4 give totals 2, 4, 5, 6 after the
        // engine's +1 placeholder and ties-to-even percentage rounding.
        var hp = BetaModel.ExactHealthLoss(new[] { preview }, 4, 2, out var reason);
        if (row.Min != 2 || row.Max != 6 || Math.Abs(row.Mean - 4.25) > 1e-9 || !hp.HasValue
            || Math.Abs(hp.Value.Main - 2.25) > 1e-9 || Math.Abs(hp.Value.Temporary - 2) > 1e-9)
            throw new Exception("outgoing damage bonus and health must use the same dice: " + reason);
        var resistant = new DefenseProfile { Complete = true };
        resistant.Reduction[DamageKind.Holy] = 1;
        var limited = new BetaInput("actor", "target", "weapon", "turn", "ratio",
            6, 0, 11, 1, 4, 0, 20, 2, false, true, false, components: input.Components, defense: resistant);
        if (!ReferenceEquals(limited, limited.WithOutgoingDamageBonus(DamageKind.Holy, .5f)))
            throw new Exception("unsupported bonus and typed resistance need a partial result");
    }

    static void VerifyTargetBuffRankDamage()
    {
        var target = new UnitEntityData();
        var mark = new BlueprintUnitFact();
        var rank = new ContextConditionBuffRank { Buff = new TestLoadedReference { Cached = mark },
            RankValue = new Kingmaker.UnitLogic.Mechanics.ContextValue {
                ValueType = Kingmaker.UnitLogic.Mechanics.ContextValueType.Simple, Value = 2
            }
        };
        var checker = new ConditionsChecker { Conditions = new Condition[] { rank } };
        if (WeaponDamageConditions.Evaluate(checker, target, null, allowRankSnapshot: true) != false)
            throw new Exception("an absent rank-based target mark does not trigger bonus damage");
        var fact = new EntityFact { Blueprint = mark, Rank = 1 };
        target.Facts.Entries.Add(fact);
        if (WeaponDamageConditions.Evaluate(checker, target, null, allowRankSnapshot: true) != false)
            throw new Exception("one stack remains below the trigger");
        fact.Rank = 2;
        if (WeaponDamageConditions.Evaluate(checker, target, null, allowRankSnapshot: true) != true
            || WeaponDamageConditions.Evaluate(checker, target, null) != null)
            throw new Exception("two stacks allow a current single strike; full attacks need projected state");
    }

    static void VerifyOutgoingDamageConversion()
    {
        var actor = new UnitEntityData();
        var target = new UnitEntityData();
        var holy = new Kingmaker.UnitLogic.FactLogic.ChangeOutgoingDamageType {
            Type = new Kingmaker.RuleSystem.Rules.Damage.DamageTypeDescription {
                Energy = Kingmaker.Enums.Damage.DamageEnergyType.Holy
            }
        };
        var fact = new EntityFact { Blueprint = new BlueprintUnitFact(), Active = true };
        var runtime = new EntityFactComponent { Fact = fact, SourceBlueprintComponent = holy };
        fact.Components.Add(runtime);
        actor.Facts.Entries.Add(fact);
        var notes = new System.Collections.Generic.List<string>();
        var defense = new DefenseProfile { Complete = true, PhysicalDecline = 0 };
        defense.Immunities.Add(DamageKind.Fire);
        var input = new BetaInput("actor", "target", "weapon", "turn", "conversion",
            6, 0, 11, 0, 1, 10, 20, 1, false, true, false, defense: defense);
        input = input.WithPreparedDamage(new System.Collections.Generic.List<DamageComponentSnapshot> {
            new DamageComponentSnapshot(new DamageTerm(0, 1, 4, false) { Kind = DamageKind.Fire }, false, null)
        });
        var kind = WeaponDamageConversion.Read(actor, target, notes);
        var projected = input.WithDamageConversion(kind);
        if (kind != DamageKind.Holy || notes.Count != 0
            || BetaModel.Build(input, "physical").Rows[0].AfterDefense.Normal.Mean != 0
            || BetaModel.Build(projected, "holy").Rows[0].AfterDefense.Normal.Mean != 14)
            throw new Exception("convert weapon damage and additions before target immunity");
        runtime.IsSubscribedOnEventBus = false;
        if (WeaponDamageConversion.Read(actor, target, notes) != null)
            throw new Exception("conversion must use live event subscriptions");
        runtime.IsSubscribedOnEventBus = true;
        fact.Components.Add(new EntityFactComponent { Fact = fact,
            SourceBlueprintComponent = new Kingmaker.UnitLogic.FactLogic.ChangeOutgoingDamageType {
                Type = new Kingmaker.RuleSystem.Rules.Damage.DamageTypeDescription {
                    Energy = Kingmaker.Enums.Damage.DamageEnergyType.Cold
                }
            }
        });
        if (WeaponDamageConversion.Read(actor, target, notes) != null || notes.Count != 1)
            throw new Exception("competing types retain partial damage and a diagnostic");
    }

    static void VerifyTargetFactAndAlignmentDamage()
    {
        var caster = new UnitEntityData();
        var target = new UnitEntityData();
        var marker = new BlueprintUnitFact();
        var outsider = new BlueprintUnitFact();
        var demon = new BlueprintUnitFact();
        var studied = new ConditionsChecker { Operation = Operation.And, Conditions = new Condition[] {
            new ContextConditionAlignmentDifference { AlignmentStepDifference = 4 },
            new ContextConditionHasFact { Fact = new TestLoadedReference { Cached = marker } }
        }};
        var outsiderOrDemon = new OrAndLogic { ConditionsChecker = new ConditionsChecker {
            Operation = Operation.Or, Conditions = new Condition[] {
                new ContextConditionHasFact { Fact = new TestLoadedReference { Cached = outsider } },
                new ContextConditionHasFact { Fact = new TestLoadedReference { Cached = demon } }
            }
        }};
        var angelic = new ConditionsChecker { Operation = Operation.And, Conditions = new Condition[] {
            new ContextConditionAlignment { Alignment = AlignmentComponent.Evil }, outsiderOrDemon
        }};
        var input = new BetaInput("actor", "target", "weapon", "turn", "target damage",
            6, 0, 11, 0, 1, 10, 20, 1, false, true, false, defense: new DefenseProfile { Complete = true });
        caster.Alignment.ValueRaw = Alignment.LawfulGood;
        caster.Facts.Entries.Add(new EntityFact { Blueprint = marker });
        caster.Facts.Entries.Add(new EntityFact { Blueprint = outsider });
        foreach (var alignment in new[] { Alignment.Lawful, Alignment.Neutral, Alignment.Evil })
        foreach (bool marked in new[] { false, true })
        {
            target.Alignment.ValueRaw = alignment;
            target.Facts.Entries.Clear();
            if (marked) target.Facts.Entries.Add(new EntityFact { Blueprint = marker });
            bool expected = marked && alignment != Alignment.Lawful;
            CheckDamage(studied, 2, DamageKind.Divine, expected ? 17 : 10);
        }
        foreach (bool evil in new[] { false, true })
        foreach (BlueprintUnitFact trait in new[] { null, outsider, demon })
        {
            target.Alignment.ValueRaw = evil ? Alignment.Evil : Alignment.Good;
            target.Facts.Entries.Clear();
            if (trait != null) target.Facts.Entries.Add(new EntityFact { Blueprint = trait });
            CheckDamage(angelic, 1, DamageKind.Holy, evil && trait != null ? 13.5 : 10);
        }

        var loop = new OrAndLogic();
        loop.ConditionsChecker = new ConditionsChecker { Conditions = new Condition[] {loop} };
        if (WeaponDamageConditions.Evaluate(loop.ConditionsChecker, target, caster) != null)
            throw new Exception("Cyclic condition groups must stay unverified");

        void CheckDamage(ConditionsChecker checker, int dice, DamageKind kind, double expected)
        {
            var terms = new System.Collections.Generic.List<DamageComponentSnapshot>();
            if (WeaponDamageConditions.Evaluate(checker, target, caster) == true)
                terms.Add(new DamageComponentSnapshot(new DamageTerm(dice, 6, 0, false) { Kind = kind }, false, null));
            var row = BetaModel.Build(input.WithPreparedDamage(terms), "damaged").Rows[0];
            if (Math.Abs(row.AfterDefense.Normal.Mean - expected) > 1e-9)
                throw new Exception("Target fact and nested alignment conditions must change displayed damage");
        }
    }
}
