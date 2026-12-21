using System;
using System.Linq;
using CombatPreview;
static class ShieldApproximationTests
{
    static int count;
    static void Check(bool value, string message) { count++; if (!value) throw new Exception(message); }
    static void Near(double value, double expected, string message)
        => Check(!double.IsNaN(value) && Math.Abs(value - expected) < 1e-8, message + ": " + value + " != " + expected);
    public static void Run()
    {
        var fixedDamage = new[] { new DamageTerm(0, 1, 10, true) { Kind = DamageKind.Physical } };
        var profile = new DefenseProfile { Complete = false, PoolApproximationAllowed = true, PhysicalPool = (8, 5) };
        profile.PhysicalSequenceSources.Add((0, -1, 3)); profile.PhysicalSequenceSources.Add((1, 8, 5));
        var mean = new MeanWeaponShieldApproximation(profile, false);
        Near(mean.Apply(fixedDamage, 1, 1, 0).Expected, 5, "largest protection applies first");
        Near(mean.Apply(fixedDamage, 1, 1, 0).Expected, 7, "constant wins tie after expected pool depletion");
        Near(mean.Apply(fixedDamage, 1, 1, 0).Expected, 7, "tie priority preserves the pool for later");
        Check(profile.PhysicalPool.Value.Remaining == 8, "approximation never consumes live/snapshot pool inputs");
        Check(SupportedCombatRules.Copy(profile).PoolApproximationAllowed, "approximation eligibility survives defensive copies");
        profile.PoolApproximationAllowed = false;
        Check(new MeanWeaponShieldApproximation(profile, false).Apply(fixedDamage, 1, 1, 0) == null,
            "unknown non-pool defense effects are not silently dropped");
        var clustered = new DefenseProfile { Complete = true, PhysicalPool = (100, 10),
            ClusteredStart = ClusteredAttackKind.Ranged, ClusteredWeapon = ClusteredAttackKind.Ranged };
        BetaSnapshot Model(DefenseProfile defense) => BetaModel.Build(new BetaInput("archer", "target", "bow", "turn", "shield-test",
            10, 100, 1, 0, 1, 12, 20, 1, true, true, true, attackPenalties: new[] { 0, 0 }, defense: defense)
            .WithConcealment(0, "shield-test", 0, true), "shield-test");
        var model = Model(clustered);
        Check(model.Rows.All(row => row.AfterDefense.Available && row.AfterDefense.Approximate), "clustered plus stoneskin now has labeled numeric rows");
        Near(model.Rows.Sum(row => row.AfterDefense.Expected), 14, "clustered pooled DR is not subtracted anew on every hit");
        clustered.ClusteredStart = ClusteredAttackKind.None;
        Check(Model(clustered).Rows.All(row => row.AfterDefense.Available && !row.AfterDefense.Approximate),
            "already supported exact protection calculation keeps priority");

        DefenseProfile Ordered(int remaining, int shieldOrder, int constant, int constantOrder, bool ranged = true)
        {
            var defense = new DefenseProfile { Complete = constant == 0, PoolApproximationAllowed = true, OrderedPhysicalSourcesKnown = true,
                ClusteredStart = ranged ? ClusteredAttackKind.Ranged : ClusteredAttackKind.None,
                ClusteredWeapon = ranged ? ClusteredAttackKind.Ranged : ClusteredAttackKind.None, PhysicalPool = (remaining, 10) };
            defense.PhysicalSequenceSources.Add((shieldOrder, remaining, 10));
            if (constant > 0)
            {
                defense.PhysicalSequenceSources.Add((constantOrder, -1, constant));
                defense.Reduction[DamageKind.Physical] = constant;
            }
            return defense;
        }
        BetaSnapshot ShieldWeapon(DefenseProfile defense, string weapon, int damage, int[] positions = null, int images = 0,
            bool ignoreReduction = false, bool ignoreImmunities = false, bool halfHit = false)
        {
            var term = new DamageTerm(0, 1, damage, true) { Kind = DamageKind.Physical,
                IgnoreReduction = ignoreReduction, IgnoreImmunities = ignoreImmunities };
            var input = new BetaInput("archer", "target", weapon, "turn", weapon, 10, halfHit ? 0 : 100, halfHit ? 11 : 1, 0, 1, damage, 20, 1,
                true, true, true, components: new[] { new DamageComponentSnapshot(term, false, null) },
                attackPenalties: new[] { 0, 0 }, defense: defense).WithConcealment(0, weapon, images, true);
            if (positions != null) input = input.WithPlannedAttacks(new int[positions.Length], positions, groupCount: 2);
            return BetaModel.Build(input, weapon);
        }
        var shieldThenCluster = ShieldWeapon(Ordered(5, 0, 0, -1), "pooled", 3);
        Check(shieldThenCluster.Rows.All(row => row.AfterDefense.Reason == "readonly-clustered-shield-sequence"),
            "proof of one finite shield and native order enables exact joint rows");
        Near(shieldThenCluster.Rows[0].AfterDefense.Expected, 0, "first hit spends three pool points and counts three for clustered DR");
        Near(shieldThenCluster.Rows[1].AfterDefense.Expected, 3, "leftover two pool points are lower than three already counted in clustered DR");
        var combinedLoss = BetaModel.ExactHealthLoss(new[] { shieldThenCluster }, 10, 1, out _).Value;
        Near(combinedLoss.Temporary, 1, "joint defense resolves before temporary HP");
        Near(combinedLoss.Main, 2, "second hit spills from temporary HP after both reductions are resolved");

        var firstBypass = ShieldWeapon(Ordered(5, 0, 0, -1), "first-bypass", 3, new[] { 0 }, ignoreReduction: true);
        var ordinaryNext = ShieldWeapon(Ordered(5, 0, 0, -1), "ordinary-next", 3, new[] { 1 });
        var jointBypass = BetaModel.BuildSequence(new[] { firstBypass, ordinaryNext });
        Near(jointBypass[0].Rows[0].AfterDefense.Expected, 3, "reduction-bypassing hit deals full damage even though it spends shield");
        Near(jointBypass[1].Rows[0].AfterDefense.Expected, 3, "the bypass hit still records three points of clustered reduction");
        combinedLoss = BetaModel.ExactHealthLoss(jointBypass, 10, 4, out _).Value;
        Near(combinedLoss.Temporary, 4, "both hits are combined before temporary HP is applied");
        Near(combinedLoss.Main, 2, "clustered reduction registered by the bypass hit changes health loss");

        var rolledFirst = ShieldWeapon(Ordered(5, 0, 0, -1), "bypass-roll", 3, new[] { 0 }, ignoreReduction: true, halfHit: true);
        var rolledSecond = ShieldWeapon(Ordered(5, 0, 0, -1), "follow-up-roll", 3, new[] { 1 }, halfHit: true);
        var rolledBypass = BetaModel.BuildSequence(new[] { rolledFirst, rolledSecond });
        Near(rolledBypass[0].Rows[0].AfterDefense.Expected, 1.5, "the bypass hit deals three half the time");
        Near(rolledBypass[1].Rows[0].AfterDefense.Expected, .75, "the follow-up deals three only if the first hit spent shield");
        combinedLoss = BetaModel.ExactHealthLoss(rolledBypass, 10, 4, out _).Value;
        Near(combinedLoss.Temporary, 1.75, "the two damaging branches consume three or four temporary HP");
        Near(combinedLoss.Main, .5, "only two hits spill two points into main HP");

        var noClusterFirst = ShieldWeapon(Ordered(5, 0, 0, -1, ranged: false), "shield-only-bypass", 3, new[] { 0 }, ignoreReduction: true);
        var noClusterNext = ShieldWeapon(Ordered(5, 0, 0, -1, ranged: false), "shield-only-next", 3, new[] { 1 });
        var shieldOnly = BetaModel.BuildSequence(new[] { noClusterFirst, noClusterNext });
        Near(shieldOnly[1].Rows[0].AfterDefense.Expected, 1, "without clustered DR, the shield still loses three points to the first hit");
        Near(BetaModel.ExactHealthLoss(shieldOnly, 10, 2, out _).Value.Main, 2, "ordered shield-only damage also drives health loss");

        var fixedCluster = new DefenseProfile { Complete = true, ClusteredStart = ClusteredAttackKind.Ranged,
            ClusteredWeapon = ClusteredAttackKind.Ranged };
        fixedCluster.Reduction[DamageKind.Physical] = 5;
        var fixedFirst = ShieldWeapon(fixedCluster, "fixed-bypass", 3, new[] { 0 }, ignoreReduction: true);
        var fixedNext = ShieldWeapon(fixedCluster, "fixed-normal", 5, new[] { 1 });
        var fixedBypass = BetaModel.BuildSequence(new[] { fixedFirst, fixedNext });
        Near(fixedBypass[1].Rows[0].AfterDefense.Expected, 3, "fixed DR remains recorded for clustered attack even when damage ignores it");
        Near(BetaModel.ExactHealthLoss(fixedBypass, 10, 2, out _).Value.Main, 4, "fixed clustered state is shared by damage rows and HP");

        var immuneDefense = Ordered(5, 0, 0, -1);
        immuneDefense.Immunities.Add(DamageKind.Physical);
        var immunityBypass = ShieldWeapon(immuneDefense, "ignore-immunity", 3, ignoreImmunities: true);
        Near(immunityBypass.Rows[0].AfterDefense.Expected, 0, "immunity bypass opens the shield path rather than bypassing shield reduction");
        Near(immunityBypass.Rows[1].AfterDefense.Expected, 3, "the first immunity-bypassing hit changes the second strike's shield state");

        var mirror = ShieldWeapon(Ordered(5, 0, 0, -1), "pooled-images", 3, images: 1);
        Near(mirror.Rows[1].AfterDefense.Expected, .75, "hitting an image cannot spend the pool or clustered DR");
        combinedLoss = BetaModel.ExactHealthLoss(new[] { mirror }, 10, 2, out _).Value;
        Near(combinedLoss.Temporary, .5, "mirror branches preserve the two temporary HP absorbed on a body hit");
        Near(combinedLoss.Main, .25, "mirror branches preserve the one main HP on the damaging branch");

        BetaSnapshot OffhandAfterTie(bool shieldFirst)
        {
            int shieldOrder = shieldFirst ? 0 : 1;
            var main = ShieldWeapon(Ordered(7, shieldOrder, 7, 1 - shieldOrder), "ranged", 4, new[] { 0 });
            var melee = ShieldWeapon(Ordered(7, shieldOrder, 0, -1, ranged: false), "melee", 6, new[] { 1 });
            return BetaModel.BuildSequence(new[] { main, melee })[1];
        }
        Near(OffhandAfterTie(true).Rows[0].AfterDefense.Expected, 3, "earlier registered shield wins a tie and loses pool for the melee strike");
        Near(OffhandAfterTie(false).Rows[0].AfterDefense.Expected, 0, "earlier registered constant wins a tie and leaves the shield intact");

        var unknownOrder = Ordered(5, 0, 0, -1);
        unknownOrder.OrderedPhysicalSourcesKnown = false;
        var unknownShield = ShieldWeapon(unknownOrder, "unknown-order", 3);
        Check(unknownShield.Rows.All(row => row.AfterDefense.Approximate), "unknown pool order still displays approximate damage");
        Check(!BetaModel.ExactHealthLoss(new[] { unknownShield }, 10, 1, out _).HasValue, "unknown joint sources cannot certify health loss");
        var unknownBypass = BetaModel.ForDisplay(ShieldWeapon(unknownOrder, "unknown-bypass-shield", 3, ignoreReduction: true));
        foreach (var row in unknownBypass.Rows)
        {
            Check(row.AfterDefense.Approximate, "unknown shield order is still partial");
            Near(row.AfterDefense.Expected, 3, "unknown shield order keeps known damage bypass visible");
        }

        for (int pool = 1; pool <= 6; pool++) for (int fixedDr = 0; fixedDr <= 4; fixedDr++)
        {
            var defense = Ordered(pool, 1, fixedDr, 0);
            var input = new BetaInput("archer", "target", "dice", "turn", "dice-shield", 10, 0, 11, 1, 3, 0, 20, 1,
                true, true, true, attackPenalties: new[] { 0, 0 }, defense: defense).WithConcealment(0, "dice-shield");
            var prediction = BetaModel.Build(input, "dice-shield");
            double allDamage = 0, mainLoss = 0, tempLoss = 0;
            foreach (int firstHit in new[] { 0, 1 }) foreach (int secondHit in new[] { 0, 1 })
            for (int firstRoll = 1; firstRoll <= 3; firstRoll++) for (int secondRoll = 1; secondRoll <= 3; secondRoll++)
            {
                var currentPool = pool;
                int spentInAttack = 0, taken = 0;
                foreach (int raw in new[] { firstHit * firstRoll, secondHit * secondRoll })
                {
                    int shieldDr = Math.Min(10, currentPool);
                    bool shieldWins = shieldDr > fixedDr;
                    int amount = shieldWins ? shieldDr : fixedDr;
                    int reduced = Math.Max(0, Math.Min(raw, amount - spentInAttack));
                    if (shieldWins) currentPool -= reduced;
                    spentInAttack += reduced;
                    taken += raw - reduced;
                }
                allDamage += taken / 36.0;
                mainLoss += Math.Min(2, Math.Max(0, taken - 2)) / 36.0;
                tempLoss += Math.Min(2, taken) / 36.0;
            }
            var projection = BetaModel.ExactHealthLoss(new[] { prediction }, 2, 2, out _).Value;
            Near(prediction.Rows.Sum(row => row.AfterDefense.Expected), allDamage, "rolled shield and clustered state matches independent enumerable damage");
            Near(projection.Main, mainLoss, "rolled shield and clustered state matches independent main HP branches");
            Near(projection.Temporary, tempLoss, "rolled shield and clustered state matches independent temporary HP branches");
        }
        for (int remaining = 1; remaining <= 8; remaining++) for (int perHit = 1; perHit <= 8; perHit++)
        foreach (double hit in new[] { 0.0, .25, .5, 1.0 })
        {
            var shield = new DefenseProfile { Complete = true, PhysicalPool = (remaining, perHit) };
            var approximation = new MeanWeaponShieldApproximation(shield, false);
            var terms = new[] { new DamageTerm(1, 6, 0, true) { Kind = DamageKind.Physical } };
            for (int attack = 0; attack < 3; attack++)
            {
                var result = approximation.Apply(terms, 1, hit, 0);
                Check(result.Available && result.Approximate && result.Expected >= 0 && result.Expected <= 3.5 * hit + 1e-9,
                    "mean depletion is finite and bounded by unmitigated expected damage");
            }
        }
        var depleted = new SpellProtection { Order = 0, Remaining = 0, PerHit = 10 };
        SpellRollPart Part(int damage, SpellProtection protection) => new SpellRollPart { Kind = DamageKind.Fire,
            Dice = 0, Sides = 1, Bonus = damage, FailedFactor = 1, PassedFactor = .5, Protections = new[] { protection } };
        var gated = MeanSpellShieldApproximation.Compute(new[] { Part(10, depleted) }, 1, .8, .5, .25, 1000, 0);
        Near(gated.ExpectedDamage, 2.5, "spell attack, SR and save gates are applied once");
        Near(gated.HpLoss, 2.5, "large target HP retains gated mean loss");
        var overkill = MeanSpellShieldApproximation.Compute(new[] { Part(100, depleted) }, 1, .1, 1, 1, 20, 0);
        Near(overkill.HpLoss, 2, "conditional HP cap occurs before hit probability weighting");
        var shared = new SpellProtection { Order = 17, Remaining = 10, PerHit = 10 };
        var fire = Part(8, shared); var cold = Part(8, shared); cold.Kind = DamageKind.Cold;
        var mixed = MeanSpellShieldApproximation.Compute(new[] { fire, cold }, 1, 1, 1, 1, 1000, 0);
        Near(mixed.ExpectedDamage, 6, "same source order shares one residual budget across parts");
        cold.Protections = new[] { new SpellProtection { Order = 18, Remaining = 10, PerHit = 10 } };
        Near(MeanSpellShieldApproximation.Compute(new[] { fire, cold }, 1, 1, 1, 1, 1000, 0).ExpectedDamage, 0,
            "different source orders preserve separate protection budgets");
        var many = new[] { Part(10, new SpellProtection { Order = 1, Remaining = 100, PerHit = 10 }) };
        Check(SpellSequenceMath.Compute(many, 64, 1, 1, 1, 1000, 5) == null, "fixture exceeds exact delivery limit");
        var fallback = MeanSpellShieldApproximation.Compute(many, 64, 1, 1, 1, 1000, 5);
        Near(fallback.ExpectedDamage, 540, "bounded mean fallback still shows long protected sequences");
        Near(fallback.TemporaryHpLoss, 5, "approximate sequence includes expected temp absorption");
        Near(fallback.HpLoss, 535, "temporary HP is consumed separately from protection");
        Check(fallback.Approximate && fallback.Operations == 64, "fallback is explicitly approximate with bounded linear work");
        Check(MeanSpellShieldApproximation.Compute(many, 1, double.NaN, 1, 1, 100, 0) == null,
            "unknown probability is not converted to a guessed number");
        many[0].Kind = DamageKind.Unknown;
        Check(MeanSpellShieldApproximation.Compute(many, 1, 1, 1, 1, 100, 0) == null, "unknown damage type stays unknown");
        MultiplePhysicalShields();
        MixedPhysicalEnergyShields();
        OnlyRelevantProtectionEntersWeaponDamage();
        EnergyOrderingFollowsDamageKinds();
        SeveralEnergyComponentsInOneHit();
        Console.WriteLine("PASS: " + count + " shield mean approximation / exact-priority assertions");
    }

