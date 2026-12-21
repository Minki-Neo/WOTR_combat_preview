using System;
using System.Collections.Generic;
using System.Linq;
using CombatPreview;
using Kingmaker.Designers.EventConditionActionSystem.Conditions;
using Kingmaker.Designers.EventConditionActionSystem.Evaluators;
using Kingmaker.ElementsSystem;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Abilities.Components.Base;
using Kingmaker.UnitLogic.Mechanics.Conditions;
static class SpellSequenceTests
{
    static int count;
    static void Near(double value, double expected, string message)
    { count++; if (Math.Abs(value - expected) > 1e-9) throw new Exception(message + ": " + value + " != " + expected); }

    static void ProjectileDeliverySelectsActionBranch()
    {
        var root = new AbilityDeliverProjectile { Type = AbilityProjectileType.Simple };
        var ricochet = new AbilityDeliverRicochet { ConfiguredLayer = 1 };
        var mainTarget = new ContextConditionIsMainTarget();
        var layer = new DeliverEffectLayer();
        var layerZero = new IsEqual { FirstValue = layer, SecondValue = new IntConstant { Value = 0 } };
        var reversed = new IsEqual { FirstValue = new IntConstant { Value = 1 }, SecondValue = layer };
        var unknown = new IsEqual { FirstValue = layer, SecondValue = new IntEvaluator() };
        var direct = SpellDeliveryContext.DirectProjectile(new object[] { ricochet, root }, root, true, false);
        if (direct.Read(layerZero) != true || direct.Read(reversed) != false || direct.Read(mainTarget) != true
            || direct.Read(unknown).HasValue || !direct.HasDependentDelivery)
            throw new Exception("only the actual root layer and selected target may select the primary projectile branch");
        var weapon = new AbilityDeliverAttackWithWeapon();
        if (SpellDeliveryContext.DirectProjectile(new object[] { weapon, root }, root, true, false).Read(layerZero).HasValue
            || SpellDeliveryContext.DirectProjectile(new object[] { root, weapon }, root, true, false).Read(layerZero) != true)
            throw new Exception("the first layer-zero delivery must own the selected target");
        foreach (var unresolved in new[] {
            SpellDeliveryContext.DirectProjectile(new object[] { root, new AbilitySelectTarget() }, root, true, false),
            SpellDeliveryContext.DirectProjectile(new object[] { root }, root, true, true),
            SpellDeliveryContext.DirectProjectile(new object[] { root }, root, false, false),
            SpellDeliveryContext.DirectProjectile(new object[] { ricochet }, root, true, false),
            SpellDeliveryContext.DirectProjectile(new object[] { new AbilityDeliverEffect(), root }, root, true, false)
        })
            if (unresolved.Read(layerZero).HasValue || unresolved.Read(mainTarget).HasValue)
                throw new Exception("an unproven delivery or area target must leave conditions unresolved");
        var output = SpellBranchMath.Projection(7, 2, 9);
        output["primaryDeliveryOnly"] = direct.HasDependentDelivery;
        var metadata = new Dictionary<string, object> { ["branchPreview"] = output };
        var estimate = SpellDisplayEstimate.Read(metadata, null);
        Near(estimate.Damage, 9, "unmodeled dependent delivery must retain the first delivery's damage");
        if (estimate.Basis != "첫 전달 기준 · 연쇄 전달 미반영")
            throw new Exception("the displayed estimate must state its first-delivery scope");
        Console.WriteLine("PASS: primary projectile layer and target conditions with unmodeled dependent or area delivery");
    }

    static void ImpactAreaUsesOneAttackAndPerTargetEffects()
    {
        var projectile = new AbilityDeliverProjectile { Type = AbilityProjectileType.Simple };
        var check = new ContextConditionIsMainTarget();
        var components = new object[] { projectile, new AbilityTargetsAround(), new AbilityDeliverAttackWithWeapon() };
        var main = new object();
        var splash = new object();
        var direct = SpellDeliveryContext.DirectProjectile(components, projectile, true, false, true);
        var nearby = SpellDeliveryContext.DirectProjectile(components, projectile, true, false, false);
        var unconfirmed = SpellDeliveryContext.DirectProjectile(components, projectile, true, false);
        if (direct.Read(check) != true || nearby.Read(check) != false || unconfirmed.Read(check).HasValue
            || !ReferenceEquals(nearby.AttackTarget(splash, main), main)
            || unconfirmed.AttackTarget(splash, null) != null
            || nearby.AppliesWeaponDamageTo(splash, main)
            || unconfirmed.AppliesWeaponDamageTo(splash, null)
            || !direct.AppliesWeaponDamageTo(main, main))
            throw new Exception("impact area must use the aim unit's roll and reserve bow damage for that unit");

        foreach (var unsupported in new[] {
            components.Append(new AbilityEffectMiss()).ToArray(),
            components.Append(new AbilityTargetsAround()).ToArray(),
            new object[] { projectile, new AbilityTargetsAround { SpreadSpeed = new Kingmaker.Utility.Feet { Meters = 1 } } },
            components.Append(new AbilityDeliverRicochet { ConfiguredLayer = 1 }).ToArray()
        })
            if (SpellDeliveryContext.DirectProjectile(unsupported, projectile, true, false, false).HasImpactArea)
                throw new Exception("miss effects, delayed or multiple area selection, and chain layers must remain unresolved");

        void Display(SpellDeliveryContext context, object recipient, double sr, double failsSave, int temporary,
            double damage, double bodyLoss, double temporaryLoss)
        {
            // The splash recipient's own hypothetical chance to be hit is 20%.
            double hit = ReferenceEquals(context.AttackTarget(recipient, main), main) ? .75 : .20;
            bool directBranch = context.Read(check) == true;
            var (reach, _) = SpellBranchMath.Delivery(hit, sr, false);
            var part = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = directBranch ? 12 : 6 };
            var outcome = SpellBranchMath.Damage(new[] { part }, 100, temporary, 0, true, false, false).Sequence;
            double weight = reach * (directBranch ? 1 : failsSave);
            var metadata = new Dictionary<string, object> { ["branchPreview"] =
                SpellBranchMath.Projection(outcome.HpLoss * weight, outcome.TemporaryHpLoss * weight, outcome.ExpectedDamage * weight) };
            var estimate = SpellDisplayEstimate.Read(metadata, null);
            HealthProjectionSelection.SpellDisplay(metadata, 100, 100, temporary, estimate, false,
                out double? body, out double? temp);
            Near(estimate.Damage, damage, "impact damage uses recipient-specific branching, SR and Reflex");
            Near(body.Value, bodyLoss, "impact body HP loss uses the recipient's HP and the shared attack");
            Near(temp.Value, temporaryLoss, "impact temporary HP loss uses the recipient's HP and the shared attack");
        }

