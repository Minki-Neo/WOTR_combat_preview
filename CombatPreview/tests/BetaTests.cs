using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.IO;
using CombatPreview;

static class BetaTests
{
    static int assertions;
    static void Check(bool yes, string reason) { assertions++; if (!yes) throw new Exception(reason); }
    static void Near(double actual, double expected, string reason)
    { Check(!double.IsNaN(actual) && Math.Abs(actual - expected) < 1e-9, reason); }
    static BetaInput Input(string signature = "state-a", bool full = true, bool damage = true, string weapon = "sword", string turn = "turn", bool defense = false)
    { return new BetaInput("actor", "target", weapon, turn, signature, 16, 22, 28, 1, 8, 15, 19, 2, full, damage, defense); }
    static BetaComparison Finish(BetaTracker tracker, string id = "attack", long now = 10, bool rolled = true,
        int ab = 22, int ac = 28, int? rolls = 1, int? sides = 8, int? bonus = 15, int count = 1)
    { return tracker.Finish(id, "actor", "target", "sword", rolled, ab, ac, rolls, sides, bonus, now, count); }
    static void VerifyWeaponCriticalRiders()
    {
        var defense = new DefenseProfile { Complete = true };
        defense.Reduction[DamageKind.Fire] = 4;
        var input = new BetaInput("actor", "target", "weapon", "turn", "critical riders",
            6, 0, 11, 0, 1, 10, 11, 3, true, true, false, attackPenalties: new[] { 0 },
            defense: defense).WithConcealment(0, "visible").WithAutomaticConfirmation(true, 0).WithFortification(50);
        var riders = new List<DamageComponentSnapshot> {
            new DamageComponentSnapshot(new DamageTerm(1, 10, 0, false) { Kind = DamageKind.Fire }, false, null, null, null,
                WeaponDamageBranch.CriticalHit),
            new DamageComponentSnapshot(new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Cold }, false, null, null, null,
                WeaponDamageBranch.NormalHit)
        };
        input = input.WithPreparedDamage(riders);
        var snapshot = BetaModel.Build(input, "critical riders");
        var row = snapshot.Rows[0];
        Near(row.Hit, .5, "critical riders do not change hit odds");
        Near(row.Crit, .25, "fortification moves confirmed criticals to the normal branch");
        Near(row.AfterDefense.Normal.Mean, 13.5, "normal rider has no critical-only fire");
        Near(row.AfterDefense.Critical.Mean, 32.1, "fire resistance applies to unmultiplied critical-only dice");
        Near(row.AfterDefense.Expected, (.25 * 13.5 + .25 * 32.1), "weighted critical and normal damage");
        var exact = BetaModel.ExactHealthLoss(new[] { snapshot }, 100, 12, out _);
        double expectedMain = 0, expectedTemporary = 0;
        foreach (int fire in Enumerable.Range(1, 10))
        {
            int damage = 30 + Math.Max(0, fire - 4);
            expectedMain += .025 * Math.Max(0, damage - 12);
            expectedTemporary += .025 * Math.Min(12, damage);
        }
        foreach (int cold in Enumerable.Range(1, 6))
        {
            int damage = 10 + cold;
            expectedMain += .25 / 6 * Math.Max(0, damage - 12);
            expectedTemporary += .25 / 6 * Math.Min(12, damage);
        }
        Near(exact.Value.Main, expectedMain, "branch-specific dice reach exact main HP");
        Near(exact.Value.Temporary, expectedTemporary, "branch-specific dice consume the same temporary HP reservoir");
        var volleySnapshot = BetaModel.Build(input.WithManyshot(), "critical volley");
        var volley = volleySnapshot.Rows[0];
        Near(volley.AfterDefense.Normal.Mean, 27, "manyshot second arrow shares the normal-hit condition");
        Near(volley.AfterDefense.Critical.Mean, 44.2, "manyshot second arrow shares the critical condition without multiplying its flat base");
        var scenario = BetaModel.ScenarioDamage(volleySnapshot.Input, volley, defense);
        Near(scenario.Expected, volley.AfterDefense.Expected, "manual scenario uses both arrows and their critical conditions");
        var lines = new List<string>();
        var recorder = new DiagnosticRecorder(lines.Add, () => 10) { Enabled = true };
        Check(recorder.RecordBetaPreview(volleySnapshot, defense), "scenario diagnostic recorded");
        using (var document = JsonDocument.Parse(lines.Single()))
        {
            var recorded = document.RootElement.GetProperty("rows")[0].GetProperty("expectedManualScenario").GetDouble();
            Near(recorded, scenario.Expected, "logged manual scenario matches the rendered both-arrow calculation");
        }
        var absorbed = BetaModel.Build(input.WithFortification(100), "fortified").Rows[0];
        Near(absorbed.Crit, 0, "critical chance suppressed by fortification");
        Near(absorbed.AfterDefense.Expected, .5 * 13.5, "blocked crit cannot trigger the fire rider");
        Check(PanelPresentation.DiceLines(input).Contains("치명타 시"), "conditional dice are labeled in the weapon formula");
    }

    static void VerifyOpeningAttackRider()
    {
        var defense = new DefenseProfile { Complete = true };
        var rider = new DamageComponentSnapshot(new DamageTerm(1, 4, 0, false) { Kind = DamageKind.Divine },
            false, null, null, null, openingAttackOnly: true);
        BetaInput Weapon(string weapon) => new BetaInput("actor", "target", weapon, "turn", "opening " + weapon, 6,
            0, 11, 0, 1, 10, 20, 1, true, true, false, defense: defense)
            .WithConcealment(0, "visible").WithPreparedDamage(new List<DamageComponentSnapshot> { rider });
        var main = BetaModel.Build(Weapon("main").WithPlannedAttacks(new[] { 0, 0 }, new[] { 0, 2 }, groupCount: 2), "main");
        var offhand = BetaModel.Build(Weapon("offhand").WithPlannedAttacks(new[] { 0 }, new[] { 1 }, groupCount: 2), "offhand");
        Near(main.Rows[0].AfterDefense.Normal.Mean, 12.5, "the globally first strike receives the d4");
        Near(main.Rows[1].AfterDefense.Normal.Mean, 10, "first-attack rider never moves to a later strike after a miss");
        Near(offhand.Rows[0].AfterDefense.Normal.Mean, 10, "first displayed offhand row is the second strike");
        Check(PanelPresentation.DiceLines(main.Input).Contains("첫 공격 시") &&
            !PanelPresentation.DiceLines(offhand.Input).Contains("첫 공격 시"), "formula shows an opening rider only on the opening weapon");
        double mainOracle = 0, temporaryOracle = 0;
        foreach (int first in new[] { 0, 1 }) foreach (int second in new[] { 0, 1 }) foreach (int third in new[] { 0, 1 })
        for (int die = 1; die <= 4; die++)
        {
            var damage = 10 * (first + second + third) + first * die;
            mainOracle += Math.Max(0, damage - 12) / 32.0;
            temporaryOracle += Math.Min(damage, 12) / 32.0;
        }
        var loss = BetaModel.ExactHealthLoss(new[] { offhand, main }, 100, 12, out _);
        Near(loss.Value.Main, mainOracle, "first-attack rider reaches the interleaved exact main-HP distribution");
        Near(loss.Value.Temporary, temporaryOracle, "later hits share the same remaining temporary HP");
        Near(BetaModel.ScenarioDamage(main.Input, main.Rows[1], defense).Normal.Mean, 10,
            "manual defense uses the same later-row gates");
        var unknown = BetaModel.Build(Weapon("unknown").WithPlannedAttacks(new[] { 0 }, new[] { 0 }, openingKnown: false), "unknown");
        Near(unknown.Rows[0].AfterDefense.Normal.Mean, 10, "a local zero is insufficient when the opening attack is unknown");
        var volley = BetaModel.Build(main.Input.WithManyshot(), "opening volley");
        Near(volley.Rows[0].AfterDefense.Normal.Mean, 25, "both arrows share the first attack rule");
        Near(volley.Rows[1].AfterDefense.Normal.Mean, 10, "subsequent volley row receives no opening rider");

        var ward = new DefenseProfile { Complete = true, HasConsumablePool = true, OrderedPhysicalSourcesKnown = true };
        ward.EnergySequenceSources[DamageKind.Fire] = new List<(int, int, int)> { (0, 2, 2) };
        ward.EnergyPools[DamageKind.Fire] = (2, 2);
        ward.Reduction[DamageKind.Fire] = 2;
        SupportedCombatRules.SetEnergyPoolOrder(ward, true, new HashSet<DamageKind>());
        var wardInput = new BetaInput("actor", "target", "weapon", "turn", "opening ward",
            6, 0, 11, 0, 1, 10, 20, 1, true, true, false, defense: ward)
            .WithConcealment(0, "visible")
            .WithPlannedAttacks(new[] { 0, 0 }, new[] { 0, 1 }, groupCount: 1)
            .WithPreparedDamage(new List<DamageComponentSnapshot> {
                new DamageComponentSnapshot(new DamageTerm(1, 4, 0, false) { Kind = DamageKind.Fire }, false, null, null, null,
                    openingAttackOnly: true)
            });
        var wardSnapshot = BetaModel.Build(wardInput, "opening ward");
        Near(wardSnapshot.Rows[0].AfterDefense.Normal.Mean, 10.75, "only the opening hit rolls fire against ordered protection");
        Near(wardSnapshot.Rows[1].AfterDefense.Normal.Mean, 10, "later attack does not reuse the opening damage distribution");
        var wardLoss = BetaModel.ExactHealthLoss(new[] { wardSnapshot }, 100, 0, out _);
        Near(wardLoss.Value.Main, 10.375, "ordered protection and the first-attack rider reach the exact HP sequence");
    }

    static void VerifyRepeatedHitCycle()
    {
        var defense = new DefenseProfile { Complete = true };
        var input = new BetaInput("actor", "target", "bow", "turn", "hit cycle", 6, 0, 11, 0, 1, 10, 20, 1,
            true, true, false, defense: defense)
            .WithConcealment(0, "visible")
            .WithPlannedAttacks(new[] {0, 0, 0, 0}, new[] {0, 1, 2, 3}, groupCount: 1)
            .WithPreparedDamage(new List<DamageComponentSnapshot> {
                new DamageComponentSnapshot(new DamageTerm(0, 1, 4, false) { Kind = DamageKind.Divine }, false, null,
                    null, null, firstHitKey: "rank-mark").WithHitCycle(2, 0)
            });
        var snapshot = BetaModel.Build(input, "rank-mark");
        Near(snapshot.Rows[0].AfterDefense.Normal.Mean, 10, "first hit raises mark rank");
        Near(snapshot.Rows[1].AfterDefense.Normal.Mean, 10, "second hit reaches threshold only after damage");
        Near(snapshot.Rows[2].AfterDefense.Normal.Mean, 11, "third attack's rider depends on two previous hits");
        Near(snapshot.Rows[3].AfterDefense.Normal.Mean, 11.5, "misses retain mark count and successful threshold hits consume it");
        var health = BetaModel.ExactHealthLoss(new[] {snapshot}, 100, 0, out var reason);
        Check(health.HasValue, "rank cycle can be included in the exact HP distribution: " + reason);
        Near(health.Value.Main, 21.25, "four fair attacks add the mark on three or four total hits");
        var manyshot = BetaModel.Build(input.WithManyshot(), "rank-mark-manyshot");
        Check(manyshot.Rows.All(row => row.AfterDefense.Approximate), "unresolved projectile timing remains partial");
    }

    static void VerifyFirstHitRider()
    {
        var defense = new DefenseProfile { Complete = true };
        BetaInput InputFor(string weapon, bool spent, int[] positions, int groups = 1, string source = "shared-buff") =>
            new BetaInput("actor", "target", weapon, "turn", "first hit " + weapon,
                6, 0, 11, 0, 1, 10, 20, 1, true, true, false, defense: defense)
                .WithConcealment(0, "visible")
                .WithPlannedAttacks(Enumerable.Repeat(0, positions.Length).ToArray(), positions, groupCount: groups)
                .WithPreparedDamage(new List<DamageComponentSnapshot> {
                    new DamageComponentSnapshot(new DamageTerm(1, 4, 0, false) { Kind = DamageKind.Divine }, false, null,
                        null, null, firstHitKey: source, firstHitSpent: spent)
                });
        var fresh = BetaModel.Build(InputFor("main", false, new[] {0, 1}), "fresh");
        Near(fresh.Rows[0].AfterDefense.Normal.Mean, 12.5, "opening hit always gets the rider");
        Near(fresh.Rows[1].AfterDefense.Normal.Mean, 11.25, "next attack gets rider only when opening attack missed");
        var spent = BetaModel.Build(InputFor("main", true, new[] {0, 1}), "spent");
        Near(spent.Rows[0].AfterDefense.Normal.Mean, 12.5, "opening hit bypasses prior HadHit");
        Near(spent.Rows[1].AfterDefense.Normal.Mean, 10, "missed opening attack never reset prior HadHit");
        var volley = BetaModel.Build(InputFor("main", true, new[] {0, 1}).WithManyshot(), "volley");
        Near(volley.Rows[0].AfterDefense.Normal.Mean, 25, "both opening packets share first attack and each applies the rider");
        Near(volley.Rows[1].AfterDefense.Normal.Mean, 10, "later hit cannot reuse the spent opening rider");

        var off = BetaModel.Build(InputFor("offhand", false, new[] {1}, 2), "offhand");
        var main = BetaModel.Build(InputFor("main", false, new[] {0, 2}, 2), "main");
        var combined = BetaModel.BuildSequence(new[] {main, off});
        Near(combined[1].Rows[0].AfterDefense.Normal.Mean, 11.25, "same buff crossed the hand boundary");
        Near(combined[0].Rows[1].AfterDefense.Normal.Mean, 10.625, "third attack inherits the result of both preceding hits");
        var loss = BetaModel.ExactHealthLoss(combined, 100, 11, out _);
        double expectedMain = 0, expectedTemporary = 0;
        foreach (int a in new[] {0, 1}) foreach (int b in new[] {0, 1}) foreach (int c in new[] {0, 1})
        for (int die = 1; die <= 4; die++)
        {
            int hits = a + b + c;
            int damage = hits == 0 ? 0 : 10 * hits + die;
            expectedMain += Math.Max(0, damage - 11) / 32.0;
            expectedTemporary += Math.Min(11, damage) / 32.0;
        }
        Near(loss.Value.Main, expectedMain, "first-hit state is shared with the exact HP distribution");
        Near(loss.Value.Temporary, expectedTemporary, "temporary HP uses every joint first-hit outcome");
        Check(BetaModel.ExactHealthLoss(new[] {off}, 100, 0, out _) == null,
            "an offhand group by itself cannot certify the prior first-hit state");
        var independentOffhand = BetaModel.Build(InputFor("offhand", false, new[] {1}, 2, "offhand-enchantment"), "independent offhand");
        var separate = BetaModel.BuildSequence(new[] { main, independentOffhand });
        Near(separate[1].Rows[0].AfterDefense.Normal.Mean, 12.5,
            "main-hand hits do not spend a separate offhand enchantment");
        Near(separate[0].Rows[1].AfterDefense.Normal.Mean, 11.25,
            "offhand-only hits do not spend the main-hand source");
    }

    static void VerifyWeaponEnergyRecipes()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Fixtures", "WeaponEnergyDice.tsv");
        foreach (var line in File.ReadLines(file).Skip(1))
        {
            var fields = line.Split((char)9);
            var energy = WeaponEffectMath.EnergyDice(fields[1], int.Parse(fields[2]), int.Parse(fields[3]));
            Check(energy.Kind != DamageKind.Unknown && energy.Kind.ToString() == fields[1], fields[0]);
            var physical = new DamageTerm(0, 1, 10, true) { Kind = DamageKind.Physical };
            foreach (int resist in new[] { 0, 3, energy.Rolls * energy.Sides })
            foreach (bool immune in new[] { false, true })
            {
                double Enumerate(int left, int sum)
                {
                    if (left == 0) return immune ? 0 : Math.Max(0, sum - resist);
                    return Enumerable.Range(1, energy.Sides).Average(face => Enumerate(left - 1, sum + face));
                }
                var defense = new DefenseProfile { Complete = true };
                defense.Reduction[energy.Kind] = resist;
                if (immune) defense.Immunities.Add(energy.Kind);
                var result = MitigationMath.Calculate(new[] { physical, energy }, 3, .5, .1, defense);
                double extra = Enumerate(energy.Rolls, 0);
                Near(result.Normal.Mean, 10 + extra, fields[0]);
                Near(result.Critical.Mean, 30 + extra, fields[0]);
                Near(result.Expected, .4 * (10 + extra) + .1 * (30 + extra), fields[0]);
            }
        }
    }
    public static void Run()
    {
        VerifyWeaponEnergyRecipes();
        VerifyWeaponCriticalRiders();
        VerifyOpeningAttackRider();
        VerifyFirstHitRider();
        VerifyRepeatedHitCycle();
        var mixedDefense = new DefenseProfile { Complete = true };
        mixedDefense.Reduction[DamageKind.Fire] = 1;
        var mixed = new BetaInput("a", "t", "w", "turn", "mixed", 1, 0, 11, 1, 2, 0, 20, 1,
            false, true, true, new[] {
                new DamageComponentSnapshot(new DamageTerm(1, 2, 0, true) { Kind = DamageKind.Physical }, false, null),
                new DamageComponentSnapshot(new DamageTerm(1, 2, 0, false) { Kind = DamageKind.Fire }, false, null)
            }, defense: mixedDefense);
        var mixedLoss = BetaModel.ExactHealthLoss(new[] { BetaModel.Build(mixed, "mixed") }, 10, 2, out _);
        // Half the attacks hit. Conditional damage is 1, 2, 2, 3 with equal weights.
        Near(mixedLoss.Value.Main, .125, "mixed types after separate mitigation spill into main HP");
        Near(mixedLoss.Value.Temporary, .875, "physical and fire share one hit and one temporary HP pool");
        // Two independent d2 holy components on the same hit. With 3 temporary HP,
        // only 2+2 spills through. At 50% to hit, E[HP loss] = 1/8.
        var holyPair = new BetaInput("a", "t", "w", "turn", "holy", 1, 0, 11, 1, 2, 0, 20, 1,
            false, true, true, Enumerable.Repeat(new DamageComponentSnapshot(
                new DamageTerm(1, 2, 0, false) { Kind = DamageKind.Holy }, false, null), 2),
            defense: new DefenseProfile { Complete = true });
        var holyLoss = BetaModel.ExactHealthLoss(new[] { BetaModel.Build(holyPair, "holy") }, 10, 3, out _);
        Near(holyLoss.Value.Main, .125, "two holy components spill through temporary HP together");
        Near(holyLoss.Value.Temporary, 1.375, "same-kind damage consumes one temporary HP pool");
        var baseline = Input();
        var withRiders = baseline.WithPreparedDamage(new List<DamageComponentSnapshot> {
            new DamageComponentSnapshot(new DamageTerm(2, 6, 0, false) { Kind = DamageKind.Force }, false, null),
            new DamageComponentSnapshot(new DamageTerm(6, 6, 0, false) { Kind = DamageKind.Holy }, false, null)
        });
        var baseHit = BetaModel.Build(baseline, "base").Rows[0];
        var boostedHit = BetaModel.Build(withRiders, "riders").Rows[0];
        Near(boostedHit.Normal.Value.Mean - baseHit.Normal.Value.Mean, 28, "conditional force and holy dice on hit");
        Near(boostedHit.Critical.Value.Mean - baseHit.Critical.Value.Mean, 28, "riders do not inherit weapon critical multiplier");
        Check(baseline.Components.Count == 1 && baseline.Signature != withRiders.Signature, "prepared terms have their own snapshot identity");
        var riderTracker = new BetaTracker();
        riderTracker.Shown(BetaModel.Build(withRiders, "shown"), 0);
        riderTracker.Begin("attack", withRiders, 0, true, 1);
        var matched = Finish(riderTracker);
        Check(matched.ComparedFields.Contains("DamageComponents") && !matched.Differences.Contains("DamageComponents"),
            "attack roll compares only weapon-stat components before riders are prepared");
        var beforeCast = BetaModel.Build(Input(), "pre-cast");
        var castAttack = BetaModel.Build(Input().WithPreAttackModifiers(2, 3), "cast-attack");
        Near(castAttack.Rows[0].Hit, .85, "pre-attack bonus changes the actual hit calculation");
        Near(castAttack.Rows[0].Normal.Value.Mean, beforeCast.Rows[0].Normal.Value.Mean + 3,
            "pre-attack damage feeds the primary weapon packet");
        Near(castAttack.Rows[0].Critical.Value.Mean, beforeCast.Rows[0].Critical.Value.Mean + 3 * castAttack.Input.Multiplier,
            "pre-attack damage is also carried by the critical packet");
        var focused = BetaModel.Build(Input().WithConfirmation(4), "confirmed");
        Near(focused.Rows[0].Hit, .75, "confirmation bonus preserves attack probability");
        Near(focused.Rows[0].Crit, .1 * .95, "19-20 threat and confirmation succeeds on 2-20");
        var defendedCrit = BetaModel.Build(Input().WithConfirmation(4).WithConfirmationArmor(4), "confirmation-armor");
        Near(defendedCrit.Rows[0].Hit, .75, "confirmation armor does not change initial hit probability");
        Near(defendedCrit.Rows[0].Crit, .1 * .75, "confirmation armor is added only to the confirmation target");
        Near(ProjectedStatMath.Project(0, new[] { new ProjectedModifier { Descriptor = 1, Value = 3 } },
            new[] { new ProjectedModifier { Descriptor = 1, Value = 4 }, new ProjectedModifier { Descriptor = 2, Value = 2, Stacks = true } }),
            3, "typed confirmation armor contributes only the net increase over the existing modifier");
        var mastery = Input().WithConfirmation(null).WithConfirmationArmor(100).WithAutomaticConfirmation(true, 1);
        var masteryRoll = BetaModel.Build(mastery, "mastery").Rows[0];
        Near(masteryRoll.Hit, .75, "automatic confirmation does not auto-hit");
        Near(masteryRoll.Crit, .10, "automatic confirmation bypasses only the confirmation roll and its AC");
        Check(masteryRoll.RollProbabilityAvailable && mastery.Multiplier == Input().Multiplier + 1,
            "automatic confirmation needs no numeric confirmation bonus and mastery multiplies on a critical");
        var fortified = BetaModel.Build(mastery.WithFortification(25), "fortified").Rows[0];
        Near(fortified.Hit, .75, "fortification converts critical hits to normal hits without changing hit rate");
        Near(fortified.Crit, .075, "fortification may negate an automatically confirmed critical");
        Near(fortified.ExpectedRaw.Value,
            .675 * fortified.Normal.Value.Mean + .075 * fortified.Critical.Value.Mean,
            "fortification transfers negated critical probability to normal damage");
        Near(BetaModel.Build(mastery.WithFortification(100), "all-fortified").Rows[0].Crit, 0,
            "100 percent fortification negates every critical");
        Check(WeaponEffectMath.FortificationPass(-10) == 1 && WeaponEffectMath.FortificationPass(150) == 0,
            "fortification bounds match the percentile roll");
        var explicitHit = Input().WithConcealment(.5, "explicit-hit", 3).WithFortification(100);
        var forcedCritical = BetaModel.Build(explicitHit.WithActionAttackFlags(true, true, true), "force-crit").Rows[0];
        Near(forcedCritical.Hit, 1, "explicit automatic hit skips concealment and mirror images");
        Near(forcedCritical.Crit, 1, "explicit automatic hit with both crit flags skips fortification");
        Near(forcedCritical.MirrorImageConsumed, 0, "explicit automatic hit does not consume images");
        var forcedNormal = BetaModel.Build(explicitHit.WithActionAttackFlags(true, true, false), "force-normal").Rows[0];
        Near(forcedNormal.Crit, 0, "explicit automatic hit cannot generate a confirmation roll");
        var threat = BetaModel.Build(Input().WithFortification(25).WithActionAttackFlags(false, true, true), "force-threat").Rows[0];
        Near(threat.Hit, .75, "automatic threat still requires an initial hit");
        Near(threat.Crit, .75 * .75, "ordinary hits with automatic threat still test fortification");
        Check(WeaponEffectMath.ConfirmationHits(1, 25, 4, 30) &&
            !WeaponEffectMath.ConfirmationHits(1, 25, 3, 30) &&
            !WeaponEffectMath.ConfirmationHits(20, 5, 0, 30), "confirmation compares the total on both natural extremes");
        Check(WeaponEffectMath.Confirmation(2, 0, true) == 0 && WeaponEffectMath.Confirmation(2, 1, true) == 3
            && WeaponEffectMath.Confirmation(2, -3, false) == -1, "positive gate uses context contribution before adding basis");
        Check(!BetaModel.Build(Input().WithConfirmation(null), "unknown").Rows[0].RollProbabilityAvailable, "unresolved confirmation is explicit");
        var bowDefense = new DefenseProfile { Complete = true };
        bowDefense.Reduction[DamageKind.Physical] = 5;
        BetaSnapshot Volley() => BetaModel.Build(new BetaInput("archer", "target", "bow", "turn", "manyshot",
            16, 39, 12, 4, 6, 38, 20, 3, true, true, true, attackPenalties: new[] { 0, 5 },
            defense: bowDefense).WithManyshot(), "volley");
        var volley = Volley();
        Near(volley.Rows[0].AfterDefense.Normal.Mean, 94, "both arrows of a normal hit face ordinary DR");
        Near(volley.Rows[0].AfterDefense.Critical.Mean, 151 + 75, "second critical arrow carries dice without tripling its flat bonus");
        Near(volley.Rows[0].AfterDefense.Expected, .90 * 94 + .05 * 226, "two arrows share one attack roll");
        Near(volley.Rows[1].AfterDefense.Normal.Mean, 47, "iterative attacks have one projectile");
        var holyArrows = volley.Input.WithPreparedDamage(new List<DamageComponentSnapshot> {
            new DamageComponentSnapshot(new DamageTerm(2, 6, 0, false) { Kind = DamageKind.Holy }, false, null),
            new DamageComponentSnapshot(new DamageTerm(6, 6, 0, false) { Kind = DamageKind.Holy }, false, null)
        }).WithConditionalDamageSources(new List<string> { "첫 명중 한정 효과" });
        var buffedVolley = BetaModel.Build(holyArrows, "holy-manyshot");
        Near(buffedVolley.Rows[0].AfterDefense.Normal.Mean - volley.Rows[0].AfterDefense.Normal.Mean, 56,
            "two manyshot arrows each deliver the prepared holy dice on the shared hit");
        Near(buffedVolley.Rows[0].AfterDefense.Critical.Mean - volley.Rows[0].AfterDefense.Critical.Mean, 56,
            "holy riders do not triple on a confirmed critical");
        Near(buffedVolley.Rows[1].AfterDefense.Normal.Mean - volley.Rows[1].AfterDefense.Normal.Mean, 28,
            "iterative arrow delivers per-hit riders once");
        Check(buffedVolley.Input.ConditionalDamageSources.Count == 1, "uncomputed first-hit effect retained for display");
        var cappedVolley = BetaModel.ExactHealthLoss(new[] { volley }, 0, 10, out var volleyReason);
        // Each landed attack already exceeds the shield. Both arrows miss together.
        Near(cappedVolley.Value.Temporary, 10 * (1 - .05 * .05), "manyshot uses a shared hit before HP capping");
        var oneVolley = BetaModel.Build(new BetaInput("a", "t", "w", "turn", "volley-dice",
            1, 0, 11, 1, 2, 0, 20, 1, true, true, true, attackPenalties: new[] { 0 },
            defense: new DefenseProfile { Complete = true }).WithManyshot(), "volley-dice");
        var diceLoss = BetaModel.ExactHealthLoss(new[] { oneVolley }, 10, 3, out volleyReason);
        Near(diceLoss.Value.Main, .125, "shared hit and independent d2 damage pushes through 3 temporary HP");
        Near(diceLoss.Value.Temporary, 1.375, "two d2 damage rolls consume temporary HP first");
        bowDefense.ClusteredStart = bowDefense.ClusteredWeapon = ClusteredAttackKind.Ranged;
        Near(Volley().Rows[0].AfterDefense.Normal.Mean, 99, "clustered DR is exhausted by the first landed arrow");
        var pooled = new DefenseProfile { Complete = true, OrderedPhysicalSourcesKnown = true, PhysicalPool = (6, 4) };
        pooled.PhysicalSequenceSources.Add((0, 6, 4));
        var pooledVolley = BetaModel.Build(new BetaInput("archer", "target", "bow", "turn", "pooled-volley",
            16, 0, 11, 0, 1, 10, 20, 1, true, true, true, attackPenalties: new[] { 0, 0 },
            defense: pooled).WithManyshot().WithConcealment(0, "test"), "pooled-volley");
        Near(pooledVolley.Rows[0].AfterDefense.Expected, 7, "a shared hit removes four then two protection from two arrows");
        Near(pooledVolley.Rows[1].AfterDefense.Expected, 4, "the iterative attack sees a depleted pool only after a shared hit");
        var pooledLoss = BetaModel.ExactHealthLoss(new[] { pooledVolley }, 100, 10, out var pooledReason);
        Check(pooledLoss.HasValue, "a single source can cover multiple arrows in the ordered HP model: " + pooledReason);
        Near(pooledLoss.Value.Temporary, 6.5, "the pool applies its per-packet limit before temporary HP");
        Near(pooledLoss.Value.Main, 4.5, "the first pair and the iterative shot preserve shared attack outcomes");

        var criticalPool = BetaModel.Build(new BetaInput("archer", "target", "bow", "turn", "critical-volley",
            16, 39, 12, 0, 1, 10, 20, 3, true, true, true, attackPenalties: new[] { 0 },
            defense: pooled).WithManyshot().WithConcealment(0, "test"), "critical-volley");
        var criticalRow = criticalPool.Rows[0];
        Check(criticalRow.Crit > 0, "the second arrow's critical variant is reachable");
        Near(criticalRow.AfterDefense.Critical.Mean, 34, "the second arrow does not multiply its bonus when the first arrow crits");
        var criticalLoss = BetaModel.ExactHealthLoss(new[] { criticalPool }, 100, 15, out pooledReason);
        Check(criticalLoss.HasValue, "a shared critical result reaches exact HP: " + pooledReason);
        Near(criticalLoss.Value.Main, 19 * criticalRow.Crit, "only the confirmed critical crosses fifteen temporary HP");

        var ordinaryFire = new DamageComponentSnapshot(new DamageTerm(0, 1, 4, false) { Kind = DamageKind.Fire }, false, null);
        var precisionFire = new DamageComponentSnapshot(new DamageTerm(0, 1, 9, false) { Kind = DamageKind.Fire, Precision = true }, false, null);
        var primaryArrow = new DamageComponentSnapshot(new DamageTerm(0, 1, 10, true) { Kind = DamageKind.Physical }, false, null);
        var firePool = new DefenseProfile { Complete = true, OrderedPhysicalSourcesKnown = true, OrderedEnergySourcesKnown = true };
        SupportedCombatRules.AddEnergyResistance(firePool, DamageKind.Fire, 5, 0, remainingPool: 6);
        BetaSnapshot PrecisionVolley(DefenseProfile defense, DamageComponentSnapshot[] terms, string source = "observed-fixture", int multiplier = 1)
            => BetaModel.Build(new BetaInput("archer", "target", "bow", "turn", "precision-volley",
                16, 0, 11, 0, 1, 0, 20, multiplier, true, true, true, components: terms, attackPenalties: new[] { 0 },
                defense: defense, source: source).WithManyshot().WithConcealment(0, "test"), "precision-volley");
        var precisionTerms = new[] { primaryArrow, ordinaryFire, precisionFire };
        var openDefense = new DefenseProfile { Complete = true };
        var precise = PrecisionVolley(openDefense, precisionTerms);
        Near(precise.Rows[0].AfterDefense.Expected, 18.5, "precision is applied once but ordinary fire is applied twice");
        var preciseLoss = BetaModel.ExactHealthLoss(new[] { precise }, 100, 30, out var precisionReason);
        Check(preciseLoss.HasValue, "ordinary distribution handles one precision packet per volley: " + precisionReason);
        Near(preciseLoss.Value.Temporary, 15, "each shared hit removes all thirty temporary HP");
        Near(preciseLoss.Value.Main, 3.5, "37 damage crosses the temporary HP cap only on the shared hit");

        precise = PrecisionVolley(firePool, precisionTerms);
        Near(precise.Rows[0].AfterDefense.Expected, 15.5, "only the first arrow's fire damage uses precision and shares the per-packet limit");
        preciseLoss = BetaModel.ExactHealthLoss(new[] { precise }, 100, 30, out precisionReason);
        Check(preciseLoss.HasValue, "the typed pool accepts the filtered second arrow: " + precisionReason);
        Near(preciseLoss.Value.Temporary, 15, "both arrows share temporary HP after the fire pool is spent");
        Near(preciseLoss.Value.Main, .5, "the ordered pool removes six from the volley");
        var preciseCritical = PrecisionVolley(firePool, precisionTerms, multiplier: 3);
        Check(preciseCritical.Rows[0].Crit > 0, "a confirmed critical can land with known precision");
        Near(preciseCritical.Rows[0].AfterDefense.Critical.Mean, 51, "the second arrow's critical variant also suppresses precision");
        var preciseCriticalLoss = BetaModel.ExactHealthLoss(new[] { preciseCritical }, 100, 50, out _);
        Near(preciseCriticalLoss.Value.Main, preciseCritical.Rows[0].Crit, "only the confirmed critical exceeds fifty temporary HP");

        var partialVolley = BetaModel.ForDisplay(PrecisionVolley(openDefense, precisionTerms, "basic-display"));
        Near(partialVolley.Rows[0].AfterDefense.Expected, 18.5, "basic display follows the same precision suppression");
        precise = PrecisionVolley(openDefense, new[] { precisionFire });
        Near(precise.Rows[0].AfterDefense.Expected, 4.5, "an arrow with no remaining damage does not add a minimum damage point");

        var precisionPhysical = new DamageComponentSnapshot(new DamageTerm(0, 1, 9, false)
            { Kind = DamageKind.Physical, Precision = true }, false, null);
        var mixedPhysicalVolley = BetaModel.ForDisplay(PrecisionVolley(openDefense, new[] { primaryArrow, precisionPhysical }));
        Check(mixedPhysicalVolley.Rows[0].AfterDefense.Approximate, "unsupported physical grouping keeps a partial estimate");
        Near(mixedPhysicalVolley.Rows[0].AfterDefense.Expected, 14.5, "partial physical grouping still suppresses precision on the extra arrow");

        var shortArrow = new DamageComponentSnapshot(new DamageTerm(0, 1, 3, true) { Kind = DamageKind.Physical }, false, null);
        var physicalTerms = new[] { shortArrow, precisionPhysical };
        var flatDr = new DefenseProfile { Complete = true, UniformPhysicalSources = true };
        flatDr.Reduction[DamageKind.Physical] = 5;
        var sharedPhysical = PrecisionVolley(flatDr, physicalTerms);
        Near(sharedPhysical.Rows[0].AfterDefense.Expected, 3.5, "precision can use the first arrow's remaining DR, while the extra arrow has a new DR allowance");
        var sharedLoss = BetaModel.ExactHealthLoss(new[] { sharedPhysical }, 20, 5, out var sharedReason);
        Check(sharedLoss.HasValue, "uniform physical reduction reaches HP: " + sharedReason);
        Near(sharedLoss.Value.Temporary, 2.5, "seven damage on a shared hit consumes all five temporary HP");
        Near(sharedLoss.Value.Main, 1, "the primary and precision damage are not reduced as independent hits");

        flatDr.ClusteredStart = flatDr.ClusteredWeapon = ClusteredAttackKind.Ranged;
        var clusteredPhysical = PrecisionVolley(flatDr, physicalTerms);
        Near(clusteredPhysical.Rows[0].AfterDefense.Expected, 5, "the next arrow inherits the physical DR used by both first-arrow components");
        var clusteredLoss = BetaModel.ExactHealthLoss(new[] { clusteredPhysical }, 20, 5, out sharedReason);
        Check(clusteredLoss.HasValue, "clustered precision reaches HP: " + sharedReason);
        Near(clusteredLoss.Value.Main, 2.5, "clustered DR is spent once across the two arrows");

        var precisionPool = new DefenseProfile { Complete = true, UniformPhysicalSources = true, OrderedPhysicalSourcesKnown = true,
            PhysicalPool = (8, 5) };
        precisionPool.PhysicalSequenceSources.Add((0, 8, 5));
        var pooledPrecision = BetaModel.Build(new BetaInput("archer", "target", "bow", "turn", "physical-precision-pool",
            16, 0, 11, 0, 1, 0, 20, 1, true, true, true, components: physicalTerms, attackPenalties: new[] { 0, 0 },
            defense: precisionPool).WithManyshot().WithConcealment(0, "test"), "physical-precision-pool");
        Near(pooledPrecision.Rows[0].AfterDefense.Expected, 3.5, "the second projectile spends only the three remaining protection points");
        Near(pooledPrecision.Rows[1].AfterDefense.Expected, 4.75, "the later hit inherits the exhausted pool only when the opening attack hit");
        sharedLoss = BetaModel.ExactHealthLoss(new[] { pooledPrecision }, 20, 10, out sharedReason);
        Check(sharedLoss.HasValue, "the shared physical pool reaches HP: " + sharedReason);
        Near(sharedLoss.Value.Temporary, 6, "temporary HP sums the single and double hit branches");
        Near(sharedLoss.Value.Main, 2.25, "only the double hit reaches body HP");

        var rollDr = new DefenseProfile { Complete = true, UniformPhysicalSources = true };
        rollDr.Reduction[DamageKind.Physical] = 2;
        var diceTerms = new[] {
            new DamageComponentSnapshot(new DamageTerm(1, 2, 0, true) { Kind = DamageKind.Physical }, false, null),
            new DamageComponentSnapshot(new DamageTerm(1, 2, 0, false) { Kind = DamageKind.Physical, Precision = true }, false, null)
        };
        var dicePrecision = PrecisionVolley(rollDr, diceTerms);
        Near(dicePrecision.Rows[0].AfterDefense.Expected, .5, "two independent d2s share a flat allowance inside the landed packet");
        sharedLoss = BetaModel.ExactHealthLoss(new[] { dicePrecision }, 20, 1, out sharedReason);
        Check(sharedLoss.HasValue, "an independently rolled physical component reaches HP: " + sharedReason);
        Near(sharedLoss.Value.Temporary, .375, "one or two post-reduction damage consumes temporary HP");
        Near(sharedLoss.Value.Main, .125, "only the maximum roll from both first-arrow dice reaches body HP");
        var healthInput = new BetaInput("actor", "target", "weapon", "turn", "conditions",
            6, 0, 11, 0, 1, 10, 20, 1, true, true, false,
            attackPenalties: new[] { 0, 0 }, defense: new DefenseProfile { Complete = true });
        var healthPreview = BetaModel.Build(healthInput, "health");
        // Two half-chance hits, one shared target mark. Weapon deals 10 per hit.
        var oneMark = new FirstHitMark { Id = "mark", Label = "mark", Damage = new DamageComponentSnapshot(
            new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Divine }, false, null) };
        var marked = healthInput.WithConcealment(0, "visible").WithMark(oneMark);
        var markedPreview = BetaModel.Build(marked, "marked");
        var markPlan = FirstHitProjection.Read(new[] { markedPreview });
        Check(markPlan.Known, "readable first-hit mark");
        Near(markPlan.ExpectedRaw, .75 * 3.5, "mark triggers at most once on two rolls");
        var markLoss = BetaModel.ExactHealthLoss(new[] { markedPreview }, 100, 12, out _);
        double expectedMain = 0, expectedTemp = 0;
        foreach (int h1 in new[] { 0, 1 }) foreach (int h2 in new[] { 0, 1 })
        for (int die = 1; die <= 6; die++)
        {
            int combined = 10 * (h1 + h2) + (h1 + h2 > 0 ? die : 0);
            expectedMain += Math.Max(0, combined - 12) / 24.0;
            expectedTemp += Math.Min(12, combined) / 24.0;
        }
        Near(markLoss.Value.Main, expectedMain, "enumerated first-hit mark spilling into HP");
        Near(markLoss.Value.Temporary, expectedTemp, "enumerated first-hit mark absorption");
        Near(FirstHitProjection.Read(new[] { BetaModel.Build(marked.WithManyshot(), "two-arrows") }).ExpectedAfter,
            markPlan.ExpectedAfter, "shared-roll arrow does not consume or duplicate the mark twice");
        Near(FirstHitProjection.Read(new[] { markedPreview, markedPreview }).ExpectedAfter,
            (1 - Math.Pow(.5, 4)) * 3.5, "shared mark across displayed weapons");
        Check(!FirstHitProjection.Read(new[] { markedPreview, healthPreview }).Known,
            "ambiguous consumption or renewal by another weapon does not assume eligibility");
        // Build the final weapon rows with an independent per-hit rider and a shared, once-per-target rider.
        var defenseWithFire = new DefenseProfile { Complete = true };
        defenseWithFire.Reduction[DamageKind.Fire] = 4;
        var withFire = new BetaInput("actor", "target", "weapon", "turn", "with-fire",
            6, 0, 11, 0, 1, 10, 20, 1, true, true, false,
            attackPenalties: new[] { 0, 0 }, defense: defenseWithFire).WithConcealment(0, "visible");
        var fireTerm = new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Fire };
        var source = new Dictionary<string, object> { { "instanceId", "current-fire-effect" } };
        var withBoth = withFire.WithPreparedDamage(new List<DamageComponentSnapshot> {
            new DamageComponentSnapshot(fireTerm, false, null, null, source)
        }).WithMark(oneMark);
        var bothPreview = BetaModel.Build(withBoth, "both");
        var withBothLoss = BetaModel.ExactHealthLoss(new[] { bothPreview }, 100, 12, out _);
        double mainOracle = 0, tempOracle = 0;
        foreach (int h1 in new[] { 0, 1 }) foreach (int h2 in new[] { 0, 1 })
        for (int f1 = 1; f1 <= 6; f1++) for (int f2 = 1; f2 <= 6; f2++)
        for (int markDie = 1; markDie <= 6; markDie++)
        {
            int damage = h1 * (10 + Math.Max(0, f1 - 4)) + h2 * (10 + Math.Max(0, f2 - 4))
                + (h1 + h2 > 0 ? markDie : 0);
            mainOracle += Math.Max(0, damage - 12) / 864.0;
            tempOracle += Math.Min(12, damage) / 864.0;
        }
        Check(withBothLoss.HasValue, "prepared fire and first-hit divine share the exact HP path");
        Near(withBothLoss.Value.Main, mainOracle, "per-hit fire resistance and one consumed mark reach main HP");
        Near(withBothLoss.Value.Temporary, tempOracle, "both contributions spend temporary HP in attack order");
        Near(bothPreview.Rows[0].AfterDefense.Normal.Mean, 10.5, "per-hit rider reaches the displayed mitigation row");
        Check(withBoth.Components[1].SourceStamp == "/current-fire-effect" && withBoth.Signature != withFire.Signature,
            "attached damage source is frozen with its displayed component");
        Near(BetaModel.Build(withFire, "removed-effect").Rows[0].AfterDefense.Normal.Mean, 10,
            "removing an active rider removes its contribution on the next model capture");
        var imageMark = FirstHitProjection.Read(new[] { BetaModel.Build(marked.WithConcealment(0, "images", 1), "image") });
        Check(imageMark.Known, "a recognized mark uses the shared mirror sequence");
        Near(imageMark.MissAll, .4375, "mirror interceptions and near misses advance only non-body-hit branches");
        var exactLoss = BetaModel.ExactHealthLoss(new[] { healthPreview }, 10, 10, out var healthReason);
        Check(exactLoss.HasValue && Math.Abs(exactLoss.Value.Main - 2.5) < 1e-9
            && Math.Abs(exactLoss.Value.Temporary - 7.5) < 1e-9, "two half-hit attacks expect 10 combined HP loss");
        var capped = BetaModel.ExactHealthLoss(new[] { healthPreview }, 4, 0, out healthReason);
        Check(capped.HasValue && Math.Abs(capped.Value.Main - 3) < 1e-9, "cap each outcome before averaging");
        Check(!BetaModel.ExactHealthLoss(new[] { healthPreview }, 513, 0, out healthReason).HasValue
            && healthReason == "health-distribution-budget", "over-budget HP falls back explicitly");

        var input = Input(); var model = BetaModel.Build(input, "shown-1");
        BetaSnapshot FixedWeapon(string weapon, int damage, DefenseProfile profile, int images) => BetaModel.Build(
            new BetaInput("actor", "target", weapon, "turn", weapon, 1, 100, 1, 0, 1, damage, 20, 1,
                false, true, true, defense: profile).WithConcealment(0, weapon, images, true), weapon);
        var sharedPool = new DefenseProfile { Complete = true, PhysicalPool = (5, 5) };
        var firstWeapon = FixedWeapon("first", 4, sharedPool, 0);
        var nextWeapon = FixedWeapon("second", 7, sharedPool, 0);
        var sequence = BetaModel.BuildSequence(new[] { firstWeapon, nextWeapon });
        Near(sequence.Sum(snapshot => snapshot.Rows[0].AfterDefense.Expected), 6,
            "different weapons spend one physical pool instead of resetting it");
        firstWeapon = FixedWeapon("first", 4, sharedPool, 1);
        nextWeapon = FixedWeapon("second", 7, sharedPool, 1);
        sequence = BetaModel.BuildSequence(new[] { firstWeapon, nextWeapon });
        Near(sequence.Sum(snapshot => snapshot.Rows[0].AfterDefense.Expected), 2.5,
            "different dice/weapon damage retains mirror and pool correlation");
        Near(sequence[1].Rows[0].Hit, .75, "second weapon uses images left by first weapon");
        sequence = BetaModel.BuildSequence(new[] { nextWeapon, firstWeapon });
        Near(sequence.Sum(snapshot => snapshot.Rows[0].AfterDefense.Expected), 2,
            "display order is a material input to shared mirror and protection prediction");
        var bypassWeapon = FixedWeapon("bypass", 4, new DefenseProfile { Complete = true }, 1);
        sequence = BetaModel.BuildSequence(new[] { bypassWeapon, nextWeapon });
        Near(sequence.Sum(snapshot => snapshot.Rows[0].AfterDefense.Expected), 3.5,
            "bypassing weapon consumes images but leaves physical protection for next weapon");
        Near(firstWeapon.Rows[0].Hit, .5, "sequence does not mutate cached independent snapshots");

        BetaSnapshot PlannedWeapon(string weapon, int damage, int[] penalties, int[] positions) => BetaModel.Build(
            new BetaInput("actor", "target", weapon, "turn", weapon, 5, 100, 1, 0, 1, damage, 20, 1,
                true, true, true, defense: sharedPool).WithConcealment(0, weapon, 1, true).WithPlannedAttacks(penalties, positions), weapon);
        var mainGroup = PlannedWeapon("main", 4, new[] { 0, 5 }, new[] { 0, 2 });
        var offhandGroup = PlannedWeapon("offhand", 7, new[] { 0 }, new[] { 1 });
        var chronological = BetaModel.BuildSequence(new[] { PlannedWeapon("main", 4, new[] { 0 }, new[] { 0 }),
            offhandGroup, PlannedWeapon("main", 4, new[] { 5 }, new[] { 2 }) });
        var mixedSequence = BetaModel.BuildSequence(new[] { mainGroup, offhandGroup });
        Near(mixedSequence[0].Rows[0].AfterDefense.Expected, chronological[0].Rows[0].AfterDefense.Expected, "first main strike spends the shared pool first");
        Near(mixedSequence[1].Rows[0].AfterDefense.Expected, chronological[1].Rows[0].AfterDefense.Expected, "offhand strike happens before the next main attack");
        Near(mixedSequence[0].Rows[1].AfterDefense.Expected, chronological[2].Rows[0].AfterDefense.Expected, "second main strike sees what the offhand consumed");
        Check(mixedSequence[0].Rows[1].Index == 1 && mixedSequence[0].Rows[1].AB == 95 && mixedSequence[1].Rows[0].AB == 100,
            "grouped presentation retains each weapon's row identity and penalty");
        var wrongOrder = BetaModel.BuildSequence(new[] { PlannedWeapon("main", 4, new[] { 0, 5 }, new[] { 0, 1 }),
            PlannedWeapon("offhand", 7, new[] { 0 }, new[] { 2 }) });
        Check(Math.Abs(wrongOrder[1].Rows[0].AfterDefense.Expected - mixedSequence[1].Rows[0].AfterDefense.Expected) > 1e-6,
            "changing weapon order must change the damage attached to the offhand strike");
        Func<DefenseProfile, string[], BetaInput> drInput = (profile, notes) => new BetaInput("actor", "target", "sword", "turn", "dr",
            1, 1, 1, 1, 8, 0, 20, 2, false, true, true, defense: profile, defenseNotes: notes);
        var drProfile = new DefenseProfile { Complete = true }; drProfile.Reduction[DamageKind.Physical] = 5;
        Check(PanelPresentation.DefenseLabel(drInput(drProfile, new[] { "enemy effect: 물리 DR 5 적용 후보 (OR)" })).Contains("적용 DR 5"), "effective DR is visible");
        drProfile.Reduction.Clear();
        string bypassLabel = PanelPresentation.DefenseLabel(drInput(drProfile, new[] { "enemy effect: 물리 DR 10 관통 (OR)" }));
        Check(bypassLabel.Contains("DR 10 관통") && bypassLabel.Contains("적용 DR 0"), "target DR survives successful weapon bypass in display");
        drProfile.Complete = false;
        Check(PanelPresentation.DefenseLabel(drInput(drProfile, new string[0])).Contains("미확인"), "incomplete defense is not displayed as zero DR");
        Check(WeaponModelRules.StrengthDamage(4, true) == 6 && WeaponModelRules.StrengthDamage(4, false) == 4, "longsword actual two-hand grip changes strength damage from four to six");
        Check(WeaponModelRules.StrengthDamage(-2, true) == -2 && WeaponModelRules.StrengthDamage(0, true) == 0, "negative strength penalty is not multiplied by two-hand grip");
        Check(WeaponModelRules.StrengthDamage(3, true) == 4, "odd positive strength multiplier rounds down");
        Check(WeaponModelRules.BasicPattern(2, true, false, 1, 0).SequenceEqual(new[] { 0, 0 }), "Zen Archer flurry adds a highest-bonus attack without BAB-six prerequisite");
        Check(WeaponModelRules.BasicPattern(2, false, false, 1, 0).SequenceEqual(new[] { 0 }), "standard bow attack does not gain full-attack flurry");
        Check(WeaponModelRules.BasicPattern(6, true, false, 1, 0).SequenceEqual(new[] { 0, 0, 5 }), "extra highest-bonus attack remains distinct from BAB iterative penalty");
        Check(WeaponModelRules.BasicPattern(6, true, false, 1, 1).SequenceEqual(new[] { 0, 0, 0, 5 }), "flurry and one haste attack add without replacing iteratives");
        Check(WeaponModelRules.BasicPattern(16, true, true, 1, 1).SequenceEqual(new[] { 0 }), "unmodeled natural extras do not fabricate manufactured iteratives");
        Check(WeaponModelRules.CompletedCountPattern(0, 3, false).SequenceEqual(new[] { 0, 5, 10 }),
            "a completed attack count can have iteratives without any added strikes");
        Check(WeaponModelRules.CompletedCountPattern(2, 3, true).SequenceEqual(new[] { 0, 0, 0, 4, 8 }),
            "the game emits highest-bonus extras before four-point flawless iteratives");
        var flurryInput = new BetaInput("lann", "target", "bow", "turn", "flurry", 2, 7, 20, 1, 8, 0, 20, 3, true, true, false,
            attackPenalties: new[] { 0, 0 }, attackCountSource: "active-extra-attack-components", attackCountReasons: new[] { "질풍격 +1" }, grip: "ranged");
        var flurry = BetaModel.Build(flurryInput, "flurry");
        Check(flurry.Rows.Count == 2 && flurry.Rows.All(r => r.AB == 7), "two observed +7 bow attacks rendered independently");
        Near(PanelPresentation.TotalRaw(flurry).Value, 2 * flurry.Rows[0].ExpectedRaw.Value, "flurry total includes both attacks");
        var flurryTracker = new BetaTracker(); flurryTracker.Shown(flurry, 0); flurryTracker.Begin("flurry-2", flurryInput, 1, true, 1);
        Check(!flurryTracker.Finish("flurry-2", "lann", "target", "bow", true, 7, 20, 1, 8, 0, 2, 1).HasDifference,
            "second flurry attack is modeled at same bonus rather than skipped or penalized five");
        var correctedSword = BetaModel.Build(new BetaInput("rider", "target", "sword", "turn", "grip", 2, 5, 15, 1, 8,
            WeaponModelRules.StrengthDamage(4, true), 19, 2, false, true, false, grip: "two-handed"), "two-hand");
        Near(correctedSword.Rows[0].Normal.Value.Mean, 10.5, "corrected 1d8+6 normal average");
        Near(correctedSword.Rows[0].MeanOnHit.Value, 11.55, "corrected 1d8+6 conditional mean includes critical chance");
        float leftX, leftY;
        Near(PanelPresentation.HealthLoss(24, 29, 0, 13.86), 13.86, "mean damage segment follows expected damage");
        Near(PanelPresentation.HealthLoss(4, 29, 0, 13.86), 4, "overkill is clipped to current HP");
        Near(PanelPresentation.HealthLoss(24, 29, 5, 13.86), 0, "temporary HP does not imply exact mean loss after absorption");
        Near(PanelPresentation.HealthLoss(24, 29, 0, null), 0, "unknown prediction has no invented loss segment");
        Near(PanelPresentation.HealthLoss(24, 0, 0, 13.86), 0, "unknown max HP does not divide by zero");
        PanelPresentation.PlaceLeft(2560, 1440, 720, 341, out leftX, out leftY);
        Check(leftX == 0 && Math.Abs(leftY + 341 + 16 - 1440 * .78f) < .01f, "left panel bottom follows portrait fallback");
        PanelPresentation.PlaceLeft(1920, 1080, 820, 341, 900, out leftX, out leftY);
        Check(leftX == 0 && leftY == 543, "left panel stays 16 pixels above detected portraits");
        PanelPresentation.PlaceLeft(800, 600, 788, 420, 460, out leftX, out leftY);
        Check(leftX >= 0 && leftX + 788 <= 800 && leftY >= 0 && leftY + 420 < 460, "small screen remains visible above portraits");
        Check(PanelPresentation.CompactHeight(4, 1, true, 1440) < 400, "rider plus three natural attacks fits compact expanded layout");
        Check(PanelPresentation.CompactHeight(24, 4, true, 720) <= 420, "large attack list is height-bounded and scrollable");
        Check(model.Rows.Count == 4, "BAB16 basic primary iteratives");
        double[] hits = { .75, .5, .25, .05 };
        for (int i = 0; i < 4; i++)
        {
            Check(model.Rows[i].Penalty == i * 5 && model.Rows[i].AB == 22 - i * 5, "basic iterative penalty");
            Near(model.Rows[i].Hit, hits[i], "hand-checked hit thresholds");
        }
        Near(model.Rows[0].Crit, .075, "unconditional threat and confirmation");
        Near(model.Rows[0].Normal.Value.Mean, 19.5, "basic normal weapon mean");
        Near(model.Rows[0].Critical.Value.Mean, 39, "basic critical mean");
        Near(model.Rows[0].ExpectedRaw.Value, 16.0875, "raw expected value");
        var concealed = BetaModel.Build(input.WithConcealment(.5, "concealed"), "concealed").Rows[0];
        Near(concealed.HitAcOnly, .75, "concealment preserves the AC roll chance");
        Near(concealed.Hit, .375, "total concealment halves hit chance");
        Near(concealed.Crit, .0375, "concealment is applied once to critical chance");
        Near(concealed.ExpectedRaw.Value, 16.0875 / 2, "expected damage includes concealment misses");
        var partial = BetaModel.Build(input.WithConcealment(.2, "partially-concealed"), "partial").Rows[0];
        Near(partial.Hit, .6, "partial concealment lowers chance by a factor of 0.8");
        var reflected = BetaModel.Build(input.WithConcealment(0, "one-image", 1), "one-image");
        Near(reflected.Rows[0].Hit, .375, "one image intercepts half of successful rolls");
        Near(reflected.Rows[0].MirrorImageConsumed, .625, "image is removed by an intercepted hit or a five-point near miss");
        Near(reflected.Rows[1].Hit, .40625, "second strike accounts for image consumption");
        Near(reflected.Rows[0].ExpectedRaw.Value, model.Rows[0].ExpectedRaw.Value / 2, "image reduces expected normal and critical damage");
        var logCase = new MirrorImageSequence(5);
        Near(.76 * logCase.Apply(AttackOutcome.FromRoll(.76)), .76 / 6, "observed five-image 76-percent roll hits actual target about 13 percent");
        Near(MirrorImageSequence.NearMiss(20, 16), .05, "natural one can still remove an image if within five of AC");
        Near(MirrorImageSequence.NearMiss(20, 16, true), 0, "natural one is a hit under Always a Chance with enough bonus");
        var changedTracker = new BetaTracker();
        changedTracker.Shown(model, 0);
        changedTracker.Begin("attack", Input("changed"), 1, true, 1);
        var changedEvidence = Finish(changedTracker);
        Check(changedEvidence.Status == BetaComparisonStatus.InputsChanged && changedEvidence.Row == null
            && changedEvidence.PreviousRow?.AB == 17 && !changedEvidence.HasDifference,
            "changed context preserves old attack row for diagnostics without certifying it");
        var retained = DisplayedCombatEvidence.Capture(changedEvidence);
        Near((int)retained["ab"], 17, "raw displayed AB survives changed input status");
        Check((string)retained["rowAssociation"] == "PreviousDisplayedRowOnly", "raw evidence does not certify stale row");
        using (var rawJson = JsonDocument.Parse(DamageTrace.Json(retained)))
        {
            Check(rawJson.RootElement.GetProperty("damageComponents")[0].GetProperty("bonus").GetInt32() == 15, "original displayed dice bonus is retained");
            Check(rawJson.RootElement.GetProperty("rows").GetArrayLength() == model.Rows.Count, "all displayed rows retained with changed conditions");
            Check(rawJson.RootElement.GetProperty("defense").ValueKind == JsonValueKind.Null, "missing defense remains null rather than invented zero DR");
        }
        var rawDefense = new DefenseProfile { Complete = true };
        rawDefense.Reduction[DamageKind.Physical] = 10;
        var rawInput = new BetaInput("actor", "target", "sword", "turn", "raw", 10, 20, 30, 12, 6, 12, 20, 2, false, true, true, defense: rawDefense);
        var rawPreview = BetaModel.Build(rawInput, "raw-snapshot");
        var rawComparison = new BetaComparison { Preview = rawPreview, PreviousRow = rawPreview.Rows[0], Status = BetaComparisonStatus.InputsChanged };
        using (var rawJson = JsonDocument.Parse(DamageTrace.Json(DisplayedCombatEvidence.Capture(rawComparison))))
        {
            Check(rawJson.RootElement.GetProperty("defense").GetProperty("reductionByKind").GetProperty("Physical").GetInt32() == 10, "typed raw DR survives changed-input association");
            Check(rawJson.RootElement.GetProperty("damageComponents")[0].GetProperty("rolls").GetInt32() == 12, "displayed 12D6 formula retained independently of actual result");
            Check(rawJson.RootElement.GetProperty("damageComponents")[0].GetProperty("bonus").GetInt32() == 12, "displayed fixed damage bonus retained independently");
        }
        Near(model.Rows[0].MeanOnHit.Value, 21.45, "conditional hit mean includes criticals, not misses");
        Check(AttackThreshold.Required(5, 20) == 15, "basic AB5 AC20 requires fifteen");
        Check(AttackThreshold.Required(9, 17) == 8, "observed AB9 AC17 requires eight and matches screenshot 65 percent");
        Check(AttackThreshold.Required(100, 1) == 2, "natural one still misses despite huge bonus");
        Check(AttackThreshold.Required(-100, 100) == 20 && AttackThreshold.Describe(-100, 100).Contains("자연 20"), "unreachable arithmetic threshold still allows natural twenty");
        Check(AttackThreshold.Required(int.MaxValue, int.MinValue) == 2 && AttackThreshold.Required(int.MinValue, int.MaxValue) == 20, "threshold arithmetic avoids overflow");
        var hold = new PanelRetention();
        hold.Hover("rider", "turn1", "enemy", 100);
        Check(hold.Keep("rider", "turn1", "enemy", true, false, 1000), "cursor can travel from enemy to panel during grace");
        Check(hold.Keep("rider", "turn1", "enemy", true, true, 5000), "pointer over panel retains target to click details");
        Check(!hold.Keep("rider", "turn1", "enemy", true, false, 1401), "unfocused unpinned panel expires");
        hold.TogglePin(); Check(hold.Keep("rider", "turn1", "enemy", true, false, 5000), "pinned panel can be inspected without hovering enemy");
        Check(!hold.Keep("rider", "turn2", "enemy", true, true, 5000), "pin cannot survive turn transition");
        Check(!hold.Keep("other", "turn1", "enemy", true, true, 5000), "pin cannot survive attacker transition");
        Check(!hold.Keep("rider", "turn1", "enemy", false, true, 5000), "dead/missing target invalidates pin");
        hold.Hover("rider", "turn1", "other-enemy", 5000); Check(!hold.Pinned, "changing hovered target releases old pin");
        hold.Clear(); Check(!hold.Keep("rider", "turn1", "other-enemy", true, true, 5000), "scene/ability/disable clears retained target");
        var completed = new CompletedRuleCache();
        completed.Put("rider-target-weapon-state", 9, 100);
        Check(completed.Read("rider-target-weapon-state", 101) == 9, "completed rule result is copied without adding bonuses twice");
        Check(!completed.Read("rider-target-other-weapon-state", 101).HasValue, "rule results never cross weapons");
        Check(!completed.Read("rider-target-weapon-state", 99).HasValue && !completed.Read("rider-target-weapon-state", 1601).HasValue, "completed rule clock/age invalidation");
        completed.Clear(); Check(!completed.Read("rider-target-weapon-state", 101).HasValue, "completed results clear on invalidation");
        var mountInput = new BetaInput("mount", "target", "bite", "turn", "mount-state", 16, 5, 20, 1, 6, 3, 20, 2, true, true, false, naturalWeapon: true);
        var mountModel = BetaModel.Build(mountInput, "mount-shown");
        Check(mountModel.Rows.Count == 1, "natural bite does not invent BAB iteratives");
        Near(PanelPresentation.TotalRaw(new[] { model, mountModel }).Value, model.Rows.Sum(r => r.ExpectedRaw.Value) + mountModel.Rows[0].ExpectedRaw.Value,
            "mounted total includes rider and mount rows");
        Check(!PanelPresentation.TotalRaw(new BetaSnapshot[] { model, null }).HasValue, "missing mount data makes combined total unknown rather than omitting mount");
        var mountedTracker = new BetaTracker();
        mountedTracker.Shown(model, 0); mountedTracker.Shown(mountModel, 0);
        mountedTracker.Begin("rider-attack", input, 0, true, 1);
        mountedTracker.Begin("mount-attack", mountInput, 1, true, 1, "bite");
        Check(mountedTracker.Finish("rider-attack", "actor", "target", "sword", true, 22, 28, 1, 8, 15, 2, 1).Preview.Id == model.Id,
            "mount display never overwrites rider association");
        var mountComparison = mountedTracker.Finish("mount-attack", "mount", "target", "bite", true, 5, 20, 1, 6, 3, 2, 1);
        Check(mountComparison.Preview.Id == mountModel.Id && !mountComparison.HasDifference,
            "natural attack with a global nonzero attack index associates to its own weapon row");
        var hoofInput = new BetaInput("mount", "target", "hoof-left", "turn", "hoof-state", 16, 0, 20, 1, 4, 1, 20, 2, true, true, false, naturalWeapon: true);
        var hoof = BetaModel.Build(hoofInput, "hoof-shown"); mountedTracker.Shown(hoof, 0);
        mountedTracker.Begin("hoof-attack", hoofInput, 2, true, 1, "hoof-left");
        Check(mountedTracker.Finish("hoof-attack", "mount", "target", "hoof-left", true, 0, 20, 1, 4, 1, 2, 1).Preview.Id == hoof.Id,
            "same mount's different limb uses its own weapon identity and global index");
        var terms = new List<DamageComponentSnapshot> {
            new DamageComponentSnapshot(new DamageTerm(1, 8, 4, true) { Kind = DamageKind.Physical }, false, null),
            new DamageComponentSnapshot(new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Fire }, false, null)
        };
        var multiInput = new BetaInput("actor", "target", "sword", "turn", "multi", 16, 22, 28, 1, 8, 4, 19, 2,
            true, true, false, terms, "observed-existing-estimate/basic-primary-iteratives");
        var multi = BetaModel.Build(multiInput, "multi");
        Near(multi.Rows[0].Normal.Value.Mean, 12, "multiple dice normal hit mean");
        Near(multi.Rows[0].Critical.Value.Mean, 20.5, "extra fire dice do not multiply on critical");
        Near(multi.Rows[0].ExpectedRaw.Value, 9.6375, "multi-component expectation accounts for hit and criticals");
        Near(multi.Rows[0].MeanOnHit.Value, 12.85, "multi-component conditional mean");
        Check(PanelPresentation.DiceLines(multiInput) == "1D8+4 +\n1D6 (화염)", "damage components on distinct lines with join marker");
        terms.Clear(); Check(multiInput.Components.Count == 2, "input copies mutable component list");
        Near(PanelPresentation.TotalRaw(multi).Value, multi.Rows.Sum(r => r.ExpectedRaw.Value), "full basic attack sum includes every displayed row");
        Check(!PanelPresentation.TotalRaw(BetaModel.Build(Input(damage: false), "no-damage")).HasValue, "unknown total never becomes zero");
        float px, py;
        PanelPresentation.Place(2560, 1440, 820, 264, 1068, out px, out py);
        Check(px == 870 && py == 792, "screenshot-sized layout centers immediately above action bar");
        foreach (var size in new[] { new[] { 1280f, 720f }, new[] { 1920f, 1080f }, new[] { 3440f, 1440f } })
        {
            float width = Math.Min(820, size[0] - 12), height = size[1] * .65f, top = size[1] * .74f;
            PanelPresentation.Place(size[0], size[1], width, height, top, out px, out py);
            Check(px >= 0 && py >= 0 && px + width <= size[0] && py + height < top, "anchored panel fits common viewport");
        }
        var native = new ObservedPreviewCache();
        Check(ReferenceEquals(native.Read(input, 0), input), "no observed estimate uses basic model");
        native.Store(input, multiInput, 100);
        Check(ReferenceEquals(native.Read(input, 100), multiInput), "fresh matching game-created estimate used without replay");
        Check(ReferenceEquals(native.Read(input, 2101), input), "expired estimate cannot contaminate current preview");
        Check(ReferenceEquals(native.Read(input, 99), input), "observed estimate rejects clock regression");
        Check(native.Read(Input("changed"), 101).Signature == "changed", "changed state invalidates copied game estimate");
        Check(native.Read(Input(turn: "new-turn"), 101).Turn == "new-turn", "other turn cannot reuse estimate");
        Check(native.Read(Input(weapon: "other"), 101).Weapon == "other", "other weapon cannot reuse estimate");
        native.Clear(); Check(ReferenceEquals(native.Read(input, 101), input), "toggle/scene clears native estimate");
        bool rejected = false;
        try { native.Store(Input(weapon: "other"), multiInput, 100); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "cache refuses an observed estimate from another weapon");
        Check(!model.Context().Complete, "beta never certifies complete game conditions");
        Check(BetaModel.Build(Input(full: false), "single").Rows.Count == 1, "single attack remains single");
        Check(!BetaModel.Build(Input(damage: false), "unknown").Rows[0].ExpectedRaw.HasValue, "unknown damage is unavailable, not zero");
        Near(BetaModel.Build(Input(defense: true), "defense").Rows[0].ExpectedRaw.Value, 16.0875, "raw model never silently subtracts or assumes defenses");
        // Independent 400-pair attack/confirmation enumeration across thresholds.
        for (int ab = -2; ab <= 12; ab++) for (int ac = 8; ac <= 26; ac += 3)
        {
            int hitPairs = 0, critPairs = 0;
            for (int a = 1; a <= 20; a++) for (int confirm = 1; confirm <= 20; confirm++)
                if (a == 20 || (a != 1 && a + ab >= ac))
                { hitPairs++; if (a >= 19 && confirm + ab >= ac) critPairs++; }
            var m = BetaModel.Build(new BetaInput("a", "t", "w", "turn", "s", 1, ab, ac, 1, 6, 0, 19, 2, false, false, false), "oracle");
            Near(m.Rows[0].Hit, hitPairs / 400.0, "enumerated attack probability");
            Near(m.Rows[0].Crit, critPairs / 400.0, "enumerated confirmation probability");
        }
        var tracker = new BetaTracker();
        var shownHealth = FrozenDiagnosticJson.Capture(new Dictionary<string, object> { { "temporaryHp", 10 } });
        model.DisplayedHealth = shownHealth;
        tracker.Shown(model, 0);
        model.DisplayedHealth = FrozenDiagnosticJson.Capture(new Dictionary<string, object> { { "temporaryHp", 999 } });
        tracker.Begin("health-test", input, 0, true, 1);
        var frozenHealthComparison = tracker.Finish("health-test", "actor", "target", "sword", true, 22, 28, 1, 8, 15, 2);
        using (var doc = JsonDocument.Parse(DamageTrace.Json(DisplayedCombatEvidence.Capture(frozenHealthComparison))))
            Near(doc.RootElement.GetProperty("healthProjection").GetProperty("temporaryHp").GetInt32(), 10,
                "health evidence freezes at shown frame, not later refresh or attack completion");
        model.DisplayedHealth = null;
        tracker.Shown(model, 0); tracker.Begin("health-unknown", input, 0, true, 1);
        model.DisplayedHealth = shownHealth;
        var absentHealthComparison = tracker.Finish("health-unknown", "actor", "target", "sword", true, 22, 28, 1, 8, 15, 2);
        using (var doc = JsonDocument.Parse(DamageTrace.Json(DisplayedCombatEvidence.Capture(absentHealthComparison))))
            Check(doc.RootElement.GetProperty("healthProjection").ValueKind == JsonValueKind.Null,
                "missing shown health is not replaced by a later available snapshot");
        model.DisplayedHealth = null;

        Check(Finish(tracker) == null, "no displayed preview means no comparison");
        tracker.Shown(model, 0); tracker.Begin("attack", input, 0, true, 1);
        var equal = Finish(tracker);
        Check(equal.Status == BetaComparisonStatus.ComparedPartialModel && !equal.HasDifference && equal.ComparedFields.Count == 5,
            "deterministic fields match within partial model");
        Check(Finish(tracker) == null, "consume real attack only once");
        tracker.Shown(model, 0); tracker.Begin("attack", input, 0, true, 1);
        var mismatch = Finish(tracker, ab: 24, ac: 30, bonus: 17, count: 2);
        Check(mismatch.HasDifference && mismatch.Differences.Contains("AB") && mismatch.Differences.Contains("AC")
            && mismatch.Differences.Contains("WeaponBonus") && mismatch.Differences.Contains("DamageComponents"), "deterministic differences identified");
        tracker.Shown(model, 0); tracker.Begin("attack", Input("buff-changed"), 0, true, 1);
        var changedInput = Finish(tracker);
        Check(changedInput.Status == BetaComparisonStatus.InputsChanged, "changed model input is not called a mismatch");
        Check(changedInput.InputChanges.Contains("ContextSignature") && !changedInput.InputChanges.Contains("AB"), "opaque context change is distinct from numeric AB change");
        Check(changedInput.DisplayAgeAtBeginMs == 1 && changedInput.AttackDurationMs == 9, "display freshness and attack duration have separate clocks");
        var changedLog = new List<string>();
        var changedRecorder = new DiagnosticRecorder(changedLog.Add, () => 10, "changed-input-fixture") { Enabled = true };
        changedRecorder.RecordBetaComparison(changedInput, model.Context(), "attack");
        using (var changedJson = JsonDocument.Parse(changedLog.Single()))
        {
            Check(changedJson.RootElement.GetProperty("inputChanges").EnumerateArray().Any(v => v.GetString() == "ContextSignature"), "input rejection reason survives JSON serialization");
            Check(changedJson.RootElement.GetProperty("displayAgeAtBeginMs").GetInt64() == 1, "logged age describes attack start rather than finish");
        }
        tracker.Shown(model, 0); tracker.Begin("attack", input, 0, true, 2001);
        Check(Finish(tracker, now: 2010).Status == BetaComparisonStatus.PreviewExpired, "display freshness bounded");
        tracker.Shown(model, 0); tracker.Begin("attack", input, 0, true, 1);
        Check(Finish(tracker, now: 10002).Status == BetaComparisonStatus.PreviewExpired, "delayed completion expires");
        tracker.Shown(model, 100); tracker.Begin("attack", input, 0, true, 99);
        Check(Finish(tracker, now: 100).Status == BetaComparisonStatus.PreviewExpired, "clock regression expires preview");
        tracker.Shown(model, 0); tracker.Begin("attack", input, 0, false, 1);
        Check(Finish(tracker).Status == BetaComparisonStatus.AttackModeChanged, "single/full transition not called a bug");
        tracker.Shown(model, 0); tracker.Begin("attack", input, 4, true, 1);
        Check(Finish(tracker).Status == BetaComparisonStatus.UnmodeledAttack, "haste/extra attacks are not silently folded into a base row");
        tracker.Shown(model, 0); tracker.Begin("attack", input, 0, true, 1, "offhand");
        Check(Finish(tracker).Status == BetaComparisonStatus.PairChanged, "offhand or changed weapon not compared as main hand");
        tracker.Shown(model, 0); tracker.Begin("attack", Input(turn: "other-turn"), 0, true, 1);
        Check(Finish(tracker).Status == BetaComparisonStatus.PairChanged, "turn transition invalidates association");
        tracker.Shown(model, 0); tracker.Begin("attack", input, 0, true, 1);
        Check(tracker.Finish("attack", "actor", "redirected-target", "sword", true, 22, 28, 1, 8, 15, 10).Status == BetaComparisonStatus.PairChanged,
            "redirected target cannot be treated as unchanged");
        tracker.Shown(model, 0); tracker.Begin("attack", input, 0, true, 1); tracker.Invalidate();
        Check(Finish(tracker) == null, "UI disable/scene invalidation clears pending");
        tracker.Shown(model, 0); tracker.Begin("attack", input, 0, true, 1); tracker.Cancel("attack");
        Check(Finish(tracker) == null, "actual attack completion cleans abandoned pending");
        tracker.Shown(model, 0); tracker.Begin("attack", input, 0, true, 1);
        var noFields = Finish(tracker, rolled: false, rolls: null, sides: null, bonus: null, count: -1);
        Check(noFields.Status == BetaComparisonStatus.NoComparableFields && !noFields.HasDifference, "zero comparable fields is not a passing comparison");
        var lines = new List<string>();
        var recorder = new DiagnosticRecorder(lines.Add, () => 20, "beta-fixture") { Enabled = true };
        Check(recorder.RecordBetaPreview(model), "displayed model JSON recorded");
        var actual = new ActualAttackObservation(model.Context(0), 22, 28, true, true, hasWeaponAttack: true);
        Check(recorder.Observe("roll-1", actual, model.Id).Status == ComparisonStatus.BetaPreviewAssociated, "actual roll links to the displayed beta model");
        recorder.RecordBetaComparison(equal, model.Context(0), "roll-1");
        // This random/mitigated damage differs from ExpectedRaw; it never becomes
        // an expected-value mismatch or affects deterministic comparison status.
        recorder.RecordDamage("damage-1", "roll-1", model.Context(0), 4, 18, 4, "defense unsupported");
        Check(lines.Count == 4 && !equal.HasDifference, "random damage sample not compared with expectation");
        using (var doc = JsonDocument.Parse(lines[0]))
        {
            Check(doc.RootElement.GetProperty("quality").GetString() == "PartialEstimate", "beta scope explicit in report");
            Check(!doc.RootElement.GetProperty("fullConditionsVerified").GetBoolean() && !doc.RootElement.GetProperty("afterDefenseAvailable").GetBoolean(),
                "neither complete conditions nor actual mitigation is certified");
            Check(doc.RootElement.GetProperty("rows").GetArrayLength() == 4, "exact displayed basic rows persisted");
            Check(doc.RootElement.GetProperty("rows")[0].GetProperty("requiredD20").GetInt32() == 6, "displayed d20 requirement logged");
        }
        using (var doc = JsonDocument.Parse(lines[2]))
            Check(doc.RootElement.GetProperty("rollEventId").GetString() == "roll-1" && doc.RootElement.GetProperty("differentFields").GetArrayLength() == 0,
                "traceable partial-model comparison");
        foreach (var line in lines) using (JsonDocument.Parse(line)) { }
        var healthData = new Dictionary<string, object> { { "currentHp", 50L }, { "temporaryHp", 10 },
            { "expectedHpLoss", 2.0 }, { "expectedTemporaryHpLoss", 10.0 }, { "basis", "mean-state-hp-display" } };
        multi.DisplayedHealth = FrozenDiagnosticJson.Capture(healthData);
        healthData["temporaryHp"] = 999; // A later target change must not change the shown value.
        tracker.Shown(multi, 0); tracker.Begin("multi-attack", multiInput, 0, true, 1);
        var actualParts = new[] {
            multiInput.Components[0],
            new DamageComponentSnapshot(new DamageTerm(2, 6, 0, false) { Kind = DamageKind.Fire }, false, null)
        };
        var extraDifference = tracker.Finish("multi-attack", "actor", "target", "sword", true, 22, 28, 1, 8, 4, 2, 2, actualParts);
        Check(extraDifference.Differences.SequenceEqual(new[] { "Damage[2]" }), "extra damage component dice compared independently");
        recorder.RecordBetaPreview(multi);
        recorder.RecordBetaComparison(extraDifference, multi.Context(), "multi-roll");
        using (var doc = JsonDocument.Parse(lines[lines.Count - 2]))
        {
            Check(doc.RootElement.GetProperty("basis").GetString().StartsWith("observed-"), "copied estimate source explicit in log");
            Check(doc.RootElement.GetProperty("damageComponents").GetArrayLength() == 2, "all displayed dice logged");
            Near(doc.RootElement.GetProperty("healthProjection").GetProperty("temporaryHp").GetInt32(), 10, "immutable shown temporary HP retained");
            Near(doc.RootElement.GetProperty("rows")[0].GetProperty("meanOnHitRaw").GetDouble(), 12.85, "displayed conditional mean logged");
        }
        using (var doc = JsonDocument.Parse(lines.Last()))
            Check(doc.RootElement.GetProperty("displayedInputs").GetProperty("healthProjection").GetProperty("temporaryHp").GetInt32() == 10,
                "actual comparison includes the shown health evidence");
        using (var doc = JsonDocument.Parse(lines.Last()))
            Check(doc.RootElement.GetProperty("actualDamageComponents")[1].GetProperty("rolls").GetInt32() == 2,
                "all actual component dice logged for review");
        var manualDefense = new DefenseProfile { Complete = true, Source = "MANUAL SCENARIO" };
        manualDefense.Reduction[DamageKind.Physical] = 4;
        recorder.RecordBetaPreview(multi, manualDefense);
        using (var doc = JsonDocument.Parse(lines.Last()))
        {
            var row = doc.RootElement.GetProperty("rows")[0];
            Near(row.GetProperty("expectedRaw").GetDouble(), 9.6375, "manual DR preserves original raw expectation in log");
            Near(row.GetProperty("expectedManualScenario").GetDouble(), 6.6375, "manual DR expectation logged separately");
            Near(row.GetProperty("meanOnHitManualScenario").GetDouble(), 8.85, "conditional mean includes manual DR when explicitly selected");
            Check(doc.RootElement.GetProperty("manualScenario").GetBoolean() && !doc.RootElement.GetProperty("afterDefenseAvailable").GetBoolean(),
                "manual defense never certifies actual target defense");
        }
        recorder.RecordBetaPreview(flurry);
        using (var doc = JsonDocument.Parse(lines.Last()))
        {
            Check(doc.RootElement.GetProperty("rows").GetArrayLength() == 2, "both flurry attacks persisted in log");
            Check(doc.RootElement.GetProperty("attackCountSource").GetString() == "active-extra-attack-components"
                && doc.RootElement.GetProperty("attackCountReasons")[0].GetString() == "질풍격 +1", "extra-attack cause logged without hardcoding actor identity");
            Check(doc.RootElement.GetProperty("grip").GetString() == "ranged", "grip interpretation logged separately from attack bonus source");
        }
        Console.WriteLine("PASS: " + assertions + " read-only beta math/association/logging assertions (not in-game UI validation)");
    }
    public static void WriteExample(string path)
    {
        if (File.Exists(path)) throw new IOException("Refusing to overwrite an existing beta example");
        long now = 0;
        var log = new LocalDiagnosticLog(path);
        var recorder = new DiagnosticRecorder(log.Write, () => now, "beta-example-fixture") { Enabled = true };
        recorder.SetRuntimeMetadata(new Dictionary<string, string> { { "gameVersion", "FIXTURE, not a game run" } });
        var snapshot = BetaModel.Build(Input(), "beta-example");
        var tracker = new BetaTracker(); tracker.Shown(snapshot, now); recorder.RecordBetaPreview(snapshot);
        now = 1; tracker.Begin("actual-attack", snapshot.Input, 0, true, now);
        now = 2;
        var actual = new ActualAttackObservation(snapshot.Context(0), 24, 28, true, true, hasWeaponAttack: true);
        recorder.Observe("roll-example", actual, snapshot.Id);
        var difference = Finish(tracker, "actual-attack", now, ab: 24);
        recorder.RecordBetaComparison(difference, snapshot.Context(0), "roll-example");
        recorder.RecordDamage("damage-example", "roll-example", snapshot.Context(0), 4, 19, 4, "FIXTURE: mitigation unsupported; no sample-vs-mean comparison");
        Console.WriteLine("Wrote illustrative beta model/difference/actual fixture (not game validation): " + path);
    }
}