    static void MultiplePhysicalShields()
    {
        DefenseProfile Shield(bool cluster, params (int Order, int Remaining, int PerHit)[] sources)
        {
            var defense = new DefenseProfile { Complete = false, PoolApproximationAllowed = true, OrderedPhysicalSourcesKnown = true,
                ClusteredStart = cluster ? ClusteredAttackKind.Ranged : ClusteredAttackKind.None,
                ClusteredWeapon = cluster ? ClusteredAttackKind.Ranged : ClusteredAttackKind.None };
            defense.PhysicalSequenceSources.AddRange(sources);
            var pool = sources.FirstOrDefault(source => source.Remaining > 0);
            if (pool.Remaining > 0) defense.PhysicalPool = (pool.Remaining, pool.PerHit);
            int reduction = sources.Where(source => source.Remaining < 0).Select(source => source.PerHit).DefaultIfEmpty().Max();
            if (reduction > 0) defense.Reduction[DamageKind.Physical] = reduction;
            return defense;
        }

        BetaSnapshot Build(DefenseProfile defense, string weapon, int flat, int count = 1, int? position = null, bool ignores = false, bool rolled = false)
        {
            var term = new DamageTerm(rolled ? 1 : 0, rolled ? 2 : 1, flat, true) {
                Kind = DamageKind.Physical, IgnoreReduction = ignores };
            var input = new BetaInput("actor", "target", weapon, "turn", "shield-" + weapon, 8, rolled ? 0 : 100, rolled ? 11 : 1,
                term.Rolls, term.Sides, flat, 20, 1, true, true, true, attackPenalties: new int[count],
                components: new[] { new DamageComponentSnapshot(term, false, null) }, defense: defense).WithConcealment(0, "shield-" + weapon);
            if (position.HasValue) input = input.WithPlannedAttacks(new[] { 0 }, new[] { position.Value }, groupCount: 2);
            if (!rolled) input = input.WithActionAttackFlags(true, false, false);
            return BetaModel.Build(input, weapon);
        }

        var two = Shield(false, (0, 5, 5), (1, 6, 3), (2, -1, 2));
        var ordinary = Build(two, "ordinary", 4, count: 4);
        Check(ordinary.Rows.All(row => row.AfterDefense.Reason == "readonly-ordered-physical-shield-sequence"),
            "two independent pools have ordered exact rows without Clustered Shots");
        Near(ordinary.Rows[0].AfterDefense.Expected, 0, "the high-limit shield applies before the lower-limit shield");
        Near(ordinary.Rows[1].AfterDefense.Expected, 1, "only the first shield was spent, so the second supplies three points");
        Near(ordinary.Rows[2].AfterDefense.Expected, 1, "the second shield's own remaining three points still apply");
        Near(ordinary.Rows[3].AfterDefense.Expected, 2, "the fixed DR wins when both pools have a lower effective limit");
        var loss = BetaModel.ExactHealthLoss(new[] { ordinary }, 10, 2, out _).Value;
        Near(loss.Main, 2, "both independent pool states affect capped main HP loss");
        Near(loss.Temporary, 2, "the combined damage consumes two temporary HP");

        var both = Build(Shield(false, (0, 4, 4), (1, 9, 4)), "both", 5, position: 0);
        var bypassSecond = Build(Shield(false, (0, 4, 4)), "bypass-second", 5, position: 1);
        var ordered = BetaModel.BuildSequence(new[] { both, bypassSecond });
        Near(ordered[1].Rows[0].AfterDefense.Expected, 5, "the earlier shield wins a tie and is depleted for the weapon that bypasses the other shield");
        var incompatible = Build(Shield(false, (0, 3, 4)), "incompatible", 5, position: 1);
        ordered = BetaModel.BuildSequence(new[] { both, incompatible });
        Check(ordered.All(snapshot => snapshot.Rows[0].AfterDefense.Approximate), "conflicting residuals for the same registration slot are not modeled as exact");

        var onlyA = Build(Shield(false, (0, 4, 4)), "only-A", 4, position: 0);
        var onlyB = Build(Shield(false, (1, 4, 4)), "only-B", 4, position: 1);
        ordered = BetaModel.BuildSequence(new[] { onlyA, onlyB });
        Check(ordered.All(snapshot => !snapshot.Rows[0].AfterDefense.Approximate), "matching pool values on distinct slots still have independent exact state");
        Near(ordered.Sum(snapshot => snapshot.Rows[0].AfterDefense.Expected), 0, "identical pool values on different slots must not share spending");

        var fourSources = Enumerable.Range(0, 4).Select(index => (index, 1, 1)).ToArray();
        var four = Build(Shield(false, fourSources), "four-shields", 1, count: 5);
        Check(four.Rows.All(row => !row.AfterDefense.Approximate), "all four shield states fit the bounded distribution");
        Near(four.Rows.Sum(row => row.AfterDefense.Expected), 1, "the fourth slot is depleted before damage reaches HP");
        var five = Build(Shield(false, fourSources.Append((4, 1, 1)).ToArray()), "five-shields", 1, count: 6);
        Check(five.Rows.All(row => row.AfterDefense.Approximate), "the shield count budget preserves the partial display");

        var clustered = Shield(true, (0, 5, 5), (1, 9, 4));
        var bypass = Build(clustered, "ignore-DR", 3, position: 0, ignores: true);
        var follow = Build(clustered, "follow-up", 3, position: 1);
        ordered = BetaModel.BuildSequence(new[] { bypass, follow });
        Near(ordered[0].Rows[0].AfterDefense.Expected, 3, "the ignore-DR hit deals full damage while spending the better shield");
        Near(ordered[1].Rows[0].AfterDefense.Expected, 2, "after the bypass hit the second shield wins and only one new clustered point applies");

        var fixedRoll = Shield(false, (0, 2, 2), (1, 2, 1));
        var rolled = Build(fixedRoll, "rolled", 0, count: 3, rolled: true);
        double mean = 0, temporary = 0, main = 0;
        for (int hitMask = 0; hitMask < 8; hitMask++)
        for (int diceMask = 0; diceMask < 8; diceMask++)
        {
            int left = 2, right = 2, damage = 0;
            for (int strike = 0; strike < 3; strike++)
            {
                if ((hitMask & (1 << strike)) == 0) continue;
                int raw = 1 + ((diceMask >> strike) & 1);
                int other = Math.Min(1, right);
                if (left >= other) { int block = Math.Min(raw, left); left -= block; damage += raw - block; }
                else { int block = Math.Min(raw, other); right -= block; damage += raw - block; }
            }
            mean += damage / 64.0;
            temporary += Math.Min(damage, 1) / 64.0;
            main += Math.Min(3, Math.Max(0, damage - 1)) / 64.0;
        }
        loss = BetaModel.ExactHealthLoss(new[] { rolled }, 3, 1, out _).Value;
        Near(rolled.Rows.Sum(row => row.AfterDefense.Expected), mean, "two shield states match enumerated rolls and misses");
        Near(loss.Temporary, temporary, "joint shield distribution matches enumerated temporary HP loss");
        Near(loss.Main, main, "joint shield distribution matches enumerated main HP loss");
    }