        Display(direct, main, .8, 0, 3, 7.2, 5.4, 1.8);
        Display(nearby, splash, .5, .4, 1, .9, .75, .15);
    }

    static void ImpactAreaMembershipReachesDisplay()
    {
        var caster = new Kingmaker.EntitySystem.Entities.UnitEntityData();
        var aimed = new Kingmaker.EntitySystem.Entities.UnitEntityData { Position = 0, EyePosition = 5, Enemy = true };
        var enemy = new Kingmaker.EntitySystem.Entities.UnitEntityData { Position = 6, Enemy = true };
        var blocked = new Kingmaker.EntitySystem.Entities.UnitEntityData { Position = 6, Enemy = true, Blocked = true };
        var ally = new Kingmaker.EntitySystem.Entities.UnitEntityData { Position = 4, IsPlayerFaction = true };
        var neutral = new Kingmaker.EntitySystem.Entities.UnitEntityData { Position = 5, AttackableNeutral = true };
        var bystander = new Kingmaker.EntitySystem.Entities.UnitEntityData { Position = 5 };
        var wrongOrigin = new Kingmaker.EntitySystem.Entities.UnitEntityData { Position = 1 };
        var selector = new AbilityTargetsAround { AoERadius = new Kingmaker.Utility.Feet { Meters = 2 } };
        var units = Kingmaker.Designers.GameHelper.Units;
        units.Clear();
        units.AddRange(new[] { enemy, blocked, ally, neutral, bystander, wrongOrigin });
        try
        {
            var reached = SpellImpactArea.ReadTargets(selector, aimed);
            if (!reached.SequenceEqual(new[] { enemy, ally, neutral, bystander }))
                throw new Exception("impact area must use the target's eye position, radius and game LOS query");
            Kingmaker.Designers.GameHelper.Unavailable = true;
            if (SpellImpactArea.ReadTargets(selector, aimed) != null)
                throw new Exception("an unread area must remain distinct from an empty area");
        }
        finally
        {
            units.Clear();
            Kingmaker.Designers.GameHelper.Unavailable = false;
        }

        if (SpellImpactArea.Includes(selector, caster, ally, false, false) != true
            || SpellImpactArea.Includes(selector, caster, neutral, false, false) != true
            || SpellImpactArea.Includes(selector, caster, bystander, false, false) != false
            || SpellImpactArea.Includes(selector, caster, neutral, true, true) != false
            || SpellImpactArea.Includes(selector, caster, ally, true, null).HasValue
            || SpellImpactArea.Includes(selector, caster, enemy, true, null) != true)
            throw new Exception("area relationship and Selective are independent from clicking a friendly target");
        selector.Conditions.Conditions = new Condition[] { new ContextConditionIsAlly() };
        if (SpellImpactArea.Includes(selector, caster, ally, true, true, _ => true) != true
            || SpellImpactArea.Includes(selector, caster, ally, true, false, _ => false) != false
            || SpellImpactArea.Includes(selector, caster, ally, true, false).HasValue)
            throw new Exception("explicit ally conditions control the exception and unresolved conditions remain unknown");

        var metadata = new Dictionary<string, object> {
            ["impactAreaEffectEligible"] = false,
            ["branchPreview"] = SpellBranchMath.Projection(7, 2, 9)
        };
        var excluded = SpellDisplayEstimate.Read(metadata, null);
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 4, excluded, false, out var hp, out var temp);
        Near(excluded.Damage, 0, "confirmed excluded target must receive no burst damage");
        Near(hp.Value, 0, "excluded burst target retains body HP");
        Near(temp.Value, 0, "excluded burst target retains temporary HP");
        metadata["impactAreaEffectEligible"] = null;
        var conditional = SpellDisplayEstimate.Read(metadata, null);
        Near(conditional.Damage, 9, "unconfirmed membership retains damage conditional on selection");
        if (!conditional.Approximate || !conditional.Basis.Contains("범위 조건 충족 시"))
            throw new Exception("unconfirmed impact membership must label the conditional result");

        var weaponOnly = SpellBranchMath.Projection(0, 3, 3);
        weaponOnly["preSpellWeaponIncluded"] = true;
        weaponOnly["weaponOnlyAfterSpellBlock"] = true;
        weaponOnly["outcomes"] = new[] { new Dictionary<string, object> {
            ["path"] = "명중 · 폭발 적용 대상 제외", ["chancePerCast"] = .75, ["hpLossIfReached"] = 0.0
        } };
        metadata["impactAreaEffectEligible"] = false;
        metadata["branchPreview"] = weaponOnly;
        var checks = new[] { new SpellCheckRecord { Kind = "attack", Status = "Estimated", Probability = .75 },
            new SpellCheckRecord { Kind = "sr", Status = "TargetExcluded", Probability = 0 } };
        var estimate = SpellDisplayEstimate.Read(metadata, checks);
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 4, estimate, false, out hp, out temp);
        Near(estimate.Damage, 3, "excluding the burst does not remove the independent prior weapon damage");
        Near(temp.Value, 3, "weapon-only branch still spends temporary HP");
        var table = SpellOutcomePresentation.Build(metadata, checks);
        Near(table.Rows.Sum(row => row.Chance ?? 0), 1, "blocked spell with weapon damage must appear once in the outcome table");
    }
    static void WeaponDamageInConditionalSpell()
    {
        var protection = new[] { new SpellProtection { Order = 4, Remaining = 6, PerHit = 6 } };
        var caster = new Kingmaker.EntitySystem.Entities.UnitEntityData();
        var target = new Kingmaker.EntitySystem.Entities.UnitEntityData {
            ProjectileDefense = new DefenseProfile { Complete = true, OrderedEnergySourcesKnown = true }
        };
        SupportedCombatRules.AddEnergyResistance(target.ProjectileDefense, DamageKind.Fire, 6, 4, 6);
        var weapon = new Kingmaker.Items.ItemEntityWeapon { Id = "equipped bow" };
        var source = new object();
        weapon.ProjectileTraits.EnergyDice.Add(new DamageComponentSnapshot(new DamageTerm(0, 1, 8, false) {
            Kind = DamageKind.Fire
        }, true, null, "fire enchantment", source));
        // An unread component must leave the known enchantment in the estimate.
        weapon.ProjectileTraits.EnergyDice.Add(new DamageComponentSnapshot(new DamageTerm(0, 1, 30, false) {
            Kind = DamageKind.Direct
        }, true, null, "unknown enchantment", null));
        var previousSettings = Main.Settings;
        var previousDiagnostics = Main.Diagnostics;
        ProjectileWeaponDamageReader weaponDamage;
        try
        {
            Main.Settings = new AuditSettings { LocalDiagnostics = true };
            var diagnostics = Main.Diagnostics = new AuditDiagnostics();
            using (var audit = EffectAudit.Begin(caster, target, null, "spell"))
            {
                weaponDamage = ProjectileWeaponDamageReader.Read(caster, target, weapon);
                if (!Equals(audit.Summary()["partial"], true))
                    throw new Exception("an unread equipped component must mark the estimate partial");
            }
            if (!diagnostics.Events.Any(entry => Equals(entry["reason"], "UnreadWeaponDamageKind/Direct")
                && ReferenceEquals(entry["source"], weapon)))
                throw new Exception("an unread equipped component must report the source weapon");
        }
        finally
        {
            Main.Settings = previousSettings;
            Main.Diagnostics = previousDiagnostics;
        }
        var knownWeapon = new Kingmaker.Items.ItemEntityWeapon { Id = "known bow" };
        knownWeapon.ProjectileTraits.EnergyDice.Add(weapon.ProjectileTraits.EnergyDice[0]);
        var knownDamage = ProjectileWeaponDamageReader.Read(caster, target, knownWeapon);
        var fullPacketList = Enumerable.Range(0, 12).Select(_ => new SpellRollPart()).ToList();
        bool incompletePool = false;
        int retained = knownDamage.Prepend(fullPacketList, new List<string>(), ref incompletePool);
        if (retained != 0 || !knownDamage.CoverageIncomplete(retained) || knownDamage.CoverageIncomplete(1))
            throw new Exception("the packet budget must distinguish omitted equipment damage from a complete projection");

        var replacement = new Kingmaker.Items.ItemEntityWeapon { Id = "replacement bow" };
        var replacementDamage = ProjectileWeaponDamageReader.Read(caster, target, replacement);
        if (!weaponDamage.MayDepleteProtection || replacementDamage.HasDamage || replacementDamage.Fallback(.8, 100, 4) != null
            || SpellBranchMath.MayDepleteProtection(new[] { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1,
                Bonus = 5, BeforeSpellResistance = true, Protections = protection } }))
            throw new Exception("weapon damage must identify whether pool-dependent branch conditions can change");

        var (spell, resisted) = weaponDamage.Delivery(.8, .5);
        Near(spell + resisted, .8, "the resisted weapon branch and spell branches partition hits");
        var leaves = new List<(double Weight, SpellSequenceResult State)>();
        Add(resisted, 0);
        Add(spell / 2, 5);
        Add(spell / 2, 10);

        void Add(double weight, int spellDamage)
        {
            var parts = new List<SpellRollPart>();
            if (spellDamage > 0) parts.Add(new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = spellDamage,
                Protections = protection });
            var formulas = new List<string>();
            bool incomplete = false;
            if (weaponDamage.Prepend(parts, formulas, ref incomplete) != 1 || !parts[0].BeforeSpellResistance ||
                parts[0].SharedRoll == 0 || parts[0].SourceEvidence != source || incomplete ||
                !formulas.Single().StartsWith("fire enchantment", StringComparison.Ordinal))
                throw new Exception("read equipped damage and its source must reach each branch");
            var (sequence, _) = SpellBranchMath.Damage(parts.ToArray(), 100, 4, 0, true, false, true);
            leaves.Add((weight, sequence));
        }

        double Total(Func<SpellSequenceResult,double> value) => SpellBranchMath.IndependentExpectation(leaves
            .Select(leaf => new BranchContribution { Weight = leaf.Weight, Value = value(leaf.State) }).ToArray()).Value;
        var branch = SpellBranchMath.Projection(Total(s => s.HpLoss), Total(s => s.TemporaryHpLoss), Total(s => s.ExpectedDamage));
        branch["preSpellWeaponIncluded"] = true;
        var metadata = new Dictionary<string, object> {
            ["branchPreview"] = branch,
            ["stagedOutcome"] = SpellBranchMath.Projection(0, 0, 0)
        };
        void Display(double damage, double hp, double temp)
        {
            var display = SpellDisplayEstimate.Read(metadata, null);
            HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 4, display, false, out double? main, out double? shield);
            if (!main.HasValue || !shield.HasValue) throw new Exception("branch weapon damage must reach the selected HP projection");
            Near(display.Damage, damage, "displayed damage must retain the weapon damage in all reached branches");
            Near(main.Value, hp, "displayed body HP must follow the selected weapon and spell branch");
            Near(shield.Value, temp, "displayed temporary HP includes the resisted weapon branch");
        }
        Display(4.6, 2.2, 2.4);
        if (!weaponDamage.CoverageIncomplete(1) || replacementDamage.CoverageIncomplete(0))
            throw new Exception("a known component cannot mask another unread equipped component");
        branch["preSpellWeaponDamageIncomplete"] = weaponDamage.CoverageIncomplete(1);
        void RequirePartialWeaponDisplay()
        {
            var estimate = SpellDisplayEstimate.Read(metadata, null);
            var health = HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 4, estimate, false, out _, out _);
            if (!estimate.WeaponDamageIncomplete || !estimate.Approximate || !estimate.Basis.Contains("일부 활 피해 미확인") ||
                !Equals(health["approximate"], true))
                throw new Exception("unread equipment damage must qualify both the damage and HP shown from known components");
        }
        RequirePartialWeaponDisplay();
        metadata.Remove("branchPreview");
        metadata.Remove("stagedOutcome");
        metadata["spellDamage"] = new Dictionary<string, object> {
            ["sequenceProjection"] = branch,
            ["terms"] = new List<Dictionary<string, object>> { new() { ["hpDamage"] = true } }
        };
        Display(4.6, 2.2, 2.4);
        RequirePartialWeaponDisplay();
        metadata.Remove("spellDamage");
        metadata["branchPreview"] = branch;

        metadata.Remove("stagedOutcome");
        metadata["registeredSpellImmunity"] = true;
        var checks = new[] {
            new SpellCheckRecord { Kind = "attack", Status = "Estimated", Probability = .8 },
            new SpellCheckRecord { Kind = "sr", Status = "Immune", Probability = 0 }
        };
        weaponDamage.AppendBlockedSpell(metadata, "주문 면역", checks[0].Probability, 100, 4);
        Display(1.6, 0, 1.6);
        RequirePartialWeaponDisplay();
        weaponDamage.AppendBlockedSpell(metadata, "주문 면역", 0, 100, 4);
        Display(0, 0, 0);
        if (SpellDisplayEstimate.Read(metadata, checks).WeaponDamageIncomplete)
            throw new Exception("omitted on-hit damage cannot change a guaranteed miss");
        weaponDamage.AppendBlockedSpell(metadata, "주문 면역", checks[0].Probability, 100, 4);
        var table = SpellOutcomePresentation.Build(metadata, checks);
        Near(table.Rows.Sum(row => row.Chance ?? 0), 1, "immune spell keeps a single weapon hit branch and a miss branch");
        if (table.Rows.Single(row => row.Path.Contains("주문 면역")).Chance != .8)
            throw new Exception("spell immunity must not replace the already-resolved weapon attack");

        checks[0].Probability = null;
        weaponDamage.AppendBlockedSpell(metadata, "주문 면역", null, 100, 4);
        var unknown = SpellDisplayEstimate.Read(metadata, checks);
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 4, unknown, false, out var unknownHp, out var unknownTemp);
        if (unknown.Source != "preSpellWeaponUnresolved" || unknownHp.HasValue || unknownTemp.HasValue)
            throw new Exception("unresolved weapon hit must not become zero HP loss through spell immunity");
        var unknownTable = SpellOutcomePresentation.Build(metadata, checks);
        if (unknownTable.Rows.Count != 2 || unknownTable.Rows.Any(row => row.Chance.HasValue))
            throw new Exception("unresolved weapon hit must remain unknown in the outcome table");

        metadata.Remove("branchPreview");
        replacementDamage.AppendBlockedSpell(metadata, "주문 면역", .8, 100, 4);
        Display(0, 0, 0);
        if (metadata.ContainsKey("branchPreview"))
            throw new Exception("spell immunity without independent weapon damage keeps its ordinary result");

        var onlyWeapon = weaponDamage.Fallback(.8, 100, 4);
        metadata["branchPreview"] = new Dictionary<string, object>(onlyWeapon) { ["preSpellWeaponIncluded"] = true };
        Display(1.6, 0, 1.6);

        metadata["branchPreview"] = SpellBranchMath.Projection(null, null, null);
        metadata["preSpellWeaponFallback"] = onlyWeapon;
        Display(1.6, 0, 1.6);

        var resistance = checks[1];
        var rolls = new D20RollModel();
        resistance.Status = "Estimated";
        resistance.Probability = rolls.Resistance(18, 38);
        Near(resistance.Probability.Value, .05, "meeting SR with a natural 20 passes the check");
        if (SpellEffectBlocks.FromCheck(resistance) != SpellEffectBlock.None)
            throw new Exception("any reachable penetration roll must still reach the spell branch");
        resistance.Probability = 1e-12;
        if (SpellEffectBlocks.FromCheck(resistance) != SpellEffectBlock.None)
            throw new Exception("rounded display percentages must not decide the resistance block");
        resistance.Probability = rolls.Resistance(18, 39);
        var block = SpellEffectBlocks.FromCheck(resistance);
        if (block != SpellEffectBlock.Resistance)
            throw new Exception("a fully modeled resistance check with no passing roll must stop the spell effect");
        resistance.Status = "Unavailable";
        if (SpellEffectBlocks.FromCheck(resistance) != SpellEffectBlock.None)
            throw new Exception("unresolved resistance must never be treated as a proven block");
        resistance.Status = "Estimated";
        checks[0].Probability = .8;
        metadata.Clear();
        metadata["spellEffectBlock"] = block.ToString();
        metadata["impactAreaEffectEligible"] = null;
        metadata["stagedOutcome"] = SpellBranchMath.Projection(7, 2, 9);
        Display(0, 0, 0);
        var blocked = SpellDisplayEstimate.Read(metadata, checks);
        if (blocked.Source != "spellResistanceBlocked" || blocked.Approximate)
            throw new Exception("a certain resistance block has its own display result regardless of area uncertainty");
        table = SpellOutcomePresentation.Build(metadata, checks);
        Near(table.Rows.Sum(row => row.Chance ?? 0), 1, "pure spell block partitions misses and resisted hits");
        Near(table.Rows.Single(row => row.Path == "SR 차단").Chance.Value, .8, "pure spell resistance follows delivery hit");

        weaponDamage.AppendBlockedSpell(metadata, SpellEffectBlocks.Label(block), checks[0].Probability, 100, 4);
        metadata["castFailureCheck"] = new Dictionary<string, object> { ["pass"] = .5 };
        Display(.8, 0, .8);
        table = SpellOutcomePresentation.Build(metadata, checks);
        Near(table.Rows.Sum(row => row.Chance ?? 0), 1, "fully resisted weapon spell retains cast, miss and weapon-only branches");
        Near(table.Rows.Single(row => row.Path == "명중 · 주문 저항 차단").Chance.Value, .4,
            "resisted weapon-only branch is weighted by cast success and delivery hit");

        metadata.Remove("castFailureCheck");
        weaponDamage.AppendBlockedSpell(metadata, SpellEffectBlocks.Label(block), .8, 100, 4, singleDelivery: false);
        var unknownDeliveries = SpellDisplayEstimate.Read(metadata, checks);
        var unknownDeliveriesTable = SpellOutcomePresentation.Build(metadata, checks);
        if (unknownDeliveries.Source != "preSpellWeaponUnresolved" || unknownDeliveriesTable.Rows.Any(row => row.Chance.HasValue))
            throw new Exception("unconfirmed delivery count must not reuse a single-projectile expectation");

        metadata.Clear();
        resistance.Status = "Unavailable";
        resistance.Probability = null;
        metadata["spellDamage"] = new Dictionary<string, object> { ["expectedApproximateTotal"] = 15.0 };
        void AppendFallback(bool single = true, double? hit = .8) =>
            ProjectileWeaponDamageReader.AppendKnownFallback(metadata, caster, target, weapon, single, hit, 100, 4);
        AppendFallback(single: false);
        AppendFallback(hit: null);
        if (metadata.ContainsKey("preSpellWeaponFallback"))
            throw new Exception("unknown delivery count or hit must not manufacture a weapon estimate");
        try
        {
            Main.Settings = new AuditSettings { LocalDiagnostics = true };
            var diagnostics = Main.Diagnostics = new AuditDiagnostics();
            using (EffectAudit.Begin(caster, target, null, "spell")) AppendFallback();
            if (!diagnostics.Events.Any(entry => Equals(entry["reason"], "PreSpellWeaponDamageOnly")
                && ReferenceEquals(entry["source"], weapon)))
                throw new Exception("the retained partial weapon projection must report its source and scope");
        }
        finally
        {
            Main.Settings = previousSettings;
            Main.Diagnostics = previousDiagnostics;
        }
        var fallback = SpellDisplayEstimate.Read(metadata, checks);
        Display(1.6, 0, 1.6);
        if (fallback.Source != "preSpellWeaponFallback" || SpellEffectBlocks.Read(metadata) != SpellEffectBlock.None)
            throw new Exception("an unavailable resistance check keeps the known weapon estimate without asserting a block");
        RequirePartialWeaponDisplay();

        resistance.Status = "Estimated";
        resistance.Probability = .5;
        var fallbackModel = (Dictionary<string, object>)metadata["spellDamage"];
        metadata["branchPreview"] = SpellBranchMath.Projection(5, 2, 7);
        fallbackModel["sequenceProjection"] = SpellBranchMath.Projection(4, 2, 6);
        Display(1.6, 0, 1.6);
        if (SpellDisplayEstimate.Read(metadata, checks).Source != "preSpellWeaponFallback")
            throw new Exception("spell-only projections with uncombined damage cannot hide known weapon damage");

        metadata.Remove("preSpellWeaponFallback");
        fallbackModel["sequenceProjection"] = branch;
        AppendFallback();
        if (metadata.ContainsKey("preSpellWeaponFallback"))
            throw new Exception("a successful weapon-inclusive sequence must not do fallback work");
        metadata.Remove("branchPreview");
        fallbackModel["terms"] = new List<Dictionary<string, object>> { new() { ["hpDamage"] = true } };
        Display(4.6, 2.2, 2.4);

        metadata.Remove("spellDamage");
        metadata["branchPreview"] = branch;
        AppendFallback();
        if (metadata.ContainsKey("preSpellWeaponFallback"))
            throw new Exception("a successful weapon-inclusive branch must not do fallback work");
        Display(4.6, 2.2, 2.4);
    }

    static void WeaponAndProjectileConsumeTheSameAttackRoll()
    {
        var caster = new Kingmaker.EntitySystem.Entities.UnitEntityData();
        var target = new Kingmaker.EntitySystem.Entities.UnitEntityData();
        var weapon = new Kingmaker.Blueprints.Items.Weapons.BlueprintItemWeapon { CriticalRollEdge = 20 };
        var rolls = new D20RollModel();
        rolls.Modifiers.Add(new D20Modifier { Rerolls = 1, TakeBest = true, Chance = 100 });

        var delivery = new SpellAttackDelivery(Kingmaker.RuleSystem.AttackType.RangedTouch);
        var check = delivery.Estimate(rolls, 0, 11, false, .2, "shared-test", out var outcomes);
        var critical = SpellCriticalReader.Read(caster, target, 0, 0, rolls, 0, 11, check.AcOnlyProbability.Value,
            weapon, attackOutcomes: outcomes);
        var input = new BetaInput("actor", "target", "weapon", "turn", "shared-attack", 10, 0, 11, 0, 1, 10, 20, 2,
            false, true, true, defense: new DefenseProfile { Complete = true })
            .WithConcealment(.2, "shared-attack", mirrorImages: 1).WithRollModel(rolls, "reroll");
        var row = BetaModel.Build(input, "shared-attack").Rows.Single();

        Near(check.AcOnlyProbability.Value, .75, "weapon and projectile use a best-of-two attack against the same AC");
        Near(check.Probability.Value, .6, "concealment applies to the common projectile hit");
        Near(check.NearMissBeforeImages.Value, .15, "the mirror-removal window uses the same modified dice as the projectile hit");
        Near(row.HitAcOnly, check.AcOnlyProbability.Value, "weapon hit uses the same distribution as the projectile");
        Near(row.BeforeImages.Value.NearMiss, check.NearMissBeforeImages.Value, "weapon and projectile share near-miss probabilities");
        Near(row.Hit, .3, "one image halves the delivered hit");
        Near(row.Crit, .02925, "weapon critical uses confirmation before the one-image split");
        Near(row.Crit, row.Hit * critical.Critical, "the projectile uses its original attack distribution for its threat");
        Near(row.AfterDefense.Expected, 3.2925, "the common hit and critical branches reach displayed weapon damage");

        var parts = new[] { new SpellRollPart { Kind = DamageKind.Fire, Bonus = 10, Sides = 1, Multiplier = 2 } };
        var spell = SpellSequenceMath.Compute(parts, 1, check.Probability.Value, 1, 1, 20, 12,
            images: 1, nearMiss: check.NearMissBeforeImages.Value, critical: critical.Critical);
        Near(spell.ExpectedDamage, row.AfterDefense.Expected, "both attack paths deliver the same expected damage");
        Near(spell.HpLoss, .234, "only confirmed projectile criticals cross temporary HP through the image");

        var directWeapon = BetaModel.Build(input.WithConcealment(.2, "shared-direct-attack"), "shared-direct-attack");
        var weaponHp = BetaModel.ExactHealthLoss(new[] { directWeapon }, 20, 12, out var reason);
        if (!weaponHp.HasValue) throw new Exception("weapon damage must reach exact HP: " + reason);
        var directSpell = SpellSequenceMath.Compute(parts, 1, check.Probability.Value, 1, 1, 20, 12, critical: critical.Critical);
        Near(weaponHp.Value.Main, directSpell.HpLoss, "the common confirmation probability reaches both HP projections");
        Near(weaponHp.Value.Temporary, directSpell.TemporaryHpLoss, "temporary HP is derived from the same hit branches");
    }

    static void SingleUseProjectileRerollReachesDamage()
    {
        var actor = new Kingmaker.EntitySystem.Entities.UnitEntityData();
        var target = new Kingmaker.EntitySystem.Entities.UnitEntityData();
        var weapon = new Kingmaker.Blueprints.Items.Weapons.BlueprintItemWeapon { CriticalRollEdge = 19 };
        // Installed Scorching Ray delivery: three references capped by a caster-level rank.
        var projectile = new AbilityDeliverProjectile { Type = AbilityProjectileType.Simple,
            Projectiles = new object[3], UseMaxProjectilesCount = true };
        var components = new object[] { projectile };
        SpellProjectileDamageDelivery.Plan Delivery(int? level) => SpellProjectileDamageDelivery.Resolve(components,
            _ => level.HasValue ? SpellDamageMath.Rank(level.Value, "StartPlusDivStep", 3, 4, null, null) : null);
        var delivery = Delivery(6);
        if (!delivery.MatchesSimple(projectile) || delivery.Count != 1 || Delivery(7).Count != 2
            || Delivery(11).Count != 3 || Delivery(15).Count != 3 || Delivery(null).Count.HasValue
            || Delivery(null).CountUnavailableReason != "ProjectileRankUnavailable")
            throw new Exception("effective projectile count must follow the current cast rank capped by configured references");
        var ambiguous = SpellProjectileDamageDelivery.Resolve(new object[] { projectile, new AbilityDeliverProjectile() }, _ => 1);
        if (delivery.MatchesSimple(new AbilityDeliverProjectile())
            || ambiguous.Count.HasValue || ambiguous.CountUnavailableReason != "MultipleProjectileDeliveryComponents")
            throw new Exception("a plan cannot identify the selected delivery across different or ambiguous components");
        var attack = new SpellAttackDelivery(Kingmaker.RuleSystem.AttackType.Ranged);
        var rolls = new D20RollModel { ConsumesEffect = true };
        var modifier = new D20Modifier { FactKey = "single-projectile-luck", Rerolls = 1, TakeBest = true, ConsumeWhenApplied = true,
            SimpleAttackConsumption = true, AttackOnlySource = true };
        rolls.Modifiers.Add(modifier);

        var check = attack.Estimate(rolls, 0, 11, false, .2, "fixture", out _);
        bool resolved = SpellAttackDelivery.RetainSingleProjectileHit(check, rolls,
            delivery.MatchesSimple(projectile) && delivery.Count == 1);
        if (!resolved || check.Reason != "TrackedSingleProjectileConsumption")
            throw new Exception("known single-projectile hit must retain its supported consumable reroll");
        Near(check.AcOnlyProbability.Value, .75, "best of two dice improves the first attack's hit probability");
        Near(check.Probability.Value, .6, "the single projectile still checks concealment");
        var critical = SpellCriticalReader.Read(actor, target, 0, 0, rolls, 0, 11,
            check.AcOnlyProbability.Value, weapon, trackSingleConsumption: resolved);
        Near(critical.Critical, .095 / .75, "spent attack reroll cannot improve its critical confirmation");

        var result = SpellSequenceMath.Compute(new[] {
            new SpellRollPart { Kind = DamageKind.Fire, Bonus = 10, Sides = 1, Multiplier = critical.Multiplier }
        }, delivery.Count.Value, check.Probability.Value, 1, 1, 100, 12, images: 1, critical: critical.Critical);
        check.Probability /= 2;
        var metadata = new Dictionary<string, object> {
            ["branchPreview"] = SpellBranchMath.Projection(result.HpLoss, result.TemporaryHpLoss, result.ExpectedDamage)
        };
        var display = SpellDisplayEstimate.Read(metadata, new[] { check });
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 12, display, false, out var hp, out var temp);
        Near(display.Hit, .3, "only the real target receives the single projectile");
        Near(display.Damage, 3.38, "confirmed hit distribution reaches displayed damage");
        Near(hp.Value, .304, "only confirmed criticals reach body HP");
        Near(temp.Value, 3.076, "both confirmed criticals and normal hits consume temporary HP");

        modifier.Chance = 50;
        double mixedHit = rolls.Attack(0, 11, false);
        var mixed = SpellCriticalReader.Read(actor, target, 0, 0, rolls, 0, 11, mixedHit, weapon, trackSingleConsumption: true);
        Near(mixed.Critical, .07875 / .625, "only threats with an unspent modifier use the modified confirmation die");
        modifier.Replace = true;
        modifier.Roll = 20;
        modifier.Rerolls = 0;
        modifier.Chance = 100;
        double fixedHit = rolls.Attack(0, 11, false);
        var fixedCritical = SpellCriticalReader.Read(actor, target, 0, 0, rolls, 0, 11, fixedHit, weapon, trackSingleConsumption: true);
        Near(fixedHit, 1, "one-use fixed twenty guarantees the initial attack roll");
        Near(fixedCritical.Critical, .5, "a consumed fixed twenty does not guarantee critical confirmation");
        if (SpellAttackDelivery.RetainSingleProjectileHit(check, rolls, Delivery(null).Count == 1)
            || SpellAttackDelivery.RetainSingleProjectileHit(check, rolls, Delivery(7).Count == 1)
            || SpellAttackDelivery.RetainSingleProjectileHit(attack.Estimate(rolls, 0, 11, false, null, "fixture", out _), rolls, true))
            throw new Exception("unknown delivery count, multiple deliveries or unknown concealment cannot resolve as a single attack");
        projectile.UseMaxProjectilesCount = false;
        projectile.Projectiles = new object[1];
        if (Delivery(null).Count != 1)
            throw new Exception("fixed single deliveries do not require a rank");
        modifier.AttackOnlySource = false;
        if (SpellAttackDelivery.RetainSingleProjectileHit(check, rolls, true))
            throw new Exception("a modifier consumed by earlier non-attack checks must remain unresolved");
    }

    static void FormulaFallbackDisclosesUnknownDeliveryCount()
    {
        var model = new Dictionary<string, object> {
            ["deliveryCount"] = null,
            ["terms"] = new List<Dictionary<string, object>> {
                new Dictionary<string, object> { ["hpDamage"] = true, ["meanPerApplicationRaw"] = 10.0 }
            }
        };
        var metadata = new Dictionary<string, object> { ["spellDamage"] = model };
        var checks = new[] {
            new SpellCheckRecord { Kind = "attack", Probability = .5 },
            new SpellCheckRecord { Kind = "sr", Status = "NotRequired", Probability = 1 }
        };
        var partial = SpellDisplayEstimate.Read(metadata, checks);
        Near(partial.Damage, 5, "known per-hit spell damage is still displayed if the delivery count is missing");
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 0, partial, false, out var hp, out var temp);
        Near(hp.Value + temp.Value, 5, "the same partial spell total reaches the health preview");
        if (!partial.Approximate || partial.AssumedDeliveryCount != 1 || !partial.Basis.Contains("적용 횟수 미확인"))
            throw new Exception("the fallback must disclose its assumed delivery count");

        model["deliveryCount"] = 2;
        var known = SpellDisplayEstimate.Read(metadata, checks);
        Near(known.Damage, 10, "a known second delivery reaches the fallback damage");
        if (known.AssumedDeliveryCount.HasValue) throw new Exception("a known count is not an assumption");
        model["deliveryCount"] = 0;
        var none = SpellDisplayEstimate.Read(metadata, checks);
        Near(none.Damage, 0, "zero deliveries cause zero damage");
        if (none.AssumedDeliveryCount.HasValue) throw new Exception("zero deliveries is a known count");
    }

    static void FailedSaveChangesOnlyFollowingDeliveredDamage()
    {
        var damage = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, PassedFactor = 1,
            Protections = new[] { new SpellProtection { Order = 0, Remaining = 6, PerHit = 6 } } };
        SpellSequenceResult Compute(double hit, double penetration, double fail, double[] vulnerable)
            => SpellSequenceMath.Compute(new[] { damage }, 2, hit, penetration, fail, 100, 10,
                vulnerabilityAfterFailedSave: vulnerable);
        // Exactly one delivery leaves 4 damage; two deliveries leave 14 or 19
        // depending on the first save. The first delivery spends the shared pool.
        var result = Compute(.5, 1, .5, new[] { 1.5 });
        Near(result.ExpectedDamage, 6.125, "a failed first save affects only a subsequent landed delivery");
        Near(result.TemporaryHpLoss, 4.5, "one protection and one temporary HP balance span both attacks");
        Near(result.HpLoss, 1.625, "post-save damage and shared protection remain correlated");
        Near(Compute(1, 1, 1, new[] { 1.5 }).ExpectedDamage, 19, "the applying packet keeps its original damage");
        Near(Compute(1, 1, 1, new[] { 2.0 }).ExpectedDamage, 24, "the changed damage scale participates in cache identity");
        Near(Compute(1, 1, 0, new[] { 1.5 }).ExpectedDamage, 14, "a successful save keeps the original damage scale");
        Near(Compute(1, .5, 1, new[] { 1.5 }).ExpectedDamage, 6.75, "a resisted delivery cannot apply the vulnerability");
        var rerolls = new ProjectileRerollSequence {
            Retained = new AttackOutcome { Miss = .2 },
            Consumed = new AttackOutcome { Miss = .2, Normal = .6 },
            Absent = new AttackOutcome { Miss = .6, Normal = .4 }
        };
        // Exactly one hit has probability .56. Two hits have probability .24
        // because the first hit consumed the reroll before the second attack.
        var combined = SpellSequenceMath.Compute(new[] { damage }, 2, rerolls.MeanHit(2), 1, .5, 100, 10,
            rerolls: rerolls, vulnerabilityAfterFailedSave: new[] { 1.5 });
        Near(combined.ExpectedDamage, 6.2, "vulnerability and reroll consumption stay correlated with the first hit");
        Near(combined.TemporaryHpLoss, 4.64, "both effects share the same temporary HP balance");
        Near(combined.HpLoss, 1.56, "only two landed hits can reach body HP");
        damage.Multiplier = 2;
        rerolls.Consumed = new AttackOutcome { Miss = .2, Normal = .5, Critical = .1 };
        rerolls.Absent = new AttackOutcome { Miss = .6, Normal = .36, Critical = .04 };
        double expected = 0, temporary = 0, main = 0;
        foreach (var first in new[] { (.2, 0, false), (.2, 0, true), (.5, 10, true), (.1, 20, true) })
        foreach (var second in first.Item3 ? new[] { (.6, 0), (.36, 10), (.04, 20) } : new[] { (.4, 0), (.5, 10), (.1, 20) })
        foreach (bool failed in new[] { false, true })
        {
            double chance = first.Item1 * second.Item1 * .5;
            double total = Math.Max(0, first.Item2 + second.Item2 * (first.Item2 > 0 && failed ? 1.5 : 1) - 6);
            expected += chance * total;
            temporary += chance * Math.Min(10, total);
            main += chance * Math.Max(0, total - 10);
        }
        var critical = SpellSequenceMath.Compute(new[] { damage }, 2, rerolls.MeanHit(2), 1, .5, 100, 10,
            rerolls: rerolls, vulnerabilityAfterFailedSave: new[] { 1.5 });
        Near(critical.ExpectedDamage, expected, "critical RNG follows the launch state without retroactive vulnerability");
        Near(critical.TemporaryHpLoss, temporary, "the combined critical distribution reaches temporary HP");
        Near(critical.HpLoss, main, "the combined critical distribution reaches body HP");
        damage.Protections[0].Remaining = 10;
        damage.Protections[0].PerHit = 10;
        Near(Compute(1, 1, 1, new[] { 1.5 }).ExpectedDamage, 15,
            "absorbing the first damage does not stop the save after a delivered spell");
    }

    static void CriticalImmunitySkipsConfirmationAndPreservesRerolls()
    {
        var caster = new Kingmaker.EntitySystem.Entities.UnitEntityData();
        var target = new Kingmaker.EntitySystem.Entities.UnitEntityData { TestCriticalThreatsAllowed = false };
        var weapon = new Kingmaker.Blueprints.Items.Weapons.BlueprintItemWeapon { CriticalRollEdge = 19 };
        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(new D20Modifier { Rerolls = 1, TakeBest = true, Chance = 50,
            ConsumeWhenApplied = true, SimpleAttackConsumption = true, AttackOnlySource = true });
        var immune = SpellCriticalReader.Read(caster, target, 0, 0, rolls, 0, 11, .625, weapon, orderedVisibility: 1);
        Near(immune.Critical, 0, "attack immunity prevents the critical threat");
        Near(immune.Rerolls.Retained.Total, .5, "no later confirmation die can consume an unspent reroll");
        double hit = immune.Rerolls.MeanHit(2);
        Near(hit, .59375, "the next projectile retains the reroll when only confirmation would have spent it");
        var parts = new[] { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, Multiplier = 2 } };
        var damage = SpellSequenceMath.Compute(parts, 2, hit, 1, 1, 100, 10, rerolls: immune.Rerolls);
        Near(damage.ExpectedDamage, 11.875, "both hits deal normal damage");
        Near(damage.HpLoss, 3.4375, "two-hit probabilities reach body HP against critical immunity");
        Near(damage.TemporaryHpLoss, 8.4375, "one or more hits spend temporary HP against critical immunity");
        parts[0].PassedFactor = 1;
        var vulnerable = SpellSequenceMath.Compute(parts, 2, hit, 1, .5, 100, 10, rerolls: immune.Rerolls,
            vulnerabilityAfterFailedSave: new[] { 1.5 });
        Near(vulnerable.ExpectedDamage, 12.734375, "critical immunity does not drop the later vulnerability transition");
        Near(vulnerable.HpLoss, 4.296875, "vulnerability and retained rerolls remain correlated against critical immunity");

        target.TestCriticalThreatsAllowed = true;
        target.TestFortification = 100;
        var fortified = SpellCriticalReader.Read(caster, target, 0, 0, rolls, 0, 11, .625, weapon, orderedVisibility: 1);
        Near(fortified.Rerolls.MeanCritical(2), 0, "fortification negates critical damage");
        Near(fortified.Rerolls.Retained.Total, .475, "fortification happens after critical confirmation can consume the reroll");
        Near(fortified.Rerolls.MeanHit(2), .5921875, "fortification and early immunity have different later attacks");
        target.TestFortification = 0;
        target.TestCriticalImmunityBypassed = true;
        var bypassed = SpellCriticalReader.Read(caster, target, 0, 0, rolls, 0, 11, .625, weapon, orderedVisibility: 1);
        if (!bypassed.BypassesImmunity(target) || bypassed.BypassesImmunity(caster) || bypassed.Rerolls.MeanCritical(2) <= 0)
            throw new Exception("known bypass preserves confirmation and critical damage");
        target.TestCriticalImmunityBypassed = false;
        target.TestCriticalThreatsAllowed = null;
        if (SpellCriticalReader.Read(caster, target, 0, 0, rolls, 0, 11, .625, weapon, orderedVisibility: 1).Rerolls != null)
            throw new Exception("unknown bypass cannot certify the reroll consumption sequence");
    }

    static void FormulaFallbackKeepsKnownDamageAcrossUnresolvedBranches()
    {
        var direct = new Dictionary<string, object> { ["hpDamage"] = true, ["meanPerApplicationRaw"] = 11.0,
            ["dice"] = 0, ["sides"] = 1, ["bonus"] = 11, ["targetDamageMultiplier"] = 1.5 };
        var conditional = new Dictionary<string, object> { ["hpDamage"] = true, ["branchCandidate"] = true,
            ["path"] = "cast/Conditional.IfTrue", ["meanPerApplicationRaw"] = 100.0 };
        var model = new Dictionary<string, object> { ["deliveryCount"] = 2,
            ["terms"] = new List<Dictionary<string, object>> { direct, conditional } };
        var metadata = new Dictionary<string, object> { ["spellDamage"] = model,
            ["branchAnalysis"] = new Dictionary<string, object> { ["status"] = "MultipleDeliveriesWithBranchActions" } };
        var checks = new[] { new SpellCheckRecord { Kind = "attack", Probability = .5 } };
        var partial = SpellDisplayEstimate.Read(metadata, checks);
        Near(partial.Damage, 16, "the fallback includes the rounded vulnerability damage of each known packet only");
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 0, partial, false, out var hp, out var temp);
        Near(hp.Value + temp.Value, 16, "the partial total supplies the health preview");
        if (!partial.Approximate || partial.ConditionalDamageTermsExcluded != 1 || !partial.BetweenDeliveryEffectsUnmodeled)
            throw new Exception("an omitted branch and unresolved state change must both be disclosed");

        direct["meanWithRegisteredResistance"] = 6.0;
        Near(SpellDisplayEstimate.Read(metadata, checks).Damage, 6, "a known defended value does not receive vulnerability again");
        model["terms"] = new List<Dictionary<string, object>> { conditional };
        partial = SpellDisplayEstimate.Read(metadata, checks);
        Near(partial.Damage, 0, "an unresolved branch with no known direct damage has no included total");
        if (partial.ConditionalDamageTermsExcluded != 1 || !partial.Approximate)
            throw new Exception("only conditional damage remains unresolved even when its known contribution is zero");

        metadata.Remove("branchAnalysis");
        metadata["branchPreview"] = SpellBranchMath.Projection(23, 0, 23);
        var resolved = SpellDisplayEstimate.Read(metadata, checks);
        Near(resolved.Damage, 23, "a resolved branch total supersedes the formula fallback");
        if (resolved.ConditionalDamageTermsExcluded != 0 || resolved.BetweenDeliveryEffectsUnmodeled)
            throw new Exception("a resolved branch keeps its own coverage");
    }

    static void ProjectileRerollSequenceSharesDefenseAndHp()
    {
        var reference = new TestLoadedReference();
        var projectile = new AbilityDeliverProjectile {
            Type = AbilityProjectileType.Simple, UseMaxProjectilesCount = true, Projectiles = new object[] { reference, reference }
        };
        if (!SpellProjectileDamageDelivery.UniformProjectileSequence(projectile))
            throw new Exception("a rank-based ordered sequence accepts the same projectile definition on each launch");
        projectile.Projectiles[1] = new TestLoadedReference();
        if (SpellProjectileDamageDelivery.UniformProjectileSequence(projectile))
            throw new Exception("different projectiles must not assume launch order matches impact order");

        var rolls = new D20RollModel { ConsumesEffect = true };
        var modifier = new D20Modifier { Rerolls = 1, TakeBest = true, ConsumeWhenApplied = true,
            SimpleAttackConsumption = true, AttackOnlySource = true };
        rolls.Modifiers.Add(modifier);
        var rerolls = ProjectileRerollSequence.Read(rolls, 0, 11, 19, false, 0, 11, false, 0, .8);
        Near(rerolls.Retained.Miss, .2, "concealment miss retains the use");
        Near(rerolls.Consumed.Miss, .2, "failed attack roll can consume the use");
        Near(rerolls.Consumed.Normal, .524, "first active noncritical hit probability");
        Near(rerolls.Consumed.Critical, .076, "first active critical requires a plain confirmation after consumption");
        Near(rerolls.MeanHit(2), .52, "second attack sees the retained or consumed state from the first");

        var parts = new[] { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, Multiplier = 2,
            Protections = new[] { new SpellProtection { Order = 1, Remaining = 6, PerHit = 6 } } } };
        // Populate the cache with the old independent approximation first.
        SpellSequenceMath.Compute(parts, 2, .52, 1, 1, 100, 10, critical: .13);
        var result = SpellSequenceMath.Compute(parts, 2, .52, 1, 1, 100, 10, critical: .13, rerolls: rerolls);
        Near(result.ExpectedDamage, 6.832, "correlated projectile damage must include prior reroll and protection consumption");
        Near(result.TemporaryHpLoss, 5.0528, "correlated projectiles share one temporary HP budget");
        Near(result.HpLoss, 1.7792, "body HP receives only damage beyond the remaining temporary HP");
        var model = new Dictionary<string, object> {
            ["deliveryCount"] = 2,
            ["terms"] = new List<Dictionary<string, object>> {
                new Dictionary<string, object> { ["hpDamage"] = true, ["path"] = "cast", ["formula"] = "10" }
            },
            ["sequenceProjection"] = SpellBranchMath.Projection(result.HpLoss, result.TemporaryHpLoss, result.ExpectedDamage)
        };
        var metadata = new Dictionary<string, object> { ["spellDamage"] = model, ["projectileMeanHit"] = rerolls.MeanHit(2) };
        var checks = new[] {
            new SpellCheckRecord { Kind = "attack", Status = "Estimated", Probability = rerolls.MeanHit(2) },
            new SpellCheckRecord { Kind = "sr", Status = "NotRequired", Probability = 1 }
        };
        var display = SpellDisplayEstimate.Read(metadata, checks);
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 10, display, false, out var hp, out var temp);
        Near(display.Damage, 6.832, "tracked projectile damage reaches the display");
        Near(hp.Value + temp.Value, 6.832, "tracked projectile losses reach both HP bars");
        if (SpellOutcomePresentation.Build(metadata, checks).ProbabilityHeading != "타격당 평균 확률")
            throw new Exception("a sequence must label its varying hit probability as a delivery average");
        var throughResistance = SpellSequenceMath.Compute(parts, 2, .52, 0, 1, 100, 10, rerolls: rerolls);
        Near(throughResistance.ExpectedDamage, 0, "resisted projectiles do not undo a spent attack reroll");

        modifier.Chance = 50;
        var mixed = ProjectileRerollSequence.Read(rolls, 0, 11, 19, false, 0, 11, false, 0, 1);
        Near(mixed.Retained.Total, .475, "a surviving attack reroll can be consumed on critical confirmation");
        Near(mixed.Retained.Critical, .0125, "a confirmed critical can also leave the effect available");
        Near(mixed.Consumed.Critical, .06625, "track consumption on either the attack or its confirmation");
    }

    static void ConditionalAttackRerollsUseParentArmor()
    {
        var effect = new D20Modifier { FactKey = "one-use", Rerolls = 1, TakeBest = true,
            OnlyIfFailed = true, ConsumeWhenApplied = true, SimpleAttackConsumption = true, AttackOnlySource = true };
        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(effect);
        if (!rolls.CanResolveSingleProjectileConsumption)
            throw new Exception("conditional attack-only source must reach the ordered projection");
        var attack = new AttackRollProjection(0, 11, false);
        Near(attack.Confirmation(rolls, 0, 6), .9375, "ordinary attack AC decides whether to reroll confirmation");
        var sequence = ProjectileRerollSequence.Read(rolls, 0, 11, 19, false, 0, 6, false, 0, 1);
        double active = 1;
        var first = sequence.Marginal(ref active);
        Near(first.Hit, .75, "first failure can use the effect for a new attack roll");
        Near(first.Critical, .13125, "confirmed threat uses available effect only once");
        Near(active, .45, "a confirmation passing critical AC can still use the effect");
        Near(sequence.Marginal(ref active).Hit, .6125, "the following attack uses the correct retained branch");

        var automatic = ProjectileRerollSequence.Read(rolls, 0, 11, 19, false, 0, 6, true, 0, 1);
        active = 1;
        automatic.Marginal(ref active);
        Near(active, .5, "automatic confirmation cannot spend a roll effect");

        effect.OnlyIfFailed = false;
        effect.OnlyIfSuccess = true;
        var onSuccess = ProjectileRerollSequence.Read(rolls, 0, 11, 19, false, 0, 6, false, 0, 1);
        active = 1;
        Near(onSuccess.Marginal(ref active).Hit, .5, "rerolling only successes preserves the hit gate");
        Near(active, .5, "a failed first roll leaves the success-triggered effect intact");
    }

    static void AttackEffectSpendsOnlyOnKeptTwenty()
    {
        const string key = "kept-twenty";
        var effect = new D20Modifier { FactKey = key, Rerolls = 1, TakeBest = true, ConsumeOn20 = true,
            SimpleAttackConsumption = true, AttackOnlySource = true };
        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(effect);
        var attacks = ProjectileRerollSequence.Read(rolls, 0, 11, 20, false, 0, 11, false, 0, 1);
        double available = 1;
        var first = attacks.Marginal(ref available);
        Near(first.Hit, .75, "best of two also applies to the non-consuming hit branch");
        Near(first.Critical, .04875, "a threatening 20 spends the effect before ordinary confirmation");
        Near(available, .9025, "only the best-of-two result of 20 consumes the source");
        Near(attacks.Marginal(ref available).Hit, .725625, "the effect remains on subsequent attacks in other branches");
        effect.Chance = 50;
        var chance = ProjectileRerollSequence.Read(rolls, 0, 11, 21, false, 0, 11, false, 0, 1);
        Near(chance.Consumed.Total, .04875, "an unmodified 20 does not spend the source when its chance gate fails");

        effect.Chance = 100;
        attacks = ProjectileRerollSequence.Read(rolls, 0, 11, 21, false, 0, 11, false, 0, 1);
        var parts = new[] { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, PassedFactor = 1 } };
        var damage = SpellSequenceMath.Compute(parts, 2, .75, 1, 1, 100, 10, rerolls: attacks);
        Near(damage.ExpectedDamage, 14.75625, "later direct damage uses the conserved result-dependent source");
        Near(damage.TemporaryHpLoss, 9.375, "temporary HP loss uses the joint distribution");
        Near(damage.HpLoss, 5.38125, "both successful deliveries are required to reach body HP");

        effect.AttackOnlySource = false;
        effect.RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Save;
        var hit = new SpellCheckRecord { Probability = .75, VisibilityMiss = 0 };
        if (SpellAttackDelivery.RetainSingleProjectileHit(hit, rolls, true)
            || !SpellAttackDelivery.RetainSingleProjectileHit(hit, rolls, true, separateRollOwners: true))
            throw new Exception("single-delivery projection must verify separate attack and save owners");

        effect.RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Skill;
        var skill = D20RollLifecycle.ReadSkillResistance(rolls, 0, 11, 0, rolls.SharedProjectileAttackResistanceFact());
        var penetrating = SpellSequenceMath.Compute(parts, 1, .75, .75, 1, 100, 6, rerolls: attacks, repeatedResistance: skill);
        Near(penetrating.MeanTrackedPenetration ?? -1, .7175, "only an attack leaving the effect active improves the skill roll");
        Near(penetrating.ExpectedDamage, 5.38125, "result-dependent attack consumption reaches skill-based penetration");
    }

    static void LastingRollEffectsSurviveAttackConsumption()
    {
        const string key = "inspiration";
        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(new D20Modifier { FactKey = "luck", Rerolls = 1, TakeBest = true });
        rolls.Modifiers.Add(new D20Modifier { FactKey = key, Rerolls = 1, TakeBest = true, ConsumeOn20 = true,
            SimpleAttackConsumption = true, RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Skill });
        var transition = ProjectileRerollSequence.Read(rolls, 0, 11, 20, false, 0, 11, false, 0, 1);
        double active = 1;
        var first = transition.Marginal(ref active);
        Near(first.Hit, .875, "the two effects grant best of three");
        Near(first.Critical, .10696875, "confirmation after a kept 20 still sees the persistent reroll");
        Near(active, .857375, "only an actually kept 20 spends inspiration");
        Near(transition.Marginal(ref active).Hit, .857171875, "a depleted branch keeps best of two");

        var skill = D20RollLifecycle.ReadSkillResistance(rolls, 0, 11, 0, rolls.SharedProjectileAttackResistanceFact());
        var damage = SpellSequenceMath.Compute(new[] { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1,
            Bonus = 10, PassedFactor = 1 } }, 1, .875, .875, 1, 100, 10, rerolls: transition, repeatedResistance: skill);
        Near(damage.ExpectedDamage, 7.47796875, "lasting luck survives into skill-based penetration");

        rolls.Modifiers.Add(new D20Modifier { FactKey = key, Rerolls = 1, TakeBest = true });
        Near(ProjectileRerollSequence.Read(rolls, 0, 11, 21, false, 0, 11, false, 0, 1).Absent.Hit,
            .75, "other components from an expired fact are removed together");
        rolls.Modifiers.Add(new D20Modifier { FactKey = "other-consumable", Rerolls = 1, ConsumeWhenApplied = true,
            SimpleAttackConsumption = true });
        if (rolls.ReadSingleConsumableAttackFact() != null)
            throw new Exception("two separate expiring facts cannot share one state");
    }

    static void IndependentAttackSourcesSurviveAcrossProjectiles()
    {
        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(new D20Modifier { FactKey = "surge", Chance = 50, Rerolls = 1, TakeBest = true,
            ConsumeWhenApplied = true, SimpleAttackConsumption = true, AttackOnlySource = true });
        rolls.Modifiers.Add(new D20Modifier { FactKey = "precision", Chance = 50, Rerolls = 1, TakeBest = true,
            ConsumeWhenApplied = true, SimpleAttackConsumption = true, AttackOnlySource = true });
        if (!rolls.CanResolveIndependentAttackFacts(separateRollOwners: true))
            throw new Exception("two attack-only sources can be tracked independently");

        var weapon = new Kingmaker.Blueprints.Items.Weapons.BlueprintItemWeapon { CriticalRollEdge = 19 };
        var critical = SpellCriticalReader.Read(new Kingmaker.EntitySystem.Entities.UnitEntityData(),
            new Kingmaker.EntitySystem.Entities.UnitEntityData(), 0, 0, rolls, 0, 11, .71875, weapon,
            orderedVisibility: 1, trackIndependentFacts: true);
        var lifecycle = critical.Rerolls;
        if (lifecycle?.ByRemoved.Count != 4) throw new Exception("each source needs its own state in the runtime reader");
        var part = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, Multiplier = 2, PassedFactor = 1 };
        var conditions = new SpellDamageConditions { Hit = .71875, Rerolls = lifecycle };
        SpellSequenceResult Project(int count, ProjectileRerollSequence graph)
            => conditions.Project(new[] { part }, count, 1, 100, 10, 0, graph);
        var first = Project(1, lifecycle);
        var both = Project(2, lifecycle);
        Near(first.MeanTrackedHit, .71875, "both eligible effects apply on the first attack");
        Near(first.MeanTrackedCritical, .11121875, "confirmation reads the sources that survived the attack roll");
        Near(2 * both.MeanTrackedHit - first.MeanTrackedHit, .6087109375, "confirmation can spend a source before the next attack");
        Near(both.ExpectedDamage, 15.162052734375, "the per-source lifecycle reaches the damage calculation");
        Near(both.TemporaryHpLoss, 9.0234375, "both rolls share the same temporary HP");
        Near(both.HpLoss, 6.138615234375, "critical branches reach body HP after temporary HP");
        Near(lifecycle.MeanHit(2), both.MeanTrackedHit, "the attack display and damage distribution use the same graph");

        part.Protections = new[] { new SpellProtection { Order = -1, Remaining = 4, PerHit = 4 } };
        var fallback = conditions.ProjectApproximation(new[] { part }, 2, 100, 10, 0, lifecycle,
            true, out var gates, out _);
        if (fallback?.Approximate != true)
            throw new Exception("unregistered protection order keeps a partial projection");
        Near(gates.MeanTrackedHit, both.MeanTrackedHit, "approximate damage keeps the independent source lifecycle");

        rolls.Modifiers[0].AttackOnlySource = false;
        rolls.Modifiers[0].RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Resistance;
        if (rolls.CanResolveIndependentAttackFacts(separateRollOwners: true))
            throw new Exception("a source shared with SR requires a joint schedule");
    }

    static void SingleProjectileSharesAttackAndResistanceFact()
    {
        const string key = "shared-caster-fact";
        var attack = new D20RollModel { ConsumesEffect = true };
        attack.Modifiers.Add(new D20Modifier { FactKey = key, Replace = true, Roll = 20, OnlyIfFailed = true,
            ConsumeWhenApplied = true, SimpleAttackConsumption = true,
            RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Resistance });
        var sr = new D20RollModel { ConsumesEffect = true };
        sr.Modifiers.Add(new D20Modifier { FactKey = key, Replace = true, Roll = 20, ConsumeWhenApplied = true });
        var transition = ProjectileRerollSequence.Read(attack, 0, 11, 21, false, 0, 11, false, 0, 1);
        var check = D20RollLifecycle.ReadResistance(sr, 0, 11, true, attack.SharedProjectileAttackResistanceFact());
        if (check == null || check.RemovedByAttack == 0) throw new Exception("attack and resistance must identify the same source");
        var conditions = new SpellDamageConditions { Hit = 1, Penetration = 1, RepeatedResistance = check, Rerolls = transition };
        var spell = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, PassedFactor = 1 };
        var parts = new[] { spell };
        var result = conditions.Project(parts, 1, 1, 100, 6, 0, transition);
        Near(result.MeanTrackedPenetration ?? -1, .75, "attack failure uses the source before the caster checks SR");
        Near(result.ExpectedDamage, 7.5, "only three quarters of the landed shots penetrate");
        Near(result.TemporaryHpLoss, 4.5, "shared checks reach the temporary HP display");
        Near(result.HpLoss, 3, "shared checks reach the body HP display");
        if (conditions.Project(parts, 2, 1, 100, 6, 0, transition) != null
            || conditions.Project(parts, 1, 1, 100, 6, 0, null) != null)
            throw new Exception("shared checks require a known launch and impact order");

        spell.Protections = new[] { new SpellProtection { Order = -1, Remaining = 2, PerHit = 2 } };
        var fallback = conditions.ProjectApproximation(parts, 1, 100, 6, 0, transition, false, out var gates, out _);
        Near(gates?.DeliveryChances[0].Passed ?? -1, .75, "the approximate pool reads the coupled gates");
        Near(fallback.ExpectedDamage, 6, "the pool is applied only after the shared SR gate");
        if (conditions.ProjectApproximation(parts, 1, 100, 6, 0, null, false, out _, out _) != null)
            throw new Exception("an unavailable shared gate must not be treated as independent");

        spell.Protections = null;
        attack.Modifiers[0].RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Skill;
        var skillSource = new D20Modifier { FactKey = key, Replace = true, Roll = 20,
            OnlyIfFailed = true, ConsumeWhenApplied = true };
        var skill = new D20RollModel { ConsumesEffect = true };
        skill.Modifiers.Add(skillSource);
        conditions.RepeatedResistance = D20RollLifecycle.ReadSkillResistance(skill, 3, 14, 2,
            attack.SharedProjectileAttackResistanceFact());
        result = conditions.Project(parts, 1, 1, 100, 6, 0, transition);
        Near(result.MeanTrackedPenetration ?? -1, .8, "depleted branches use the base skill and its success bonus");
        Near(result.ExpectedDamage, 8, "skill-based penetration reaches the same damage projection");
        Near(result.HpLoss, 3.2, "skill-based penetration reaches the same body HP projection");
        skillSource.Roll = 1;
        skillSource.OnlyIfFailed = false;
        skillSource.OnlyIfSuccess = true;
        conditions.RepeatedResistance = D20RollLifecycle.ReadSkillResistance(skill, 3, 14, 2, key);
        result = conditions.Project(parts, 1, 1, 100, 6, 0, transition);
        Near(result.MeanTrackedPenetration ?? -1, .35, "skill reroll activation uses the skill check before the success bonus");
        if (D20RollLifecycle.ReadSkillResistance(skill, 3, 14, 2, "another-fact") != null)
            throw new Exception("only the identical active source is carried across checks");

        var metadata = new Dictionary<string, object> {
            ["unresolvedSharedProjectileResistance"] = "SharedProjectileSkillResistanceLifecycleUnavailable"
        };
        var estimate = SpellDisplayEstimate.Read(metadata, new List<SpellCheckRecord>());
        if (!estimate.Approximate || !estimate.Basis.EndsWith("공격과 관통의 공유 소모 미반영"))
            throw new Exception("the display must identify an unresolved shared gate");
    }

    static void MultipleSharedFactsReachResistanceWithTheirOwnMasks()
    {
        const D20CheckScope scope = D20CheckScope.Attack | D20CheckScope.Resistance | D20CheckScope.Skill;
        var attack = new D20RollModel { ConsumesEffect = true };
        var resistance = new D20RollModel { ConsumesEffect = true };
        D20Modifier Effect(string key, int chance, bool best) => new D20Modifier {
            FactKey = key, Chance = chance, Rerolls = 1, TakeBest = best, ConsumeWhenApplied = true,
            SimpleAttackConsumption = true, RollOnlySourceChecks = scope
        };
        attack.Modifiers.Add(Effect("benefit", 50, true));
        attack.Modifiers.Add(Effect("penalty", 50, false));
        resistance.Modifiers.Add(Effect("penalty", 100, false));
        resistance.Modifiers.Add(Effect("benefit", 100, true));
        if (!attack.CanResolveIndependentAttackFacts(true, allowSharedResistance: true)
            || attack.CanResolveIndependentAttackFacts(true))
            throw new Exception("multiple coupled rolls require an explicitly verified schedule");
        var sequence = ProjectileRerollSequence.ReadIndependent(attack, 0, 11, 21, false, 0, 11, false, 0, 1);
        var check = D20RollLifecycle.ReadResistance(resistance, 0, 11, true, attackSequence: sequence);
        if (check == null || check.SharedAttackMask != 3)
            throw new Exception("the two checks must map matching facts onto the same two slots");
        var conditions = new SpellDamageConditions { Hit = .5, Penetration = .5, Rerolls = sequence, RepeatedResistance = check };
        var parts = new[] { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, PassedFactor = 1 } };
        var single = conditions.Project(parts, 1, 1, 100, 6, 0, sequence);
        Near(single.MeanTrackedPenetration ?? -1, .4375, "the SR roll reads only the facts that remain after a hit");
        Near(single.ExpectedDamage, 2.1875, "swapping resolver list order cannot swap source ownership");
        Near(single.TemporaryHpLoss, 1.3125, "shared source state reaches temporary HP");
        Near(single.HpLoss, .875, "shared source state reaches body HP");

        conditions.RepeatedResistance = D20RollLifecycle.ReadSkillResistance(resistance, 0, 11, 0, null, sequence);
        Near(conditions.Project(parts, 1, 1, 100, 6, 0, sequence).ExpectedDamage, 2.1875,
            "skill-based resistance uses the same source identities");
        if (conditions.Project(parts, 2, 1, 100, 6, 0, sequence) != null)
            throw new Exception("a shared multi-projectile effect requires verified delivery order");
        conditions.LaunchBeforeResistance = true;
        var two = conditions.Project(parts, 2, 1, 100, 6, 0, sequence);
        Near(two.ExpectedDamage, 4.8828125, "all launch branches are carried into the delayed resistance rolls");
        Near(two.TemporaryHpLoss, 2.61328125, "simultaneous launches share one temporary HP pool");
        Near(two.HpLoss, 2.26953125, "simultaneous launches share each consumed effect");
    }

    static void SimultaneousLaunchesShareResistanceAfterAllAttacks()
    {
        const string key = "shared";
        var attack = new D20RollModel { ConsumesEffect = true };
        attack.Modifiers.Add(new D20Modifier { FactKey = key, Replace = true, Roll = 20, OnlyIfFailed = true,
            ConsumeWhenApplied = true, SimpleAttackConsumption = true,
            RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Resistance });
        var sr = new D20RollModel { ConsumesEffect = true };
        sr.Modifiers.Add(new D20Modifier { FactKey = key, Replace = true, Roll = 20, ConsumeWhenApplied = true });
        var transition = ProjectileRerollSequence.Read(attack, 0, 11, 21, false, 0, 11, false, 0, 1);
        var check = D20RollLifecycle.ReadResistance(sr, 0, 16, true, attack.SharedProjectileAttackResistanceFact());
        var conditions = new SpellDamageConditions { Hit = .875, Penetration = 1, RepeatedResistance = check, Rerolls = transition,
            LaunchBeforeResistance = true };
        var parts = new[] { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, PassedFactor = 1 } };
        var result = conditions.Project(parts, 2, 1, 100, 6, 0, transition);
        Near(result.MeanTrackedHit, .875, "both attacks roll before any resistance check");
        Near(result.DeliveryChances[0].Passed, .4375, "the second launch can spend the effect before the first impact");
        Near(result.MeanTrackedPenetration ?? -1, 5.0 / 14, "only impacts attempt SR");
        Near(result.ExpectedDamage, 6.25, "launch and impact order remain distinct");
        Near(result.TemporaryHpLoss, 3.1875, "temporary HP uses the coupled impact distribution");
        Near(result.HpLoss, 3.0625, "body HP is reached only through the coupled impact distribution");
        conditions.MirrorImages = 1;
        var mirrored = conditions.Project(parts, 2, 1, 100, 6, 0, transition);
        Near(mirrored.MeanTrackedHit, 17.0 / 32, "a mirror reserved by an earlier shot cannot absorb a later launch");
        Near(mirrored.ExpectedDamage, 145.0 / 32, "a shot aimed at an image does not check spell resistance");
        Near(mirrored.TemporaryHpLoss, 165.0 / 64, "mirror reservation reaches temporary HP");
        Near(mirrored.HpLoss, 125.0 / 64, "mirror reservation reaches body HP");
        var third = conditions.Project(parts, 3, 1, 100, 6, 0, transition);
        Near(third.MeanTrackedHit, 103.0 / 192, "a near miss reserves the image before the next launch");
        Near(third.ExpectedDamage, 635.0 / 128, "the third launch can spend the effect before the first impact");
        conditions.MirrorImages = 0;
        parts[0].FirstOnly = 1;
        if (conditions.ProjectApproximation(parts, 2, 100, 6, 0, transition, true, out _, out _) != null)
            throw new Exception("first-shot damage must not assume arrival order");
    }

    static void SimultaneousCriticalImpactsRequireOrderIndependentDamage()
    {
        const string key = "shared";
        var attack = new D20RollModel { ConsumesEffect = true };
        attack.Modifiers.Add(new D20Modifier { FactKey = key, Replace = true, Roll = 20, OnlyIfFailed = true,
            ConsumeWhenApplied = true, SimpleAttackConsumption = true,
            RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Resistance });
        var resistance = new D20RollModel { ConsumesEffect = true };
        resistance.Modifiers.Add(new D20Modifier { FactKey = key, Replace = true, Roll = 20, ConsumeWhenApplied = true });
        var sequence = ProjectileRerollSequence.Read(attack, 0, 11, 20, false, 0, 11, true, 0, 1);
        D20RollLifecycle.RepeatedCheck Gate(int threshold) => D20RollLifecycle.ReadResistance(resistance, 0, threshold,
            true, attack.SharedProjectileAttackResistanceFact());
        var conditions = new SpellDamageConditions { Hit = .875, Penetration = 1, Rerolls = sequence,
            RepeatedResistance = Gate(1), LaunchBeforeResistance = true };
        var part = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, Multiplier = 2, PassedFactor = 1 };
        var parts = new[] { part };
        SpellSequenceResult Exact() => conditions.Project(parts, 2, 1, 100, 6, 0, sequence);
        var result = Exact();
        Near(result.DeliveryChances[0].Critical, .55, "first critical stays on the first launch while pending");
        Near(result.DeliveryChances[1].Critical, .3, "second launch has its own critical result");
        Near(result.ExpectedDamage, 26, "same SR pass rates allow different damage packets in any impact order");
        Near(result.TemporaryHpLoss, 6, "either delivery order consumes guaranteed temporary HP");
        Near(result.HpLoss, 20, "order-independent body damage includes pending criticals");

        part.Protections = new[] { new SpellProtection { Order = 1, Remaining = 9, PerHit = 6 } };
        var protectedDamage = Exact();
        Near(protectedDamage.ExpectedDamage, 17.75, "only the available capacity of the sole shield can be absorbed");
        Near(protectedDamage.TemporaryHpLoss, 6, "a critical alone or both landed shots remove temporary HP");
        Near(protectedDamage.HpLoss, 11.75, "the finite shield and critical impacts share the same body HP result");

        var cold = new SpellRollPart { Kind = DamageKind.Cold, Sides = 1, Bonus = 8, PassedFactor = 1,
            Protections = new[] { new SpellProtection { Order = 2, Remaining = 5, PerHit = 5 } } };
        var separate = conditions.Project(new[] { part, cold }, 2, 1, 100, 6, 0, sequence);
        Near(separate.ExpectedDamage, 26.75, "independent energy shields retain separate capacities");
        Near(separate.HpLoss, 20.75, "the two independent shields share one HP projection");
        cold.Protections = part.Protections;
        if (conditions.Project(new[] { part, cold }, 2, 1, 100, 6, 0, sequence) != null)
            throw new Exception("packets sharing a finite shield can depend on native damage-event caps");
        cold.Protections = null;
        cold.RequiresPositivePrimary = true;
        if (conditions.Project(new[] { part, cold }, 2, 1, 100, 6, 0, sequence) != null)
            throw new Exception("damage-triggered riders can depend on when a shield depletes");

        part.Protections = new[] { new SpellProtection { Order = 1, Remaining = 12, PerHit = 12 },
            new SpellProtection { Order = 2, Remaining = -1, PerHit = 6 } };
        if (Exact() != null)
            throw new Exception("competing protection can change the total under different impact orders");
        var approximate = conditions.ProjectApproximation(parts, 2, 100, 6, 0, sequence, true, out var gates, out _);
        if (approximate?.Approximate != true || gates?.DeliveryChances.Count != 2)
            throw new Exception("known attack and SR probabilities remain available for the partial estimate");
        part.Protections = null;
        conditions.RepeatedResistance = Gate(11);
        if (Exact() != null || conditions.ProjectApproximation(parts, 2, 100, 6, 0, sequence, true, out _, out _) != null)
            throw new Exception("varying SR rates cannot be assigned to critical impacts of uncertain order");
    }

    static void DelayedSharedProjectileChecksCanBeOrderIndependent()
    {
        const string key = "shared";
        var attack = new D20RollModel { ConsumesEffect = true };
        var modifier = new D20Modifier { FactKey = key, Replace = true, Roll = 20, ConsumeWhenApplied = true,
            SimpleAttackConsumption = true, RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Resistance };
        attack.Modifiers.Add(modifier);
        var sr = new D20RollModel { ConsumesEffect = true };
        var shared = new D20Modifier { FactKey = key, Replace = true, Roll = 20, ConsumeWhenApplied = true };
        sr.Modifiers.Add(shared);
        var graph = ProjectileRerollSequence.Read(attack, 0, 11, 20, false, 0, 11, true, 0, 1);
        D20RollLifecycle.RepeatedCheck Gate(int threshold) => D20RollLifecycle.ReadResistance(sr, 0, threshold,
            true, attack.SharedProjectileAttackResistanceFact());
        var check = Gate(11);
        if (!graph.CanIgnoreLaunchImpactInterleaving(check) || check.HasUniformPassChance())
            throw new Exception("unreachable intact SR effects do not depend on an impact order");
        var conditions = new SpellDamageConditions { Hit = .75, Penetration = 1, Rerolls = graph,
            RepeatedResistance = check, LaunchBeforeResistance = graph.CanIgnoreLaunchImpactInterleaving(check) };
        var parts = new[] { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, Multiplier = 2, PassedFactor = 1 } };
        var damage = conditions.Project(parts, 2, 1, 100, 6, 0, graph);
        Near(damage.MeanTrackedPenetration ?? -1, .5, "misses or criticals cannot restore the spent shared fact");
        Near(damage.ExpectedDamage, 12.75, "delayed critical impacts retain each launch outcome");
        Near(damage.TemporaryHpLoss, 3.75, "interleaved impacts consume the same temporary HP");
        Near(damage.HpLoss, 9, "interleaved impacts consume the same body HP");

        modifier.OnlyIfFailed = true;
        var retained = ProjectileRerollSequence.Read(attack, 0, 11, 20, false, 0, 11, true, 0, 1);
        if (retained.CanIgnoreLaunchImpactInterleaving(Gate(1)))
            throw new Exception("constant SR success alone does not prevent later attack effects from being spent");
        shared.ConsumeWhenApplied = false;
        sr.ConsumesEffect = false;
        var passive = Gate(1);
        if (!retained.CanIgnoreLaunchImpactInterleaving(passive)
            || retained.CanIgnoreLaunchImpactInterleaving(Gate(11)))
            throw new Exception("a shared source that SR never spends still needs a uniform pass chance");

        var charge = new D20RollModel { ConsumesEffect = true };
        charge.Modifiers.Add(new D20Modifier { FactKey = "concentration-and-resistance", Rerolls = 1,
            TakeBest = true, Compare = 2, CompareValue = 11, ConsumeWhenApplied = true,
            SingleRollComponentSource = true, RollOnlySourceChecks = D20CheckScope.Concentration | D20CheckScope.Resistance });
        var cast = new SpellCastD20State();
        if (!cast.Advance(charge, 0, new int?[] { 1 }, out _))
            throw new Exception("the concentration roll can leave or spend a caster resistance charge");
        cast.PrepareDelivery();
        var plainAttack = new D20RollModel();
        var launchSlots = cast.ReadLaunchSlots(plainAttack, out var starting);
        var seeded = ProjectileRerollSequence.ReadIndependent(plainAttack, 0, 11, 21, false, 0, 11, false, 0, 1,
            launchSlots, initialRemoved: starting);
        var seededGate = D20RollLifecycle.ReadResistance(charge, 0, 11, true, attackSequence: seeded);
        if (!seeded.CanIgnoreLaunchImpactInterleaving(seededGate) || seeded.HasUniformResistanceAtImpact(seededGate))
            throw new Exception("an SR-only cast charge cannot change the attacks, while its pass rate can vary");
        var damagePart = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, PassedFactor = 1 };
        var delayed = SpellSequenceMath.Compute(new[] { damagePart }, 2, .5, .5, 1, 100, 4,
            rerolls: seeded, repeatedResistance: seededGate, launchBeforeResistance: true);
        Near(delayed.ExpectedDamage, 6.09375, "equivalent impacts keep the pre-cast SR-only mixture and all subsequent consumption");
        Near(delayed.TemporaryHpLoss, 2.0625, "the temporary shield only depletes when some impact passes");
        Near(delayed.HpLoss, 4.03125, "remaining damage reaches body HP with either permitted interleaving");

        var criticalSeeded = ProjectileRerollSequence.ReadIndependent(plainAttack, 0, 11, 20, false, 0, 11, true, 0, 1,
            launchSlots, initialRemoved: starting);
        var criticalGate = D20RollLifecycle.ReadResistance(charge, 0, 11, true, attackSequence: criticalSeeded);
        if (SpellSequenceMath.Compute(parts, 2, .5, .5, 1, 100, 4, rerolls: criticalSeeded,
            repeatedResistance: criticalGate, launchBeforeResistance: true) != null)
            throw new Exception("a varying resistance chance cannot be assigned to ordinary and critical arrivals");

        var rankedSlot = new D20RollLifecycle.FactSlot(0, 2);
        var delayedGraph = new ProjectileRerollSequence {
            AttackInfluenceMask = rankedSlot.Mask,
            ByRemoved = new Dictionary<int, Dictionary<int, AttackOutcome>> {
                [0] = new Dictionary<int, AttackOutcome> { [1] = new AttackOutcome { Normal = 1 } },
                [1] = new Dictionary<int, AttackOutcome> { [2] = new AttackOutcome { Miss = 1 } },
                [2] = new Dictionary<int, AttackOutcome> { [2] = new AttackOutcome { Miss = 1 } }
            }
        };
        D20RollLifecycle.State[] Outcomes(int spent, double pass) => new[] {
            new D20RollLifecycle.State { Removed = spent, P = pass },
            new D20RollLifecycle.State { Removed = spent, Failed = true, P = 1 - pass }
        };
        var impactRows = new Dictionary<int, D20RollLifecycle.State[]> {
            [0] = Outcomes(1, 1), [1] = Outcomes(1, .5), [2] = Outcomes(2, .5)
        };
        var reachable = new D20RollLifecycle.RepeatedCheck(impactRows, 0, new[] { rankedSlot });
        if (!delayedGraph.CanIgnoreLaunchImpactInterleaving(reachable))
            throw new Exception("the intact resistance row is unreachable because no body hit has landed");
        impactRows[2] = Outcomes(2, .75);
        if (delayedGraph.CanIgnoreLaunchImpactInterleaving(reachable))
            throw new Exception("a later miss may spend another charge before an earlier body hit arrives");
    }

    static void RankedRerollsSpendOneChargePerParticipatingRoll()
    {
        var model = new D20RollModel { ConsumesEffect = true };
        var effect = new D20Modifier { FactKey = "ranked-misfortune", Rerolls = 1, Charges = 2,
            ConsumeWhenApplied = true, SimpleAttackConsumption = true,
            RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Save | D20CheckScope.Resistance };
        model.Modifiers.Add(effect);
        var save = D20SaveSequence.Compute(model, 0, 11, persistent: true, second: model, secondBonus: 0, secondDc: 11);
        Near(save.FirstFailure, .9375, "persistent save uses the second charge on its reroll");
        Near(save.BothFailure, .796875, "a second save observes how many charges the first used");

        var shots = ProjectileRerollSequence.ReadIndependent(model, 0, 11, 21, false, 0, 11, false, 0, 1);
        if (model.ReadSingleConsumableAttackFact() != null || shots.ByRemoved.Count != 3)
            throw new Exception("two charges require three separately reachable attack states");
        Near(shots.MeanHit(3), 1.0 / 3, "the third launch has an ordinary die after two charges are spent");
        var resistance = D20RollLifecycle.ReadResistance(model, 0, 11, true, attackSequence: shots);
        if (resistance.MergeAttackState(2, 1) != 2 || shots.CanIgnoreLaunchImpactInterleaving(resistance))
            throw new Exception("shared ranked effects preserve consumed counts and require verified timing");
        var part = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, PassedFactor = 1 };
        var single = SpellSequenceMath.Compute(new[] { part }, 1, .25, .25, 1, 100, 10,
            rerolls: shots, repeatedResistance: resistance);
        Near(single.MeanTrackedPenetration ?? -1, .25, "the second charge still affects resistance after one launch");
        Near(single.ExpectedDamage, .625, "a single attack and resistance share the ranked source");
        var two = SpellSequenceMath.Compute(new[] { part }, 2, .25, .25, 1, 100, 10,
            rerolls: shots, repeatedResistance: resistance, launchBeforeResistance: true);
        Near(two.ExpectedDamage, 2.5, "two simultaneous launches spend both charges before either resistance roll");
    }

    static void ProjectileRerollsAndMirrorImagesSurviveResistance()
    {
        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(new D20Modifier { Rerolls = 1, TakeBest = true, Chance = 50, ConsumeWhenApplied = true,
            SimpleAttackConsumption = true, AttackOnlySource = true });
        var rerolls = ProjectileRerollSequence.Read(rolls, 0, 11, 19, false, 0, 11, true, 0, .8);
        var parts = new[] { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, Multiplier = 2, PassedFactor = 1,
            Protections = new[] { new SpellProtection { Order = 1, Remaining = 6, PerHit = 6 } } } };
        var withoutNearMiss = new ProjectileRerollSequence { Retained = rerolls.Retained, Consumed = rerolls.Consumed, Absent = rerolls.Absent };
        withoutNearMiss.Retained.NearMiss = withoutNearMiss.Consumed.NearMiss = withoutNearMiss.Absent.NearMiss = 0;
        SpellSequenceResult Read(ProjectileRerollSequence sequence, double resistance)
            => SpellSequenceMath.Compute(parts, 2, .53, resistance, 1, 100, 10, images: 1, rerolls: sequence);

        var cached = Read(withoutNearMiss, .5);
        Near(cached.MeanTrackedHit, .2675, "a wasted miss cannot destroy an image");
        Near(cached.ExpectedDamage, 1.7555, "the cache initially has no near-miss removal");
        var result = Read(rerolls, .5);
        Near(result.MeanTrackedHit, .2875, "image removal on attack changes the next hit before SR");
        Near(result.MeanTrackedCritical, .0647, "mean critical chance uses the landed attacks rather than the attack-roll-only rate");
        Near(result.ExpectedDamage, 1.8795, "SR failure preserves attack state but does not spend the shield");
        Near(result.TemporaryHpLoss, 1.5291, "image and SR branches share one temporary HP budget");
        Near(result.HpLoss, .3504, "only body hits that pass SR can damage body HP");
        var mean = rerolls.MeanAttack(2, 1);
        Near(mean.Hit, result.MeanTrackedHit, "the fast attack-only projection matches the joint damage distribution");
        Near(mean.Critical, result.MeanTrackedCritical, "the attack-only critical projection uses the same state order");

        var repeated = Read(rerolls, .5);
        Near(repeated.MeanTrackedHit, result.MeanTrackedHit, "cached damage results preserve hit evidence");
        Near(repeated.MeanTrackedCritical, result.MeanTrackedCritical, "cached damage results preserve critical evidence");
        var blocked = Read(rerolls, 0);
        Near(blocked.MeanTrackedHit, .2875, "SR cannot prevent the earlier mirror image and attack reroll transitions");
        Near(blocked.ExpectedDamage, 0, "complete SR blocks all spell damage");
        var unresisted = Read(rerolls, 1);
        Near(unresisted.ExpectedDamage, 3.924, "unresisted rays use the same ordered damage and image states as weapon attacks");
        Near(unresisted.HpLoss, .884, "unresisted damage spills over the temporary HP cap");

        SpellSequenceResult WithVulnerability(double penetration, double fail, ProjectileRerollSequence attack)
            => SpellSequenceMath.Compute(parts, 2, attack == null ? .4 : .53, penetration, fail, 100, 10,
                images: 1, nearMiss: attack == null ? .2 : 0, critical: .2,
                rerolls: attack, vulnerabilityAfterFailedSave: new[] { 1.5 })
                ?? throw new Exception("image and vulnerability inputs must reach the shared solver");
        var vulnerable = WithVulnerability(.5, .5, rerolls);
        Near(vulnerable.MeanTrackedHit, .2875, "damage-only vulnerability leaves launch probabilities unchanged");
        Near(vulnerable.MeanTrackedCritical, .0647, "previous delivery effects do not change critical confirmation");
        Near(vulnerable.ExpectedDamage, 1.92125, "only a landed delivery that passes SR and then fails its save changes the next hit");
        Near(vulnerable.TemporaryHpLoss, 1.5291, "vulnerability and imagery do not spend temporary HP independently");
        Near(vulnerable.HpLoss, .39215, "the conditional extra damage reaches the remaining HP in the same branch");
        Near(WithVulnerability(.5, 0, rerolls).ExpectedDamage, result.ExpectedDamage, "successful saves keep the earlier expectation");
        Near(WithVulnerability(0, .5, rerolls).ExpectedDamage, 0, "resisted attacks do not deal or enable vulnerability damage");
        var ordinaryVulnerable = WithVulnerability(.5, .5, null);
        Near(ordinaryVulnerable.ExpectedDamage, 1.53, "ordinary attacks use the pre-image hit and near-miss chances");
        Near(ordinaryVulnerable.TemporaryHpLoss, 1.244, "ordinary image branches also share one temporary HP pool");
        Near(ordinaryVulnerable.HpLoss, .286, "ordinary damage keeps the same timed save sequence");
        parts[0].Protections[0].Remaining = parts[0].Protections[0].PerHit = 20;
        var absorbed = WithVulnerability(1, 1, rerolls);
        Near(absorbed.ExpectedDamage, .578, "protection can absorb all first-hit damage without blocking the subsequent failed save");
        Near(absorbed.HpLoss, .1944, "the next delivery inherits both the protection spend and vulnerability");
        parts[0].Protections[0].Remaining = parts[0].Protections[0].PerHit = 6;

        var model = new Dictionary<string, object> {
            ["deliveryCount"] = 2,
            ["terms"] = new List<Dictionary<string, object>> {
                new Dictionary<string, object> { ["hpDamage"] = true, ["path"] = "cast", ["formula"] = "10" }
            },
            ["sequenceProjection"] = SpellBranchMath.Projection(vulnerable.HpLoss, vulnerable.TemporaryHpLoss, vulnerable.ExpectedDamage)
        };
        var metadata = new Dictionary<string, object> { ["spellDamage"] = model, ["projectileMeanHit"] = vulnerable.MeanTrackedHit };
        var checks = new[] {
            new SpellCheckRecord { Kind = "attack", Status = "Estimated", Probability = result.MeanTrackedHit, MirrorImages = 1 },
            new SpellCheckRecord { Kind = "sr", Status = "Estimated", Probability = .5 }
        };
        var display = SpellDisplayEstimate.Read(metadata, checks);
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 10, display, false, out var hp, out var temporary);
        Near(display.Hit, result.MeanTrackedHit, "the attack entry does not apply mirror images twice");
        Near(display.Damage, vulnerable.ExpectedDamage, "the selected damage estimate includes the later vulnerability and does not apply SR again");
        Near(hp.Value, vulnerable.HpLoss, "body HP includes the later vulnerability from the tracked spell sequence");
        Near(temporary.Value, vulnerable.TemporaryHpLoss, "temporary HP draws from the tracked spell sequence");
        if (SpellOutcomePresentation.Build(metadata, checks).ProbabilityHeading != "타격당 평균 확률")
            throw new Exception("a mirror-image sequence must distinguish mean hit chance from the first hit");
    }

    static void SaveOnlyConsumptionAcrossVulnerabilityDeliveries()
    {
        var saves = new D20RollModel { ConsumesEffect = true };
        var forced = new D20Modifier { FactKey = "one-success", Replace = true, Roll = 20,
            ConsumeWhenApplied = true, SaveOnlySource = true };
        saves.Modifiers.Add(forced);
        var plain = D20SaveSequence.ReadRepeated(saves, 0, 11, false);
        var persistent = D20SaveSequence.ReadRepeated(saves, 0, 11, true);
        if (plain == null || persistent == null) throw new Exception("save-only scope should be recognized");
        Near(plain.ByRemoved[0].Where(save => save.Failed).Sum(save => save.P), 0, "the first save automatically succeeds");
        Near(plain.ByRemoved[1].Where(save => save.Failed).Sum(save => save.P), .5, "the next save sees the depleted effect");
        Near(persistent.ByRemoved[0].Where(save => save.Failed).Sum(save => save.P), .5, "persistent rerolls the first success with the effect gone");
        Near(persistent.ByRemoved[1].Where(save => save.Failed).Sum(save => save.P), .75, "later persistent saves use two ordinary rolls");
        Near(persistent.ByRemoved[0].Where(save => save.Failed).Sum(save => save.P),
            D20SaveSequence.Compute(saves, 0, 11, true).FirstFailure, "single and repeated saves share lifecycle logic");

        var other = new D20Modifier { FactKey = "failed-only", Rerolls = 1, TakeBest = true,
            OnlyIfFailed = true, ConsumeWhenApplied = true, SaveOnlySource = true };
        saves.Modifiers.Add(other);
        var twoSources = D20SaveSequence.ReadRepeated(saves, 0, 11, false);
        Near(twoSources.ByRemoved[0].Where(save => !save.Failed && save.Removed == 1).Sum(save => save.P), 1,
            "the fixed success spends only its source");
        Near(twoSources.ByRemoved[1].Where(save => save.Failed).Sum(save => save.P), .25, "the previously unused safeguard still applies");
        Near(twoSources.ByRemoved[3].Where(save => save.Failed).Sum(save => save.P), .5, "both sources can independently expire");

        var parts = new[] { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, Multiplier = 2, PassedFactor = 1 } };
        SpellSequenceResult FullHits(D20RollLifecycle.RepeatedCheck save)
            => SpellSequenceMath.Compute(parts, 3, 1, 1, 0, 100, 12,
                vulnerabilityAfterFailedSave: new[] { 1.5 }, repeatedSave: save);
        Near(FullHits(null).ExpectedDamage, 30, "a fixed first-save chance without tracked state cannot gain vulnerability");
        Near(FullHits(plain).ExpectedDamage, 32.5, "a later failed save applies vulnerability after the spent first success");
        Near(FullHits(plain).HpLoss, 20.5, "the third delivery includes the vulnerability before calculating HP");
        Near(FullHits(twoSources).ExpectedDamage, 31.25, "separate consumable facts preserve a later safeguard");

        parts[0].Protections = new[] { new SpellProtection { Order = 1, Remaining = 6, PerHit = 6 } };
        var attack = new D20RollModel { ConsumesEffect = true };
        attack.Modifiers.Add(new D20Modifier { Chance = 50, Rerolls = 1, TakeBest = true, ConsumeWhenApplied = true });
        var rerolls = ProjectileRerollSequence.Read(attack, 0, 11, 19, false, 0, 11, true, 0, .8);
        SpellSequenceResult WithDefense(double penetration, double firstFailure, D20RollLifecycle.RepeatedCheck save)
            => SpellSequenceMath.Compute(parts, 3, .53, penetration, firstFailure, 100, 10, images: 1, rerolls: rerolls,
                vulnerabilityAfterFailedSave: new[] { 1.5 }, repeatedSave: save);
        var combined = WithDefense(.5, 0, plain);
        Near(combined.ExpectedDamage, 3.2558625, "only earlier landed hits passing SR can spend the next save's effect");
        Near(combined.TemporaryHpLoss, 2.448245, "save consumption shares the same shield, images, and temporary HP");
        Near(combined.HpLoss, .8076175, "post-save vulnerability applies to remaining body HP");
        var combinedPersistent = WithDefense(.5, .5, persistent);
        Near(combinedPersistent.ExpectedDamage, 3.430815625, "persistent save consumption reaches damage across deliveries");
        Near(combinedPersistent.HpLoss, .982570625, "the changing persistent DC outcome reaches body HP");
        Near(WithDefense(0, 0, plain).ExpectedDamage, 0, "blocked deliveries do not reach a save");
        forced.SaveOnlySource = false;
        if (D20SaveSequence.ReadRepeated(saves, 0, 11, false, separateRollOwners: true) != null)
            throw new Exception("a consuming source with other effects cannot be assumed isolated by owner");

        var targetRolls = new D20RollModel { ConsumesEffect = true };
        var targetEffect = new D20Modifier { FactKey = "target-mixed-rolls", Rerolls = 1, OnlyIfSuccess = true,
            ConsumeWhenApplied = true, RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Save };
        targetRolls.Modifiers.Add(targetEffect);
        if (D20SaveSequence.ReadRepeated(targetRolls, 0, 11, false) != null)
            throw new Exception("a source shared by attack and save on one owner needs a combined lifecycle");
        var isolated = D20SaveSequence.ReadRepeated(targetRolls, 0, 11, false, separateRollOwners: true);
        parts[0].Protections = null;
        Near(FullHits(isolated).ExpectedDamage, 38.125, "the target's attack-and-save fact only enters this action's saves");
        targetEffect.TakeBest = true;
        var fortune = D20SaveSequence.ReadRepeated(targetRolls, 0, 11, false, separateRollOwners: true);
        Near(fortune.ByRemoved[0].Where(save => !save.Failed && save.Removed != 0).Sum(save => save.P), .5,
            "a best-of-two triggered on success spends only on the successful first roll");
        Near(FullHits(fortune).ExpectedDamage, 36.25, "a best-of-two on success preserves the save outcome");
    }

    static void ResistanceConsumptionReachesSpellDisplay()
    {
        var rolls = new D20RollModel { ConsumesEffect = true };
        var modifier = new D20Modifier { FactKey = "penetration", Rerolls = 1, TakeBest = true,
            ConsumeWhenApplied = true, ResistanceOnlySource = true };
        rolls.Modifiers.Add(modifier);
        var attack = new SpellCheckRecord { Kind = "attack", Status = "Estimated", Probability = 1 };
        var resistance = new SpellCheckRecord { Kind = "sr", Status = "Estimated" };
        var checks = new List<SpellCheckRecord> { attack, resistance };
        var components = new Kingmaker.Blueprints.BlueprintComponent[] { new AbilityEffectRunAction() };
        var spell = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, PassedFactor = 1 };
        SpellSequenceResult Project(params SpellRollPart[] parts)
        {
            var conditions = SpellDamageConditions.Create(null, null, checks, components, true, new(), false, out string reason);
            return conditions?.Project(parts, 2, 1, 100, 10, 0, null)
                ?? throw new Exception("ordered SR does not reach the sequence: " + reason);
        }
        void Capture()
        {
            resistance.Probability = rolls.Resistance(0, 11);
            resistance.RepeatedResistance = D20RollLifecycle.ReadResistance(rolls, 0, 11);
        }

        Capture();
        var result = Project(spell);
        Near(result.ExpectedDamage, 12.5, "both landed checks share one reroll");
        Near(result.MeanTrackedPenetration ?? -1, .625, "reported SR is averaged over both attempted checks");
        Near(result.TemporaryHpLoss, 8.75, "temporary HP is consumed only on penetrating branches");
        Near(result.HpLoss, 3.75, "both hits penetrate with probability 37.5%");

        var model = new Dictionary<string, object> {
            ["deliveryCount"] = 2,
            ["terms"] = new List<Dictionary<string, object>> {
                new() { ["hpDamage"] = true, ["path"] = "cast", ["formula"] = "10" }
            },
            ["sequenceProjection"] = SpellBranchMath.Projection(result.HpLoss, result.TemporaryHpLoss, result.ExpectedDamage)
        };
        var metadata = new Dictionary<string, object> { ["spellDamage"] = model };
        var display = SpellDisplayEstimate.Read(metadata, checks);
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 10, display, false, out var body, out var temporary);
        Near(display.Damage, 12.5, "the damage display keeps the sequence expectation");
        Near(body ?? -1, 3.75, "body HP display consumes the same projection");
        Near(temporary ?? -1, 8.75, "temporary HP display consumes the same projection");

        modifier.Rerolls = 0;
        modifier.Replace = true;
        modifier.Roll = 1;
        Capture();
        if (SpellEffectBlocks.FromCheck(resistance) != SpellEffectBlock.None)
            throw new Exception("first-shot resistance must not hide later penetration");
        var failedFirst = Project(spell);
        Near(failedFirst.ExpectedDamage, 5, "a failed check can spend the effect and let a later projectile pass");
        Near(failedFirst.MeanTrackedPenetration ?? -1, .25, "failed checks still enter the displayed average");

        var unknownProtectionOrder = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 16, Multiplier = 2,
            FirstOnly = 6, PassedFactor = 1, Protections = new[] { new SpellProtection { Order = -1, Remaining = 6, PerHit = 6 } } };
        var fallbackConditions = SpellDamageConditions.Create(null, null, checks, components, true, new(), false, out _);
        if (fallbackConditions.Project(new[] { unknownProtectionOrder }, 2, 1, 100, 10, 0, null) != null)
            throw new Exception("an unknown protection order requires approximate damage");
        var fallback = fallbackConditions.ProjectApproximation(new[] { unknownProtectionOrder }, 2, 100, 10,
            0, null, false, out var gates, out _);
        if (fallback?.Approximate != true) throw new Exception("mean damage and HP must be marked as approximate");
        Near(gates?.MeanTrackedPenetration ?? -1, .25, "the fallback retains the mean SR chance");
        Near(gates.DeliveryChances[0].Passed, 0, "first guaranteed resistance stays on the first delivery");
        Near(gates.DeliveryChances[1].Passed, .5, "later SR uses the consumed effect");
        Near(fallback.ExpectedDamage, 2, "only the second delivery can pass SR and spend the six-point protection");
        Near(fallback.TemporaryHpLoss, 2, "fallback HP uses the same per-delivery gate");
        Near(fallback.HpLoss, 0, "the remaining damage stays within temporary HP");
        var criticalOnSecond = new ProjectileRerollSequence {
            Consumed = new AttackOutcome { Normal = 1 },
            Absent = new AttackOutcome { Critical = 1 }
        };
        var criticalFallback = fallbackConditions.ProjectApproximation(new[] { unknownProtectionOrder }, 2, 100, 10,
            0, criticalOnSecond, false, out var criticalGates, out _);
        Near(criticalGates.DeliveryChances[1].PassedCritical, .5, "second-shot critical and SR stay correlated");
        Near(criticalFallback.ExpectedDamage, 7, "only critical hits penetrate with damage after protection");
        Near(criticalFallback.HpLoss, 2, "only the penetrating critical spills over temporary HP");
        Near(criticalFallback.TemporaryHpLoss, 5, "the body and temporary bars use the same penetrating critical");

        var ordinaryResistance = new SpellDamageConditions { Hit = .5, Penetration = .5 };
        var firstMissThenCritical = new ProjectileRerollSequence {
            Consumed = new AttackOutcome { Miss = 1 },
            Absent = new AttackOutcome { Critical = 1 }
        };
        ordinaryResistance.Rerolls = firstMissThenCritical;
        var attackFallback = ordinaryResistance.ProjectApproximation(new[] { unknownProtectionOrder }, 2, 100, 10,
            0, firstMissThenCritical, false, out var attackGates, out double conditionalCritical);
        Near(attackGates?.DeliveryChances[0].Hit ?? -1, 0, "the initial miss cannot spend the shield");
        Near(attackGates.DeliveryChances[1].PassedCritical, .5, "only the second critical attempts ordinary SR");
        Near(conditionalCritical, 1, "all landed shots are critical");
        Near(attackFallback.ExpectedDamage, 7, "ordered attack gates keep the first-shot bonus off the second attack");
        Near(attackFallback.TemporaryHpLoss, 5, "second shot spends temporary HP only when it passes SR");
        Near(attackFallback.HpLoss, 2, "only the penetrating critical reaches body HP");

        var saves = new D20RollModel { ConsumesEffect = true };
        saves.Modifiers.Add(new D20Modifier { FactKey = "save", Replace = true, Roll = 20,
            ConsumeWhenApplied = true, SaveOnlySource = true });
        var save = D20SaveSequence.ReadRepeated(saves, 0, 11, false);
        var firstMiss = new ProjectileRerollSequence {
            Consumed = new AttackOutcome { Miss = 1 },
            Absent = new AttackOutcome { Normal = 1 }
        };
        var combined = fallbackConditions.Project(new[] { spell }, 5, 1, 100, 10, 0, firstMiss,
            new[] { 1.5 }, save);
        Near(combined.ExpectedDamage, 15.3125, "attack, SR and vulnerability save preserve independent consumption order");
        Near(combined.MeanTrackedPenetration ?? -1, .375, "only the four landed shots attempt SR");

        var weapon = new SpellRollPart { Kind = DamageKind.Force, Sides = 1, Bonus = 4,
            SharedRoll = -1, BeforeSpellResistance = true };
        var mixed = Project(weapon, spell);
        Near(mixed.ExpectedDamage, 13, "pre-resistance damage survives a failed check");
        Near(mixed.HpLoss, 4, "only the second spell packet can exceed temporary HP");

        modifier.ResistanceOnlySource = false;
        Capture();
        if (resistance.RepeatedResistance != null || SpellEffectBlocks.FromCheck(resistance) != SpellEffectBlock.Resistance)
            throw new Exception("unverified scope must not be treated as ordered SR");

        modifier.RollOnlySourceChecks = D20CheckScope.Resistance | D20CheckScope.Save;
        if (D20RollLifecycle.ReadResistance(rolls, 0, 11) != null)
            throw new Exception("an overlapping source on the same owner cannot have independent SR");
        resistance.RepeatedResistance = D20RollLifecycle.ReadResistance(rolls, 0, 11, separateRollOwners: true);
        Near(Project(spell).ExpectedDamage, 5, "caster SR-and-save fact is unaffected by target saves");
        modifier.RollOnlySourceChecks |= D20CheckScope.Attack;
        if (D20RollLifecycle.ReadResistance(rolls, 0, 11, separateRollOwners: true) != null)
            throw new Exception("caster attack and SR can share an effect even with a separate target");

        var casterRolls = new D20RollModel { ConsumesEffect = true };
        var casterEffect = new D20Modifier { FactKey = "caster-mixed-rolls", Rerolls = 1, TakeBest = true,
            SimpleAttackConsumption = true, ConsumeWhenApplied = true,
            RollOnlySourceChecks = D20CheckScope.Attack | D20CheckScope.Save };
        casterRolls.Modifiers.Add(casterEffect);
        if (!casterRolls.CanResolveProjectileConsumption(separateRollOwners: true) || casterRolls.CanResolveSingleProjectileConsumption)
            throw new Exception("attack-and-save sources are isolated only across verified different owners");
        casterEffect.RollOnlySourceChecks |= D20CheckScope.Resistance;
        if (casterRolls.CanResolveProjectileConsumption(separateRollOwners: true))
            throw new Exception("an attack-and-resistance source still shares one caster's lifecycle");
    }

    static void WeaponDamageBeforeResistance()
    {
        var pool = new[] { new SpellProtection { Order = 2, Remaining = 6, PerHit = 6 } };
        var parts = new[] {
            new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 8, SharedRoll = -1,
                BeforeSpellResistance = true, Protections = pool },
            new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10, SharedRoll = 0,
                PassedFactor = 1, Protections = pool }
        };
        var exact = SpellSequenceMath.Compute(parts, 1, .5, .5, 0, 100, 4);
        Near(exact.ExpectedDamage, 3.5, "weapon hit survives SR failure with a shared consumable pool");
        Near(exact.TemporaryHpLoss, 1.5, "temporary HP is consumed per joint hit and SR outcome");
        Near(exact.HpLoss, 2, "only the joint successful hit and penetration consumes body HP");

        var mean = MeanSpellShieldApproximation.Compute(parts, 1, .5, .5, 0, 100, 4, allowFixed: true);
        Near(mean.ExpectedDamage, 2.75, "mean pool estimate keeps weapon damage outside the SR gate");
        Near(mean.TemporaryHpLoss, 1.5, "mean HP estimate keeps both phase outcomes");
        Near(mean.HpLoss, 1.25, "mean body HP estimate does not require SR for weapon damage");
        var resisted = SpellSequenceMath.Compute(parts, 1, .5, 0, 0, 100, 4);
        Near(resisted.ExpectedDamage, 1, "pre-spell weapon damage remains on completely resisted spells");
        Near(resisted.HpLoss, 0, "the weapon-only hit is absorbed by temporary HP");
        Near(resisted.TemporaryHpLoss, 1, "temporary HP still reflects the weapon-only hit");
        var secondResisted = SpellSequenceMath.Compute(parts, 2, 1, 0, 0, 100, 4);
        Near(secondResisted.ExpectedDamage, 10, "weapon hits consume a shield even when every spell is resisted");
        Near(secondResisted.HpLoss, 6, "a previous resisted application has still consumed the shield");

        var metadata = new Dictionary<string, object> {
            ["registeredSpellImmunity"] = true,
            ["spellDamage"] = new Dictionary<string, object> {
                ["terms"] = new List<Dictionary<string, object>> { new Dictionary<string, object> { ["hpDamage"] = true } },
                ["sequenceProjection"] = new Dictionary<string, object> {
                    ["preSpellWeaponIncluded"] = true, ["expectedDamage"] = resisted.ExpectedDamage,
                    ["expectedHpLoss"] = resisted.HpLoss, ["expectedTemporaryHpLoss"] = resisted.TemporaryHpLoss
                }
            }
        };
        var display = SpellDisplayEstimate.Read(metadata, new[] { new SpellCheckRecord { Kind = "sr", Status = "Immune" } });
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 4, display, false, out double? hp, out double? temp);
        Near(display.Damage, 1, "spell immunity must not erase the displayed weapon damage");
        if (!hp.HasValue || !temp.HasValue) throw new Exception("weapon damage before SR must reach both HP values");
        Near(hp.Value, 0, "displayed body HP after weapon damage");
        Near(temp.Value, 1, "displayed temporary HP after weapon damage");
    }

    static void RiderDisplayFlow()
    {
        var parts = new List<SpellRollPart> {
            new SpellRollPart { Origin = "original-event", Kind = DamageKind.Fire, Dice = 1, Sides = 2, Reduction = 1 }
        };
        SpellRollPart.InsertRiders(parts, DamageKind.Fire, new SpellRollPart {
            Origin = "conditional-source", Kind = DamageKind.Cold, Sides = 1, Bonus = 2, RequiresPositivePrimary = true
        });
        SpellRollPart.InsertRiders(parts, DamageKind.Fire, new SpellRollPart {
            Origin = "unconditional-source", Kind = DamageKind.Unholy, Sides = 1, Bonus = 4
        });
        var exact = SpellSequenceMath.Compute(parts.ToArray(), 1, 1, 1, 1, 100, 0);
        var mean = MeanSpellShieldApproximation.Compute(parts.ToArray(), 1, 1, 1, 1, 100, 0, allowFixed: true);
        var model = new Dictionary<string, object> { { "expectedSupportedTotal", .5d } };
        var metadata = new Dictionary<string, object> { { "spellDamage", model } };
        Dictionary<string, object> Coverage(SpellSequenceResult result, bool details = false)
        {
            var projection = new Dictionary<string, object> { { "expectedDamage", result?.ExpectedDamage },
                { "approximate", result?.Approximate } };
            SpellRiderCoverage.Write(projection, parts, result, selected: true, includeDetails: details);
            return projection;
        }
        model["sequenceProjection"] = Coverage(exact);
        var displayed = SpellDisplayEstimate.Read(metadata, null);
        Near(displayed.Damage, 5.5, "both supported riders reach the exact displayed total");
        if (displayed.ExtraPacketsExcluded || displayed.ExtraPacketsInSelectedTotal != true)
            throw new Exception("exact rider display coverage");
        var approximation = Coverage(mean, details: true);
        model["sequenceProjection"] = approximation;
        displayed = SpellDisplayEstimate.Read(metadata, null);
        Near(displayed.Damage, 4.5, "mean keeps the unconditional rider in the displayed total");
        var sources = (Dictionary<string, object>[])approximation["extraPacketSources"];
        if (!Equals(sources[0]["source"], "conditional-source") || !Equals(sources[0]["status"], "conditional-mean-omission") ||
            !Equals(sources[1]["source"], "unconditional-source") || !Equals(sources[1]["status"], "modeled") ||
            !Equals(sources[1]["primaryAction"], "original-event") || !displayed.ExtraPacketsExcluded ||
            displayed.ExtraPacketsInSelectedTotal != true)
            throw new Exception("mean display must distinguish the omitted source from the modeled source");

        var selected = displayed.RiderSources().ToArray();
        if (selected.Length != 2 || !Equals(selected[0]["candidateModel"], "sequenceProjection") ||
            !Equals(selected[0]["status"], "conditional-mean-omission") || !Equals(selected[1]["status"], "modeled"))
            throw new Exception("selected mean must expose the rider outcomes consumed by the display");

        var branch = new Dictionary<string, object>(approximation) {
            { "outcomes", new[] { new Dictionary<string, object>(approximation) { { "path", "save-failure" } } } }
        };
        branch.Remove("extraPacketSources");
        metadata["branchPreview"] = branch;
        model["sequenceProjection"] = Coverage(exact, details: true);
        displayed = SpellDisplayEstimate.Read(metadata, null);
        Near(displayed.Damage, 4.5, "selected branch keeps its mean total");
        if (!displayed.ExtraPacketsExcluded || !displayed.Approximate || displayed.ExtraPacketsInSelectedTotal != true)
            throw new Exception("selected branch must disclose the conditional omission");
        selected = displayed.RiderSources().ToArray();
        if (selected.Length != 2 || selected.Any(row => !Equals(row["candidateModel"], "branchPreview") ||
            !Equals(row["branchPath"], "save-failure")))
            throw new Exception("only the selected branch explains its displayed total, with its original path");

        metadata["branchPreview"] = Coverage(null, details: true);
        displayed = SpellDisplayEstimate.Read(metadata, null);
        Near(displayed.Damage, 5.5, "a complete sequence can replace a failed branch");
        if (displayed.ExtraPacketsExcluded || displayed.RiderSources().Any(row => !Equals(row["status"], "modeled")))
            throw new Exception("a replaced candidate cannot change the selected sequence's coverage");

        model.Remove("sequenceProjection");
        displayed = SpellDisplayEstimate.Read(metadata, null);
        Near(displayed.Damage, .5, "failed branch falls back to the underlying known damage");
        selected = displayed.RiderSources().ToArray();
        if (!displayed.ExtraPacketsExcluded || !displayed.Approximate || selected.Length != 2 ||
            selected.Any(row => !Equals(row["status"], "excluded-by-display-fallback") ||
                !Equals(row["candidateStatus"], "distribution-unavailable")))
            throw new Exception("fallback must disclose riders discovered only by branch analysis");
        metadata["branchPreview"] = Coverage(null);
        var withoutTracing = SpellDisplayEstimate.Read(metadata, null);
        Near(withoutTracing.Damage, displayed.Damage, "source tracing does not change the selected total");
        if (!withoutTracing.ExtraPacketsExcluded || withoutTracing.RiderSources().Any())
            throw new Exception("fallback quality remains available with source tracing off");
    }
    static void RiderDefenseAcrossPackets()
    {
        // A repeated action can have the same blueprint identity at each occurrence.
        var noDefense = new DefenseProfile();
        var shield = new DefenseProfile();
        SupportedCombatRules.AddEnergyResistance(shield, DamageKind.Fire, 10, order: 256, remainingPool: 10);
        SpellRollPart Packet(int damage, DefenseProfile defense)
            => new SpellRollPart { Origin = "same-action", Kind = DamageKind.Fire, Sides = 1, Bonus = damage }.WithDefense(defense);
        var before = Packet(8, noDefense);
        var after = Packet(8, shield);
        var unread = Packet(3, noDefense);
        var snapshots = new Dictionary<SpellRollPart, DefenseProfile> { {before, noDefense}, {after, shield} };
        var parts = new List<SpellRollPart> { before, after, unread };
        int inserted = SpellRollPart.InsertRiders(parts, DamageKind.Fire,
            new SpellRollPart { Origin = "active-source", Kind = DamageKind.Fire, Sides = 1, Bonus = 6 },
            (primary, rider) =>
            {
                if (!snapshots.TryGetValue(primary, out var defense)) return false;
                rider.WithDefense(defense);
                return true;
            });
        Near(inserted, 2, "unknown third rider does not discard modeled first and second riders");
        var (result, damage) = SpellBranchMath.Damage(parts.ToArray(), 100, 10, 0, true, false, false);
        var branch = SpellBranchMath.Projection(result?.HpLoss, result?.TemporaryHpLoss, damage);
        SpellRiderCoverage.Write(branch, parts, result, selected: true, includeDetails: true, unread: 1);
        var sources = (Dictionary<string, object>[])branch["extraPacketSources"];
        if (!Equals(sources[0]["primaryAction"], sources[1]["primaryAction"])
            || !Equals(sources[0]["primaryPacket"], 1) || !Equals(sources[1]["primaryPacket"], 2))
            throw new Exception("each rider identifies its packet within a repeated action");
        var metadata = new Dictionary<string, object> { { "branchPreview", branch }, { "directDamageNoAttackRoll", true } };
        var estimate = SpellDisplayEstimate.Read(metadata, null);
        HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 10, estimate, false, out var hpLoss, out var temporaryLoss);
        Near(estimate.Damage, 21, "riders use the defense of their primary event and share the second event's shield budget");
        Near(hpLoss ?? double.PositiveInfinity, 11, "modeled riders reach displayed main HP");
        Near(temporaryLoss ?? double.PositiveInfinity, 10, "modeled riders reach displayed temporary HP");
        if (!estimate.ExtraPacketsExcluded || estimate.ExtraPacketsInSelectedTotal != true)
            throw new Exception("partial display discloses its omitted rider and keeps the supported riders");
    }

    static void RiderAbilityFamily()
    {
        var parent = new Guid(1, 0, 0, new byte[8]);
        var child = new Guid(2, 0, 0, new byte[8]);
        var other = new Guid(3, 0, 0, new byte[8]);
        var listed = new Guid?[] { parent };

        double Damage(Guid ability, Guid? immediateParent)
        {
            var parts = new List<SpellRollPart> { new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 5 } };
            if (AttackEffectRules.MatchesDamageAbility(listed, true, ability, immediateParent) == true)
                SpellRollPart.InsertRiders(parts, DamageKind.Fire, new SpellRollPart {
                    Kind = DamageKind.Fire, Sides = 1, Bonus = 4, RequiresPositivePrimary = true
                });
            var (result, damage) = SpellBranchMath.Damage(parts.ToArray(), 100, 0, 0, true, false, false);
            var metadata = new Dictionary<string, object> {
                { "directDamageNoAttackRoll", true },
                { "branchPreview", SpellBranchMath.Projection(result?.HpLoss, result?.TemporaryHpLoss, damage) }
            };
            return SpellDisplayEstimate.Read(metadata, null).Damage;
        }

        Near(Damage(parent, null), 9, "explicit ability qualifies for its trigger");
        Near(Damage(child, parent), 9, "immediate parent qualifies the selected spell variant");
        Near(Damage(child, other), 5, "unlisted variant or non-immediate parent does not qualify");
        if (AttackEffectRules.MatchesDamageAbility(Array.Empty<Guid?>(), false, child) != false
            || AttackEffectRules.MatchesDamageAbility(listed, false, child) != null
            || AttackEffectRules.MatchesDamageAbility(new Guid?[] { null, parent }, false, parent) != true
            || AttackEffectRules.MatchesDamageAbility(new Guid?[] { null, parent }, true, child) != null)
            throw new Exception("missing family identities are distinct from a known empty or matching list");
    }

    static void IncorporealRiderAndProtection()
    {
        var reduced = new DefenseProfile { IncorporealEnergyFactor = .5 };
        SupportedCombatRules.AddEnergyResistance(reduced, DamageKind.Fire, 9, order: 0, remainingPool: 9);
        var first = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 15 }.WithDefense(reduced);
        var parts = new List<SpellRollPart> { first };
        SpellRollPart.InsertRiders(parts, DamageKind.Fire,
            new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 11 },
            (_, rider) => { rider.WithDefense(reduced); return true; });
        var incorporeal = new DefenseProfile { IncorporealEnergyFactor = .5 };
        parts.Add(new SpellRollPart { Kind = DamageKind.Force, Sides = 1, Bonus = 4 }.WithDefense(incorporeal));
        parts.Add(new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 8 }.WithDefense(incorporeal, ghostDamage: true));
        var exact = SpellBranchMath.Damage(parts.ToArray(), 100, 10, 0, true, false, false);
        Near(exact.Mean ?? double.PositiveInfinity, 15, "halving comes before protection, including the child damage");
        Near(exact.Sequence?.HpLoss ?? double.PositiveInfinity, 5, "incorporeal damage reaches the correct main HP");
        Near(exact.Sequence?.TemporaryHpLoss ?? double.PositiveInfinity, 10, "incorporeal damage reaches the correct temporary HP");
        var fallback = SpellBranchMath.Damage(parts.ToArray(), 100, 10, 0, true, true, false);
        if (fallback.Sequence?.Approximate != true) throw new Exception("incorporeal pool mean path was not exercised");
        Near(fallback.Mean ?? double.PositiveInfinity, 15, "mean recovery uses the same packet defense scaling");
        parts[1].WithDefense(reduced, ghostDamage: true);
        Near(SpellBranchMath.Damage(parts.ToArray(), 100, 10, 0, true, false, false).Mean ?? double.PositiveInfinity,
            21, "protected sequence cache differentiates the rider's damage reality");
        parts[1].WithDefense(reduced).WithDefense(reduced);
        Near(SpellBranchMath.Damage(parts.ToArray(), 100, 10, 0, true, false, false).Mean ?? double.PositiveInfinity,
            15, "replacing a defense does not apply the divisor twice");
        foreach (var exempt in new[] { DamageKind.Force, DamageKind.Direct, DamageKind.PositiveEnergy,
            DamageKind.NegativeEnergy, DamageKind.Divine, DamageKind.Holy, DamageKind.Unholy })
            Near(SupportedCombatRules.IncorporealSpellFactor(incorporeal, exempt, false), 1, "damage kind bypasses the divisor");
        Near(SupportedCombatRules.IncorporealSpellFactor(incorporeal, DamageKind.Magic, false), .5, "magic energy is reduced");
        Near(SupportedCombatRules.IncorporealDifficultyFactor(false, true, true), .5, "difficulty weakening does not apply to allies");
        reduced.IncorporealEnergyFactor = SupportedCombatRules.IncorporealDifficultyFactor(true, false, true);
        parts[0].WithDefense(reduced);
        parts[1].WithDefense(reduced);
        Near(SpellBranchMath.Damage(parts.ToArray(), 100, 10, 0, true, false, false).Mean ?? double.PositiveInfinity,
            22, "weaker enemy decline applies three quarters before protection");
        reduced.IncorporealEnergyFactor = SupportedCombatRules.IncorporealDifficultyFactor(true, true, false);
        parts[0].WithDefense(reduced);
        parts[1].WithDefense(reduced);
        Near(SpellBranchMath.Damage(parts.ToArray(), 100, 10, 0, true, false, false).Mean ?? double.PositiveInfinity,
            29, "easiest enemy adjustment removes the incorporeal decline");
    }

    static void GhostDefenseChangesDamageWithoutChangingConfirmation()
    {
        var defense = new DefenseProfile { GhostDamageDefense = true };
        var ordinary = new GhostDamagePacket(0, false, true);
        SpellRollPart Packet(DamageKind kind, GhostDamagePacket packet) => new SpellRollPart {
            Kind = kind, Bonus = 10, Sides = 1, Multiplier = 2, SharedRoll = (int)kind
        }.WithDefense(defense, ghostPacket: packet);
        var fire = Packet(DamageKind.Fire, ordinary);
        var force = Packet(DamageKind.Force, ordinary);
        var split = SpellSequenceMath.Compute(new[] { fire, force }, 1, 1, 1, 1, 100, 18, critical: .5);
        Near(split.ExpectedDamage, 20, "late defense affects fire but preserves the force critical");
        Near(split.TemporaryHpLoss, 16.5, "normal and critical mixed packets share temporary HP");
        Near(split.HpLoss, 3.5, "only the mixed critical reaches body HP");
        if (!fire.GhostCriticalSuppressed || force.GhostCriticalSuppressed)
            throw new Exception("late defense must preserve the critical event and remove only affected multipliers");
        var ghostWeapon = Packet(DamageKind.Fire, new GhostDamagePacket(3, false, true));
        Near(ghostWeapon.DamageFactor(false), 1, "the ghost bit bypasses the damage handler even alongside normal reality");
        Near(ghostWeapon.Multiplier, 2, "a ghost weapon's damage bundle keeps its critical multiplier");
        Near(Packet(DamageKind.Fire, new GhostDamagePacket(2, false, false)).DamageFactor(false), .5,
            "a ghost-tagged packet with no weapon does not bypass the damage handler");
        Near(Packet(DamageKind.Fire, new GhostDamagePacket(0, true, true)).DamageFactor(false), 0, "precision takes total decline");
        defense.SpellPhysicalEnhancementTotal = 0;
        Near(Packet(DamageKind.Physical, ordinary).DamageFactor(false), 0, "unenhanced physical damage takes total decline");
        defense.SpellPhysicalEnhancementTotal = 1;
        Near(Packet(DamageKind.Physical, ordinary).DamageFactor(false), .5, "enhanced physical damage takes half decline");
        defense.EnergyBypassSources[DamageKind.Fire] = "Ascendant Element";
        var ascendant = Packet(DamageKind.Fire, ordinary);
        Near(ascendant.DamageFactor(false), 1, "Ascendant Element resolves the generic late decline");
        Near(ascendant.Multiplier, 1, "an energy decline bypass cannot restore a removed critical multiplier");
    }

    static void WeakCriticalSpellDamageUsesTheSameRule()
    {
        var defense = new DefenseProfile { Complete = true, OrderedEnergySourcesKnown = true };
        SupportedCombatRules.AddEnergyResistance(defense, DamageKind.Fire, 1, 0, remainingPool: 1);
        SpellRollPart Packet() => new SpellRollPart { Kind = DamageKind.Fire, Dice = 1, Bonus = 4, Sides = 6, Multiplier = 2 }
            .WithDefense(defense);
        var normal = SpellSequenceMath.Compute(new[] { Packet() }, 1, 1, 1, 1, 100, 7, critical: 1);
        Near(normal.ExpectedDamage, 14, "normal critical spell damage is 2d6+8 before the shield");
        defense.CriticalDamageRule = CriticalDamageMode.Weak;
        var rule = Packet();
        var weak = SpellSequenceMath.Compute(new[] { rule }, 1, 1, 1, 1, 100, 7, critical: 1);
        Near(weak.ExpectedDamage, 10, "weak critical mode is applied and distinguishes cached protected distributions");
        Near(weak.HpLoss, 3 + 4.0 / 36, "the shield and temporary HP use the weak critical damage distribution");
        var fallback = MeanSpellShieldApproximation.Compute(new[] { rule }, 1, 1, 1, 1, 100, 7, critical: 1);
        Near(fallback.ExpectedDamage, 10, "the partial shield forecast also uses separate critical multipliers");
    }

    static void IncorporealPhysicalDamage()
    {
        void Check(bool enhanced, bool ghost, bool remove, bool reduce, double expected)
        {
            var defense = new DefenseProfile { IncorporealPhysicalFactor = SupportedCombatRules.IncorporealDifficultyFactor(
                true, remove, reduce, unenhancedPhysical: !enhanced) };
            SupportedCombatRules.AddReduction(defense, DamageKind.Physical, 4);
            var part = new SpellRollPart { Kind = DamageKind.Physical, Sides = 1, Bonus = 18 }.WithDefense(defense, ghost);
            var (sequence, mean) = SpellBranchMath.Damage(new[] { part }, 100, 6, 0, true, false, false);
            var metadata = new Dictionary<string, object> {
                { "directDamageNoAttackRoll", true },
                { "branchPreview", SpellBranchMath.Projection(sequence?.HpLoss, sequence?.TemporaryHpLoss, mean) }
            };
            var display = SpellDisplayEstimate.Read(metadata, null);
            HealthProjectionSelection.SpellDisplay(metadata, 100, 100, 6, display, false, out var hp, out var temporary);
            Near(display.Damage, expected, "physical spell defense changes displayed damage before DR");
            Near(hp ?? double.PositiveInfinity, Math.Max(0, expected - 6), "physical spell defense reaches body HP");
            Near(temporary ?? double.PositiveInfinity, Math.Min(expected, 6), "physical spell defense reaches temporary HP");
        }
        Check(enhanced: false, ghost: false, remove: false, reduce: false, expected: 0);
        Check(enhanced: true, ghost: false, remove: false, reduce: false, expected: 5);
        Check(enhanced: false, ghost: true, remove: false, reduce: false, expected: 14);
        Check(enhanced: false, ghost: false, remove: false, reduce: true, expected: 5);
        Check(enhanced: true, ghost: false, remove: false, reduce: true, expected: 9);
        Check(enhanced: false, ghost: false, remove: true, reduce: false, expected: 14);
        Check(enhanced: true, ghost: false, remove: true, reduce: false, expected: 14);

        var traits = new WeaponTraits { PrimaryKind = DamageKind.Physical, Reality = 0 };
        SupportedCombatRules.ApplyPhysicalDamageProperties(traits, false, 0, 0, reality: SupportedCombatRules.GhostDamageReality);
        var profile = new DefenseProfile { IncorporealPhysicalFactor = 0, SpellPhysicalReality = traits.Reality };
        var part = new SpellRollPart { Kind = DamageKind.Physical, Sides = 1, Bonus = 10 }.WithDefense(profile);
        var result = SpellBranchMath.Damage(new[] { part }, 100, 2, 0, true, false, false);
        Near(result.Mean ?? -1, 10, "newly applied Ghost bypasses physical immunity on a direct spell");
        Near(result.Sequence?.HpLoss ?? -1, 8, "spell outgoing reality survives on the HP path");
        SupportedCombatRules.ApplyPhysicalDamageProperties(traits, false, 0, 0, reality: 1);
        profile.SpellPhysicalReality = traits.Reality;
        Near(SpellBranchMath.Damage(new[] { part.WithDefense(profile, ghostDamage: true) }, 100, 2, 0, true, false, false).Mean ?? -1,
            0, "a later reality mask replaces the raw spell Ghost decision with the combined value");
    }

    public static void Run()
    {
        IncorporealPhysicalDamage();
        GhostDefenseChangesDamageWithoutChangingConfirmation();
        WeakCriticalSpellDamageUsesTheSameRule();
        IncorporealRiderAndProtection();
        RiderAbilityFamily();
        RiderDefenseAcrossPackets();
        // New riders are independent rolls and cannot recursively trigger themselves.
        var packets = new List<SpellRollPart> {
            new SpellRollPart { Kind = DamageKind.Fire, SharedRoll = 0, Bonus = 10, Sides = 1 },
            new SpellRollPart { Kind = DamageKind.Cold, SharedRoll = 1, Bonus = 2, Sides = 1 },
            new SpellRollPart { Kind = DamageKind.Fire, SharedRoll = 2, Bonus = 10, Sides = 1 }
        };
        var extra = new SpellRollPart { Kind = DamageKind.Fire, Dice = 1, Sides = 4, Multiplier = 2 };
        Near(SpellRollPart.InsertRiders(packets, DamageKind.Fire, extra), 2, "one trigger per matching event");
        Near(SpellRollPart.InsertRiders(packets, DamageKind.Fire, extra), 2, "ignore secondary trigger inputs");
        var allPackets = new List<SpellRollPart> {
            new SpellRollPart { Kind = DamageKind.Fire, SharedRoll = 1 },
            new SpellRollPart { Kind = DamageKind.Unholy, SharedRoll = 1 }
        };
        Near(SpellRollPart.InsertRiders(allPackets, null, extra), 2, "no energy filter matches each original event even when raw roll is shared");
        Near(SpellRollPart.InsertRiders(allPackets, null, extra), 2, "unfiltered riders cannot use other projected riders as original events");
        if (packets[3].Kind != DamageKind.Cold || packets[1].SharedRoll == packets[2].SharedRoll)
            throw new Exception("trigger order or independent group");
        Near(SpellSequenceMath.Compute(packets.ToArray(), 1, 1, 1, 1, 100, 0).ExpectedDamage, 32, "direct trigger total");
        Near(SpellSequenceMath.Compute(packets.ToArray(), 1, 1, 1, 1, 26, 0).KillChance, 1, "four independent rider minima");
        Near(SpellSequenceMath.Compute(packets.ToArray(), 1, 1, 1, 1, 38, 0).KillChance, 1.0 / 256, "independent rider maxima");
        Near(SpellSequenceMath.Compute(packets.ToArray(), 1, .5, 1, 1, 100, 0, critical: .25).ExpectedDamage, 17.25, "one hit gate with separate multipliers");
        var primary = new SpellRollPart { Kind = DamageKind.Fire, Dice = 1, Sides = 2, Reduction = 1 };
        var gated = new List<SpellRollPart> { primary };
        SpellRollPart.InsertRiders(gated, DamageKind.Fire, new SpellRollPart {
            Kind = DamageKind.Unholy, Sides = 1, Bonus = 2, RequiresPositivePrimary = true
        });
        var gatedResult = SpellSequenceMath.Compute(gated.ToArray(), 1, 1, 1, 1, 100, 2);
        Near(gatedResult.ExpectedDamage, 1.5, "a roll fully absorbed by resistance cannot trigger a positive-damage rider");
        Near(gatedResult.HpLoss, .5, "temporary HP cannot suppress a positive-damage trigger");
        Near(gatedResult.TemporaryHpLoss, 1, "temporary HP consumes only damage actually triggered");
        Near(SpellSequenceMath.Compute(gated.ToArray(), 1, 1, 1, .5, 100, 0).ExpectedDamage, .75,
            "a zero-damage save branch does not trigger a rider");
        var meanFallback = MeanSpellShieldApproximation.Compute(gated.ToArray(), 1, 1, 1, 1, 100, 0, allowFixed: true);
        Near(meanFallback.ExpectedDamage, .5, "mean fallback keeps original damage only");
        Near(meanFallback.OmittedConditionalRiders, 1, "mean fallback discloses the omitted gate");
        RiderDisplayFlow();
        WeaponDamageBeforeResistance();
        ProjectileDeliverySelectsActionBranch();
        ImpactAreaUsesOneAttackAndPerTargetEffects();
        ImpactAreaMembershipReachesDisplay();
        WeaponDamageInConditionalSpell();
        WeaponAndProjectileConsumeTheSameAttackRoll();
        SingleUseProjectileRerollReachesDamage();
        FailedSaveChangesOnlyFollowingDeliveredDamage();
        CriticalImmunitySkipsConfirmationAndPreservesRerolls();
        FormulaFallbackDisclosesUnknownDeliveryCount();
        FormulaFallbackKeepsKnownDamageAcrossUnresolvedBranches();
        ProjectileRerollSequenceSharesDefenseAndHp();
        ConditionalAttackRerollsUseParentArmor();
        AttackEffectSpendsOnlyOnKeptTwenty();
        LastingRollEffectsSurviveAttackConsumption();
        IndependentAttackSourcesSurviveAcrossProjectiles();
        SingleProjectileSharesAttackAndResistanceFact();
        MultipleSharedFactsReachResistanceWithTheirOwnMasks();
        SimultaneousLaunchesShareResistanceAfterAllAttacks();
        SimultaneousCriticalImpactsRequireOrderIndependentDamage();
        DelayedSharedProjectileChecksCanBeOrderIndependent();
        RankedRerollsSpendOneChargePerParticipatingRoll();
        ProjectileRerollsAndMirrorImagesSurviveResistance();
        SaveOnlyConsumptionAcrossVulnerabilityDeliveries();
        ResistanceConsumptionReachesSpellDisplay();
        primary.Dice = 0; primary.Sides = 1; primary.Bonus = 1; primary.Reduction = 0;
        primary.Protections = new[] { new SpellProtection { Order = 0, Remaining = 1, PerHit = 1 } };
        Near(SpellSequenceMath.Compute(gated.ToArray(), 2, 1, 1, 1, 100, 0).ExpectedDamage, 3,
            "only the second packet triggers once the first depletes the protection pool");
        gated[1].RequiresPositivePrimary = false;
        Near(SpellSequenceMath.Compute(gated.ToArray(), 2, 1, 1, 1, 100, 0).ExpectedDamage, 5,
            "cached distributions keep conditional and unconditional riders separate");
        primary.Dice = 1; primary.Sides = 4; primary.Bonus = 0; primary.Reduction = 1; primary.Protections = null;
        gated[1].PrimaryComparison = PrimaryDamageComparison.GreaterOrEqual;
        gated[1].PrimaryThreshold = 2;
        Near(SpellSequenceMath.Compute(gated.ToArray(), 1, 1, 1, 1, 100, 0).ExpectedDamage, 2.5,
            "inclusive threshold applies to two of four post-resistance outcomes");
        gated[1].PrimaryComparison = PrimaryDamageComparison.Greater;
        Near(SpellSequenceMath.Compute(gated.ToArray(), 1, 1, 1, 1, 100, 0).ExpectedDamage, 2,
            "strict threshold excludes equality and uses a distinct cache entry");
        gated[1].PrimaryComparison = PrimaryDamageComparison.Equal;
        gated[1].PrimaryThreshold = 0;
        Near(SpellSequenceMath.Compute(gated.ToArray(), 1, 1, 1, 1, 100, 0).ExpectedDamage, 2,
            "equality at zero can trigger after full resistance");
        gated[1].RequiresPositivePrimary = true;
        Near(SpellSequenceMath.Compute(gated.ToArray(), 1, 1, 1, 1, 100, 0).ExpectedDamage, 1.5,
            "positive condition and comparison must both pass");
        gated[1].RequiresPositivePrimary = false;
        gated[1].PrimaryThreshold = 16777216;
        if (!gated[1].AcceptsPrimaryDamage(16777217))
            throw new Exception("game comparison uses single precision");
        // Both halves round down independently after the same per-die bonus.
        var split = new[] {
            new SpellRollPart { Dice = 15, Sides = 6, Bonus = 15, Half = true, SharedRoll = 0 },
            new SpellRollPart { Dice = 15, Sides = 6, Bonus = 15, Half = true, SharedRoll = 0 }
        };
        Near(SpellSequenceMath.Compute(split, 1, 1, 1, 1, 500, 0).HpLoss, 67, "modified split ray");
        Near(SpellSequenceMath.Compute(split, 1, 1, 1, 1, 1, 67).HpLoss, .5, "split ray shares roll across HP threshold");
        var rays = new[] { split[0], split[1], new SpellRollPart { Dice = 2, Sides = 6, SharedRoll = -2, Multiplier = 2 } };
        split[0].Multiplier = split[1].Multiplier = 3;
        Near(SpellSequenceMath.Compute(rays, 1, 1, 1, 1, 390, 0).ExpectedDamage, 74, "normal ray plus rider");
        Near(SpellSequenceMath.Compute(rays, 1, 1, 1, 1, 390, 0, critical: 1).ExpectedDamage, 216, "independent rider multiplier");
        rays[2].Multiplier = AttackEffectRules.SpellDamageCriticalMultiplier(true, false, 2, 3);
        Near(SpellSequenceMath.Compute(rays, 1, 1, 1, 1, 390, 0, critical: 1).ExpectedDamage, 223,
            "a rider using the ray's ability context shares the current multiplier");
        rays[2].Multiplier = AttackEffectRules.SpellDamageCriticalMultiplier(false, false, 2, 3);
        Near(SpellSequenceMath.Compute(rays, 3, .8, .7, 1, 390, 0, critical: .1).ExpectedDamage,
            3 * .8 * .7 * (74 * .9 + 216 * .1), "three rays with one hit and SR gate per delivery");
        split[0].Bonus = split[1].Bonus = 48;
        split[0].Protections = new[] { new SpellProtection { Order = 6, Remaining = -1, PerHit = 10 },
            new SpellProtection { Order = 7, Remaining = -1, PerHit = 15 } };
        var resisted = SpellSequenceMath.Compute(rays, 3, .8, 1, 1, 367, 0, critical: .15);
        split[0].Protections = null;
        var bypassed = SpellSequenceMath.Compute(rays, 3, .8, 1, 1, 367, 0, critical: .15);
        Near(bypassed.ExpectedDamage, 3 * .8 * (.85 * 107 + .15 * 315), "bolstered split ray with ascendant fire");
        Near(bypassed.ExpectedDamage - resisted.ExpectedDamage, 3 * .8 * 15, "strongest unlimited resistance without pool explosion");
        split[0].FirstOnly = split[1].FirstOnly = 3;
        var ember = SpellSequenceMath.Compute(rays, 3, .8, 1, 1, 367, 0, critical: .15);
        Near(ember.ExpectedDamage, .8 * (.85 * (107 + 104 * 2) + .15 * (315 + 306 * 2)), "first ray only stat and distance");
        var fixedRay = new SpellRollPart { Bonus = 10, Sides = 1, Multiplier = 2 };
        var pair = SpellSequenceMath.Compute(new[] { fixedRay }, 2, 1, 1, 1, 25, 10, critical: .5);
        Near(pair.KillChance, .25, "both rays must independently confirm");
        Near(pair.HpLoss, 18.75, "cap after mixed critical outcomes");
        fixedRay.Protections = new[] { new SpellProtection { Order = 0, Remaining = 10, PerHit = 10 } };
        Near(SpellSequenceMath.Compute(new[] { fixedRay }, 2, 1, 1, 1, 100, 0, critical: .5).HpLoss, 20, "critical with shared shield");
        Near(SpellSequenceMath.Compute(new[] { fixedRay }, 2, 1, 1, 1, 100, 0).HpLoss, 10, "shield cache separates immunity");
        fixedRay.Kind = DamageKind.Fire;
        Near(MeanSpellShieldApproximation.Compute(new[] { fixedRay }, 2, 1, 1, 1, 100, 0, critical: .5).HpLoss,
            20, "shield approximation retains critical weighting");
        // Exhaustively enumerate two independent d4 components, HP and temp HP.
        for (int hp = 1; hp <= 10; hp++) for (int temp = 0; temp <= 4; temp++)
        {
            double expected = 0, kills = 0, shared = 0, expectedTemporary = 0;
            for (int a = 1; a <= 4; a++) for (int b = 1; b <= 4; b++)
            { expectedTemporary += Math.Min(temp, a + b) / 16.0; expected += Math.Min(hp, Math.Max(0, a + b - temp)) / 16.0; if (a + b >= hp + temp) kills += 1 / 16.0; }
            for (int a = 1; a <= 4; a++) shared += Math.Min(hp, Math.Max(0, a * 2 - temp)) / 4.0;
            var parts = new[] { new SpellRollPart { Dice = 1, Sides = 4, SharedRoll = 0 },
                new SpellRollPart { Dice = 1, Sides = 4, SharedRoll = 1 } };
            var result = SpellSequenceMath.Compute(parts, 1, 1, 1, 1, hp, temp);
            Near(result.TemporaryHpLoss, expectedTemporary, "joint temp consumption matches enumerated rolls");
            Near(result.HpLoss, expected, "independent components use one temp HP pool");
            Near(result.KillChance, kills, "damage kill probability enumerated");
            parts[1].SharedRoll = 0;
            Near(SpellSequenceMath.Compute(parts, 1, 1, 1, 1, hp, temp).HpLoss, shared, "shared roll correlation retained");
        }
        // DR is applied per landed hit before one shared temporary-HP budget.
        for (int reduction = 0; reduction <= 5; reduction++)
        for (int temp = 0; temp <= 8; temp++)
        foreach (double chance in new[] { 0.0, .25, 1.0 })
        {
            double body = 0, temporary = 0;
            for (int a = 0; a <= 4; a++) for (int b = 0; b <= 4; b++)
            {
                double pa = a == 0 ? 1 - chance : chance / 4;
                double pb = b == 0 ? 1 - chance : chance / 4;
                int damage = Math.Max(0, a - reduction) + Math.Max(0, b - reduction);
                body += pa * pb * Math.Min(6, Math.Max(0, damage - temp));
                temporary += pa * pb * Math.Min(temp, damage);
            }
            var result = SpellSequenceMath.Compute(new[] { new SpellRollPart { Dice = 1, Sides = 4, Reduction = reduction } },
                2, chance, 1, 1, 6, temp);
            Near(result.HpLoss, body, "target DR precedes temp absorption on every hit");
            Near(result.TemporaryHpLoss, temporary, "misses never spend temp HP; shared across hits");
        }
        var fixedHit = new[] { new SpellRollPart { Dice = 0, Sides = 1, Bonus = 10, PassedFactor = .5 } };
        Near(SpellSequenceMath.Compute(fixedHit, 1, .8, .5, .25, 100, 0).HpLoss, 2.5,
            "hit SR and failed/passed save weighted once for a whole damage application");
        // One image, two certain attacks: first hits image 1/2; second then hits
        // body 1, otherwise body 1/2. Expected real hits = .5 + .75.
        Near(SpellSequenceMath.Compute(fixedHit, 2, 1, 1, 1, 100, 0, 1).HpLoss, 12.5,
            "mirror depletion correlated across deliveries");
        Near(SpellSequenceMath.Compute(fixedHit, 2, 1, 1, 1, 10, 0, 1).HpLoss, 10,
            "two attacks guarantee at least one body hit after one image");
        Near(SpellSequenceMath.Compute(fixedHit, 2, 0, 1, 1, 100, 0).HpLoss, 0, "all misses zero HP loss");
        Near(SpellSequenceMath.Compute(fixedHit, 1, 1, 0, 1, 100, 0).HpLoss, 0, "immune/blocked spell zero HP loss");
        var highHp = SpellSequenceMath.Compute(fixedHit, 1, 1, 1, 1, 100000, 0);
        Near(highHp.HpLoss, 10, "large target HP uses the reachable damage range, not a huge HP array");
        Near(highHp.KillChance, 0, "damage range saturation is not a kill on a high HP target");
        foreach (int sides in new[] { 6, 8, 10, 12 })
        {
            double damage = SpellDamageMath.MeanHitPoints(16, sides, 0, false, false, false).Value;
            var branches = new[] {
                new BranchContribution { Weight = 1, Value = damage, UnknownChoices = new Dictionary<string, bool> { { "status-save", false } } },
                new BranchContribution { Weight = 1, Value = damage, UnknownChoices = new Dictionary<string, bool> { { "status-save", true } } }
            };
            Near(SpellBranchMath.IndependentExpectation(branches).Value, 16 * (sides + 1) / 2.0,
                "unconditional CL-scaled damage survives an unknown downstream status save");
            branches[1].Value /= 2;
            count++; if (SpellBranchMath.IndependentExpectation(branches).HasValue)
                throw new Exception("unknown damage-halving save must not invent an expectation");
            branches[1].Value = null;
            count++; if (SpellBranchMath.IndependentExpectation(branches).HasValue)
                throw new Exception("unknown reachable damage cannot certify HP loss");
        }
        Console.WriteLine("PASS: " + count + " joint spell damage distribution assertions");
    }
}
