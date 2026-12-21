using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    internal static class HealthProjectionSelection
    {
        static Dictionary<string, object> Data(Dictionary<string, object> metadata, string key)
            => metadata != null && metadata.TryGetValue(key, out var value) ? value as Dictionary<string, object> : null;
        static double? Number(Dictionary<string, object> data, string key)
            => data != null && data.TryGetValue(key, out var value) && value is double number
                && !double.IsNaN(number) && !double.IsInfinity(number) && number >= 0 ? (double?)number : null;
        internal static double? MeanLoss(long hp, int maximum, int temporary, double? mean)
            => maximum > 0 && mean.HasValue && mean.Value >= 0 && !double.IsInfinity(mean.Value) && !double.IsNaN(mean.Value)
                ? (double?)Math.Min(Math.Max(0, Math.Min(hp, maximum)), Math.Max(0, mean.Value - Math.Max(0, temporary))) : null;
        internal static double? MeanTemporaryLoss(int temporary, double? mean)
            => mean.HasValue && mean.Value >= 0 && !double.IsInfinity(mean.Value) && !double.IsNaN(mean.Value)
                ? (double?)Math.Min(Math.Max(0, temporary), mean.Value) : null;
        internal static double? TemporaryLoss(Dictionary<string, object> metadata, int temporary, string basis)
        {
            if (temporary <= 0 || basis == "registered-spell-immunity" || basis == "impact-area-target-excluded"
                || basis == "spell-resistance-blocked" || basis == "spell-reflected") return 0;
            if (basis == "secondary-effects-unresolved") return null;
            if (basis == "weapon-action-distribution")
                return Number(Data(metadata, "weaponActionPreview"), "expectedTemporaryHpLoss");
            var pit = Data(metadata, "pitPreview"); var stage = Data(metadata, "stagedOutcome"); var branch = Data(metadata, "branchPreview");
            var source = basis == "initial-pit-fall" ? pit
                : basis == "staged-damage-and-instant-death" ? stage
                : basis == "conditional-action-tree-distribution" ? branch : null;
            if (source != null) return Number(source, "expectedTemporaryHpLoss");
            if (basis == "mean-state-hp-display")
                foreach (var candidate in pit != null ? new[] { pit } : new[] { stage, branch })
                {
                    var loss = MeanTemporaryLoss(temporary, Number(candidate, "expectedDamage"));
                    if (loss.HasValue) return loss;
                }
            return null;
        }
        internal static double? Select(Dictionary<string, object> metadata, long hp, int maximum, int temporary,
            out bool authoritative, out bool approximate, out string basis)
        {
            approximate = false; basis = null;
            var sequence = Data(Data(metadata, "spellDamage"), "sequenceProjection");
            var branch = Data(metadata, "branchPreview");
            bool IncludesWeaponDamage(Dictionary<string, object> projection)
                => projection != null && projection.TryGetValue("preSpellWeaponIncluded", out var included) && Equals(included, true);
            bool hasWeaponDamage = IncludesWeaponDamage(sequence) || IncludesWeaponDamage(branch);
            var spellBlock = SpellEffectBlocks.Read(metadata);
            if (!hasWeaponDamage && spellBlock != SpellEffectBlock.None)
            {
                authoritative = true;
                basis = spellBlock switch {
                    SpellEffectBlock.Immunity => "registered-spell-immunity",
                    SpellEffectBlock.TargetExcluded => "impact-area-target-excluded",
                    SpellEffectBlock.Reflected => "spell-reflected",
                    _ => "spell-resistance-blocked"
                };
                return 0;
            }
            var weapon = Data(metadata, "weaponActionPreview");
            if (weapon != null)
            {
                approximate = true;
                authoritative = true;
                basis = "weapon-action-distribution";
                return Number(weapon, "expectedHpLoss");
            }
            var pit = Data(metadata, "pitPreview"); var stage = Data(metadata, "stagedOutcome");
            authoritative = pit != null || stage != null || branch != null;
            var secondary = Data(metadata, "secondaryTargetEffects");
            if (secondary != null && secondary.TryGetValue("status", out var status) && Equals(status, "Unmodeled"))
            { authoritative = true; basis = "secondary-effects-unresolved"; return null; }
            bool preferWeaponBranch = IncludesWeaponDamage(branch);
            var sources = preferWeaponBranch ? new[] { branch } : pit != null ? new[] { pit } : new[] { stage, branch };
            var labels = preferWeaponBranch ? new[] { "conditional-action-tree-distribution" }
                : pit != null ? new[] { "initial-pit-fall" }
                : new[] { "staged-damage-and-instant-death", "conditional-action-tree-distribution" };
            for (int i = 0; i < sources.Length; i++)
            {
                var loss = Number(sources[i], "expectedHpLoss");
                if (loss.HasValue) { basis = labels[i]; return Math.Min(Math.Max(0, hp), loss.Value); }
            }
            // Only a complete branch mean; never substitute one damage branch
            // for an unknown instant-death probability or collateral effects.
            foreach (var source in sources)
            {
                var loss = MeanLoss(hp, maximum, temporary, Number(source, "expectedDamage"));
                if (loss.HasValue) { approximate = true; basis = "mean-state-hp-display"; return loss; }
            }
            return null;
        }

        internal static Dictionary<string, object> SpellDisplay(Dictionary<string, object> metadata,
            long currentHp, int maximumHp, int temporaryHp, SpellDisplayEstimate estimate, bool shieldApproximate,
            out double? mainLoss, out double? tempHpLoss)
        {
            mainLoss = Select(metadata, currentHp, maximumHp, temporaryHp,
                out bool authoritative, out bool approximateHealth, out string basis);
            tempHpLoss = TemporaryLoss(metadata, temporaryHp, basis);
            bool damageSpell = authoritative;
            if (!authoritative && metadata.TryGetValue("spellDamage", out var damage) && damage is Dictionary<string, object> model
                && model.TryGetValue("terms", out var rawTerms) && rawTerms is List<Dictionary<string, object>> terms)
            {
                damageSpell = terms.Any(term => Equals(term["hpDamage"], true));
                var hpTerms = terms.Where(term => Equals(term["hpDamage"], true)).Take(2).ToArray();
                if (model.TryGetValue("sequenceProjection", out var sequence) && sequence is Dictionary<string, object> projection
                    && Number(projection, "expectedHpLoss") is double sequenceLoss)
                {
                    mainLoss = sequenceLoss;
                    tempHpLoss = temporaryHp == 0 ? 0 : Number(projection, "expectedTemporaryHpLoss");
                    approximateHealth = Equals(projection.TryGetValue("approximate", out var approximate) ? approximate : null, true);
                    basis = approximateHealth ? "approximate-shield-mean-state" : "joint-damage-roll-distribution";
                }
                else if (hpTerms.Length == 1 && hpTerms[0].TryGetValue("expectedSupportedModel", out var expected) && expected is double mean)
                {
                    var term = hpTerms[0];
                    bool single = term.TryGetValue("singleDamageApplication", out var application) && Equals(application, true);
                    if (mean == 0) mainLoss = 0;
                    else if (single || term.ContainsKey("independentDamageApplications"))
                        mainLoss = SpellHpLoss(term, currentHp, temporaryHp);
                    if (mainLoss.HasValue)
                    {
                        basis = "damage-roll-distribution";
                        tempHpLoss = temporaryHp == 0 || mean == 0 ? 0
                            : SpellHpLoss(term, Math.Min(int.MaxValue, currentHp + (long)temporaryHp), 0) - mainLoss;
                    }
                    else
                    {
                        mainLoss = MeanLoss(currentHp, maximumHp, temporaryHp, mean);
                        tempHpLoss = MeanTemporaryLoss(temporaryHp, mean);
                        approximateHealth = true;
                        basis = "mean-state-hp-display";
                    }
                }
                else if (model.TryGetValue("expectedSupportedTotal", out var total) && total is double totalMean)
                {
                    mainLoss = MeanLoss(currentHp, maximumHp, temporaryHp, totalMean);
                    tempHpLoss = MeanTemporaryLoss(temporaryHp, totalMean);
                    approximateHealth = true;
                    basis = "mean-state-hp-display";
                }
            }

            if (estimate.Source == "preSpellWeaponFallback")
            {
                var knownWeapon = Data(metadata, "preSpellWeaponFallback");
                mainLoss = Number(knownWeapon, "expectedHpLoss");
                tempHpLoss = Number(knownWeapon, "expectedTemporaryHpLoss");
                approximateHealth = true;
                damageSpell = true;
                basis = "weapon-damage-before-unresolved-spell-branch";
            }

            var pass = estimate.CastPass;
            if (estimate.DamageUnavailable && pass != 0 && !authoritative)
            {
                mainLoss = null;
                tempHpLoss = temporaryHp <= 0 ? 0 : (double?)null;
                damageSpell = true;
                basis = "unresolved-conditional-hp-damage";
                approximateHealth = true;
            }
            else if (estimate.Source == "preSpellWeaponUnresolved")
            {
                mainLoss = null;
                tempHpLoss = temporaryHp <= 0 ? 0 : (double?)null;
                damageSpell = true;
                basis = "weapon-before-spell-block-unresolved";
                approximateHealth = true;
            }
            else if (pass != 0 && !(mainLoss + tempHpLoss).HasValue)
            {
                mainLoss = MeanLoss(currentHp, maximumHp, temporaryHp, estimate.ConditionalDamage);
                tempHpLoss = MeanTemporaryLoss(temporaryHp, estimate.ConditionalDamage);
                basis = "display-mean-estimate";
                approximateHealth = true;
            }
            if (metadata.ContainsKey("unresolvedPreDeliveryD20") && SpellEffectBlocks.Read(metadata) == SpellEffectBlock.None)
            {
                approximateHealth = true;
                basis = "unresolved-pre-delivery-d20-states";
            }
            mainLoss = SpellCastProbability.Weight(mainLoss, estimate.KnownCastPass);
            tempHpLoss = SpellCastProbability.Weight(tempHpLoss, estimate.KnownCastPass);
            return new Dictionary<string, object> {
                { "currentHp", currentHp }, { "maximumHp", maximumHp }, { "temporaryHp", temporaryHp },
                { "displayedTotalLoss", mainLoss + tempHpLoss }, { "expectedHpLoss", mainLoss },
                { "expectedTemporaryHpLoss", tempHpLoss },
                { "absorptionOrder", "target-defenses-then-temporary-hp-then-main-hp" }, { "basis", basis },
                { "hasDamage", damageSpell }, { "castPass", pass },
                { "approximate", pass != 0 && (approximateHealth || shieldApproximate || estimate.Approximate
                    || estimate.WeaponDamageIncomplete || !pass.HasValue) }
            };
        }

        static double? SpellHpLoss(Dictionary<string, object> term, long hp, int temporaryHp)
        {
            if (Equals(term["registeredEnergyImmunity"], true)) return 0;
            if (!(term["probabilityInputs"] is Dictionary<string, object> inputs)
                || !(term["dice"] is int dice) || !(term["sides"] is int sides) || !(term["bonus"] is int bonus)
                || !(term["registeredResistance"] is int reduction)) return null;
            double decline = (double)term["damageDeclineFactor"];
            double vulnerability = SpellTargetScaling.Factor(term);
            if (term.TryGetValue("independentDamageApplications", out var applications) && applications is int count)
                return SpellDamageMath.MeanIndependentHitsHpLoss(dice, Math.Max(1, sides), bonus,
                    Equals(term["maximize"], true), Equals(term["empower"], true), Equals(term["effectiveHalf"], true),
                    reduction, decline, count, (double)inputs["hitAfterVisibility"], hp, temporaryHp, vulnerability, SpellTargetScaling.Percent(term));
            double? Roll(double factor) => SpellDamageMath.MeanCappedHpLoss(dice, Math.Max(1, sides), bonus,
                Equals(term["maximize"], true), Equals(term["empower"], true), Equals(term["effectiveHalf"], true),
                hp, temporaryHp, reduction, factor * decline, vulnerability, SpellTargetScaling.Percent(term));
            bool hasSave = Equals(term["halfIfSaved"], true);
            double savedFactor = (double)inputs["savedMultiplier"];
            var failed = Roll(hasSave && Equals(inputs["improvedEvasion"], true) ? savedFactor : 1);
            double? passed = !hasSave || Equals(inputs["evasion"], true) ? 0 : Roll(savedFactor);
            return failed.HasValue && passed.HasValue
                ? SpellDamageMath.Expected(1, (double)inputs["hitAfterVisibility"], (double)inputs["srPenetration"],
                    (double)inputs["targetFailsSave"], failed.Value, passed.Value) : (double?)null;
        }
    }
}