    static void MixedPhysicalEnergyShields()
    {
        var defense = new DefenseProfile { Complete = true, OrderedPhysicalSourcesKnown = true,
            OrderedEnergySourcesKnown = true, HasConsumablePool = true, PhysicalPool = (5, 4) };
        defense.PhysicalSequenceSources.Add((0, 5, 4));
        defense.EnergySequenceSources[DamageKind.Fire] = new System.Collections.Generic.List<(int, int, int)> { (1, 3, 3) };
        defense.EnergyPools[DamageKind.Fire] = (3, 3);
        defense.Reduction[DamageKind.Fire] = 3;
        BetaSnapshot Build(bool rolled = false, bool fireIgnoresReduction = false)
        {
            var physical = new DamageComponentSnapshot(new DamageTerm(0, 1, 4, true) { Kind = DamageKind.Physical }, false, null);
            var fire = new DamageComponentSnapshot(new DamageTerm(0, 1, 5, false) {
                Kind = DamageKind.Fire, IgnoreReduction = fireIgnoresReduction }, false, null);
            var input = new BetaInput("fighter", "target", "sword", "turn", "mixed", 8, rolled ? 0 : 100, rolled ? 11 : 1,
                0, 1, 4, 20, 1, true, true, true, attackPenalties: new[] { 0, 0 }, components: new[] { physical, fire }, defense: defense)
                .WithConcealment(0, "mixed");
            return BetaModel.Build(rolled ? input : input.WithActionAttackFlags(true, false, false), "mixed");
        }

        Check(SupportedCombatRules.Copy(defense).OrderedEnergySourcesKnown, "energy order proof survives the defense snapshot");
        var mixed = Build();
        Check(mixed.Rows.All(row => row.AfterDefense.Reason == "readonly-ordered-mixed-shield-sequence"), "mixed shields are modeled together");
        Near(mixed.Rows[0].AfterDefense.Expected, 2, "each pool can only absorb its own damage type on the first strike");
        Near(mixed.Rows[1].AfterDefense.Expected, 8, "depleted energy and one physical shield point leave eight damage on the next strike");
        var loss = BetaModel.ExactHealthLoss(new[] { mixed }, 20, 3, out _).Value;
        Near(loss.Main, 7, "mixed shield state reaches the main HP projection");
        Near(loss.Temporary, 3, "mixed shield state reaches the temporary HP projection");

        var rolled = Build(rolled: true);
        loss = BetaModel.ExactHealthLoss(new[] { rolled }, 20, 3, out _).Value;
        Near(rolled.Rows.Sum(row => row.AfterDefense.Expected), 3.5, "two hits occur one quarter of the time and a miss spends neither shield");
        Near(loss.Main, 1.75, "only the two-hit branch reaches main HP");
        Near(loss.Temporary, 1.75, "each single hit consumes two temporary HP");

        defense.ClusteredStart = defense.ClusteredWeapon = ClusteredAttackKind.Ranged;
        mixed = Build(fireIgnoresReduction: true);
        Near(mixed.Rows[0].AfterDefense.Expected, 5, "the fire component ignores reduction without changing the physical shield");
        Near(mixed.Rows[1].AfterDefense.Expected, 9, "only physical reduction is accumulated for clustered attacks");
        defense.OrderedEnergySourcesKnown = false;
        var partial = BetaModel.ForDisplay(Build());
        Check(partial.Rows.All(row => row.AfterDefense.Approximate), "unverified mixed pool order preserves partial damage");
        Check(!BetaModel.ExactHealthLoss(new[] { partial }, 20, 3, out _).HasValue, "unknown energy pool scope precludes exact health projection");
    }

