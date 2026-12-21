using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CombatPreview;

static class NativeDefenseTests
{
    static int assertions;
    static void Check(bool ok, string why) { assertions++; if (!ok) throw new Exception(why); }
    static void Near(double actual, double expected, string why) { Check(Math.Abs(actual - expected) < 1e-9, why); }
    static BetaInput Input(DefenseProfile defense = null, string stamp = "off")
    { return new BetaInput("actor", "enemy", "weapon", "turn", stamp, 4, 7, 17, 1, 8, 6, 19, 2, true, true, true, defense: defense, modifierNotes: new[] { "fallback PA" }); }
    static void WeaponImmunityBypassReachesConfirmationAndDamage()
    {
        var profile = new DefenseProfile { Complete = true, CriticalImmune = true,
            WeaponCriticalThreats = CriticalThreatState.Suppressed };
        BetaInput Weapon(int count) => new BetaInput("actor", "target", "weapon", "turn", "critical-immunity", 5, 0, 11, 0, 1, 10,
            19, 2, count > 1, true, true, attackPenalties: new int[count], defense: profile)
            .WithConcealment(0, "visible");
        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(new D20Modifier { FactKey = "luck", Chance = 50, Rerolls = 1, TakeBest = true,
            SimpleAttackConsumption = true, ConsumeWhenApplied = true });

        var blocked = BetaModel.Build(Weapon(2).WithConfirmation(null).WithRollModel(rolls, "luck"), "blocked");
        Check(blocked.Rows.All(row => row.RollProbabilityAvailable), "immunity skips confirmation input and keeps attack rolls available");
        Near(blocked.Rows[0].Crit, 0, "early immunity prevents weapon critical confirmation");
        Near(blocked.Rows[1].Hit, .5625, "a blocked confirmation never consumes a surviving reroll");

        profile.CriticalImmunityBypassed = true;
        profile.WeaponCriticalThreats = CriticalThreatState.Allowed;
        var restored = BetaModel.Build(Weapon(2).WithConfirmation(0).WithRollModel(rolls, "luck"), "bypassed");
        Near(restored.Rows[0].Crit, .07875, "bypass reopens the first weapon confirmation");
        Near(restored.Rows[1].Hit, .559375, "reopened confirmation can spend the reroll before the next hit");
        Near(restored.Rows[0].AfterDefense.Expected, 7.0375, "bypass restores the weapon damage multiplier");

        var independent = BetaModel.Build(Weapon(1).WithConfirmation(0), "bypassed-health");
        var hp = BetaModel.ExactHealthLoss(new[] { independent }, 100, 10, out string reason);
        Check(hp.HasValue, "bypass reaches the exact weapon HP projection: " + reason);
        Near(hp.Value.Main, .5, "only an allowed critical reaches body HP");

        profile.WeaponCriticalThreats = CriticalThreatState.Suppressed;
        profile.CriticalDamageRule = CriticalDamageMode.Off;
        var forced = BetaModel.Build(Weapon(1).WithActionAttackFlags(true, true, true), "forced");
        Near(forced.Rows[0].Crit, 1, "the explicit automatic branch can confirm before the normal threat gate");
        Near(forced.Rows[0].AfterDefense.Expected, 10, "difficulty still blocks the extra damage from automatic confirmation");
        hp = BetaModel.ExactHealthLoss(new[] { forced }, 100, 10, out reason);
        Check(hp.HasValue, "forced confirmation reaches the damage-stage protection: " + reason);
        Near(hp.Value.Main, 0, "disabled critical damage cannot reach body HP after ten temporary HP");
    }

    static void ConsumableRerollsShareWeaponHealthDistribution()
    {
        var defense = new DefenseProfile { Complete = true, CriticalImmune = true };
        var rolls = new D20RollModel { ConsumesEffect = true };
        var modifier = new D20Modifier { FactKey = "luck", Chance = 50, Rerolls = 1, TakeBest = true,
            SimpleAttackConsumption = true, AttackOnlySource = true, ConsumeWhenApplied = true };
        rolls.Modifiers.Add(modifier);
        BetaInput Weapon(string id, int ab, int damage, params int[] penalties)
            => new BetaInput("actor", "target", id, "turn", id, 5, ab, 11, 0, 1, damage,
                19, 2, true, true, true, attackPenalties: penalties, defense: defense)
                .WithConcealment(0, "visible").WithConfirmation(null).WithRollModel(rolls, "luck");
        var two = BetaModel.Build(Weapon("sword", 0, 10, 0, 0), "two");
        Near(two.Rows[0].Hit, .625, "first swing can use the reroll");
        Near(two.Rows[1].Hit, .5625, "second swing depends on whether the reroll was spent");
        var hp = BetaModel.ExactHealthLoss(new[] { two }, 100, 10, out string reason, out string basis);
        Check(hp.HasValue, "known attack-only reroll reaches the weapon HP calculation: " + reason);
        Check(basis == "capped-ordered-reroll-attack-distribution", "health evidence identifies the reroll-aware distribution");
        Near(hp.Value.Main, 3.4375, "body HP uses the two-hit probability rather than multiplying marginal chances");
        Near(hp.Value.Temporary, 8.4375, "temporary HP uses the probability of at least one hit");

        var late = BetaModel.Build(Weapon("axe", 5, 20, 0).WithPlannedAttacks(new[] { 0 }, new[] { 1 }, groupCount: 2), "late");
        var early = BetaModel.Build(Weapon("sword", 0, 10, 0).WithPlannedAttacks(new[] { 0 }, new[] { 0 }, groupCount: 2), "early");
        var interleaved = BetaModel.BuildSequence(new[] { late, early });
        hp = BetaModel.ExactHealthLoss(interleaved, 100, 15, out reason);
        Check(hp.HasValue, "native strike positions reach the shared weapon HP calculation: " + reason);
        Near(hp.Value.Main, 8.90625, "different weapons use the native strike order rather than the displayed group order");
        Near(hp.Value.Temporary, 13.28125, "the two weapons share one temporary HP budget");

        modifier.Chance = 100;
        modifier.ConsumeWhenApplied = false;
        modifier.ConsumeOn20 = true;
        var onTwenty = BetaModel.Build(Weapon("sword", 0, 10, 0, 0), "on-twenty");
        Near(onTwenty.Rows[0].Hit, .75, "the first swing takes the best of two");
        Near(onTwenty.Rows[1].Hit, .725625, "only the kept 20 changes the next weapon attack");
        hp = BetaModel.ExactHealthLoss(new[] { onTwenty }, 100, 10, out reason);
        Check(hp.HasValue, "weapon HP uses the kept-result lifecycle: " + reason);
        Near(hp.Value.Main, 5.38125, "weapon HP uses the joint distribution after only a 20 spends the effect");
        Near(hp.Value.Temporary, 9.375, "weapon temporary HP shares the same distribution");

        var lastingLuck = new D20Modifier { FactKey = "lasting", Rerolls = 1, TakeBest = true };
        rolls.Modifiers.Insert(0, lastingLuck);
        var stacked = BetaModel.Build(Weapon("sword", 0, 10, 0, 0), "stacked");
        Near(stacked.Rows[0].Hit, .875, "two favorable sources add rerolls while the consumable remains");
        Near(stacked.Rows[1].Hit, .857171875, "the lasting source remains after the consumable is removed");
        Near(stacked.Rows[1].HitAcOnly, .857171875, "the attack row uses the depleted modifier set as well");
        hp = BetaModel.ExactHealthLoss(new[] { stacked }, 100, 10, out reason);
        Check(hp.HasValue, "weapon health reads the actual consumable source even when it is not the first modifier: " + reason);
        Near(hp.Value.Main, 7.47796875, "weapon body HP uses both reroll sources");
        Near(hp.Value.Temporary, 9.84375, "weapon temporary HP uses the coupled result");
        rolls.Modifiers.Remove(lastingLuck);

        modifier.AttackOnlySource = false;
        var unknown = BetaModel.Build(Weapon("sword", 0, 10, 0, 0), "unknown");
        Check(!BetaModel.ExactHealthLoss(new[] { unknown }, 100, 10, out reason).HasValue
            && reason == "weapon-health-reroll-order-or-source", "unverified consumption still falls back with a reason");
    }

