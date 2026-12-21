using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CombatPreview;
static class SpellPreviewTests
{
    static int count;
    static void Check(bool value, string reason) { count++; if (!value) throw new Exception(reason); }
    static void Near(double actual, double expected, string reason) { Check(Math.Abs(actual - expected) < 1e-10, reason); }
    public static void Run()
    {
        var reflected = new Dictionary<string, object> { { "spellEffectBlock", "Reflected" } };
        var reflectedEstimate = SpellDisplayEstimate.Read(reflected, new List<SpellCheckRecord>());
        var reflectedHealth = HealthProjectionSelection.SpellDisplay(reflected, 100, 100, 12,
            reflectedEstimate, false, out var reflectedMain, out var reflectedTemp);
        Check(reflectedEstimate.Source == "spellReflected" && reflectedEstimate.Damage == 0 &&
            reflectedEstimate.Hit == 0 && reflectedMain == 0 && reflectedTemp == 0 &&
            Equals(reflectedHealth["basis"], "spell-reflected"), "reflection suppresses every original-target effect and HP loss");
        var reflectedTable = SpellOutcomePresentation.Build(reflected, new List<SpellCheckRecord>());
        Check(reflectedTable.Rows.Count == 1 && reflectedTable.Rows[0].Chance == 1 &&
            reflectedTable.Rows[0].Effect == "시전자에게 되돌아감", "reflection outcome precedes target saves and SR");
        Check(SpellDamageMath.AngelSwordDice(10, false, false) == (2, 0) &&
            SpellDamageMath.AngelSwordDice(10, true, false) == (4, 0) &&
            SpellDamageMath.AngelSwordDice(10, false, true) == (0, 20) &&
            SpellDamageMath.AngelSwordDice(10, true, true) == (0, 40), "native Angel Sword dice/cloak/maximized bonus");
        var swordBonus = SpellDamageMath.AngelSwordDice(10, true, false);
        Near(SpellDamageMath.Mean(36 + swordBonus.Dice, 10, SpellDamageMath.BolsteredBonus(36) + swordBonus.Bonus).Value,
            292, "Storm of Justice uses base 36 dice for Bolstered before Angel Sword +4");
        var objectDefense = new DefenseProfile { Complete = true };
        objectDefense.Hardness[DamageKind.Holy] = 10;
        objectDefense.ObjectDurability[DamageKind.Holy] = .5;
        var objectPart = new SpellRollPart { Kind = DamageKind.Holy, Dice = 0, Sides = 1, Bonus = 208, FailedFactor = 1, PassedFactor = 1 }.WithDefense(objectDefense);
        Near(objectPart.MeanAfterDefense(false).Value, 94, "observed object durability then hardness");
        var empty = new Dictionary<string, object>();
        var unknown = SpellDisplayEstimate.Read(empty, new List<SpellCheckRecord>());
        Near(unknown.Hit, .5, "unreadable spell uses explicit hit prior");
        Near(unknown.Damage, 1.75, "unreadable spell uses disclosed single die estimate");
        var invalid = SpellDisplayEstimate.Read(empty, new List<SpellCheckRecord> { null,
            new SpellCheckRecord { Kind = "attack", Probability = double.NaN, VisibilityMiss = double.PositiveInfinity, AcOnlyProbability = 2 } });
        Near(invalid.Hit, .5, "invalid probabilities use the same fallback as missing probabilities");
        Check(invalid.HitEstimated, "invalid observed probability is marked estimated");
        var unresolvedBranch = new Dictionary<string, object> {
            { "directDamageNoAttackRoll", true }, { "spellDamage", new Dictionary<string, object> {
                { "deliveryCount", 1 }, { "terms", new List<Dictionary<string, object>> {
                    new Dictionary<string, object> { { "hpDamage", true }, { "branchCandidate", true },
                        { "meanPerApplicationRaw", 10.5 } }
                } }
            } }
        };
        var unresolvedDamage = SpellDisplayEstimate.Read(unresolvedBranch, new[] {
            new SpellCheckRecord { Kind = "save", Status = "Unavailable" }
        });
        var unresolvedProjection = HealthProjectionSelection.SpellDisplay(unresolvedBranch, 100, 100, 0,
            unresolvedDamage, false, out var unresolvedMain, out _);
        Check(unresolvedDamage.DamageUnavailable && !unresolvedMain.HasValue && unresolvedProjection["displayedTotalLoss"] == null,
            "a missing conditional branch cannot become known zero HP loss");
        var partialParams = new Dictionary<string, object> {
            { "parameterStatus", "ReadOnlyPartial" }, { "stagedOutcome", new Dictionary<string, object> { { "expectedDamage", 40d } } }
        };
        var partialEstimate = SpellDisplayEstimate.Read(partialParams, null);
        var partialHealth = HealthProjectionSelection.SpellDisplay(partialParams, 100, 100, 0, partialEstimate, false, out var partialMain, out _);
        Check(partialEstimate.Approximate && partialMain == 40 && Equals(partialHealth["approximate"], true),
            "known spell effects and numeric estimates survive a missing independent parameter adjustment");
        var fire = new Dictionary<string, object> { { "hpDamage", true }, { "meanWithRegisteredResistance", 16d } };
        var unholy = new Dictionary<string, object> { { "hpDamage", true }, { "meanPerApplicationRaw", 26d } };
        var ray = new Dictionary<string, object> { { "spellDamage", new Dictionary<string, object> { { "deliveryCount", 3 },
            { "terms", new List<Dictionary<string, object>> { fire, unholy } } } } };
        var rayEstimate = SpellDisplayEstimate.Read(ray, new List<SpellCheckRecord> { new SpellCheckRecord {
            Kind = "attack", Status = "Unavailable", Reason = "ConsumableRerollAcrossDeliverySequence", AcOnlyProbability = .8 } });
        Near(rayEstimate.Hit, .8, "unavailable multi-ray sequence retains its observed AC probability");
        Near(rayEstimate.Damage, .8 * 3 * 42, "all rays and both typed damage components included");
        var huge = new Dictionary<string, object> { { "hpDamage", true }, { "meanPerApplicationRaw", double.MaxValue }, { "meanRepeats", 2 } };
        var overflowModel = new Dictionary<string, object> { { "spellDamage", new Dictionary<string, object> {
            { "terms", new List<Dictionary<string, object>> { huge } } } } };
        var overflow = SpellDisplayEstimate.Read(overflowModel, null);
        Near(overflow.Damage, 1.75, "overflow in a fallback spell formula uses a finite estimate");
        Check(overflow.Basis.Contains("1d6") && overflow.Approximate, "overflow fallback discloses its assumption");
        Check(!rayEstimate.Basis.Contains("균등"), "unbranched damage does not claim equal branch weights");
        var approximateBranch = SpellDisplayEstimate.Read(new Dictionary<string, object> {
            { "branchPreview", new Dictionary<string, object> { { "expectedDamage", 8d }, { "approximate", true } } }
        }, new List<SpellCheckRecord> { new SpellCheckRecord { Kind = "attack", Status = "Estimated", Probability = .95 } });
        Check(approximateBranch.Approximate && approximateBranch.HitEstimated, "retain estimate flags from branch and attack calculations");
        var projectedDamage = new Dictionary<string, object> {
            { "expectedDamage", 23d }, { "extraPackets", 1 }, { "extrasInTotal", true }
        };
        var competingTerms = new Dictionary<string, object> {
            { "sequenceProjection", projectedDamage }, { "expectedSupportedTotal", 17d }
        };
        var competingModels = new Dictionary<string, object> { { "spellDamage", competingTerms } };
        var projected = SpellDisplayEstimate.Read(competingModels, null);
        Near(projected.Damage, 23, "selected sequence owns the displayed total");
        Check(projected.Source == "sequenceProjection" && projected.ExtraPacketsInSelectedTotal == true,
            "selected sequence reports its riders");
        // CL 14, +2 active penetration, -5 command penalty, self SR 25: 14 through 20 pass.
        var selfPass = new D20RollModel().Resistance(14 + 2 - 5, 25);
        Near(selfPass, .35, "Negated spellblight uses the check penalty against caster resistance");
        var casterGate = new Dictionary<string, object> { { "pass", selfPass } };
        competingModels["castResistanceCheck"] = casterGate;
        var gated = SpellDisplayEstimate.Read(competingModels, null);
        Near(gated.ConditionalDamage, 23, "full sequence damage remains conditional on casting");
        Near(gated.Damage, 23 * .35, "one whole-cast gate weights the full sequence");
        var castWithHealth = new Dictionary<string, object> {
            { "castFailureCheck", new Dictionary<string, object> { { "pass", SpellFailureMath.Pass(25, 20) } } },
            { "branchPreview", new Dictionary<string, object> {
                { "expectedDamage", 15d }, { "expectedHpLoss", 7d }, { "expectedTemporaryHpLoss", 8d }
            } }
        };
        var display = SpellDisplayEstimate.Read(castWithHealth, null);
        var health = HealthProjectionSelection.SpellDisplay(castWithHealth, 100, 100, 10, display, false,
            out var mainLoss, out var tempLoss);
        Near(display.Damage, 9, "cast failure weights displayed damage");
        var outcomes = SpellOutcomePresentation.Build(castWithHealth, new List<SpellCheckRecord>(), display.KnownCastPass, display.CastPass.HasValue);
        Near(outcomes.Rows[0].Chance.Value, .4, "outcome table uses the same cast pass for the failure branch");
        Near(mainLoss.Value, 4.2, "exact damage distribution retains expected main HP loss after cast failure");
        Near(tempLoss.Value, 4.8, "exact damage distribution retains expected temporary HP loss after cast failure");
        Near((double)health["displayedTotalLoss"], 9, "health bar consumes both cast-weighted losses");
        Check(Equals(health["approximate"], false), "exact damage distribution preserves its precision");
        var branch = (Dictionary<string, object>)castWithHealth["branchPreview"];
        branch.Remove("expectedHpLoss");
        branch.Remove("expectedTemporaryHpLoss");
        health = HealthProjectionSelection.SpellDisplay(castWithHealth, 100, 100, 10, display, false,
            out mainLoss, out tempLoss);
        Near(mainLoss.Value, 3, "mean recovery absorbs temporary HP before applying cast pass to main HP loss");
        Near(tempLoss.Value, 6, "mean recovery applies cast pass to absorbed temporary HP");
        Check(Equals(health["approximate"], true), "mean recovery is marked as approximate");
        castWithHealth.Remove("branchPreview");
        ((Dictionary<string, object>)castWithHealth["castFailureCheck"])["pass"] = 0d;
        display = SpellDisplayEstimate.Read(castWithHealth, null);
        health = HealthProjectionSelection.SpellDisplay(castWithHealth, 100, 100, 10, display, false, out mainLoss, out tempLoss);
        Check(mainLoss == 0 && tempLoss == 0 && Equals(health["approximate"], false),
            "a blocked cast removes both health losses even without an available damage formula");
        casterGate["pass"] = null;
        gated = SpellDisplayEstimate.Read(competingModels, null);
        Check(gated.CastPass == null && gated.Damage == 23, "unread cast chance keeps a conditional preview");
        casterGate["pass"] = 0d;
        gated = SpellDisplayEstimate.Read(competingModels, null);
        Check(gated.Damage == 0 && gated.Source == "castFailure" && !gated.Approximate &&
            SpellCastProbability.Weight(null, 0) == 0, "known failed cast has no damage even with incomplete HP");
        competingModels.Remove("castResistanceCheck");
        Check(SpellFailureMath.ArcaneChance(35, 15, -40, -5, -10, false, false) == 10,
            "armor reductions cannot drain shield or universal failure");
        Check(SpellFailureMath.ArcaneChance(35, 15, 0, 0, 15, true, true) == 15,
            "proficiency bypasses its equipment slots only");
        Check(SpellFailureMath.ArcaneChance(null, null, 10, 15, 7, false, false) == 7,
            "an equipment shift cannot create a penalty for a missing slot");
        Check(SpellFailureMath.EquipmentShift(35, .5f, 0f, 1) == -17 &&
            SpellFailureMath.EquipmentShift(35, .5f, -1f, 2) == -37,
            "game scales each source by rank before truncating toward zero");
        Near(SpellFailureMath.Pass(25, 20), .6, "ordinary and arcane failures use separate d100 rolls");
        Near(SpellFailureMath.Pass(0, 137), 0, "a chance over 100 cannot succeed");
        var failure = new Dictionary<string, object> { { "pass", SpellFailureMath.Pass(25, 20) } };
        competingModels["castFailureCheck"] = failure;
        casterGate["pass"] = .5d;
        competingModels["castResistanceCheck"] = casterGate;
        var bothGates = SpellDisplayEstimate.Read(competingModels, null);
        Near(bothGates.Damage, 23 * .5 * .6, "combined cast checks reach displayed damage once");
        casterGate["pass"] = null;
        failure["pass"] = 0d;
        Check(SpellDisplayEstimate.Read(competingModels, null).Damage == 0,
            "certain failure still blocks a cast when an earlier stage is unavailable");
        competingModels.Remove("castFailureCheck");
        competingModels.Remove("castResistanceCheck");
        int normalDc = SpellConcentrationMath.Difficulty(4, false);
        int severeDc = SpellConcentrationMath.Difficulty(4, true);
        Check(normalDc == 19 && severeDc == 23, "one condition roll uses effective spell level, doubled for severe interference");
        var concentrationDice = new D20RollModel();
        Near(concentrationDice.Resistance(17, normalDc), .95, "ordinary concentration succeeds on rolls 2 through 20");
        Near(concentrationDice.Resistance(17, severeDc), .75, "severe concentration succeeds on rolls 6 through 20");
        Near(concentrationDice.Resistance(18, normalDc), 1, "concentration has no automatic failure on a natural one");
        Near(concentrationDice.Resistance(2, severeDc), 0, "concentration has no automatic success on a natural twenty");
        Check(D20CheckApplicability.Includes(D20CheckScope.All, D20CheckScope.None)
            && !D20CheckApplicability.Includes(D20CheckScope.Concentration, D20CheckScope.None)
            && D20CheckApplicability.Includes(D20CheckScope.Concentration, D20CheckScope.Concentration),
            "only all-roll effects match defensive casting, concentration effects match the ordinary event");
        var concentrationCharge = new D20Modifier { FactKey = "concentration-charge",
            Rerolls = 1, TakeBest = true, ConsumeWhenApplied = true, RollOnlySourceChecks = D20CheckScope.Concentration };
        concentrationDice.Modifiers.Add(concentrationCharge);
        concentrationDice.ConsumesEffect = true;
        Check(SpellConcentrationMath.ConsumesOnlyConcentrationEffects(concentrationDice),
            "the pure concentration source can be resolved within the cast checks");
        Near(SpellConcentrationMath.OrderedPass(concentrationDice, 0, 11, 11).Value, .375,
            "the first check rolls twice for 75 percent; the second spends no charge and passes half the time");
        concentrationCharge.Charges = 2;
        Near(SpellConcentrationMath.OrderedPass(concentrationDice, 0, 11, 11).Value, .5625,
            "two charges allow one reroll on each of the two checks");
        concentrationCharge.Charges = 1;
        concentrationCharge.Compare = 2;
        concentrationCharge.CompareValue = 11;
        Near(SpellConcentrationMath.OrderedPass(concentrationDice, 0, 11, 11).Value, .5,
            "successful first checks keep the charge on half the rolls and spend it on one quarter");
        concentrationCharge.RollOnlySourceChecks = D20CheckScope.All;
        Check(!SpellConcentrationMath.ConsumesOnlyConcentrationEffects(concentrationDice),
            "a shared source may also change delivery and cannot be treated as a cast-only multiplier");
        var castD20 = new SpellCastD20State();
        concentrationCharge.SingleRollComponentSource = true;
        concentrationCharge.TakeBest = false;
        concentrationCharge.Compare = 0;
        concentrationCharge.Charges = 2;
        Check(castD20.Advance(concentrationDice, 0, new int?[] { null }, out double? defensiveGate),
            "an unconditional defensive roll can consume a charge even without a possible reaction");
        Near(defensiveGate.Value, 1, "the defensive roll without a reaction does not gate the cast");
        castD20.PrepareDelivery();
        var afterDefense = castD20.Apply(concentrationDice);
        Check(afterDefense.Modifiers.Single().Charges == 1 && concentrationCharge.Charges == 2,
            "projection preserves the real snapshot and subtracts one charge before concentration");
        Check(castD20.Advance(concentrationDice, 0, new int?[] { 11 }, out double? concentrationGate),
            "successful concentration branches all use the second charge");
        Near(concentrationGate.Value, .25, "both dice must meet DC 11 under disadvantage");
        castD20.PrepareDelivery();
        var atDelivery = castD20.Apply(concentrationDice);
        Check(castD20.Spent[concentrationCharge.FactKey] == 2 && !atDelivery.ConsumesEffect && atDelivery.Modifiers.Count == 0,
            "the shared source is exhausted before the delivery rolls");
        double firstAttack = atDelivery.Attack(0, 11, false);
        double targetResistance = atDelivery.Resistance(0, 11);
        Near(10 * concentrationGate.Value * firstAttack * targetResistance, .625,
            "damage pays concentration once and uses normal attack and SR after both charges are spent");

        concentrationCharge.TakeBest = true;
        concentrationCharge.Charges = 1;
        concentrationCharge.Compare = 1;
        concentrationCharge.CompareValue = 10;
        castD20 = new SpellCastD20State();
        Check(castD20.Advance(concentrationDice, 0, new int?[] { null }, out _),
            "the defensive roll preserves both possible charge states");
        castD20.PrepareDelivery();
        Check(castD20.DeliveryStateCount == 2 && castD20.Spent.Count == 0,
            "mixed branches cannot be represented as one spent charge");
        Check(castD20.Advance(concentrationDice, 0, new int?[] { 11 }, out double? filteredGate),
            "later concentration uses both incoming histories");
        castD20.PrepareDelivery();
        Check(castD20.DeliveryStateCount == 1 && castD20.Spent[concentrationCharge.FactKey] == 1,
            "a high roll always consumes the charge if it was not spent earlier, so successful branches converge");
        Near(filteredGate.Value, .5, "both incoming histories can pass only on a high first roll");

        concentrationCharge.Compare = 2;
        concentrationCharge.CompareValue = 11;
        castD20 = new SpellCastD20State();
        Check(castD20.Advance(concentrationDice, 0, new int?[] { null }, out _),
            "the low-half trigger consumes on half the defensive rolls");
        castD20.PrepareDelivery();
        Near(castD20.AverageSingleRoll(concentrationDice, model => model.Resistance(0, 11)).Value, .625,
            "the surviving half with advantage has 75 percent penetration, and the depleted half has 50 percent");
        Near(castD20.AverageSingleRoll(concentrationDice, model => model.SkillResistance(0, 11, false, 0)).Value, .625,
            "the same conditional state distribution feeds skill-based penetration");
        Check(concentrationCharge.Charges == 1, "averaging uses read-only roll models");

        Check(castD20.Advance(concentrationDice, 0, new int?[] { 11 }, out double? jointGate),
            "a gated roll filters and reweights both defensive histories before SR");
        Near(jointGate.Value, .625, "from the two equally weighted histories, concentration passes at 50 and 75 percent");
        castD20.PrepareDelivery();
        Near(castD20.AverageSingleRoll(concentrationDice, model => model.Resistance(0, 11)).Value, .6,
            "the 40 percent retained and 60 percent depleted branches average to 60 percent");
        Near(jointGate.Value * .6, .375, "the gate and subsequent weighted SR reflect both stages once");

        castD20 = new SpellCastD20State();
        Check(castD20.Advance(concentrationDice, 0, new int?[] { null }, out _),
            "mixed projectile starts from the defensive roll distribution");
        castD20.PrepareDelivery();
        var launchSlots = castD20.ReadLaunchSlots(concentrationDice, out var initialStates);
        var launch = ProjectileRerollSequence.ReadIndependent(concentrationDice, 0, 11, 21, false,
            0, 11, false, 0, 1, launchSlots, initialRemoved: initialStates);
        var resistance = D20RollLifecycle.ReadResistance(concentrationDice, 0, 11, true, attackSequence: launch);
        var packets = new[] { new SpellRollPart { Dice = 1, Sides = 1, Bonus = 9, Kind = DamageKind.Direct } };
        var oneRay = SpellSequenceMath.Compute(packets, 1, .5, .5, 1, 30, 4,
            rerolls: launch, repeatedResistance: resistance);
        Near(launch.MeanHit(1), .625, "attack marginal starts at the conditioned caster distribution");
        Near(oneRay.ExpectedDamage, 3.75, "mixing joint attack and resistance paths gives 37.5 percent of casts");
        Near(oneRay.MeanTrackedPenetration.Value, .6, "impact resistance is conditional on the body hit history");
        Near(oneRay.TemporaryHpLoss, 1.5, "temporary HP is consumed only on successful damage");
        Near(oneRay.HpLoss, 2.25, "the same successful branches deal six points to main HP");
        var twoRays = SpellSequenceMath.Compute(packets, 2, .5, .5, 1, 30, 4,
            rerolls: launch, repeatedResistance: resistance, launchBeforeResistance: true);
        Near(twoRays.ExpectedDamage, 6.40625, "two attacks finish spending first; surviving charges then pass through both impacts");

        var unequalStarts = new Dictionary<int, double> { [0] = .25, [1] = .75 };
        var unequalLaunch = ProjectileRerollSequence.ReadIndependent(concentrationDice, 0, 11, 21, false,
            0, 11, false, 0, 1, launchSlots, initialRemoved: unequalStarts);
        var different = SpellSequenceMath.Compute(packets, 1, .5, .5, 1, 30, 4,
            rerolls: unequalLaunch, repeatedResistance: resistance);
        Near(different.ExpectedDamage, 3.125, "identical transition rows with unequal seed weights use a different cached projection");

        var skillRolls = new D20RollModel { ConsumesEffect = true };
        var conditionalSkill = new D20Modifier { FactKey = "shared-skill", Rerolls = 1, TakeBest = true,
            OnlyIfFailed = true, ConsumeWhenApplied = true, SingleRollComponentSource = true,
            RollOnlySourceChecks = D20CheckScope.All };
        skillRolls.Modifiers.Add(conditionalSkill);
        var afterSkill = new SpellCastD20State();
        Check(afterSkill.AdvanceSkill(skillRolls, 5, 16, out var skillPass),
            "Spell Fool can condition later rolls on a reroll tied to the skill's original DC and bonus");
        Near(skillPass.Value, .75, "ten faces pass without consuming and ten low faces can reroll for success");
        afterSkill.PrepareDelivery();
        Check(afterSkill.DeliveryStateCount == 2 && afterSkill.Spent.Count == 0,
            "both retained and depleted histories survive the skill check");
        var follows = new D20RollModel { ConsumesEffect = true };
        var unconditional = conditionalSkill.WithCharges(1);
        unconditional.OnlyIfFailed = false;
        follows.Modifiers.Add(unconditional);
        Near(afterSkill.AverageSingleRoll(follows, model => model.Resistance(0, 11)).Value, 2d / 3,
            "the charge stays active in two thirds of successful spell commands");
        Check(afterSkill.Advance(follows, 0, new int?[] { 11 }, out var afterSkillConcentration),
            "ordinary concentration can follow the skill check with the same fact");
        Near(skillPass.Value * afterSkillConcentration.Value, .5, "the combined skill and concentration check is weighted once");
        afterSkill.PrepareDelivery();
        Check(afterSkill.DeliveryStateCount == 1 && !afterSkill.Apply(follows).ConsumesEffect,
            "concentration leaves no charge at the launch for any successful cast");

        var priorDefense = new SpellCastD20State();
        var defense = new D20RollModel { ConsumesEffect = true };
        var lowOnly = unconditional.WithCharges(1);
        lowOnly.Compare = 2;
        lowOnly.CompareValue = 11;
        defense.Modifiers.Add(lowOnly);
        Check(priorDefense.Advance(defense, 0, new int?[] { null }, out _) && priorDefense.Affects(skillRolls),
            "defensive casting can partly spend the same source before the skill");
        Check(priorDefense.AdvanceSkill(skillRolls, 5, 16, out var conditionalPass),
            "the skill phase receives the defensive distribution");
        Near(conditionalPass.Value, .625, "half the histories use a plain skill roll and half can reroll failures");
        priorDefense.PrepareDelivery();
        Near(priorDefense.AverageSingleRoll(follows, model => model.Resistance(0, 11)).Value, .6,
            "the resulting skill-success histories enter delivery as sixty percent depleted and forty percent retained");

        var savingRolls = new D20RollModel { ConsumesEffect = true };
        var saveCharge = new D20Modifier { FactKey = "shared-caster-save", Charges = 1, TakeBest = true, Rerolls = 1,
            OnlyIfFailed = true, ConsumeWhenApplied = true, SingleRollComponentSource = true,
            RollOnlySourceChecks = D20CheckScope.All };
        savingRolls.Modifiers.Add(saveCharge);
        var fromSave = new SpellCastD20State();
        Check(fromSave.AdvanceSave(savingRolls, 5, 16, out var casterSavePass),
            "a caster save uses preliminary native feedback and a resolved final modifier");
        Near(casterSavePass.Value, .75, "fifteen faces trigger the reroll even though the final bonus rescues five of them");
        fromSave.PrepareDelivery();
        var afterSaveRoll = new D20RollModel { ConsumesEffect = true };
        var saveToSr = saveCharge.WithCharges(1);
        saveToSr.OnlyIfFailed = false;
        afterSaveRoll.Modifiers.Add(saveToSr);
        Near(fromSave.AverageSingleRoll(afterSaveRoll, model => model.Resistance(0, 11)).Value, 7d / 12,
            "only one third of passed caster saves keep the charge for later resistance");
        Near(casterSavePass.Value * 7d / 12, .4375, "saving throw and target penetration combine without independent rerolls");
        var naturalSave = new SpellCastD20State();
        var normalSave = new D20RollModel();
        Check(naturalSave.AdvanceSave(normalSave, 100, 9, out var triviallyEasy),
            "the rule supports a caster save that would pass by total on all dice");
        Check(naturalSave.AdvanceSave(normalSave, 0, 50, out var impossibleByTotal),
            "the rule supports a caster save that would fail by total on all dice");
        Near(triviallyEasy.Value, .95, "a natural one still fails the easy caster save");
        Near(impossibleByTotal.Value, .05, "a natural twenty still succeeds on the high DC caster save");

        var negationRolls = new D20RollModel { ConsumesEffect = true };
        negationRolls.Modifiers.Add(new D20Modifier { FactKey = "concentration-and-self-resistance", Rerolls = 1,
            TakeBest = true, Compare = 2, CompareValue = 11, ConsumeWhenApplied = true, SingleRollComponentSource = true,
            RollOnlySourceChecks = D20CheckScope.Concentration | D20CheckScope.Resistance });
        double CastThroughSelfResistance(bool rollResistance, bool blocksOnFailure)
        {
            var cast = new SpellCastD20State();
            Check(cast.Advance(negationRolls, 0, new int?[] { 11 }, out var impededPass), "impeded magic rolls first");
            double? resistancePass = 1;
            if (rollResistance)
                Check(cast.Advance(negationRolls, 0, new int?[] { blocksOnFailure ? (int?)11 : null }, out resistancePass),
                    "caster resistance can spend the same charge after impeded magic");
            Check(cast.Advance(negationRolls, 0, new int?[] { 11 }, out var ordinaryPass), "ordinary concentration rolls last");
            var flags = new Dictionary<string, object> {
                ["castImpededMagicCheck"] = new Dictionary<string, object> { ["pass"] = impededPass.Value },
                ["castResistanceCheck"] = new Dictionary<string, object> { ["pass"] = resistancePass.Value },
                ["castConcentrationCheck"] = new Dictionary<string, object> { ["pass"] = ordinaryPass.Value }
            };
            double result = SpellCastProbability.ReadKnown(flags, out bool complete);
            Check(complete, "the split concentration gates and self SR all feed the reported cast probability");
            return result;
        }
        Near(CastThroughSelfResistance(true, true), .3125, "three gated rolls share the charge in engine order");
        Near(CastThroughSelfResistance(true, false), .4375, "an unchecked resistance outcome still spends charges");
        Near(CastThroughSelfResistance(false, false), .5, "a real bypass leaves the charge intact for the next check");

        var replacementSkill = new SpellCastD20State();
        Check(replacementSkill.AdvanceSkill(skillRolls, 5, 16, out var ignoredSkillResult, ignoreFailure: true),
            "a resistance replacement succeeds for cast purposes even when the skill check failed");
        Near(ignoredSkillResult.Value, 1, "all skill branches continue when SR cannot block");
        replacementSkill.PrepareDelivery();
        Near(replacementSkill.AverageSingleRoll(follows, model => model.Resistance(0, 11)).Value, .625,
            "successful and unsuccessful skill branches both preserve their actual spend");

        const string reserve = "skill-success-bonus";
        var noSkillReroll = new D20RollModel();
        var skillReserve = new SpellCastD20State();
        Check(skillReserve.AdvanceSkill(noSkillReroll, 0, 11, out var reservePass, successFact: reserve, successBonus: 5),
            "a success-only bonus tracks its own fact even without a d20 modifier");
        Near(reservePass.Value, .75, "five faces are rescued and ten faces already pass");
        skillReserve.PrepareDelivery();
        Near(skillReserve.AverageSingleRoll(noSkillReroll, (rolls, spent) =>
            rolls.SkillResistance(0, 11, false, spent.ContainsKey(reserve) ? 0 : 5)).Value, 2d / 3,
            "only the rescued branches lose the bonus in the next skill resistance");

        var seedSlots = skillReserve.ReadLaunchSlots(noSkillReroll, out var seedWeights);
        var seedAttack = ProjectileRerollSequence.ReadIndependent(noSkillReroll, 0, 11, 21, false,
            0, 11, false, 0, 1, seedSlots, initialRemoved: seedWeights);
        var skillImpact = D20RollLifecycle.ReadSkillResistance(noSkillReroll, 0, 11, 5, null, seedAttack, reserve);
        var skillPacket = new[] { new SpellRollPart { Dice = 1, Sides = 1, Bonus = 9, Kind = DamageKind.Direct } };
        var supportedImpact = SpellSequenceMath.Compute(skillPacket, 1, .5, .5, 1, 30, 4,
            rerolls: seedAttack, repeatedResistance: skillImpact);
        Near(supportedImpact.ExpectedDamage, 10d / 3, "the skill success resource survives into the attack/SR joint distribution");
        Near(reservePass.Value * supportedImpact.ExpectedDamage, 2.5, "cast probability is applied to the joint distribution once");

        var repeatedSkill = D20RollLifecycle.ReadSkillResistance(noSkillReroll, 0, 11, 5, null, successFact: reserve);
        var repeatedSkillDamage = SpellSequenceMath.Compute(skillPacket, 2, 1, .75, 1, 30, 4,
            repeatedResistance: repeatedSkill);
        Near(repeatedSkillDamage.ExpectedDamage, 14.375, "the next resistance has a plain roll on the quarter that used the reserve");

        var ignoredSkill = new SpellCastD20State();
        Check(ignoredSkill.AdvanceSkill(noSkillReroll, 0, 11, out var unconditionalSkill, ignoreFailure: true,
            successFact: reserve, successBonus: 5), "the ignored skill result retains failed histories");
        Near(unconditionalSkill.Value, 1, "the ignored resistance cannot cancel a cast");
        ignoredSkill.PrepareDelivery();
        Near(ignoredSkill.AverageSingleRoll(noSkillReroll, (rolls, spent) =>
            rolls.SkillResistance(0, 11, false, spent.ContainsKey(reserve) ? 0 : 5)).Value, .6875,
            "low failing rolls do not spend the reserve even when the cast goes through");

        const string saveReserve = "saving-throw-success-bonus";
        var saveReserveState = new SpellCastD20State();
        Check(saveReserveState.AdvanceSave(normalSave, 0, 21, out var highSave, saveReserve, 5),
            "a single saving throw can consume the success bonus");
        Near(highSave.Value, .25, "five high outcomes including natural twenty pass at DC 21");
        Check(saveReserveState.AdvanceSave(normalSave, 0, 11, out var nextSave, saveReserve, 5),
            "the next check shares the success source");
        Near(nextSave.Value, .5, "even a natural twenty can spend the source when its numerical total needs the bonus");

        var easySaveReserve = new SpellCastD20State();
        Check(easySaveReserve.AdvanceSave(normalSave, 0, 6, out var easySave, saveReserve, 5)
            && easySave.HasValue, "saving throw success bonus can bridge a low total");
        Near(easySave.Value, .95, "a natural one is excluded even when its numerical total would pass");

        var targetReserve = new D20RollModel { SaveSuccessFact = saveReserve, SaveSuccessBonus = 5 };
        Near(targetReserve.PredictedSaveFailure(0, 11, false).Value, .25,
            "one target save can be rescued by the verified reserve");
        Near(targetReserve.PredictedSaveFailure(0, 11, true).Value, .5,
            "Persistent Spell triggers a new save event after the reserve may have been consumed");
        var dual = D20SaveSequence.Compute(targetReserve, 0, 11, true, targetReserve, 0, 11);
        Near(dual.FirstFailure, .5, "the tracked target model includes the persistent Will retry");
        Near(dual.SecondFailureIfReached.Value, .5625,
            "the Fortitude stage includes failed Will histories with the reserve intact and gone");
        Near(dual.BothFailure, .28125, "the two persistent saving stages are not independent");
        var unmodified = D20SaveSequence.Compute(targetReserve, 0, 11, false, targetReserve, 0, 11);
        Near(unmodified.BothFailure, .0625, "an ordinary failure never spent the reserve, so the next save can use it");
        var targetSequence = D20SaveSequence.ReadRepeated(targetReserve, 0, 11, false);
        Check(targetSequence.ByRemoved.Count == 2, "a successful damage-preventing save can deplete the reserve for the next projectile");
        Near(targetSequence.ByRemoved.Single(row => row.Key != 0).Value.Where(x => x.Failed).Sum(x => x.P),
            .5, "after removal the next target save uses its baseline probability");
        Check(targetReserve.AfterSpending(new Dictionary<string, int> { [saveReserve] = 1 }).SaveSuccessFact == null
            && targetReserve.SaveSuccessFact == saveReserve,
            "projected removal does not mutate the cached target read");

        int historyWork = 0;
        var saveHistory = D20SaveSequence.Split(targetReserve, 0, 11, false, null, ref historyWork);
        Near(saveHistory.Failure, .25, "the action tree begins from the live success reserve");
        var afterSuccess = D20SaveSequence.Split(targetReserve, 0, 11, false, saveHistory.Passed, ref historyWork);
        var afterFailure = D20SaveSequence.Split(targetReserve, 0, 11, false, saveHistory.Failed, ref historyWork);
        Near(afterSuccess.Failure, 1d / 3, "a child reached after success sees a mixture of retained and spent reserves");
        Near(afterFailure.Failure, .25, "a child reached after failure retains the whole reserve");
        var siblingAfterChild = D20SaveSequence.Split(targetReserve, 0, 11, false, afterSuccess.Passed, ref historyWork);
        Near(siblingAfterChild.Failure, .375, "a later action retains the child save's history even once the parent result resumes");
        var spentHistory = D20SaveSequence.Split(targetReserve, 0, 21, false, null, ref historyWork).Passed;
        var secondSource = new D20RollModel { SaveSuccessFact = "second-reserve", SaveSuccessBonus = 5 };
        var nextOwner = D20SaveSequence.Split(secondSource, 0, 11, false, spentHistory, ref historyWork);
        Near(nextOwner.Failure, .25, "a new slot is added without inheriting the earlier source's depletion");

        var unresolvedCast = new Dictionary<string, object>(competingModels) {
            { "unresolvedPreDeliveryD20", "PreDeliveryD20StatesDiverge" },
            { "castConcentrationCheck", new Dictionary<string, object> { { "pass", .5d } } }
        };
        var unresolvedPreview = SpellDisplayEstimate.Read(unresolvedCast, null);
        Check(unresolvedPreview.Approximate && unresolvedPreview.CastPass == .5,
            "the unresolved joint delivery marks damage approximate while preserving a known cast pass");
        var unresolvedHealth = HealthProjectionSelection.SpellDisplay(unresolvedCast, 100, 100, 10, unresolvedPreview,
            false, out _, out _);
        Check(Equals(unresolvedHealth["approximate"], true)
            && Equals(unresolvedHealth["basis"], "unresolved-pre-delivery-d20-states"),
            "the uncertain delivery is also visible on the health projection");

        concentrationDice = new D20RollModel();
        Check(SpellConcentrationMath.ShieldedAllyBonus(4) == 5 && SpellConcentrationMath.ShieldedAllyBonus(6) == 6 &&
            SpellConcentrationMath.ShieldedAllyBonus(7) == 6, "heavy and tower shields give the larger ally bonus");
        competingModels["castConcentrationCheck"] = new Dictionary<string, object> {
            { "pass", concentrationDice.Resistance(17, severeDc) }
        };
        Near(SpellDisplayEstimate.Read(competingModels, null).Damage, 23 * .75,
            "concentration changes the entire displayed spell expectation once");
        Check(SpellConcentrationMath.NoReactiveInterruption(1, false) == 1,
            "an assured defensive roll with no counterstrike avoids the reactive branch");
        Check(!SpellConcentrationMath.NoReactiveInterruption(1, true).HasValue,
            "a successful defensive roll can trigger counterstrike");
        Check(!SpellConcentrationMath.NoReactiveInterruption(0, false).HasValue,
            "a failed defensive roll opens an attack branch without proving spell failure");
        competingModels["castInterruptionCheck"] = new Dictionary<string, object> {
            { "defensivePass", .5d }
        };
        var conditionalCast = SpellDisplayEstimate.Read(competingModels, null);
        Check(!conditionalCast.CastPass.HasValue, "defensive failure alone cannot determine cast interruption");
        Near(conditionalCast.Damage, 23 * .75, "an unknown reaction does not drop other verified cast checks");
        var conditionalHealth = HealthProjectionSelection.SpellDisplay(competingModels, 100, 100, 10, conditionalCast,
            false, out var conditionalMainLoss, out var conditionalTempLoss);
        Near(conditionalMainLoss.Value, 13 * .75, "known concentration affects HP conditional on an unknown interruption");
        Near(conditionalTempLoss.Value, 10 * .75, "known concentration affects temporary HP conditional on an unknown interruption");
        Check(Equals(conditionalHealth["approximate"], true), "unknown reactive damage marks the displayed HP conditional");
        var conditionalOutcomes = SpellOutcomePresentation.Build(competingModels, new List<SpellCheckRecord>(), conditionalCast.KnownCastPass, conditionalCast.CastPass.HasValue);
        Near(conditionalOutcomes.Rows[0].Chance.Value, .25, "known cast failure reaches the conditional outcome table");
        Check(conditionalOutcomes.Note.Contains("미확인"), "conditional outcome table discloses unresolved interruption");
        competingModels.Remove("castInterruptionCheck");
        competingModels.Remove("castConcentrationCheck");
        var selfSave = new Dictionary<string, object> { { "pass", 1 - new D20RollModel().SaveFailure(10, 16, false) } };
        competingModels["castSelfSaveCheck"] = selfSave;
        competingModels["castFailureCheck"] = new Dictionary<string, object> { { "pass", .6d } };
        var selfSaveDisplay = SpellDisplayEstimate.Read(competingModels, null);
        Near(selfSaveDisplay.CastPass.Value, .45, "caster save passes on 6 through 20 and combines with cast failure");
        Near(selfSaveDisplay.Damage, 23 * .45, "caster save weights the complete spell");
        selfSave["pass"] = 0d;
        Check(SpellDisplayEstimate.Read(competingModels, null).Damage == 0, "a caster effect can block the spell without a roll");
        Check(SpellOutcomePresentation.Build(competingModels, new List<SpellCheckRecord>()).Rows[0].Chance == 1,
            "a deterministic caster action block is exposed in the result table");
        selfSave.Remove("pass");
        var unknownSave = SpellDisplayEstimate.Read(competingModels, null);
        Check(!unknownSave.CastPass.HasValue, "an unresolved caster save remains conditional");
        Near(unknownSave.Damage, 23 * .6, "unknown caster save preserves mapped spell failure");
        competingModels.Remove("castSelfSaveCheck");
        competingModels.Remove("castFailureCheck");
        var contextLevels = SpellParameterRules.ClassAbilityLevels(15);
        Check(contextLevels.CasterLevel == 15 && contextLevels.SpellLevel == 7,
            "class-based parameters use class level and integer half class level");
        Check(SpellParameterRules.CasterLevel(contextLevels.CasterLevel, 2) == 17,
            "active caster-level bonus applies after the class-level replacement");
        Check(SpellParameterRules.CasterLevel(0, 2) == 3,
            "rule clamps the base caster level before active modifiers");
        Check(SpellDamageMath.BolsteredBonus(2) == 4 && SpellDamageMath.BolsteredBonus(5) == 10,
            "Bolstered uses the reevaluated dice count even when no unit modifiers apply");
        int commandLevel = 6;
        int effectiveFromConversion = SpellParameterRules.EffectiveLevel(commandLevel, 2, 0);
        Check(effectiveFromConversion == 4, "a converted spell uses the source slot and the selected spell's metamagic cost");
        Check(SpellParameterRules.EffectiveLevel(commandLevel, 2, 2) == 6,
            "Heighten is added after deducting the selected spell's slot cost");
        int spellFoolDc = SpellConcentrationMath.SpellFoolDifficulty(commandLevel);
        Check(SpellConcentrationMath.Difficulty(effectiveFromConversion, false) == 19 && spellFoolDc == 22,
            "converted spell command and effective spell levels remain separate");
        Check(spellFoolDc == 22, "SpellFool uses the command spell level including slot cost");
        var spellFoolRoll = new D20RollModel();
        Near(spellFoolRoll.SkillResistance(10, spellFoolDc, false, 0), .45, "SpellFool skill passes with rolls 12 through 20");
        Near(spellFoolRoll.SkillResistance(21, spellFoolDc, false, 0), 1, "SpellFool skill can pass on a natural one");
        competingModels["castSpellFoolCheck"] = new Dictionary<string, object> {
            { "pass", spellFoolRoll.SkillResistance(10, spellFoolDc, false, 0) }
        };
        competingModels["castConcentrationCheck"] = new Dictionary<string, object> { { "pass", .75d } };
        Near(SpellDisplayEstimate.Read(competingModels, null).Damage, 23 * .45 * .75,
            "SpellFool and ordinary concentration remain separate checks");
        competingModels.Remove("castSpellFoolCheck");
        competingModels.Remove("castConcentrationCheck");
        competingModels["branchPreview"] = new Dictionary<string, object> {
            { "expectedDamage", 29d }, { "extrasInTotal", false }
        };
        var selectedBranch = SpellDisplayEstimate.Read(competingModels, null);
        Near(selectedBranch.Damage, 29, "known branch total wins");
        Check(selectedBranch.Source == "branchPreview" && selectedBranch.ExtraPacketsInSelectedTotal == false,
            "branch does not inherit the unselected sequence's rider metadata");
        competingModels.Remove("branchPreview");
        projectedDamage["expectedDamage"] = null;
        var budgetFallback = SpellDisplayEstimate.Read(competingModels, null);
        Near(budgetFallback.Damage, 17, "unavailable distribution retains partial preview");
        Check(budgetFallback.Source == "supportedTerms" && budgetFallback.Approximate && budgetFallback.ExtraPacketsExcluded,
            "fallback discloses the detected rider it omitted");
        var weaponActionMetadata = new Dictionary<string, object> {
            { "directDamageNoAttackRoll", true },
            { "spellDamage", new Dictionary<string, object> {
                { "weaponActionCount", 1 }, { "scanTruncated", false }, { "unloadedLinks", 0 },
                { "terms", new List<Dictionary<string, object>>() }
            } },
            { "weaponActionPreview", new Dictionary<string, object> { { "hit", .7 }, { "expectedDamage", 22d } } }
        };
        var weaponAction = SpellDisplayEstimate.Read(weaponActionMetadata, null);
        Check(weaponAction.Source == "weaponActionPreview" && !weaponAction.Direct, "action weapons have their own hit source");
        Near(weaponAction.Hit, .7, "weapon action uses the shared weapon model hit chance");
        Near(weaponAction.Damage, 22, "weapon action avoids generic spell damage");
        weaponActionMetadata.Remove("weaponActionPreview");
        var unresolvedWeaponAction = SpellDisplayEstimate.Read(weaponActionMetadata, null);
        Check(!unresolvedWeaponAction.Direct && unresolvedWeaponAction.Approximate && unresolvedWeaponAction.Damage > 0,
            "a recognized but unresolved weapon action must not be labeled a zero-damage spell");
        var fortune = new SpellCheckRecord { Kind = "attack", Status = "Unavailable", AcOnlyProbability = .9975,
            RerollSpentPerAttack = .05, HitWithoutReroll = .95, VisibilityMiss = 0 };
        var rays = SpellDisplayEstimate.Read(ray, new List<SpellCheckRecord> { fortune });
        double hitSum = 3 * .95 + .0475 * (1 + .95 + .95 * .95);
        Near(rays.Hit, hitSum / 3, "per-ray mean after a natural-one reroll is spent");
        Near(rays.Damage, 42 * hitSum, "damage uses each ray's remaining reroll chance");
        ray["registeredSpellImmunity"] = true;
        Near(SpellDisplayEstimate.Read(ray, new List<SpellCheckRecord>()).Damage, 0, "immunity stays zero");
        var residual = SpellPreviewMath.ResistanceThreshold(22, true, 8, 1, true);
        Check(residual == 2 && SpellPreviewMath.ResistanceGate(false, false, true, true) == SpellResistanceGate.AllyExcluded,
            "residual SR from separate bonuses cannot restore an excluded ally roll");
        Check(SpellPreviewMath.ResistanceGate(false, false, true, false) == SpellResistanceGate.Roll,
            "the same flag on a hostile target does not exclude the roll");
        Check(SpellPreviewMath.ResistanceGate(false, true, false, false) == SpellResistanceGate.Immune,
            "an ability without a normal SR roll can still be stopped by spell immunity");
        Check(SpellPreviewMath.ResistanceGate(true, true, true, false) == SpellResistanceGate.Bypassed &&
            SpellPreviewMath.ResistanceGate(true, null, true, false) == SpellResistanceGate.Bypassed,
            "explicit bypass takes priority over active or unread immunity");
        Check(SpellPreviewMath.ResistanceGate(false, null, false, false) == SpellResistanceGate.ImmunityUnknown,
            "no regular resistance roll does not establish immunity status");
        Check(SpellPreviewMath.ResistanceGate(null, true, false, false) == SpellResistanceGate.BypassUnknown,
            "unread active bypass cannot establish a zero application chance");
        foreach (var candidate in new[] { "weaponActionPreview", "pitPreview", "stagedOutcome", "branchPreview" })
        {
            var immuneMetadata = new Dictionary<string, object> { { "registeredSpellImmunity", true },
                { candidate, new Dictionary<string, object> { { "expectedDamage", 17d }, { "expectedHpLoss", 12d },
                    { "expectedTemporaryHpLoss", 5d }, { "hit", .8d } } } };
            var status = new List<SpellCheckRecord> { new SpellCheckRecord { Kind = "sr", Status = "Immune", Probability = 0 } };
            var blocked = SpellDisplayEstimate.Read(immuneMetadata, status);
            Check(blocked.Damage == 0 && !blocked.Approximate && blocked.Source == "registeredSpellImmunity",
                "known immunity owns the expectation even when a candidate damage model exists");
            var loss = HealthProjectionSelection.Select(immuneMetadata, 100, 100, 5, out var authoritative, out var approximate, out var basis);
            Check(loss == 0 && authoritative && !approximate && HealthProjectionSelection.TemporaryLoss(immuneMetadata, 5, basis) == 0,
                "known immunity preserves both HP resources");
            Check(SpellOutcomePresentation.Build(immuneMetadata, status).Rows.Single().Chance == 1,
                "known immunity selects one no-effect outcome");
        }
        Check(ReferenceMatchPolicy.Status(false, true, 0, true, true) == "NotObserved", "no reference is not agreement");
        Check(ReferenceMatchPolicy.Status(true, false, 0, true, true) == "IdentityMismatch", "different target rejected");
        Check(ReferenceMatchPolicy.Status(true, true, -.01, true, true) == "Expired", "clock regression rejected");
        Check(ReferenceMatchPolicy.Status(true, true, .351, true, true) == "Expired", "stale result rejected");
        Check(ReferenceMatchPolicy.Status(true, true, double.NaN, true, true) == "Expired", "invalid clock rejected");
        Check(ReferenceMatchPolicy.Status(true, true, .1, false, true) == "StateChanged", "changed state rejected");
        Check(ReferenceMatchPolicy.Status(true, true, .1, true, false) == "ReferenceChangedState", "reference state mutation rejected");
        Check(ReferenceMatchPolicy.Status(true, true, .35, true, true) == "ComparablePartialModel", "fresh same-state result only partial comparison");
        Check(SpellDamageMath.Rank(5, "AsIs", 0, 0, null, 5) == 5, "CL5 burning hands cap");
        Check(SpellDamageMath.Rank(12, "AsIs", 0, 0, null, 5) == 5, "CL12 burning hands remains 5d4");
        Check(SpellDamageMath.Rank(12, "AsIs", 0, 0, null, 10) == 10, "CL12 fireball caps at 10d6");
        Check(SpellDamageMath.Rank(1, "OnePlusDiv2", 0, 0, null, 5) == 1, "magic missile starts at one");
        Check(SpellDamageMath.Rank(5, "OnePlusDiv2", 0, 0, null, 5) == 3, "magic missile CL5 three missiles");
        Check(SpellDamageMath.Rank(20, "OnePlusDiv2", 0, 0, null, 5) == 5, "magic missile caps at five");
        Check(SpellDamageMath.Rank(7, "StartPlusDivStep", 3, 4, null, 3) == 2, "scorching ray CL7 second ray");
        Check(SpellDamageMath.Rank(11, "StartPlusDivStep", 3, 4, null, 3) == 3, "scorching ray CL11 third ray");
        Check(SpellDamageMath.Rank(5, "DivStep", 0, 0, null, null) == null, "invalid rank divisor unavailable");
        Check(SpellDamageMath.Rank(5, "unknown", 0, 1, null, null) == null, "unknown progression not fabricated");
        Check(SpellDamageMath.Projectiles(5, true, 3) == 3, "rank restricts configured missiles");
        Check(SpellDamageMath.Projectiles(3, true, 7) == 3, "rank cannot create missing projectile slots");
        Check(SpellDamageMath.Projectiles(5, true, null) == null, "unknown count is not one");
        Check(SpellDamageMath.Projectiles(1, false, null) == 1, "fixed projectile independent of CL");
        Near(SpellDamageMath.Mean(5, 6, 0).Value, 17.5, "5d6 base mean");
        Near(SpellDamageMath.Through(SpellPreviewMath.SaveFailure(10, 20),
            SpellDamageMath.MeanHitPoints(5, 6, 0, false, false, false)).Value,
            7.875, "pit initial fall weights 5d6 by the entrance save, not future rounds");
        Near(SpellDamageMath.Through(0, SpellDamageMath.MeanHitPoints(5, 6, 0, false, false, false)).Value,
            0, "pit flight immunity prevents initial falling damage");
        Near(SpellDamageMath.MeanHitPoints(12, 6, 0, false, false, true).Value, 20.75,
            "Hellfire Ray half damage floors the shared twelve-die roll");
        Near(SpellDamageMath.Expected(2, .75, .8, 1, 20.75 + 20.75, 0), 49.8,
            "two Hellfire Rays weight both half-damage components by hit and SR once");
        Near(SpellPreviewMath.AttackHit(20, 16, true), 1, "Always a Chance allows a natural one with enough attack bonus");
        Near(SpellPreviewMath.AttackHit(20, 22, true), .95, "Always a Chance still compares a natural one to AC");
        Near(SpellPreviewMath.RepeatedMiss(.5, 1), .25, "total concealment reroll misses only if both rolls miss");
        Near(SpellPreviewMath.RepeatedMiss(.2, 2), .008, "partial concealment and two retries");
        Near(SpellPreviewMath.ResistancePass(8 + 2 + 2, 23), .5, "caster level and separate stacking penetration feats");
        Near(SpellDamageMath.Mean(1, 4, 1).Value * 3, 10.5, "three magic missiles raw mean");
        Near(SpellDamageMath.Mean(4, 6, 0).Value * 3, 42, "three rays raw mean excludes hit probability");
        Near(SpellDamageMath.Mean(1, 6, -3).Value, 1, "negative bonus clamps each roll before averaging");
        Near(SpellDamageMath.Mean(2, 2, -3).Value, .25, "negative bonus over two dice");
        Near(SpellDamageMath.MeanHitPoints(1, 4, 1, false, true, false).Value, 5,
            "empower multiplies the rolled sum and bonus before flooring");
        Near(SpellDamageMath.MeanHitPoints(1, 4, 1, true, true, false).Value, 7,
            "maximize and empower use the maximum roll and multiplier");
        Near(SpellDamageMath.MeanCappedHpLoss(1, 6, 0, true, true, false, 20, 5).Value, 4,
            "combined metamagic deals nine damage through five temporary HP");
        Near(SpellDamageMath.MeanIndependentHitsHpLoss(1, 6, 0, true, true, false, 0, 1, 2, .5, 20, 9).Value, 2.25,
            "only the two-hit outcome reaches body HP through nine temporary HP");
        Near(SpellDamageMath.ExpectedThroughPool(1, 6, 0, true, true, false, 2, 1, 10, 8).Value, 8,
            "two nine-damage hits exhaust a ten-point pool with eight absorption per hit");
        Near(SpellDamageMath.MeanHitPoints(1, 4, 0, false, false, true).Value, 1.25,
            "half damage rounds per outcome with the game minimum");
        Near(SpellDamageMath.MeanHitPoints(1, 4, 0, false, false, true, 1).Value, .25,
            "registered resistance applies after halving and minimum");
        Near(SpellDamageMath.Expected(2, .75, .8, .5, 10, 4), 8.4,
            "expected spell damage weights both save outcomes and delivery gates");
        Near(SpellDamageMath.Expected(3, 1, 0, 1, 8, 0), 0,
            "unpenetrated spell resistance prevents HP damage");
        double ScreamExpected(int bonus) => SpellDamageMath.Expected(1, 1, .80, .35,
            SpellDamageMath.MeanHitPoints(4, 6, bonus, false, false, false).Value,
            SpellDamageMath.MeanHitPoints(4, 6, bonus, false, false, false, 0, .5).Value);
        Near(ScreamExpected(0), 7.43, "logged Ear-Piercing Scream uses 4d6, SR and Fortitude half damage");
        Near(ScreamExpected(4), 9.59, "enhanced Ear-Piercing Scream uses 4d6+4 under the same checks");
        Near(SpellDamageMath.Through(.80, .35).Value, .28, "unconditional chance to reach failed Fortitude");
        Near(SpellDamageMath.Through(.80, 1 - .35).Value, .52, "unconditional chance to reach half damage");
        Near(SpellDamageMath.Through(0, null).Value, 0, "blocked spell never reaches an unknown save");
        Check(SpellDamageMath.Through(.80, null) == null, "unknown downstream chance stays unknown");
        Near(SpellDamageMath.InstantDeathChance(1, .85, .85), .7225,
            "instant death requires both saves to fail");
        Near(SpellDamageMath.ExpectedLethalSaveHpLoss(1, .85, .85, 30, 10.5), 23.01375,
            "instant death removes remaining HP and a passed second save contributes damage");
        Near(SpellDamageMath.ExpectedLethalSaveHpLoss(0, .85, .85, 30, 10.5), 0,
            "SR blocks all branches");
        Near(SpellDamageMath.MeanCappedHpLoss(3, 6, 0, false, false, false, 3, 3).Value, 633 / 216.0,
            "cap individual damage outcomes after temporary HP");
        Near(SpellDamageMath.MeanCappedHpLoss(1, 4, 0, false, false, false, 1, 0).Value, 1,
            "spell overkill caps each result at remaining HP");
        Near(SpellDamageMath.MeanCappedHpLoss(1, 4, 0, false, false, false, 2, 1, 1).Value, .75,
            "subtract energy resistance and temporary HP before capping HP loss");
        Near(SpellDamageMath.MeanCappedHpLoss(0, 1, 12, false, false, false, 20, 0, 0, .5).Value, 6,
            "observed incorporeal ray damage is halved");
        Near(SpellDamageMath.MeanCappedHpLoss(0, 1, 12, false, false, false, 20, 0, 2, .25).Value, 1,
            "saving throw and incorporeal halves both precede resistance");
        Near(SpellDamageMath.MeanIndependentHitsHpLoss(0, 1, 3, false, false, false, 0, 1, 2, .5, 2, 3).Value, .5,
            "multiple rays share the same temporary HP and cap cumulative overkill");
        Near(SpellDamageMath.MeanHitPoints(1, 4, 0, false, false, false, 0, .75).Value, 1.75,
            "favorable magic save multiplier applies before flooring");
        Near(SpellDamageMath.ExpectedThroughPool(0, 1, 8, false, false, false, 2, 1, 10, 10).Value, 6,
            "second strike sees depleted shared pool");
        Near(SpellDamageMath.ExpectedThroughPool(0, 1, 8, false, false, false, 2, .5, 10, 10).Value, 1.5,
            "misses preserve pool for subsequent strikes");
        Near(SpellDamageMath.ExpectedThroughPool(1, 2, 0, false, false, false, 2, 1, 2, 2).Value, 1,
            "pool is consumed by the realized damage distribution");
        Near(SpellDamageMath.ExpectedThroughPool(0, 1, 8, false, false, false, 3, 1, 20, 4).Value, 12,
            "per-hit absorption cap limits a larger pool");
        Near(SpellDamageMath.ExpectedThroughPool(0, 1, 8, false, false, false, 2, 1, 10, 10, 4).Value, 4,
            "constant resistance takes over when pool falls below its value");
        Near(SpellDamageMath.ExpectedThroughPool(0, 1, 8, false, false, false, 2, 1, 100, 10, 4).Value, 0,
            "trimming excess pool preserves resistance priority");
        Check(!SpellDamageMath.ExpectedThroughPool(0, 1, 8, false, false, false, 2, 1, 4, 10, 4).HasValue,
            "unknown tie order cannot certify subsequent absorption");
        Near(SpellDamageMath.ExpectedThroughOrderedPools(0, 1, 8, false, false, false, 2, 1, 1,
            1, 1, new[] { (5, 5), (5, 5) }).Value, 6, "depleted pool yields to the next registered pool");
        Near(SpellDamageMath.ExpectedThroughOrderedPools(0, 1, 8, false, false, false, 2, .5, 1,
            1, 1, new[] { (10, 10) }).Value, 1.5, "failed delivery gate does not consume protection");
        Near(SpellDamageMath.ExpectedThroughOrderedPools(0, 1, 8, false, false, false, 2, 1, .5,
            1, .5, new[] { (10, 10) }).Value, 2.5, "per-hit save outcomes alter depletion");
        Near(SpellDamageMath.ExpectedThroughOrderedPools(0, 1, 8, false, false, false, 4, 1, 1,
            1, 1, new[] { (5, 5), (5, 5), (5, 5), (5, 5) }).Value, 12,
            "all four registered pools can absorb damage in sequence");
        Near(SpellDamageMath.ExpectedThroughOrderedPools(0, 1, 8, false, false, false, 4, .5, 1,
            1, 1, new[] { (5, 5), (5, 5), (5, 5), (5, 5) }).Value, 6,
            "equivalent remaining balances merge across missed deliveries");
        Near(SpellDamageMath.MeanContextDice(1, 4, 1, false, true, .5, 1, 1).Value, 2.25,
            "shared initializer truncates after its multiplier and the context empower");
        var referenceLog = new List<string>();
        var referenceRecorder = new DiagnosticRecorder(referenceLog.Add, () => 0, "reference-test") { Enabled = true };
        var referenceInput = new BetaInput("c", "t", "w", "turn", "s", 1, 4, 15, 1, 6, 0, 20, 2, false, true, false);
        referenceRecorder.RecordBetaPreview(BetaModel.Build(referenceInput, "reference-preview"), externalReference: new Dictionary<string, object> {
            { "status", "StateChanged" }, { "independentGroundTruth", false }, { "differences", new object[0] } });
        using (var doc = JsonDocument.Parse(referenceLog[0])) {
            var reference = doc.RootElement.GetProperty("hcoReference");
            Check(reference.GetProperty("status").GetString() == "StateChanged", "reference rejection reason survives log serialization");
            Check(!reference.GetProperty("independentGroundTruth").GetBoolean(), "reference never certifies actual accuracy");
            Check(reference.GetProperty("differences").GetArrayLength() == 0, "rejected reference has no numeric difference");
        }
        var attackCheck = new SpellCheckRecord { Kind = "attack", Type = "RangedTouch", Status = "Estimated", Probability = .7, Bonus = 4, Threshold = 11 };
        var saveCheck = new SpellCheckRecord { Kind = "save", Type = "Will", Status = "Estimated", Probability = .35, Bonus = 8, Threshold = 16 };
        var unavailable = new SpellCheckRecord { Kind = "sr", Type = "SpellResistance", Status = "Unavailable", Reason = "NotObserved" };
        var structuredLines = new List<string>();
        var structuredRecorder = new DiagnosticRecorder(structuredLines.Add, () => 10, "structured-spell") { Enabled = true };
        var structuredContext = new DiagnosticContext("caster", "target", "ability", "turn", "unknown", 0, "", false);
        structuredRecorder.RecordSpellPreview(structuredContext, "two checks", new[] { "attack and save are separate" }, false,
            new[] { attackCheck, saveCheck, unavailable }, new Dictionary<string, object> { { "parameterStatus", "Current" }, { "dc", 16 } });
        using (var doc = JsonDocument.Parse(structuredLines[0]))
        {
            var checks = doc.RootElement.GetProperty("checkDetails");
            Near(checks[0].GetProperty("probability").GetDouble(), .7, "spell attack chance retained separately");
            Near(checks[1].GetProperty("probability").GetDouble(), .35, "spell save failure retained separately");
            Check(checks[1].GetProperty("meaning").GetString() == "target-fails-save", "save direction is explicit");
            Check(checks[2].GetProperty("probability").ValueKind == JsonValueKind.Null, "unknown SR is not zero or guaranteed success");
            Check(doc.RootElement.GetProperty("spellMetadata").GetProperty("dc").GetInt32() == 16, "DC source metadata is structured");
        }
        structuredRecorder.RecordSpellObservation("save-event", structuredContext, new Dictionary<string, object> {
            { "checkKind", "save" }, { "dc", 16 }, { "bonus", 8 }, { "die", 4 }, { "passed", false }, { "castContextId", "cast-1" }
        });
        using (var doc = JsonDocument.Parse(structuredLines[1]))
        {
            Check(doc.RootElement.GetProperty("kind").GetString() == "spell-observation", "completed spell checks are separate from weapon observations");
            Check(!doc.RootElement.GetProperty("details").GetProperty("passed").GetBoolean(), "actual save outcome recorded");
            Check(doc.RootElement.GetProperty("comparison").GetString().Contains("no verified"), "source IDs do not falsely certify preview association");
        }
        Near(SpellPreviewMath.SaveFailure(5, 16), .5, "DC16 against +5: fail on 1–10");
        Near(SpellPreviewMath.SaveFailure(5, 16, true), .75, "persistent requires both saves to succeed");
        Near(SpellPreviewMath.SaveFailure(100, 1), .05, "save natural one fails");
        Near(SpellPreviewMath.SaveFailure(-100, 100), .95, "save natural twenty succeeds");
        Near(SpellPreviewMath.SaveFailure(int.MaxValue, int.MinValue), .05, "large save bounds do not overflow");
        Near(SpellPreviewMath.SaveFailure(int.MinValue, int.MaxValue), .95, "large negative save does not overflow");
        Near(SpellPreviewMath.AttackHit(7, 15), .65, "touch AB7 vs AC15 hits on 8–20");
        Near(SpellPreviewMath.AttackHit(100, 1), .95, "attack natural one misses");
        Near(SpellPreviewMath.AttackHit(-100, 100), .05, "attack natural twenty hits");
        Near(SpellPreviewMath.ResistancePass(5, 16), .5, "SR16 vs CL5 passes on 11–20");
        Near(SpellPreviewMath.ResistanceThreshold(22, true, 0, 0, false), 0, "ally exception skips registered SR");
        Near(SpellPreviewMath.ResistanceThreshold(22, true, 8, 1, true), 2, "ally exception retains separate bonuses, penalty and piercing");
        Near(SpellPreviewMath.ResistanceThreshold(22, false, 8, 1, true), 24, "ordinary target retains registered resistance");
        Near(SpellPreviewMath.ResistanceThreshold(0, true, 2, 1, true), 0, "effective SR clamps after all adjustments");
        Near(SpellPreviewMath.ResistancePass(20, 21), 1, "SR checks have no natural-one failure");
        Near(SpellPreviewMath.ResistancePass(0, 21), 0, "SR checks have no natural-twenty success");
        Near(SpellPreviewMath.ResistancePass(int.MaxValue, int.MinValue), 1, "penetration bounds do not overflow");
        Near(SpellPreviewMath.ResistancePass(int.MinValue, int.MaxValue), 0, "negative penetration bounds do not overflow");
        var area = new SpellTargetWindow<string>();
        area.Observe("fireball", "point1", "enemy", true, 1);
        area.Observe("fireball", "point1", "ally", true, 1);
        Check(area.Read("fireball", 1.1).Length == 2, "AoE includes allies as well as enemies reported by game");
        Check(area.Read("fireball", 1.1, out var currentAim).Length == 2 && Equals(currentAim, "point1"),
            "aim anchor is bound to the current area members");
        Check(area.Read("cone", 1.1).Length == 0, "other selected spell cannot borrow area targets");
        Check(area.Read("fireball", 1.26).Length == 0, "stale targeting is not shown as current membership");
        Check(area.Read("fireball", 1.26, out var staleAim).Length == 0 && staleAim == null,
            "expired membership cannot supply an attack target anchor");
        Check(area.Read("fireball", .9).Length == 0, "clock regression rejects future target evidence");
        area.Observe("fireball", "point1", "enemy", false, 1.1);
        Check(area.Read("fireball", 1.1).SequenceEqual(new[] { "ally" }), "game exclusion removes the target immediately");
        area.Observe("fireball", "point2", "new enemy", true, 1.15);
        Check(area.Read("fireball", 1.15).SequenceEqual(new[] { "new enemy" }), "moving aim clears old area members");
        Check(area.Read("fireball", 1.15, out var movedAim).Length == 1 && Equals(movedAim, "point2"),
            "new membership cannot reuse the previous target anchor");
        area.Observe("cone", "point2", "cone enemy", true, 1.16);
        Check(area.Read("fireball", 1.16).Length == 0, "switching spell invalidates previous area");
        area.Clear(); Check(area.Read("cone", 1.17).Length == 0, "disable clears area evidence");
        var lines = new List<string>();
        var recorder = new DiagnosticRecorder(lines.Add, () => 10, "spell-fixture") { Enabled = true };
        var context = new DiagnosticContext("caster", "target", "ability", "turn", "unknown", 0, "", false);
        Check(recorder.RecordSpellPreview(context, "의지 주문 \"표본\"", new[] { "의지 내성 실패 ~50%" }, true), "spell preview writes meaningful diagnostics");
        using (var json = JsonDocument.Parse(lines.Single()))
        {
            var root = json.RootElement;
            Check(root.GetProperty("kind").GetString() == "spell-preview", "spell logs are distinct from weapon events");
            Check(root.GetProperty("observedTargetMembership").GetBoolean(), "AoE membership provenance retained");
            Check(!root.GetProperty("fullConditionsVerified").GetBoolean(), "conditional spell preview never certifies all effects");
            Check(root.GetProperty("checks")[0].GetString() == "의지 내성 실패 ~50%", "displayed checks and recorded checks agree");
        }
        Console.WriteLine("PASS: " + count + " spell attack/save/SR/diagnostic assertions (not game execution)");
    }
}