    static void OnlyRelevantProtectionEntersWeaponDamage()
    {
        var fire = new DamageComponentSnapshot(new DamageTerm(0, 1, 10, false) { Kind = DamageKind.Fire }, true, null);
        var physical = new DamageComponentSnapshot(new DamageTerm(0, 1, 10, true) { Kind = DamageKind.Physical }, true, null);
        var energy = new DefenseProfile { Complete = true, OrderedPhysicalSourcesKnown = true,
            OrderedEnergySourcesKnown = true, EnergyPoolsComplete = true };
        SupportedCombatRules.AddEnergyResistance(energy, DamageKind.Fire, 6, 0, remainingPool: 6);

        BetaInput Weapon(DefenseProfile defense, DamageComponentSnapshot component, string weapon)
            => new BetaInput("fighter", "target", weapon, "turn", weapon, 8, 0, 11, 0, 1, 10, 20, 1,
                true, true, true, attackPenalties: new[] { 0 }, components: new[] { component }, defense: defense)
                .WithConcealment(0, weapon);

        var sword = Weapon(energy, physical, "sword");
        var ordinary = BetaModel.Build(sword, "sword");
        Check(!ordinary.Rows[0].AfterDefense.Approximate && sword.Defense.HasConsumablePool,
            "irrelevant fire protection stays in captured evidence and does not force approximate sword damage");
        Near(ordinary.Rows[0].AfterDefense.Expected, 5, "a fire pool cannot absorb the physical strike");
        var loss = BetaModel.ExactHealthLoss(new[] { ordinary }, 20, 5, out var reason);
        Check(loss.HasValue, "unmatched protection allows an exact HP distribution: " + reason);
        Near(loss.Value.Temporary, 2.5, "a fifty-percent sword hit consumes five temporary HP");
        Near(loss.Value.Main, 2.5, "a fire pool cannot prevent the remaining body damage");

        var enchanted = BetaModel.Build(sword.WithPreparedDamage(new() { fire }), "enchanted");
        Near(enchanted.Rows[0].AfterDefense.Expected, 7, "a newly prepared fire component makes the original pool relevant");
        loss = BetaModel.ExactHealthLoss(new[] { enchanted }, 20, 10, out reason);
        Check(loss.HasValue, "prepared damage refreshes the pool view: " + reason);
        Near(loss.Value.Main, 2, "only four fire damage survives along with the physical damage");
        var enchantedSequence = BetaModel.Build(sword.WithPlannedAttacks(new[] { 0, 0 }, new[] { 0, 1 }, groupCount: 1)
            .WithPreparedDamage(new() { fire }), "enchanted-sequence");
        Near(enchantedSequence.Rows[1].AfterDefense.Expected, 8.5, "prepared fire damage spends the restored pool across attacks");
        var preparedLoss = BetaModel.ExactHealthLoss(new[] { enchantedSequence }, 20, 20, out reason);
        Check(preparedLoss.HasValue, "the prepared fire pool reaches the full attack HP distribution: " + reason);
        Near(preparedLoss.Value.Main, 3.5, "the matching pool is spent once across two prepared hits");

        var first = BetaModel.Build(sword.WithPlannedAttacks(new[] { 0 }, new[] { 0 }, groupCount: 2), "first");
        var second = BetaModel.Build(Weapon(energy, fire, "fire-weapon")
            .WithPlannedAttacks(new[] { 0 }, new[] { 1 }, groupCount: 2), "second");
        var combined = BetaModel.BuildSequence(new[] { second, first });
        Near(combined[0].Rows[0].AfterDefense.Expected, 2, "a different weapon in the same attack retains the fire pool");
        Near(combined[1].Rows[0].AfterDefense.Expected, 5, "the first weapon does not spend the other weapon's protection");
        loss = BetaModel.ExactHealthLoss(combined, 20, 10, out reason);
        Check(loss.HasValue, "mixed weapon groups share the retained protection state: " + reason);
        Near(loss.Value.Temporary, 6, "physical and fire attacks share temporary HP after defenses");
        Near(loss.Value.Main, 1, "both hits are needed to exceed ten temporary HP");

        var stone = new DefenseProfile { Complete = true, PhysicalPool = (6, 6) };
        var energyOnly = BetaModel.Build(Weapon(stone, fire, "energy-only"), "energy-only");
        loss = BetaModel.ExactHealthLoss(new[] { energyOnly }, 20, 5, out reason);
        Check(loss.HasValue && !energyOnly.Rows[0].AfterDefense.Approximate, "a known physical pool is irrelevant to pure fire: " + reason);
        Near(loss.Value.Main, 2.5, "physical protection does not absorb the known energy damage");

        var stackedProtection = SupportedCombatRules.Copy(energy);
        stackedProtection.PhysicalPool = (6, 6);
        stackedProtection.PhysicalSequenceSources.Add((1, 6, 6));
        var twoPhysical = BetaModel.Build(Weapon(stackedProtection, physical, "two-physical")
            .WithPlannedAttacks(new[] { 0, 0 }, new[] { 0, 1 }, groupCount: 1), "two-physical");
        loss = BetaModel.ExactHealthLoss(new[] { twoPhysical }, 20, 5, out reason);
        Check(loss.HasValue, "ignoring fire must retain the relevant single physical pool for exact HP: " + reason);
        Near(twoPhysical.Rows.Sum(row => row.AfterDefense.Expected), 5.5, "two physical hits exhaust the physical pool only");
        Near(loss.Value.Temporary, 3.25, "irrelevant fire protection leaves the single-pool temporary HP calculation intact");
        Near(loss.Value.Main, 2.25, "the second physical hit reaches body HP after the first hit spends the shield");

        energy.EnergyPoolsComplete = false;
        energy.OrderedEnergySourcesKnown = false;
        var unknown = BetaModel.Build(Weapon(energy, physical, "unknown-pool"), "unknown-pool");
        Check(unknown.Input.DefenseForDamage.HasConsumablePool &&
            !BetaModel.ExactHealthLoss(new[] { unknown }, 20, 5, out _).HasValue,
            "incomplete pool capture cannot be ruled out just because the known pool is fire");
    }