    static void OrdinaryWeaponAndSpellAttacksShareMirrorState()
    {
        var defense = new DefenseProfile { Complete = true, CriticalImmune = true };
        BetaInput Input(string weapon, params int[] attacks) => new BetaInput("archer", "target", weapon, "turn",
            weapon, 6, 0, 11, 0, 1, 10, 20, 2, true, true, true, attackPenalties: attacks, defense: defense)
            .WithConcealment(0, weapon, mirrorImages: 1);

        var weapon = BetaModel.Build(Input("bow", 0, 0), "bow");
        Near(weapon.Rows[0].Hit, .25, "the first ordinary attack can hit the body or the image");
        Near(weapon.Rows[1].Hit, .375, "earlier misses and diverted hits can remove the image");
        Near(weapon.Rows.Sum(row => row.AfterDefense.Expected), 6.25, "both weapon damage rows use the ordered body-hit chances");

        var health = BetaModel.ExactHealthLoss(new[] { weapon }, 20, 9, out string reason, out string basis);
        Check(health.HasValue && basis == "capped-ordered-images-attack-distribution",
            "ordinary weapon mirror branches reach exact health: " + reason);
        Near(health.Value.Temporary, 5.0625, "temporary HP is consumed in any branch that lands a blow");
        Near(health.Value.Main, 1.1875, "the body distribution preserves whether one or both blows land");

        var packet = new SpellRollPart { Kind = DamageKind.Fire, Sides = 1, Bonus = 10 };
        var spell = SpellSequenceMath.Compute(new[] { packet }, 2, .5, 1, 1, 20, 9, images: 1, nearMiss: .25);
        Near(spell.ExpectedDamage, weapon.Rows.Sum(row => row.AfterDefense.Expected), "ordinary spell and weapon share a mirror transition");
        Near(spell.TemporaryHpLoss, health.Value.Temporary, "spell temporary HP uses the same branch probabilities");
        Near(spell.HpLoss, health.Value.Main, "spell body HP uses the same branch probabilities");

        var late = BetaModel.Build(Input("late", 0).WithPlannedAttacks(new[] { 0 }, new[] { 1 }, groupCount: 2), "late");
        var early = BetaModel.Build(Input("early", 0).WithPlannedAttacks(new[] { 0 }, new[] { 0 }, groupCount: 2), "early");
        var ordered = BetaModel.BuildSequence(new[] { late, early });
        Near(ordered[0].Rows[0].Hit, .375, "a weapon displayed first takes the second native position");
        Near(ordered[1].Rows[0].Hit, .25, "the early native position sees the initial image");
        Check(BetaModel.ExactHealthLoss(ordered, 20, 9, out _).HasValue, "native group order reaches HP");
        var unproven = BetaModel.BuildSequence(new[] { BetaModel.Build(Input("unproven", 0), "unproven"), early });
        Check(!BetaModel.ExactHealthLoss(unproven, 20, 9, out reason).HasValue && reason == "weapon-health-image-order-unknown",
            "unknown weapon group order cannot produce exact mirror HP");
        var unknownVisibility = BetaModel.Build(Input("hidden", 0).WithConcealment(null, "hidden", mirrorImages: 1), "hidden");
        Check(!BetaModel.ExactHealthLoss(new[] { unknownVisibility }, 20, 9, out reason).HasValue &&
            reason == "weapon-health-image-visibility-unknown", "unknown concealment cannot be treated as a known mirror split");

        defense.OrderedPhysicalSourcesKnown = true;
        defense.PhysicalPool = (6, 6);
        defense.PhysicalSequenceSources.Add((0, 6, 6));
        var protectedWeapon = BetaModel.Build(Input("protected", 0, 0), "protected");
        var protectedHealth = BetaModel.ExactHealthLoss(new[] { protectedWeapon }, 20, 9, out reason);
        Check(protectedHealth.HasValue, "the mirror state also reaches the physical protection pool: " + reason);
        packet.Protections = new[] { new SpellProtection { Order = 0, Remaining = 6, PerHit = 6 } };
        var protectedSpell = SpellSequenceMath.Compute(new[] { packet }, 2, .5, 1, 1, 20, 9, images: 1, nearMiss: .25);
        Near(protectedSpell.ExpectedDamage, 2.875, "only a body hit spends a protection pool");
        Near(protectedHealth.Value.Temporary, protectedSpell.TemporaryHpLoss, "both protected projections preserve temporary HP branches");
        Near(protectedHealth.Value.Main, protectedSpell.HpLoss, "both protected projections preserve later body loss");

        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(new D20Modifier { FactKey = "once", Chance = 50, Rerolls = 1, TakeBest = true,
            SimpleAttackConsumption = true, AttackOnlySource = true, ConsumeWhenApplied = true });
        var marked = BetaModel.Build(Input("marked", 0, 0).WithConcealment(.2, "marked", mirrorImages: 1)
            .WithRollModel(rolls, "once").WithMark(new FirstHitMark { Id = "mark", Damage = new DamageComponentSnapshot(new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Divine }, false, null) }), "marked");
        var mark = FirstHitProjection.Read(new[] { marked });
        Check(mark.Known, "the first-body-hit mark can use the ordered mirror and reroll state");
        Near(mark.MissAll, .48, "concealment, misses and diversion retain the correct probability of an unspent mark");
        Near(mark.ExpectedAfter, 1.82, "only the first body hit applies the mark");
        var markedLoss = BetaModel.ExactHealthLoss(new[] { marked }, 20, 9, out reason, out _, mark);
        Check(markedLoss.HasValue, "marked mirror branches and the physical pool reach exact HP: " + reason);
        Near(markedLoss.Value.Temporary, 3.905, "the first-hit die and physical pool determine temporary HP on each branch");
        Near(markedLoss.Value.Main, .545, "the mark and later hits reach body HP at the enumerated rate");
        Near(marked.Rows.Sum(row => row.AfterDefense.Expected) + mark.ExpectedAfter, 4.45,
            "weapon damage rows and the one-time mark agree with the full distribution");
    }

    static void MirrorImagesAndWeaponRerollsShareStrikeState()
    {
        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(new D20Modifier { FactKey = "once", Chance = 50, Rerolls = 1, TakeBest = true,
            SimpleAttackConsumption = true, AttackOnlySource = true, ConsumeWhenApplied = true });
        var plain = new DefenseProfile { Complete = true };
        var shield = new DefenseProfile { Complete = true, OrderedPhysicalSourcesKnown = true, PhysicalPool = (6, 6) };
        shield.PhysicalSequenceSources.Add((0, 6, 6));
        BetaInput Weapon(DefenseProfile defense) => new BetaInput("actor", "target", "weapon", "turn", "image-reroll",
            5, 0, 11, 0, 1, 10, 19, 2, true, true, true, attackPenalties: new[] { 0, 0 }, defense: defense)
            .WithConcealment(.2, "blur-and-image", 1).WithRollModel(rolls, "once").WithActionAttackFlags(false, false, true);

        foreach (var (defense, firstDamage, secondDamage, main, temporary) in new[] {
            (plain, 3.08, 3.964, 1.844, 5.2), (shield, 1.58, 2.344, .884, 3.04) })
        {
            var sequence = BetaModel.Build(Weapon(defense), "images-with-reroll");
            Check(sequence.Rows.All(row => row.RollProbabilityAvailable && row.AfterDefense.Available
                && !row.AfterDefense.Approximate), "known mirror and reroll state reaches displayed damage");
            Near(sequence.Rows[0].Hit, .25, "one image halves first body-hit odds after concealment");
            Near(sequence.Rows[1].Hit, .325, "prior attacks consume images and rerolls on correlated branches");
            Near(sequence.Rows[0].Crit, .058, "redirected critical threats do not damage the target");
            Near(sequence.Rows[1].Crit, .0714, "the next critical chance shares both remaining states");
            Near(sequence.Rows[0].MirrorImageConsumed, .425, "near misses also consume an image");
            Near(sequence.Rows[1].MirrorImageConsumed, .24, "concealment and image count affect the next removal");
            Near(sequence.Rows[0].AfterDefense.Expected, firstDamage, "first-hit damage accounts for the same image split");
            Near(sequence.Rows[1].AfterDefense.Expected, secondDamage, "second-hit damage accounts for image and defense consumption");
            var hp = BetaModel.ExactHealthLoss(new[] { sequence }, 100, 10, out string reason, out string basis);
            Check(hp.HasValue && basis == "capped-ordered-reroll-images-attack-distribution", "joint image path reaches HP: " + reason);
            Near(hp.Value.Main, main, "a redirected hit cannot consume the target shield or body HP");
            Near(hp.Value.Temporary, temporary, "temporary HP uses the same image branches as displayed damage");
        }

        var eligible = BetaModel.Build(Weapon(shield)
            .WithPlannedAttacks(new[] { 0, 0 }, new[] { 0, 2 }, groupCount: 2), "eligible");
        var ordinary = BetaModel.Build(Weapon(shield).WithRollModel(null, "ordinary")
            .WithPlannedAttacks(new[] { 0 }, new[] { 1 }, groupCount: 2), "ordinary");
        var grouped = BetaModel.BuildSequence(new[] { ordinary, eligible });
        Near(grouped[0].Rows[0].Hit, .285, "a different weapon inherits the image state but cannot consume this reroll");
        Near(grouped[1].Rows[1].Hit, .379, "the third strike keeps the image and reroll state from both earlier strikes");
        var combined = BetaModel.ExactHealthLoss(grouped, 100, 10, out string combinedReason);
        Check(combined.HasValue, "interleaved native positions reach exact HP: " + combinedReason);
        Near(combined.Value.Main, 2.28672, "interleaved weapon groups do not treat the image count as independent of damage");
        Near(combined.Value.Temporary, 4.66808, "interleaved attacks share the same temporary HP");

        rolls.Modifiers[0].AttackOnlySource = false;
        var unknown = BetaModel.Build(Weapon(plain), "unknown-image-reroll");
        Check(!unknown.Rows[1].RollProbabilityAvailable
            && !BetaModel.ExactHealthLoss(new[] { unknown }, 100, 10, out _).HasValue,
            "unknown reroll consumption does not get a fabricated joint result");
    }

    static void FirstHitMarkUsesTheWeaponRerollSequence()
    {
        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(new D20Modifier { FactKey = "once", Chance = 50, Rerolls = 1, TakeBest = true,
            SimpleAttackConsumption = true, AttackOnlySource = true, ConsumeWhenApplied = true });
        var mark = new FirstHitMark { Id = "mark", Damage = new DamageComponentSnapshot(new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Divine }, false, null) };
        var defense = new DefenseProfile { Complete = true, CriticalImmune = true };
        BetaInput Weapon(DefenseProfile profile, int bonus = 0, int count = 2, FirstHitMark firstHit = null)
            => new BetaInput("actor", "target", "weapon", "turn", "mark-reroll", 5, bonus, 11, 0, 1, 10,
                19, 2, true, true, true, attackPenalties: new int[count], defense: profile)
                .WithConcealment(0, "visible").WithConfirmation(null).WithRollModel(rolls, "once").WithMark(firstHit ?? mark);
        var unprotected = BetaModel.Build(Weapon(defense), "unprotected");
        var projection = FirstHitProjection.Read(new[] { unprotected });
        Check(projection.Known, "a recognized mark can fire with a consumable attack-only reroll");
        Near(projection.MissAll, .15625, "the first miss can spend the reroll rather than grant two independent chances");
        Near(projection.ExpectedAfter, 2.953125, "the display adds one d6 in sequences with at least one hit");
        var hp = BetaModel.ExactHealthLoss(new[] { unprotected }, 100, 12, out string reason);
        Check(hp.HasValue, "the reroll-aware first hit mark reaches the health calculation: " + reason);
        Near(hp.Value.Main, 4.786458333333333, "only landed branches add the mark before splitting body HP");
        Near(hp.Value.Temporary, 10.041666666666666, "the first hit mark and weapon use a shared temporary HP balance");

        var otherDie = BetaModel.Build(Weapon(defense, firstHit: new FirstHitMark { Id = "mark", Damage = new DamageComponentSnapshot(new DamageTerm(1, 4, 0, false) { Kind = DamageKind.Divine }, false, null) }), "mark-d4");
        var otherProjection = FirstHitProjection.Read(new[] { otherDie });
        Near(otherProjection.ExpectedAfter, 2.109375, "the mark expectation uses the configured die size");
        Check((int)otherProjection.Mark.Data()["sides"] == 4 && unprotected.Input.Signature != otherDie.Input.Signature,
            "mark die size reaches both diagnostics and snapshot identity");
        hp = BetaModel.ExactHealthLoss(new[] { otherDie }, 100, 12, out reason);
        Check(hp.HasValue, "configured die size reaches the health calculation: " + reason);
        Near(hp.Value.Main + hp.Value.Temporary, 13.984375, "the HP distribution includes the configured one-time damage");
        Check(!FirstHitProjection.Read(new[] { unprotected, otherDie }).Known, "different versions of a mark are not shared");

        var early = BetaModel.Build(Weapon(defense, count: 1)
            .WithPlannedAttacks(new[] { 0 }, new[] { 0 }, groupCount: 2), "early");
        var late = BetaModel.Build(Weapon(defense, bonus: 5, count: 1)
            .WithPlannedAttacks(new[] { 0 }, new[] { 1 }, groupCount: 2), "late");
        var reordered = BetaModel.BuildSequence(new[] { late, early });
        Near(FirstHitProjection.Read(reordered).MissAll, .0703125, "first-hit odds use actual attack positions across weapon groups");

        var immune = new DefenseProfile { Complete = true, CriticalImmune = true };
        immune.Immunities.Add(DamageKind.Physical);
        var markOnly = BetaModel.Build(Weapon(immune), "weapon-immune");
        hp = BetaModel.ExactHealthLoss(new[] { markOnly }, 100, 3, out reason);
        Check(hp.HasValue, "a successful attack can trigger the mark with zero base damage: " + reason);
        Near(hp.Value.Main, .84375, "zero weapon damage on a hit still lets a large mark roll reach body HP");
        Near(hp.Value.Temporary, 2.109375, "zero base damage and an outright miss remain distinct");

        immune.Immunities.Add(DamageKind.Divine);
        var whollyImmune = BetaModel.Build(Weapon(immune), "mark-immune");
        projection = FirstHitProjection.Read(new[] { whollyImmune });
        Check(projection.Known && projection.Immune, "immunity blocks divine damage without changing mark activation");
        Near(projection.ExpectedAfter, 0, "immunity suppresses the mark contribution");
        hp = BetaModel.ExactHealthLoss(new[] { whollyImmune }, 100, 3, out reason);
        Check(hp.HasValue && hp.Value.Main == 0 && hp.Value.Temporary == 0, "known immunity reaches exact HP");

        var shield = new DefenseProfile { Complete = true, CriticalImmune = true,
            OrderedPhysicalSourcesKnown = true, OrderedEnergySourcesKnown = true, PhysicalPool = (6, 6) };
        shield.PhysicalSequenceSources.Add((0, 6, 6));
        SupportedCombatRules.AddEnergyResistance(shield, DamageKind.Fire, 9, 1, remainingPool: 9);
        var protectedAttack = BetaModel.Build(Weapon(shield), "protected");
        hp = BetaModel.ExactHealthLoss(new[] { protectedAttack }, 100, 10, out reason);
        Check(hp.HasValue, "an independent protection pool does not consume the divine mark: " + reason);
        Near(hp.Value.Main, 2.578125, "protected weapon and mark have a single correlated body HP result");
        Near(hp.Value.Temporary, 7.1875, "the divine roll and weapon damage share temporary HP after reduction");
        Near(hp.Value.Main + hp.Value.Temporary,
            protectedAttack.Rows.Sum(row => row.AfterDefense.Expected) + FirstHitProjection.Read(new[] { protectedAttack }).ExpectedAfter,
            "the aggregate damage shown in the panel matches the protected HP distribution");

        SupportedCombatRules.AddEnergyResistance(shield, DamageKind.Divine, 6, 2, remainingPool: 6);
        var sharedDivine = BetaModel.Build(Weapon(shield), "shared-divine");
        Check(!FirstHitProjection.Read(new[] { sharedDivine }).Known, "divine absorption needs its own applied damage distribution");
        Check(sharedDivine.Rows.All(row => row.RollProbabilityAvailable && row.AfterDefense.Available),
            "unknown mark protection keeps the supported weapon damage");
        Check(!BetaModel.ExactHealthLoss(new[] { sharedDivine }, 100, 10, out reason).HasValue
            && reason == "weapon-health-reroll-and-first-hit-mark", "unsupported mark defense retains a specific reason");
    }

    static void IndependentWeaponEffectsReachDefenseAndHealth()
    {
        var rolls = new D20RollModel { ConsumesEffect = true };
        foreach (string key in new[] { "first-effect", "second-effect" })
            rolls.Modifiers.Add(new D20Modifier { FactKey = key, Chance = 50, Rerolls = 1, TakeBest = true,
                SimpleAttackConsumption = true, AttackOnlySource = true, ConsumeWhenApplied = true });
        var shield = new DefenseProfile { Complete = true, CriticalImmune = true, OrderedPhysicalSourcesKnown = true,
            PhysicalPool = (6, 6) };
        shield.PhysicalSequenceSources.Add((0, 6, 6));
        BetaInput Weapon(string id, D20RollModel each, int[] penalties, DefenseProfile defense = null)
            => new BetaInput("actor", "target", id, "turn", id, 5, 0, 11, 0, 1, 10,
                20, 2, true, true, true, attackPenalties: penalties, defense: defense ?? shield)
                .WithConfirmation(null).WithConcealment(0, "visible").WithRollModel(each, "both");

        var snapshot = BetaModel.Build(Weapon("sword", rolls, new[] { 0, 0 }), "joint");
        Near(snapshot.Rows[0].Hit, .71875, "initial weapon attack reads both active effects");
        Near(snapshot.Rows[1].Hit, .6171875, "the next weapon attack reads each remaining effect");
        Near(BetaModel.WeaponAllMissProbability(new[] { snapshot }) ?? -1, .09765625,
            "the first-hit trigger uses the same weapon lifecycle");
        var hp = BetaModel.ExactHealthLoss(new[] { snapshot }, 100, 10, out string reason);
        Check(hp.HasValue, "multiple effects and a physical pool reach exact weapon HP: " + reason);
        Near(hp.Value.Main, 1.734375, "body loss uses the joint damage and shield distribution");
        Near(hp.Value.Temporary, 6.2109375, "temporary HP uses the same shield distribution");
        Near(snapshot.Rows.Sum(row => row.AfterDefense.Expected), 7.9453125, "displayed damage uses the same joint shield calculation");

        var plain = BetaModel.Build(Weapon("sword", rolls, new[] { 0, 0 },
            new DefenseProfile { Complete = true, CriticalImmune = true }), "no-shield");
        Check(plain.Rows.All(row => row.AfterDefense.Available && row.ExpectedRaw.HasValue),
            "tracked effects retain damage rows without requiring a shield recomputation");
        hp = BetaModel.ExactHealthLoss(new[] { plain }, 100, 10, out reason);
        Check(hp.HasValue, "unshielded weapon health keeps the multiple-effect state: " + reason);
        Near(hp.Value.Main, 4.3359375, "both unshielded strikes can reach body HP");

        var laterRolls = new D20RollModel { ConsumesEffect = true };
        laterRolls.Modifiers.Add(rolls.Modifiers[1]);
        var later = BetaModel.Build(Weapon("axe", laterRolls, new[] { 0 }).WithPlannedAttacks(new[] { 0 }, new[] { 1 }, groupCount: 2), "later");
        var earlier = BetaModel.Build(Weapon("sword", rolls, new[] { 0 }).WithPlannedAttacks(new[] { 0 }, new[] { 0 }, groupCount: 2), "earlier");
        var paired = BetaModel.BuildSequence(new[] { later, earlier });
        Near(paired[0].Rows[0].Hit, .5625, "different weapon views share the effect by instance and native strike order");
        Check(BetaModel.ExactHealthLoss(paired, 100, 10, out reason).HasValue,
            "native interleaved strikes retain the common health distribution: " + reason);

        var ranked = new D20RollModel { ConsumesEffect = true };
        ranked.Modifiers.Add(new D20Modifier { FactKey = "two-attack-charges", Charges = 2, Rerolls = 1,
            SimpleAttackConsumption = true, AttackOnlySource = true, ConsumeWhenApplied = true });
        var rankedAttacks = BetaModel.Build(Weapon("sword", ranked, new[] { 0, 0, 0 },
            new DefenseProfile { Complete = true, CriticalImmune = true }), "ranked");
        Near(rankedAttacks.Rows[1].Hit, .25, "the second weapon roll still has an attack-only charge");
        Near(rankedAttacks.Rows[2].Hit, .5, "the third weapon roll has no charges left");
        hp = BetaModel.ExactHealthLoss(new[] { rankedAttacks }, 100, 10, out reason);
        Check(hp.HasValue, "attack-only rank changes reach the shared weapon health calculation: " + reason);
        Near(hp.Value.Main, 2.8125, "the contribution above temporary HP uses all three ranked strikes");
    }

    static void WeaponRerollsAndProtectionShareStrikeOrder()
    {
        var rolls = new D20RollModel { ConsumesEffect = true };
        rolls.Modifiers.Add(new D20Modifier { FactKey = "once", Chance = 50, Rerolls = 1, TakeBest = true,
            SimpleAttackConsumption = true, AttackOnlySource = true, ConsumeWhenApplied = true });
        var physical = new DefenseProfile { Complete = true, CriticalImmune = true, OrderedPhysicalSourcesKnown = true,
            PhysicalPool = (6, 6) };
        physical.PhysicalSequenceSources.Add((0, 6, 6));
        var energy = new DefenseProfile { Complete = true, CriticalImmune = true,
            OrderedPhysicalSourcesKnown = true, OrderedEnergySourcesKnown = true };
        SupportedCombatRules.AddEnergyResistance(energy, DamageKind.Fire, 6, 0, remainingPool: 6);
        var clustered = new DefenseProfile { Complete = true, CriticalImmune = true,
            ClusteredStart = ClusteredAttackKind.Ranged, ClusteredWeapon = ClusteredAttackKind.Ranged };
        clustered.Reduction[DamageKind.Physical] = 6;
        BetaInput Weapon(DefenseProfile defense, DamageKind kind, string id, int count)
        {
            var term = new DamageTerm(0, 1, 10, true) { Kind = kind };
            return new BetaInput("actor", "target", id, "turn", id, 5, 0, 11, 0, 1, 0, 19, 2, true, true, true,
                new[] { new DamageComponentSnapshot(term, false, null) }, attackPenalties: new int[count], defense: defense)
                .WithConcealment(0, "visible").WithConfirmation(null).WithRollModel(rolls, "once");
        }

        foreach (var (defense, kind) in new[] { (physical, DamageKind.Physical), (energy, DamageKind.Fire), (clustered, DamageKind.Physical) })
        {
            var sequence = BetaModel.Build(Weapon(defense, kind, "weapon", 2), "protected");
            Check(sequence.Rows.All(row => row.AfterDefense.Available && !row.AfterDefense.Approximate
                && row.AfterDefense.Reason == "readonly-ordered-reroll-defense-sequence"), "the displayed rows consume the joint roll and defense results");
            Near(sequence.Rows[0].AfterDefense.Expected, 2.5, "the first hit spends up to six protection");
            Near(sequence.Rows[1].AfterDefense.Expected, 4.3125, "second damage follows the hit and reroll consumption from the same first branch");
            Near(sequence.Rows[1].AfterDefense.Normal.Mean, 4.3125 / .5625, "normal-hit damage is conditional on the second hit");
            var hp = BetaModel.ExactHealthLoss(new[] { sequence }, 100, 10, out string reason, out string basis);
            Check(hp.HasValue && basis == "capped-ordered-reroll-defense-attack-distribution", "joint state reaches HP: " + reason);
            Near(hp.Value.Main, 1.375, "both hits reach body HP in 34.375% of sequences");
            Near(hp.Value.Temporary, 5.4375, "one and two-hit sequences consume different amounts of temporary HP");
            Near(hp.Value.Main + hp.Value.Temporary, sequence.Rows.Sum(row => row.AfterDefense.Expected),
                "expected uncapped HP loss agrees with displayed expected damage");
        }

        foreach (var (defense, kind) in new[] { (physical, DamageKind.Physical), (energy, DamageKind.Fire), (clustered, DamageKind.Physical) })
        {
            var sequence = BetaModel.Build(Weapon(defense, kind, "volley", 2).WithManyshot(), "protected-volley");
            Near(sequence.Rows[0].Hit, .625, "two arrows share the same attack roll and its one-use reroll");
            Near(sequence.Rows[0].AfterDefense.Expected, 8.75, "the second arrow uses the pool left by the first arrow");
            Near(sequence.Rows[1].AfterDefense.Expected, 4.3125, "the later attack uses the defense and reroll left by the pair");
            var hp = BetaModel.ExactHealthLoss(new[] { sequence }, 100, 10, out string reason);
            Check(hp.HasValue, "the protected volley reaches the joint HP distribution: " + reason);
            Near(hp.Value.Temporary, 7.125, "the shared hit applies both arrows before carrying temporary HP to the next attack");
            Near(hp.Value.Main, 5.9375, "both arrows and the later attack share the same damage and HP distribution");
        }

        var late = BetaModel.Build(Weapon(energy, DamageKind.Fire, "late", 1)
            .WithPlannedAttacks(new[] { 0 }, new[] { 1 }, groupCount: 2), "late");
        var early = BetaModel.Build(Weapon(energy, DamageKind.Fire, "early", 1)
            .WithPlannedAttacks(new[] { 0 }, new[] { 0 }, groupCount: 2), "early");
        var interleaved = BetaModel.BuildSequence(new[] { late, early });
        Near(interleaved[0].Rows[0].AfterDefense.Expected, 4.3125, "the second weapon receives the consumed state even if displayed first");
        Near(interleaved[1].Rows[0].AfterDefense.Expected, 2.5, "the first weapon gets the untouched protection state");
        var capped = BetaModel.ExactHealthLoss(interleaved, 2, 5, out string capReason);
        Check(capped.HasValue, "native positions preserve joint protection at a low HP cap: " + capReason);
        Near(capped.Value.Main, .6875, "body loss is capped within each branch");
        Near(capped.Value.Temporary, 3.71875, "temporary HP is consumed from the same capped outcomes");

        physical.CriticalImmune = false;
        var obscured = BetaModel.Build(Weapon(physical, DamageKind.Physical, "obscured", 2)
            .WithConcealment(.2, "obscured").WithActionAttackFlags(false, false, true), "obscured");
        Near(obscured.Rows[0].Hit, .5, "concealment gates the first roll");
        Near(obscured.Rows[0].Crit, .116, "a confirmed threat uses the first roll's critical branch");
        Near(obscured.Rows[1].Hit, .46, "concealment can leave the reroll for the next attack");
        Near(obscured.Rows[1].Crit, .1016, "next critical chance follows the reroll state");
        Near(obscured.Rows[0].AfterDefense.Expected, 3.16, "critical and ordinary outcomes spend the same initial shield");
        Near(obscured.Rows[1].AfterDefense.Expected, 4.176, "critical damage uses the correct shield remainder");
        var obscuredHp = BetaModel.ExactHealthLoss(new[] { obscured }, 100, 10, out string obscuredReason);
        Check(obscuredHp.HasValue, "concealment and criticals reach the protected HP distribution: " + obscuredReason);
        Near(obscuredHp.Value.Main, 2.336, "body loss uses ordered normal and critical branches");
        Near(obscuredHp.Value.Temporary, 5, "temporary HP uses the same protected critical branches");

        physical.CriticalImmune = true;
        physical.OrderedPhysicalSourcesKnown = false;
        var unresolved = BetaModel.Build(Weapon(physical, DamageKind.Physical, "unknown", 2), "unknown-protection");
        Check(unresolved.Rows.All(row => row.RollProbabilityAvailable && row.AfterDefense.Available && row.AfterDefense.Approximate
            && !string.IsNullOrEmpty(row.AfterDefense.ApproximationAssumptions)), "unknown protection order preserves partial damage and its reason");
        Check(!BetaModel.ExactHealthLoss(new[] { unresolved }, 100, 10, out string fallbackReason).HasValue
            && fallbackReason == "weapon-health-reroll-defense-order-or-source", "unknown protection must explain why exact health is unavailable");
    }

    static void WeakCriticalsScaleDiceAndBonusesSeparately()
    {
        var defense = new DefenseProfile { Complete = true, CriticalDamageRule = CriticalDamageMode.Weak };
        var term = new DamageTerm(1, 6, 4, true) { Kind = DamageKind.Physical };
        var critical = MitigationMath.Calculate(new[] { term }, 2, 1, 1, defense);
        Near(critical.Normal.Mean, 7.5, "ordinary damage has one set of dice and one flat bonus");
        Near(critical.Critical.Mean, 11, "weak critical multiplies the dice but not a positive flat bonus");
        Check(critical.Critical.Min == 6 && critical.Critical.Max == 16, "weak critical weapon damage is 2d6+4");

        var input = new BetaInput("actor", "target", "weapon", "turn", "weak-critical", 5, 0, 11, 1, 6, 4,
            19, 2, false, true, true, defense: defense).WithActionAttackFlags(true, true, true);
        var preview = BetaModel.Build(input, "weak-damage");
        Near(preview.Rows[0].AfterDefense.Expected, 11, "weapon display uses the separated multipliers");
        var hp = BetaModel.ExactHealthLoss(new[] { preview }, 100, 7, out string reason);
        Check(hp.HasValue, "weak critical weapon HP distribution: " + reason);
        Near(hp.Value.Main, 4 + 1.0 / 36, "weak critical HP loss includes the possible roll beneath temporary HP");
        Near(hp.Value.Temporary, 7 - 1.0 / 36, "temporary HP follows the same weak critical dice");

        term.Bonus = -1;
        Near(MitigationMath.Calculate(new[] { term }, 2, 1, 1, defense).Critical.Mean, 5 + 1.0 / 36,
            "weak critical still multiplies a negative flat bonus");
        defense.CriticalDamageRule = CriticalDamageMode.Off;
        Near(MitigationMath.Calculate(new[] { term }, 2, 1, 1, defense).Critical.Mean, 2,
            "a forced critical on Off keeps base dice and can still multiply a negative flat bonus");
        term.Bonus = 4;
        Near(MitigationMath.Calculate(new[] { term }, 2, 1, 1, defense).Critical.Mean, 7.5,
            "a forced critical on Off keeps base dice and a positive flat bonus");
    }

    static void GhostWeaponDefenseUsesPrimaryRealityForTheBundle()
    {
        var physical = new DamageTerm(0, 1, 12, true) { Kind = DamageKind.Physical, PrimaryWeaponDamage = true, EnhancementTotal = 1 };
        var fire = new DamageTerm(0, 1, 10, false) { Kind = DamageKind.Fire, Reality = SupportedCombatRules.GhostDamageReality };
        var precision = new DamageTerm(0, 1, 8, false) { Kind = DamageKind.Fire, Precision = true };
        var force = new DamageTerm(0, 1, 4, false) { Kind = DamageKind.Force };
        var terms = new[] { physical, fire, precision, force };
        var profile = new DefenseProfile { Complete = true, GhostDamageDefense = true, GhostPrimaryWeaponReality = 0,
            PrimaryWeaponEnhancementTotal = 1 };
        var ordinary = MitigationMath.Calculate(terms, 2, 1, .5, profile);
        Near(ordinary.Normal.Mean, 15, "only reality on the first component bypasses the weapon bundle defense");
        Near(ordinary.Critical.Mean, 15, "late weapon defense removes the physical multiplier without clearing critical chance");
        profile.GhostPrimaryWeaponReality = 3;
        var ghost = MitigationMath.Calculate(terms, 2, 1, .5, profile);
        Near(ghost.Normal.Mean, 34, "the primary Ghost bit bypasses the handler for all components, including precision");
        Near(ghost.Critical.Mean, 46, "a combined primary reality mask keeps the normal critical multiplier");
        profile.IncorporealEnergyFactor = .5;
        Near(MitigationMath.Calculate(terms, 2, 1, 0, profile).Normal.Mean, 30,
            "bypassing the late handler preserves the independent divisor for non-Ghost packets");

        profile.GhostPrimaryWeaponReality = 0;
        profile.IncorporealEnergyFactor = 1;
        profile.OrderedPhysicalSourcesKnown = true;
        profile.OrderedEnergySourcesKnown = true;
        SupportedCombatRules.AddEnergyResistance(profile, DamageKind.Fire, 6, 0, remainingPool: 6);
        var components = terms.Select(term => new DamageComponentSnapshot(term, false, null)).ToArray();
        var input = new BetaInput("actor", "target", "weapon", "turn", "ghost-weapon", 5, 10, 10, 0, 1, 0,
            20, 2, true, true, true, components, attackPenalties: new[] { 0, 0 }, defense: profile)
            .WithActionAttackFlags(true, false, false);
        var sequence = BetaModel.Build(input, "ghost-weapon");
        Near(sequence.Rows[0].AfterDefense.Expected, 10, "the first hit uses five points from the fire shield");
        Near(sequence.Rows[1].AfterDefense.Expected, 14, "the second hit uses the last point from the same shield");
        var hp = BetaModel.ExactHealthLoss(new[] { sequence }, 100, 10, out string reason);
        Check(hp.HasValue, "Ghost weapon defense and shield reach exact HP calculation: " + reason);
        Near(hp.Value.Main, 14, "weapon bundle defense carries through to the body HP bar");
        Near(hp.Value.Temporary, 10, "both hits share the same temporary HP balance");
    }

    static void IncorporealWeaponDamage()
    {
        const int ghost = SupportedCombatRules.GhostDamageReality;
        var physical = new DamageTerm(0, 1, 15, true) { Kind = DamageKind.Physical, PrimaryWeaponDamage = true };
        var flame = new DamageTerm(0, 1, 11, false) { Kind = DamageKind.Fire };
        var profile = new DefenseProfile { Complete = true, IncorporealEnergyFactor = .5,
            IncorporealPhysicalFactor = .5, IncorporealUnenhancedWeaponFactor = 0, PrimaryWeaponEnhancementTotal = 0 };
        SupportedCombatRules.AddReduction(profile, DamageKind.Physical, 4);
        SupportedCombatRules.AddReduction(profile, DamageKind.Fire, 2);

        BetaSnapshot Display(DefenseProfile defense, int attacks = 1)
        {
            var parts = new[] { physical, flame }.Select(term => new DamageComponentSnapshot(term, false, null)).ToArray();
            var input = new BetaInput("actor", "target", "weapon", "turn", "incorporeal-weapon", 5, 10, 10, 0, 1, 0,
                20, 2, attacks > 1, true, true, parts, attackPenalties: new int[attacks], defense: defense)
                .WithActionAttackFlags(true, false, false);
            return BetaModel.Build(input, "incorporeal-weapon");
        }
        void Verify(double expected, string why)
        {
            var prediction = Display(profile);
            Near(BetaModel.ForDisplay(prediction).Rows[0].AfterDefense.Expected, expected, why);
            var hp = BetaModel.ExactHealthLoss(new[] { prediction }, 100, 4, out string reason);
            Check(hp.HasValue, "incorporeal weapon HP calculation: " + reason);
            Near(hp.Value.Main, Math.Max(0, expected - 4), why + " (main HP)");
            Near(hp.Value.Temporary, Math.Min(expected, 4), why + " (temporary HP)");
        }
        Verify(3, "unenchanted physical damage is immune while added fire is halved");
        profile.PrimaryWeaponEnhancementTotal = 1;
        Verify(6, "enchanted weapon and fire each halve before DR");
        profile.PrimaryWeaponRealityMask = ghost;
        Verify(14, "ghost enchantment bypasses only the first weapon component");
        physical.Reality = 1;
        Verify(6, "combined normal and ghost bits do not equal the game's ghost value");
        physical.Reality = 0;
        profile.PrimaryWeaponRealityMask = 0;
        profile.PhysicalPool = (9, 9);
        profile.OrderedPhysicalSourcesKnown = true;
        profile.PhysicalSequenceSources.Add((0, 9, 9));
        profile.Reduction.Remove(DamageKind.Physical);
        var sequence = Display(profile, attacks: 2);
        Near(sequence.Rows[0].AfterDefense.Expected, 3, "first weapon stroke spends only seven shield points after halving");
        Near(sequence.Rows[1].AfterDefense.Expected, 8, "next stroke uses two remaining shield points");
        var sequenceHp = BetaModel.ExactHealthLoss(new[] { sequence }, 100, 4, out string sequenceReason);
        Check(sequenceHp.HasValue, "physical pool and fire still reach exact weapon HP: " + sequenceReason);
        Near(sequenceHp.Value.Main, 7, "shielded weapon sequence reaches main HP");
        Near(sequenceHp.Value.Temporary, 4, "shielded weapon sequence reaches temporary HP");
    }

    static void IncomingWeaponProperties()
    {
        const int coldIron = 1, silver = 2, adamantite = 4;
        const int slashing = 1, piercing = 2;
        var original = new WeaponTraits { Form = slashing, Materials = silver, Reality = 0, Alignment = 2,
            RealityMask = SupportedCombatRules.GhostDamageReality, PrimaryKind = DamageKind.Physical };
        var first = original.ForDamageDefense(0);
        var extra = original.ForDamageDefense(3);
        Check(first.Reality == SupportedCombatRules.GhostDamageReality && extra.EnhancementTotal == 3 && extra.Enhancement == 0,
            "prepared damage copies reality and item cost without changing the weapon bonus");
        Check(original.Reality == 0 && original.EnhancementTotal == 0 && original.Materials == silver, "preparation is detached");
        Check(SupportedCombatRules.MagicBypass(extra, 3) == true, "DR compares the entire damage enchantment sum");
        Check(SupportedCombatRules.MagicBypass(original.ForDamageDefense(null), 1) == null, "unreadable item cost stays unknown");
        var prepared = original.ForDamageDefense(0);
        int delta = SupportedCombatRules.ApplyPhysicalDamageProperties(prepared, true, coldIron, piercing);
        Check(delta == 1 && prepared.Enhancement == 1 && prepared.EnhancementTotal == 1,
            "target AddMagic promotes weapon damage without adding an attack bonus");
        Check(SupportedCombatRules.ApplyPhysicalDamageProperties(prepared, true, coldIron, piercing) == 0
            && prepared.EnhancementTotal == 1, "multiple target sources grant +1 only once");
        Check(prepared.Form == (slashing | piercing) && prepared.Materials == (silver | coldIron)
            && prepared.Alignment == original.Alignment && prepared.Reality == first.Reality,
            "preparing incoming damage ORs the added forms and materials");

        double Damage(WeaponTraits traits, bool magicDr, bool ghost)
        {
            var defense = new DefenseProfile { Complete = true, IncorporealEnergyFactor = .5, IncorporealPhysicalFactor = .5,
                IncorporealUnenhancedWeaponFactor = 0, PrimaryWeaponEnhancementTotal = traits.EnhancementTotal,
                PrimaryWeaponRealityMask = ghost ? traits.RealityMask : 0 };
            bool? bypass = magicDr ? SupportedCombatRules.MagicBypass(traits, 1)
                : SupportedCombatRules.MaterialBypass(coldIron, traits.Materials, traits.Enhancement, coldIron | silver, adamantite, traits.Known);
            if (bypass != true) SupportedCombatRules.AddReduction(defense, DamageKind.Physical, 4);
            var term = new DamageComponentSnapshot(new DamageTerm(0, 1, 16, true) {
                Kind = DamageKind.Physical, PrimaryWeaponDamage = true
            }, false, null);
            var input = new BetaInput("actor", "target", "weapon", "turn", "incoming", 0, 4, 10, 0, 1, 0,
                20, 2, false, true, true, new[] { term }, defense: defense).WithActionAttackFlags(true, false, false);
            return BetaModel.ForDisplay(BetaModel.Build(input, "incoming")).Rows[0].AfterDefense.Expected;
        }
        Near(Damage(first, true, false), 0, "unmodified weapon is blocked by incorporeality");
        Near(Damage(prepared, true, false), 8, "incoming magic both enables a half hit and bypasses DR/magic");
        Near(Damage(first, false, true), 12, "Ghost bypasses the divisor and retains the cold-iron DR");
        Near(Damage(prepared, false, true), 16, "the prepared material reaches the final displayed damage");
    }

    static void OutgoingPhysicalProperties()
    {
        Check(!SupportedCombatRules.PhysicalPropertyDelivery(false, false, false, false, false, false),
            "weapon-only source cannot affect a plain spell");
        Check(SupportedCombatRules.PhysicalPropertyDelivery(true, false, false, false, false, false),
            "all-physical source can affect a plain spell");
        Check(!SupportedCombatRules.PhysicalPropertyDelivery(true, true, true, true, true, true),
            "natural-only with explicit unarmed exclusion rejects an unarmed head");
        Check(SupportedCombatRules.PhysicalPropertyDelivery(true, true, false, true, true, true),
            "unarmed exclusion only applies together with the natural-only filter");

        const int good = 1, coldIron = 1, ghost = SupportedCombatRules.GhostDamageReality;
        var traits = new WeaponTraits { PrimaryKind = DamageKind.Physical, Reality = 0 }.ForDamageDefense(0);
        SupportedCombatRules.ApplyPhysicalDamageProperties(traits, true, coldIron, 2, good, ghost);
        Check(traits.Alignment == good && traits.Reality == ghost && traits.RealityMask == ghost && traits.Enhancement == 1,
            "an outgoing physical source adds its alignment and reality to the prepared weapon");
        Check(SupportedCombatRules.ApplyPhysicalDamageProperties(traits, true, 0, 0) == 0 && traits.EnhancementTotal == 1,
            "a later target source does not add a second magic point");

        var defense = new DefenseProfile { Complete = true, IncorporealPhysicalFactor = .5, IncorporealEnergyFactor = .5,
            IncorporealUnenhancedWeaponFactor = 0, PrimaryWeaponEnhancementTotal = traits.EnhancementTotal,
            PrimaryWeaponRealityMask = traits.RealityMask };
        if (SupportedCombatRules.AlignmentBypass(good, traits.Alignment, traits.EnhancementTotal, traits.Known) != true)
            SupportedCombatRules.AddReduction(defense, DamageKind.Physical, 5);
        var weapon = new DamageTerm(0, 1, 16, true) { Kind = DamageKind.Physical, PrimaryWeaponDamage = true };
        var fire = new DamageTerm(0, 1, 8, false) { Kind = DamageKind.Fire };
        var components = new[] { weapon, fire }.Select(term => new DamageComponentSnapshot(term, false, null)).ToArray();
        var input = new BetaInput("actor", "target", "claw", "turn", "outgoing", 0, 4, 10, 0, 1, 0,
            20, 2, false, true, true, components, defense: defense).WithActionAttackFlags(true, false, false);
        var snapshot = BetaModel.Build(input, "outgoing");
        Near(BetaModel.ForDisplay(snapshot).Rows[0].AfterDefense.Expected, 20,
            "outgoing physical effects bypass incorporeality and alignment DR without granting Ghost to fire");
        var loss = BetaModel.ExactHealthLoss(new[] { snapshot }, 100, 6, out _);
        Check(loss.HasValue && loss.Value.Main == 14 && loss.Value.Temporary == 6, "outgoing properties reach actual weapon HP");
    }

    public static void Run()
    {
        OutgoingPhysicalProperties();
        IncomingWeaponProperties();
        IncorporealWeaponDamage();
        WeaponImmunityBypassReachesConfirmationAndDamage();
        ConsumableRerollsShareWeaponHealthDistribution();
        IndependentWeaponEffectsReachDefenseAndHealth();
        WeaponRerollsAndProtectionShareStrikeOrder();
        FirstHitMarkUsesTheWeaponRerollSequence();
        OrdinaryWeaponAndSpellAttacksShareMirrorState();
        MirrorImagesAndWeaponRerollsShareStrikeState();
        WeakCriticalsScaleDiceAndBonusesSeparately();
        GhostWeaponDefenseUsesPrimaryRealityForTheBundle();
        Check(WeaponModelRules.AttackPacketRejection(false, false, 1) == null, "normal weapon packet can be reused");
        Check(WeaponModelRules.AttackPacketRejection(true, false, 1) == "AttackSkipsMainDamage", "special attack cannot poison the standard packet cache");
        Check(WeaponModelRules.AttackPacketRejection(false, true, 1) == "AttackMaximizesMainDamage", "maximized packet needs its own action context");
        Check(WeaponModelRules.AttackPacketRejection(false, false, 2) == "TacticalCriticalDamage", "tactical multiplier uses a separate calculation");
        Check(WeaponModelRules.DamageDescriptionRejection(false, false) == null, "ordinary damage description is copied");
        Check(WeaponModelRules.DamageDescriptionRejection(true, false) == "EvaluatedWeaponDamageBonus", "observation must not execute damage evaluators");
        Check(WeaponModelRules.DamageDescriptionRejection(false, true) == "ConditionalWeaponDamageDescription", "check-failure damage needs its own outcome context");
        foreach (int bab in new[] { 0, 1, 3, 4, 7, 8, 12, 16, 20, 40 })
        {
            int scale = 1 + bab / 4;
            Check(SupportedCombatRules.AttackModifier(-1, bab, 1, true) == -scale, "PA penalty scales at every BAB multiple of four");
            Check(SupportedCombatRules.DamageModifier(2, bab, 1, true, true, false, false, false, false) == 2 * scale, "one-handed PA damage");
            Check(SupportedCombatRules.DamageModifier(2, bab, 1, true, true, false, true, false, false) == 3 * scale, "two-handed PA damage");
            Check(SupportedCombatRules.DamageModifier(2, bab, 1, true, true, true, true, false, false) == scale, "secondary uses half before two-hand branch");
            Check(SupportedCombatRules.DamageModifier(2, bab, 1, true, true, false, true, true, false) == 5 * scale, "mythic PA two-handed five thirds");
            Check(SupportedCombatRules.DamageModifier(2, bab, 2, true, true, false, true, true, true) == 12 * scale, "greater PA doubles before fact-rank scaling");
            Check(SupportedCombatRules.AttackModifier(-1, bab, 2, false, 3) == -6, "constant ability/fact rank/multiplier");
        }
        for (int immune = 0; immune < 8; immune++)
            for (int form = 0; form < 8; form++)
                Check(SupportedCombatRules.PhysicalImmunity(immune, form, true) == (form != 0 && (form & immune) == form), "physical immunity requires every damage form, combining masks");
        Check(SupportedCombatRules.PhysicalImmunity(1, 0, false) == null, "unknown weapon forms do not silently bypass immunity");
        Check(SupportedCombatRules.PhysicalImmunity(0, 0, false) == false, "no immunity does not require weapon form metadata");
        var physicalImmune = new DefenseProfile { Complete = true, Source = "physical-immunity-fixture" };
        physicalImmune.Immunities.Add(DamageKind.Physical);
        var physicalTerms = new[] { new DamageTerm(1, 8, 10, true) { Kind = DamageKind.Physical } };
        var immuneResult = MitigationMath.Calculate(physicalTerms, 3, .8, .1, physicalImmune);
        Check(immuneResult.Available && immuneResult.Expected == 0 && immuneResult.Normal.Max == 0 && immuneResult.Critical.Max == 0, "physical immunity yields zero even for criticals and minimum physical damage");
        var mixedImmune = MitigationMath.Calculate(new[] { physicalTerms[0], new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Fire } }, 3, .8, .1, physicalImmune);
        Near(mixedImmune.Expected, 2.8, "physical immunity preserves additional fire damage");
        var joranResistance = new DefenseProfile { Complete = true, Source = "fire-and-acid-resistance-fixture" };
        SupportedCombatRules.AddReduction(joranResistance, DamageKind.Fire, 5);
        SupportedCombatRules.AddReduction(joranResistance, DamageKind.Acid, 5);
        var bite = new DamageTerm(0, 1, 22, false) { Kind = DamageKind.Physical };
        var fire = new DamageTerm(0, 1, 9, false) { Kind = DamageKind.Fire };
        var acid = new DamageTerm(0, 1, 3, false) { Kind = DamageKind.Acid };
        var unaffectedBite = MitigationMath.Calculate(new[] { bite }, 2, .25, 0, joranResistance);
        Check(unaffectedBite.Available, "energy resistance leaves Joran's physical damage calculable");
        Near(unaffectedBite.Expected, 5.5, "energy resistance leaves 22 physical damage intact");
        Near(MitigationMath.Calculate(new[] { bite, fire, acid }, 2, 1, 0, joranResistance).Expected,
            26, "fire and acid resistance reduce only their respective damage components");
        var skin = new DefenseProfile { Complete = true, PhysicalPool = (12, 10) };
        var skinInput = new BetaInput("actor", "target", "weapon", "turn", "skin", 5, 19, 10,
            0, 1, 8, 20, 1, true, true, true, attackPenalties: new[] { 0, 0 }, defense: skin);
        var skinRows = BetaModel.Build(skinInput, "skin").Rows;
        Near(skinRows[0].AfterDefense.Expected, 0, "first eight-point hit is absorbed by stoneskin");
        Near(skinRows[1].AfterDefense.Expected, .95 * .95 * 4, "later hit models remaining pool and previous miss");
        Check(skinRows[1].AfterDefense.Reason == "readonly-physical-pool-sequence", "physical pool calculation reaches the panel");
        var both = BetaModel.Build(skinInput.WithConcealment(0, "skin+image", 1), "skin+image").Rows;
        Near(both[0].AfterDefense.Expected, 0, "first hit is fully absorbed");
        Near(both[1].AfterDefense.Expected, .475 * .475 * 4,
            "an earlier body hit drains the pool but keeps the image for the next hit");
        var allImmune = new DefenseProfile { Complete = true, Source = "complete-immunity-fixture" };
        SupportedCombatRules.AddCompleteImmunity(allImmune);
        foreach (DamageKind kind in Enum.GetValues(typeof(DamageKind)))
        {
            if (kind == DamageKind.Unknown) continue;
            Check(MitigationMath.Calculate(new[] { new DamageTerm(1, 6, 4, true) { Kind = kind } }, 2, 1, .1, allImmune).Expected == 0, "complete immunity covers each supported damage type");
        }
        Check(SupportedCombatRules.DefenseStamp(allImmune) != SupportedCombatRules.DefenseStamp(physicalImmune), "immunity change invalidates defense cache");
        var sourceProfile = new DefenseProfile { Complete = true, IncorporealEnergyFactor = .5 };
        sourceProfile.PhysicalSequenceSources.Add((0, 20, 10));
        sourceProfile.EnergySequenceSources[DamageKind.Fire] = new List<(int Order, int Remaining, int PerHit)> { (1, 30, 10) };
        sourceProfile.EnergyPools[DamageKind.Fire] = (30, 10);
        sourceProfile.ConstantEnergyResistance[DamageKind.Fire] = 5;
        sourceProfile.MultipleEnergyPools.Add(DamageKind.Fire);
        var profileCopy = SupportedCombatRules.Copy(sourceProfile);
        Check(profileCopy.IncorporealEnergyDivisor && profileCopy.EnergyPools[DamageKind.Fire].Remaining == 30
            && profileCopy.ConstantEnergyResistance[DamageKind.Fire] == 5 && profileCopy.MultipleEnergyPools.Contains(DamageKind.Fire), "copy preserves all defense metadata");
        Check(SupportedCombatRules.DefenseStamp(profileCopy) == SupportedCombatRules.DefenseStamp(sourceProfile), "copy initially has identical defense inputs");
        profileCopy.EnergySequenceSources[DamageKind.Fire][0] = (1, 20, 10);
        profileCopy.PhysicalSequenceSources[0] = (0, 5, 10);
        Check(sourceProfile.EnergySequenceSources[DamageKind.Fire][0].Remaining == 30
            && sourceProfile.PhysicalSequenceSources[0].Remaining == 20, "copied defense source collections are independent");
        Check(SupportedCombatRules.DefenseStamp(profileCopy) != SupportedCombatRules.DefenseStamp(sourceProfile), "pool balance changes invalidate defense inputs");
        Check(!SupportedCombatRules.Bypass(false, new bool?[0]).Value, "DR dash always applies");
        Check(SupportedCombatRules.Bypass(true, new bool?[] { false, true, null }) == true, "OR accepts a deciding known bypass");
        Check(SupportedCombatRules.Bypass(false, new bool?[] { false, true, null }) == false, "AND deciding mismatch keeps DR even with unknown other clause");
        Check(SupportedCombatRules.Bypass(false, new bool?[] { true, null }) == null, "AND unresolved clause never assumes bypass");
        Check(SupportedCombatRules.Bypass(true, new bool?[] { false, null }) == null, "OR unresolved clause never assumes DR");
        Check(SupportedCombatRules.Bypass(false, new bool?[] { true, true }) == true, "AND bypass requires both");
        Check(SupportedCombatRules.EpicClause(true, true, 5, false) == false && SupportedCombatRules.EpicClause(true, true, 6, false) == true, "epic uses enchantment cost strictly above five");
        Check(SupportedCombatRules.EpicClause(false, true, 6, false) == false && SupportedCombatRules.EpicClause(false, true, 5, false) == true, "installed all-conditions epic branch");
        Check(SupportedCombatRules.EpicClause(true, true, null, true) == true && SupportedCombatRules.EpicClause(true, true, null, false) == null, "owner fact can decide unknown cost");
        Check(SupportedCombatRules.EpicClause(false, false, null, false) == true, "null weapon in all-conditions epic branch");
        Check(SupportedCombatRules.MaskBypass(3, 1, true) == true, "any intersecting form inside one flag mask bypasses");
        Check(SupportedCombatRules.MaskBypass(4, 1, true) == false && SupportedCombatRules.MaskBypass(4, 4, false) == null, "unknown masks retain uncertainty");
        for (int e = 0; e <= 6; e++)
        {
            Check(SupportedCombatRules.MaterialBypass(1, 0, e, 3, 4, true) == (e >= 3), "+3 bypasses cold iron");
            Check(SupportedCombatRules.MaterialBypass(2, 0, e, 3, 4, true) == (e >= 3), "+3 bypasses silver");
            Check(SupportedCombatRules.MaterialBypass(4, 0, e, 3, 4, true) == (e >= 4), "+4 bypasses adamantite");
            Check(SupportedCombatRules.AlignmentBypass(1, 0, e, true) == (e >= 5), "+5 total bypasses alignment");
        }
        Check(SupportedCombatRules.MaterialBypass(4, 4, 0, 3, 4, true) == true, "actual material works without enhancement");
        Check(SupportedCombatRules.AlignmentBypass(3, 2, 0, true) == true, "actual alignment mask intersects");
        var defense = new DefenseProfile { Complete = true, Source = "supported-current-DR" };
        SupportedCombatRules.AddReduction(defense, DamageKind.Physical, 2);
        SupportedCombatRules.AddReduction(defense, DamageKind.Physical, 5);
        SupportedCombatRules.AddReduction(defense, DamageKind.Physical, 3);
        Check(defense.Reduction[DamageKind.Physical] == 5, "nonstacking physical DR chooses maximum, not sum");
        var input = Input(defense);
        defense.Reduction[DamageKind.Physical] = 99;
        Check(input.Defense.Reduction[DamageKind.Physical] == 5, "input takes an immutable defense snapshot");
        var copy = input.Defense; copy.Reduction.Clear();
        Check(input.Defense.Reduction[DamageKind.Physical] == 5, "defense getter cannot mutate input snapshot");
        var model = BetaModel.Build(input, "dr5"); var row = model.Rows[0];
        Check(row.AfterDefense.Available, "automatic DR is connected to visible beta rows");
        Near(row.AfterDefense.Normal.Mean, 5.5, "1d8+6 minus DR5 average");
        Near(row.AfterDefense.Critical.Mean, 16, "DR applied once after critical multiplication, not multiplied");
        Near(row.AfterDefense.Expected, DamageMath.Expected(row.Hit, row.Crit, 5.5, 16), "after-defense expected damage includes hit and critical probabilities");
        Check(row.AfterDefense.Expected < row.ExpectedRaw, "DR reduces expectation");
        var zero = BetaModel.Build(Input(new DefenseProfile { Complete = true, Source = "DR bypassed" }), "bypass");
        Near(zero.Rows[0].AfterDefense.Expected, zero.Rows[0].ExpectedRaw.Value, "successful bypass retains raw mean");
        var pool = new DefenseProfile { Complete = true, HasConsumablePool = true, Source = "pool" };
        Check(!BetaModel.Build(Input(pool), "pool").Rows[0].AfterDefense.Available, "pool never mistaken for static DR");
        var unknown = new DefenseProfile { Complete = false, UnavailableReason = "unknown bypass" };
        Check(BetaModel.Build(Input(unknown), "unknown").Rows[0].AfterDefense.Reason == "unknown bypass", "unresolved defense keeps explicit reason");
        var energy = new DefenseProfile { Complete = true, Source = "mixed" };
        SupportedCombatRules.AddReduction(energy, DamageKind.Physical, 5); SupportedCombatRules.AddReduction(energy, DamageKind.Fire, 10);
        energy.Immunities.Add(DamageKind.Electricity);
        var terms = new[] { new DamageTerm(1, 8, 6, true) { Kind = DamageKind.Physical },
            new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Fire }, new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Fire },
            new DamageTerm(3, 6, 0, false) { Kind = DamageKind.Electricity } };
        var mixed = MitigationMath.Calculate(terms, 2, 1, 0, energy);
        Near(mixed.Normal.Mean, 5.5 + 4.0 / 36, "same-energy components share one resistance; electrical immunity independent");
        var nativeTerms = new[] { new DamageComponentSnapshot(new DamageTerm(1, 8, 12, true) { Kind = DamageKind.Physical }, false, null) };
        var nativeNotes = new[] { "engine total, includes arbitrary feat/mod effect" };
        var native = new NativeCombatValues(5, 17, 3, nativeTerms, nativeNotes);
        nativeTerms[0] = null; nativeNotes[0] = "changed";
        var applied = native.Apply(input);
        Check(applied.AttackBonus == 5 && applied.Bonus == 12 && applied.CriticalEdge == 17 && applied.Multiplier == 3, "engine totals replace fallback numbers including crit properties");
        Check(applied.AttackObserved && !applied.PairObserved && applied.DamageObserved, "target-independent AB never mislabeled as final target AC");
        var estimatedDamage = applied.WithEstimatedDamage();
        Check(estimatedDamage.AttackObserved && estimatedDamage.DamageKnown && !estimatedDamage.DamageObserved && applied.DamageObserved,
            "reuse of observed attack does not turn fallback damage into a completed observation");
        Check(!applied.WithPreAttackModifiers(0, 2).DamageObserved && !applied.WithPreparedDamage(applied.Components.ToList()).DamageObserved,
            "projected damage from a pre-attack action or an additional component is not a completed observation");
        var favoredAdjusted = native.Apply(input, targetAttack: 2, targetDamage: 2, targetNotes: new[] { "favored enemy +2" });
        Check(favoredAdjusted.AttackBonus == applied.AttackBonus + 2 && favoredAdjusted.Bonus == applied.Bonus + 2 && !favoredAdjusted.DamageObserved,
            "target-independent native base receives favored AB and damage exactly once");
        var otherTarget = native.Apply(input, targetAttack: 0, targetDamage: 0);
        Check(otherTarget.Bonus == applied.Bonus, "target adjustment never mutates the reusable native base for another enemy");
        var targetAdjusted = native.Apply(input, targetAttack: 4, targetNotes: new[] { "predicted flanking" });
        Check(targetAdjusted.AttackBonus == applied.AttackBonus + 4 && !targetAdjusted.AttackObserved
            && targetAdjusted.DamageObserved, "independent target adjustment added once and marked estimated");
        Check(applied.ModifierNotes[0] != "changed" && !applied.ModifierNotes.Contains("fallback PA"), "engine modifier evidence copied and fallback bonuses never reapplied");
        Check(applied.AttackPenalties.SequenceEqual(input.AttackPenalties), "engine totals preserve the attack pattern");
        Near(BetaModel.Build(applied, "native-dr").Rows[0].AfterDefense.Normal.Mean, 11.5, "engine damage and automatic DR compose end to end");
        var damageOnly = new NativeCombatValues(null, 19, 2, native.Components, null).Apply(input);
        Check(!damageOnly.AttackObserved && damageOnly.DamageObserved && damageOnly.AttackBonus == input.AttackBonus, "damage-only engine result does not pretend observed accuracy");
        var pending = new BetaInput("actor", "enemy", "weapon", "turn", "on", 4, 5, 17, 1, 8, 12, 19, 2, true, true, true,
            defense: input.Defense, pendingAttack: -2, pendingDamage: 6);
        var pendingNative = new NativeCombatValues(7, 19, 2, new[] { new DamageComponentSnapshot(new DamageTerm(1, 8, 6, true) { Kind = DamageKind.Physical }, false, null) }, new[] { "engine before attack buff starts" });
        var withPending = pendingNative.Apply(pending);
        Check(withPending.AttackBonus == 5 && withPending.Bonus == 12, "deferred power attack applies once on top of engine output before attack-start buff exists");
        Check(!withPending.AttackObserved && !withPending.DamageObserved, "engine plus deferred projection is visibly an estimate rather than an observed final total");
        var pendingDamageOnly = new NativeCombatValues(null, 19, 2, pendingNative.Components, null).Apply(pending);
        Check(pendingDamageOnly.AttackBonus == 5 && pendingDamageOnly.Bonus == 12, "damage-only engine output does not reapply pending AB already in fallback");
        var afterStarted = new NativeCombatValues(5, 19, 2, withPending.Components, null).Apply(input);
        Check(afterStarted.AttackBonus == 5 && afterStarted.Bonus == 12, "when the engine includes active buff no pending delta is added");
        var multiPhysical = new BetaInput("actor", "enemy", "weapon", "turn", "mixed", 4, 7, 17, 1, 8, 6, 19, 2, true, true, true,
            new[] { new DamageComponentSnapshot(new DamageTerm(1, 8, 6, true) { Kind = DamageKind.Physical }, false, null), new DamageComponentSnapshot(new DamageTerm(1, 6, 0, false) { Kind = DamageKind.Physical }, false, null) }, defense: input.Defense);
        Check(!BetaModel.Build(multiPhysical, "mixed").Rows[0].AfterDefense.Available, "different physical bypass groups never silently merge under one weapon profile");
        var changedDefense = new DefenseProfile { Complete = true, Source = "same snapshot defense changed" };
        Check(native.Apply(input, changedDefense).Signature != native.Apply(input, input.Defense).Signature, "native model cache invalidates when effective bypass/defense changes without AB/dice change");
        var cache = new NativeCombatValueCache();
        cache.Put("off|actor|weapon|turn|grip|rank", native, 100);
        Check(cache.Read("off|actor|weapon|turn|grip|rank", 100) != null, "fresh native engine values available");
        foreach (string stamp in new[] { "on", "other actor", "other weapon", "other turn", "other grip", "new rank" })
            Check(cache.Read(stamp, 101) == null, "context/toggle mismatch does not reuse native result");
        Check(cache.Read("off|actor|weapon|turn|grip|rank", 99) == null && cache.Read("off|actor|weapon|turn|grip|rank", 1601) == null, "native cache has bounded lifetime and monotonic clock checks");
        cache.Put("off|actor|weapon|turn|grip|rank", new NativeCombatValues(null, native.Edge, native.Multiplier, native.Components, null, native.Enhancement, native.EnhancementTotal, native.Materials, native.Alignment, native.Form, native.TraitsKnown), 101);
        Check(cache.Read("off|actor|weapon|turn|grip|rank", 101).AttackBonus == 5, "weapon-stat callback cannot erase a just completed AB calculation");
        Check(cache.ReadStatus("off|actor|weapon|turn|grip|rank", 1601) == "Expired", "identical callbacks do not extend old AB lifetime");
        var changedDice = new NativeCombatValues(null, 20, 2, new[] { new DamageComponentSnapshot(new DamageTerm(1, 4, 3, true) { Kind = DamageKind.Physical }, false, null) }, null);
        cache.Put("off|actor|weapon|turn|grip|rank", changedDice, 102);
        Check(cache.Read("off|actor|weapon|turn|grip|rank", 102).Components[0].Sides == 4, "new completed weapon dice replace older AB-associated dice");
        Check(!cache.Read("off|actor|weapon|turn|grip|rank", 102).AttackBonus.HasValue, "changed weapon stats never inherit an unrelated AB total");
        Check(cache.ReadStatus("other", 102) == "ContextMiss" && cache.ReadStatus("off|actor|weapon|turn|grip|rank", 101) == "ClockRegression", "cache miss and clock regression are distinguished");
        cache.Clear(); Check(cache.Read("off|actor|weapon|turn|grip|rank", 101) == null, "disable/scene clear drops native results");
        Check(cache.ReadStatus("empty", 103) == "NotObserved", "empty cache is distinct from changed context");
        var log = new List<string>(); var recorder = new DiagnosticRecorder(log.Add, () => 1, "fixture") { Enabled = true };
        recorder.RecordBetaPreview(model, nativeCacheStatus: "Expired"); recorder.RecordBetaPreview(BetaModel.Build(applied, "engine"));
        using (var json = JsonDocument.Parse(log.Single(s => s.Contains("\"previewId\":\"dr5\""))))
        {
            var root = json.RootElement; Check(root.GetProperty("nativeCacheStatus").GetString() == "Expired", "cache rejection reason is serialized"); Check(root.GetProperty("afterDefenseAvailable").GetBoolean(), "DR availability logged truthfully");
            Check(!root.GetProperty("fullConditionsVerified").GetBoolean(), "supported DR model does not certify all combat/mod conditions");
            Near(root.GetProperty("rows")[0].GetProperty("expectedAfterDefense").GetDouble(), row.AfterDefense.Expected, "logged expectation equals shown beta row calculation");
        }
        using (var json = JsonDocument.Parse(log.Single(s => s.Contains("\"previewId\":\"engine\""))))
        { Check(json.RootElement.GetProperty("attackObserved").GetBoolean() && !json.RootElement.GetProperty("acObserved").GetBoolean(), "mixed engine/estimated fields are distinct in diagnostics"); }
        Console.WriteLine("PASS: " + assertions + " native-result/active-modifier/automatic-DR assertions (not game execution)");
    }
}