    static void EnergyOrderingFollowsDamageKinds()
    {
        var fire = new DamageComponentSnapshot(new DamageTerm(0, 1, 10, false) { Kind = DamageKind.Fire }, true, null);
        var cold = new DamageComponentSnapshot(new DamageTerm(0, 1, 10, false) { Kind = DamageKind.Cold }, true, null);
        var defense = new DefenseProfile { Complete = true, OrderedPhysicalSourcesKnown = true, EnergyPoolsComplete = true };
        SupportedCombatRules.AddEnergyResistance(defense, DamageKind.Fire, 6, 0, remainingPool: 6);
        SupportedCombatRules.AddEnergyResistance(defense, DamageKind.Cold, 6, 1, remainingPool: 6);
        var dependent = new System.Collections.Generic.HashSet<DamageKind> { DamageKind.Cold };
        SupportedCombatRules.SetEnergyPoolOrder(defense, knownSources: true, dependent);
        Check(!defense.OrderedEnergySourcesKnown && defense.OrderedEnergyPoolKinds.SetEquals(new[] { DamageKind.Fire }),
            "a linked cold buff blocks ordering only for its own consumable defense");

        BetaInput Attack(DefenseProfile profile, DamageComponentSnapshot damage) =>
            new BetaInput("fighter", "target", "sword", "turn", "typed-pools", 8, 0, 11, 0, 1, 10, 20, 1,
                true, true, true, attackPenalties: new[] { 0, 0 }, components: new[] { damage }, defense: profile)
                .WithConcealment(0, "typed-pools");

        var flameSword = Attack(defense, fire);
        var fireOnly = BetaModel.Build(flameSword, "fire-only");
        Near(fireOnly.Rows.Sum(row => row.AfterDefense.Expected), 5.5, "fire damage consumes only the verified fire pool");
        var loss = BetaModel.ExactHealthLoss(new[] { fireOnly }, 20, 5, out string reason);
        Check(loss.HasValue, "an unrelated dependent cold source does not block exact fire HP: " + reason);
        Near(loss.Value.Temporary, 3.25, "the surviving fire pool uses the same distribution for temporary HP");
        Near(loss.Value.Main, 2.25, "body damage requires both fire strikes to hit");

        var mixed = BetaModel.ForDisplay(BetaModel.Build(flameSword.WithPreparedDamage(new() { cold }), "fire-and-cold"));
        Check(mixed.Rows.All(row => row.AfterDefense.Approximate) &&
            !BetaModel.ExactHealthLoss(new[] { mixed }, 20, 5, out _).HasValue,
            "adding cold damage makes the dependent defense relevant to the same combat preview");

        defense.EnergySequenceSources[DamageKind.Cold][0] = (-1, 6, 6);
        dependent.Clear();
        SupportedCombatRules.SetEnergyPoolOrder(defense, knownSources: true, dependent);
        Check(defense.OrderedEnergyPoolKinds.SetEquals(new[] { DamageKind.Fire }),
            "a missing cold registration slot does not remove fire ordering proof");

        var physicalUnordered = SupportedCombatRules.Copy(defense);
        physicalUnordered.OrderedPhysicalSourcesKnown = false;
        physicalUnordered.PhysicalPool = (6, 6);
        physicalUnordered.PhysicalSequenceSources.Add((-1, 6, 6));
        var pureFire = BetaModel.Build(Attack(physicalUnordered, fire), "fire-with-unknown-physical-order");
        Check(BetaModel.ExactHealthLoss(new[] { pureFire }, 20, 5, out _).HasValue &&
            pureFire.Input.Defense.HasPhysicalPool && !pureFire.Input.DefenseForDamage.HasPhysicalPool,
            "irrelevant physical ordering does not block the verified fire pool");

        var bypass = new DefenseProfile { Complete = true, OrderedPhysicalSourcesKnown = true, EnergyPoolsComplete = true };
        bypass.EnergyBypassSources[DamageKind.Cold] = "cold bypass";
        SupportedCombatRules.AddEnergyResistance(bypass, DamageKind.Fire, 6, 0, remainingPool: 6);
        SupportedCombatRules.SetEnergyPoolOrder(bypass, knownSources: true, dependent);
        var knownBypass = Attack(bypass, fire);
        Check(!knownBypass.Defense.OrderedEnergySourcesKnown && knownBypass.DefenseForDamage.OrderedEnergySourcesKnown,
            "a bypass for an unused kind keeps the selected fire ordering exact");
        mixed = BetaModel.ForDisplay(BetaModel.Build(knownBypass.WithPreparedDamage(new() { cold }), "bypassed-cold"));
        Check(mixed.Rows.All(row => row.AfterDefense.Approximate) &&
            !BetaModel.ExactHealthLoss(new[] { mixed }, 20, 5, out _).HasValue,
            "a dealt bypassed element retains the uncertainty about its skipped source");

        SupportedCombatRules.SetEnergyPoolOrder(bypass, knownSources: false, dependent);
        Check(bypass.OrderedEnergyPoolKinds.Count == 0 &&
            !Attack(bypass, fire).DefenseForDamage.OrderedEnergySourcesKnown,
            "unknown global source selection cannot be promoted to kind-specific proof");
    }

    static void SeveralEnergyComponentsInOneHit()
    {
        var defense = new DefenseProfile { Complete = true, OrderedPhysicalSourcesKnown = true, OrderedEnergySourcesKnown = true,
            HasConsumablePool = true, PhysicalPool = (3, 2) };
        defense.PhysicalSequenceSources.Add((0, 3, 2));
        defense.EnergySequenceSources[DamageKind.Fire] = new System.Collections.Generic.List<(int, int, int)> { (1, 4, 3), (2, -1, 2) };
        defense.EnergySequenceSources[DamageKind.Cold] = new System.Collections.Generic.List<(int, int, int)> { (3, 4, 4) };
        defense.EnergyPools[DamageKind.Fire] = (4, 3);
        defense.EnergyPools[DamageKind.Cold] = (4, 4);
        defense.Reduction[DamageKind.Fire] = 3;
        defense.Reduction[DamageKind.Cold] = 4;

        DamageComponentSnapshot Part(DamageKind kind, int points, bool ignores = false) => new DamageComponentSnapshot(
            new DamageTerm(0, 1, points, false) { Kind = kind, IgnoreReduction = ignores }, false, null);
        BetaSnapshot Build(bool firstFireBypasses = false, bool reverseFire = false)
        {
            var fireA = Part(DamageKind.Fire, 2, firstFireBypasses);
            var fireB = Part(DamageKind.Fire, 4);
            var parts = new[] { Part(DamageKind.Physical, 3), reverseFire ? fireB : fireA,
                Part(DamageKind.Cold, 6), reverseFire ? fireA : fireB };
            var input = new BetaInput("fighter", "target", "mixed-weapon", "turn", "several-energy", 8, 100, 1,
                0, 1, 3, 20, 1, true, true, true, attackPenalties: new[] { 0, 0 }, components: parts, defense: defense)
                .WithActionAttackFlags(true, false, false);
            return BetaModel.Build(input, "several-energy");
        }

        var mixed = Build();
        Near(mixed.Rows[0].AfterDefense.Expected, 6, "same-kind terms compete for a single hit limit and do not reselect the fixed resistance mid-hit");
        Near(mixed.Rows[1].AfterDefense.Expected, 12, "the next hit reevaluates fire, cold and physical capacities");
        var loss = BetaModel.ExactHealthLoss(new[] { mixed }, 20, 3, out _).Value;
        Near(loss.Main, 15, "several energy components compose to exact main HP loss");
        Near(loss.Temporary, 3, "same-hit protection applies before temporary HP");
        Near(Build(firstFireBypasses: true).Rows[0].AfterDefense.Expected, 8, "a bypass component spends the first two points for the following fire component");
        Near(Build(firstFireBypasses: true, reverseFire: true).Rows[0].AfterDefense.Expected, 6,
            "moving the bypass component after ordinary damage changes absorption within that element");
    }
}
