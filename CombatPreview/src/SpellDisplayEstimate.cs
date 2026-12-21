using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    internal sealed class SpellDisplayEstimate
    {
        internal double Hit, Damage, ConditionalDamage;
        internal double? CastPass;
        internal double KnownCastPass;
        internal bool Direct, Approximate, HitEstimated, WeaponDamageIncomplete;
        internal bool? ExtraPacketsInSelectedTotal;
        internal bool ExtraPacketsExcluded;
        internal int? AssumedDeliveryCount;
        internal int ConditionalDamageTermsExcluded;
        internal bool BetweenDeliveryEffectsUnmodeled;
        internal bool DamageUnavailable;
        internal string Basis, Source = "formulaFallback";
        Dictionary<string, object> selectedRiderModel;
        List<(string Source, Dictionary<string, object> Model)> fallbackRiderModels;

        internal IEnumerable<Dictionary<string, object>> RiderSources()
        {
            if (selectedRiderModel != null)
                foreach (var row in Sources(Source, selectedRiderModel, excludedByFallback: false)) yield return row;
            if (fallbackRiderModels != null)
                foreach (var candidate in fallbackRiderModels)
                    foreach (var row in Sources(candidate.Source, candidate.Model, excludedByFallback: true)) yield return row;

            IEnumerable<Dictionary<string, object>> Sources(string source, Dictionary<string, object> model, bool excludedByFallback)
            {
                foreach (var row in Entries(model, null)) yield return row;
                if (Field(model, "outcomes") is IEnumerable<Dictionary<string, object>> branches)
                    foreach (var branch in branches)
                        foreach (var row in Entries(branch, Field(branch, "path"))) yield return row;

                IEnumerable<Dictionary<string, object>> Entries(Dictionary<string, object> data, object branchPath)
                {
                    if (!(Field(data, "extraPacketSources") is IEnumerable<Dictionary<string, object>> rows)) yield break;
                    foreach (var row in rows)
                    {
                        var entry = new Dictionary<string, object>(row) { ["candidateModel"] = source };
                        if (branchPath != null) entry["branchPath"] = branchPath;
                        if (excludedByFallback)
                        {
                            entry["candidateStatus"] = Field(row, "status");
                            entry["status"] = "excluded-by-display-fallback";
                        }
                        yield return entry;
                    }
                }
            }
        }
        static object Field(Dictionary<string, object> data, string key)
            => data != null && data.TryGetValue(key, out var value) ? value : null;
        static double? Number(Dictionary<string, object> data, string key)
        {
            var value = Field(data, key);
            double n = value is int i ? i : value is double d ? d : double.NaN;
            return !double.IsNaN(n) && !double.IsInfinity(n) && n >= 0 ? (double?)n : null;
        }
        internal static SpellDisplayEstimate Read(Dictionary<string, object> metadata, IList<SpellCheckRecord> checks)
        {
            var result = ReadAfterCasting(metadata, checks);
            var branchAnalysis = Field(metadata, "branchAnalysis") as Dictionary<string, object>;
            if (Equals(Field(branchAnalysis, "status"), "MultipleDeliveriesWithBranchActions")
                && SpellEffectBlocks.Read(metadata) == SpellEffectBlock.None)
            {
                result.BetweenDeliveryEffectsUnmodeled = true;
                result.Approximate = true;
                result.Basis += " · 후속 타격 상태 변화 미반영";
            }
            if (metadata != null && metadata.TryGetValue("impactAreaEffectEligible", out var eligible) && eligible == null
                && SpellEffectBlocks.Read(metadata) == SpellEffectBlock.None)
            {
                result.Approximate = true;
                result.Basis += " · 범위 조건 충족 시";
            }
            if (Field(metadata, "unresolvedSharedProjectileResistance") is string)
            {
                result.Approximate = true;
                result.Basis += " · 공격과 관통의 공유 소모 미반영";
            }
            if (Field(metadata, "unresolvedPreDeliveryD20") is string && SpellEffectBlocks.Read(metadata) == SpellEffectBlock.None)
            {
                result.Approximate = true;
                if (!result.Direct) result.HitEstimated = true;
                result.Basis += " · 시전 후 남은 재굴림 상태 일부 미반영";
            }
            if (Equals(Field(metadata, "parameterStatus"), "ReadOnlyPartial") || Equals(Field(metadata, "partialPenetrationBonus"), true)
                || checks?.Any(check => check?.D20Model is Dictionary<string, object> model && Equals(Field(model, "complete"), false)) == true)
            {
                result.Approximate = true;
                result.Basis += " · 일부 주문 보정 미반영";
            }
            result.KnownCastPass = SpellCastProbability.ReadKnown(metadata, out bool complete);
            result.CastPass = complete ? (double?)result.KnownCastPass : null;
            result.ConditionalDamage = result.Damage;
            result.Damage = SpellCastProbability.Weight(result.ConditionalDamage, result.KnownCastPass).Value;
            if (result.CastPass == 0)
            {
                result.Source = "castFailure";
                result.Basis = "시전 실패";
                result.Approximate = false;
                result.DamageUnavailable = false;
                result.ExtraPacketsExcluded = false;
                result.ExtraPacketsInSelectedTotal = null;
                result.AssumedDeliveryCount = null;
                result.ConditionalDamageTermsExcluded = 0;
                result.BetweenDeliveryEffectsUnmodeled = false;
                result.selectedRiderModel = null;
                result.fallbackRiderModels = null;
            }
            return result;
        }

        static SpellDisplayEstimate ReadAfterCasting(Dictionary<string, object> metadata, IList<SpellCheckRecord> checks)
        {
            double? Probability(double? value) => value >= 0 && value <= 1.000000001 ? (double?)Math.Min(1, value.Value) : null;
            var attack = checks?.FirstOrDefault(c => c?.Kind == "attack" && c.Status != "NotIdentified");
            var sr = checks?.FirstOrDefault(c => c?.Kind == "sr");
            var save = checks?.FirstOrDefault(c => c?.IsEntrySave == true)
                ?? checks?.FirstOrDefault(c => c?.Kind == "save" && c.Status != "NotIdentified");
            var model = Field(metadata, "spellDamage") as Dictionary<string, object>;
            var terms = Field(model, "terms") as List<Dictionary<string, object>>;
            bool unmodeledWeaponActions = Number(model, "weaponActionCount") > 0;
            bool direct = !unmodeledWeaponActions && attack == null && (Equals(Field(metadata, "directDamageNoAttackRoll"), true)
                || Equals(Field(metadata, "projectileNeedsAttackRoll"), false));
            var observedHit = Probability(attack?.Probability);
            double hit = observedHit ?? (Probability(attack?.AcOnlyProbability)
                ?? (attack?.Bonus is int ab && attack.Threshold is int ac ? SpellPreviewMath.AttackHit(ab, ac) : direct ? 1 : .5))
                * (1 - (Probability(attack?.VisibilityMiss) ?? 0)) / (1.0 + Math.Max(0, attack?.MirrorImages ?? 0));
            double? knownDeliveries = Number(model, "deliveryCount");
            double deliveries = knownDeliveries ?? 1;
            bool sequence = false;
            if (!observedHit.HasValue && deliveries > 1 && deliveries <= 256 && deliveries == Math.Floor(deliveries)
                && Probability(attack?.RerollSpentPerAttack) is double spent && Probability(attack?.HitWithoutReroll) is double plain
                && Probability(attack?.AcOnlyProbability) is double enhanced)
            {
                double visible = 1 - (Probability(attack.VisibilityMiss) ?? 0);
                double delivery = visible / (1.0 + Math.Max(0, attack.MirrorImages ?? 0));
                double active = 1, total = 0;
                for (int i = 0; i < (int)deliveries; i++)
                {
                    total += delivery * (active * enhanced + (1 - active) * plain);
                    active *= 1 - visible * spent;
                }
                hit = total / deliveries;
                sequence = true;
            }
            var result = new SpellDisplayEstimate { Hit = hit, Direct = direct, HitEstimated = !direct && (!observedHit.HasValue
                || attack.Status == "Estimated" && !attack.AutomaticHit) };
            var projection = Field(model, "sequenceProjection") as Dictionary<string, object>;
            var weaponFallback = Field(metadata, "preSpellWeaponFallback") as Dictionary<string, object>;
            var branchPreview = Field(metadata, "branchPreview") as Dictionary<string, object>;
            bool includesWeaponBranch = Equals(Field(branchPreview, "preSpellWeaponIncluded"), true);
            bool includesWeaponSequence = Equals(Field(projection, "preSpellWeaponIncluded"), true);
            double? knownWeaponDamage = Number(weaponFallback, "expectedDamage");
            if (Field(branchPreview, "spellBlockLabel") is string blocked && !includesWeaponBranch)
            {
                result.Source = "preSpellWeaponUnresolved";
                result.Basis = blocked + " · 활 추가 피해 미확인";
                result.Approximate = true;
                return result;
            }
            var spellBlock = SpellEffectBlocks.Read(metadata, sr);
            if (spellBlock != SpellEffectBlock.None
                && !includesWeaponSequence && !includesWeaponBranch && !knownWeaponDamage.HasValue)
            {
                result.Source = SpellEffectBlocks.Source(spellBlock);
                result.Basis = SpellEffectBlocks.Label(spellBlock);
                if (spellBlock == SpellEffectBlock.Reflected) { result.Hit = 0; result.HitEstimated = false; }
                return result;
            }
            if (Field(metadata, "weaponActionPreview") is Dictionary<string, object> weapon &&
                Probability(Number(weapon, "hit")) is double weaponHit && Number(weapon, "expectedDamage") is double weaponDamage)
            {
                result.Source = "weaponActionPreview";
                result.Direct = false;
                result.Hit = weaponHit;
                result.HitEstimated = true;
                result.Damage = weaponDamage;
                result.Approximate = true;
                result.Basis = "무기 공격 기본 판정";
                return result;
            }
            bool hasSequenceExtras = Number(projection, "extraPackets") > 0;
            List<(string Source, Dictionary<string, object> Model)> fallbackRiders = null;
            var branchOrder = includesWeaponBranch ? new[] { "branchPreview", "pitPreview", "stagedOutcome" }
                : new[] { "pitPreview", "stagedOutcome", "branchPreview" };
            foreach (var source in branchOrder)
                if (Field(metadata, source) is Dictionary<string, object> branchData)
                {
                    if (!(Number(branchData, "expectedDamage") is double branch) ||
                        knownWeaponDamage.HasValue && (source != "branchPreview" || !includesWeaponBranch))
                    {
                        RememberRiders(source, branchData);
                        continue;
                    }
                    result.selectedRiderModel = branchData;
                    result.Source = source;
                    result.Damage = branch;
                    result.ExtraPacketsInSelectedTotal = Field(branchData, "extrasInTotal") as bool?;
                    result.ExtraPacketsExcluded = Number(branchData, "omittedExtraPackets") > 0;
                    result.WeaponDamageIncomplete = Equals(Field(branchData, "preSpellWeaponDamageIncomplete"), true);
                    result.Approximate = Equals(Field(branchData, "approximate"), true) || result.ExtraPacketsExcluded || result.WeaponDamageIncomplete;
                    result.Basis = Field(branchData, "spellBlockLabel") is string block
                        ? block + " · 활 추가 피해만 반영"
                        : Equals(Field(branchData, "primaryDeliveryOnly"), true) ? "첫 전달 기준 · 연쇄 전달 미반영"
                        : result.ExtraPacketsExcluded ? "분기 가중 평균 · 일부 추가 피해 미반영" : "분기 가중 평균";
                    if (result.WeaponDamageIncomplete) result.Basis += " · 일부 활 피해 미확인";
                    return result;
                }
            if (Number(projection, "expectedDamage") is double projected &&
                (!knownWeaponDamage.HasValue || includesWeaponSequence))
            {
                result.selectedRiderModel = projection;
                result.Source = "sequenceProjection";
                result.Damage = projected;
                result.ExtraPacketsInSelectedTotal = Field(projection, "extrasInTotal") as bool?;
                result.ExtraPacketsExcluded = Number(projection, "omittedExtraPackets") > 0
                    || Number(projection, "conditionalRidersOmitted") > 0;
                result.WeaponDamageIncomplete = Equals(Field(projection, "preSpellWeaponDamageIncomplete"), true);
                result.Approximate = Equals(Field(projection, "approximate"), true) || result.WeaponDamageIncomplete ||
                    (Field(model, "ray") != null || Field(model, "projectileCritical") != null) || hasSequenceExtras || result.ExtraPacketsExcluded;
                result.Basis = result.ExtraPacketsExcluded ? "대상 방어 반영 · 조건부 추가 피해 미반영" : "대상 방어 반영";
                if (result.WeaponDamageIncomplete) result.Basis += " · 일부 활 피해 미확인";
                return result;
            }
            RememberRiders("sequenceProjection", projection);
            result.fallbackRiderModels = fallbackRiders;
            if (knownWeaponDamage.HasValue)
            {
                result.Source = "preSpellWeaponFallback";
                result.Basis = "활 추가 피해만 반영 · 주문 분기 미확인";
                result.Damage = knownWeaponDamage.Value;
                result.WeaponDamageIncomplete = Equals(Field(weaponFallback, "preSpellWeaponDamageIncomplete"), true);
                if (result.WeaponDamageIncomplete) result.Basis += " · 일부 활 피해 미확인";
                result.Approximate = true;
                result.ExtraPacketsExcluded = fallbackRiders != null;
                return result;
            }
            bool hasDetectedExtras = fallbackRiders != null;
            var supported = Number(model, "expectedSupportedTotal");
            if ((supported ?? Number(model, "expectedApproximateTotal")) is double termTotal)
            {
                result.Source = supported.HasValue ? "supportedTerms" : "approximateTerms";
                result.Damage = termTotal;
                result.ExtraPacketsExcluded = hasDetectedExtras;
                if (hasDetectedExtras) result.ExtraPacketsInSelectedTotal = false;
                result.Approximate = !supported.HasValue || (Field(model, "ray") != null || Field(model, "projectileCritical") != null) ||
                    Field(model, "extraSources") != null || hasDetectedExtras;
                result.Basis = hasDetectedExtras ? "대상 방어 반영 · 추가 피해 미반영" : "대상 방어 반영";
                return result;
            }
            result.ExtraPacketsExcluded = hasDetectedExtras;
            if (hasDetectedExtras) result.ExtraPacketsInSelectedTotal = false;
            result.Approximate = true;
            double pass = Probability(sr?.Probability) ?? (sr?.Bonus is int cl && sr.Threshold is int threshold
                ? SpellPreviewMath.ResistancePass(cl, threshold) : sr?.Status == "Unavailable" ? .5 : 1);
            double failed = Probability(save?.Probability) ?? (save?.Bonus is int bonus && save.Threshold is int dc
                ? SpellPreviewMath.SaveFailure(bonus, dc) : .5);
            double termMean(Dictionary<string, object> term)
            {
                if (Equals(Field(term, "registeredEnergyImmunity"), true)) return 0;
                double mean = Number(term, "meanWithRegisteredResistance") ?? MeanWithKnownScaling(term)
                    ?? Number(term, "meanPerApplicationRaw") ?? 3.5;
                return mean * (Number(term, "meanRepeats") ?? 1) * (Equals(Field(term, "halfIfSaved"), true) ? .5 + .5 * failed : 1);
            }
            var hp = terms?.Where(term => Equals(Field(term, "hpDamage"), true)).ToArray();
            bool knownEmpty = !unmodeledWeaponActions && hp?.Length == 0 && Equals(Field(model, "scanTruncated"), false) && Equals(Field(model, "unloadedLinks"), 0);
            result.ConditionalDamageTermsExcluded = hp?.Count(t => Equals(Field(t, "branchCandidate"), true)) ?? 0;
            double perHit = knownEmpty ? 0 : hp == null || hp.Length == 0 ? 3.5
                : hp.Where(t => !Equals(Field(t, "branchCandidate"), true)).Sum(termMean);
            result.DamageUnavailable = hit > 0 && pass > 0 && deliveries > 0 && perHit == 0
                && result.ConditionalDamageTermsExcluded > 0
                && hp.All(t => Equals(Field(t, "branchCandidate"), true));
            result.Damage = hit == 0 || pass == 0 || deliveries == 0
                ? 0 : hit * pass * perHit * deliveries;
            result.Basis = knownEmpty ? "판독한 직접 HP 피해 없음" : hp == null || hp.Length == 0
                ? "피해식 미확인 · 회당 1d6 가정" : "판독한 피해식";
            if (double.IsInfinity(result.Damage) || double.IsNaN(result.Damage))
            {
                result.Damage = hit * pass * 3.5;
                result.Basis = "피해식 수치 범위 초과 · 1d6 1회 가정";
                result.AssumedDeliveryCount = 1;
            }
            else if (!knownDeliveries.HasValue && result.Damage > 0)
            {
                result.AssumedDeliveryCount = 1;
                result.Basis += " · 적용 횟수 미확인, 1회 가정";
            }
            if (unmodeledWeaponActions) result.Basis += " · 무기 공격 미확인";
            if (result.ConditionalDamageTermsExcluded > 0) result.Basis += " · 조건부 피해 미반영";
            if (result.ExtraPacketsExcluded) result.Basis += " · 추가 피해 미반영";
            if (sequence) result.Basis += " · 광선별 평균 명중 · 공격 굴림의 재굴림 소모 추정";
            else if (!direct && !observedHit.HasValue) result.Basis += Probability(attack?.AcOnlyProbability).HasValue || attack?.Bonus != null && attack?.Threshold != null
                ? " · 기본 명중 추정" : " · 명중 50% 가정";
            if (sr?.Status == "Unavailable" && !sr.Probability.HasValue) result.Basis += " · 관통 추정";
            return result;

            void RememberRiders(string source, Dictionary<string, object> candidate)
            {
                if (Number(candidate, "extraPackets") > 0)
                    (fallbackRiders ??= new List<(string, Dictionary<string, object>)>()).Add((source, candidate));
            }
        }

        static double? MeanWithKnownScaling(Dictionary<string, object> term)
        {
            if (!(Number(term, "targetDamageMultiplier") is double scale) || scale == 1
                || !(Field(term, "dice") is int dice) || !(Field(term, "sides") is int sides)
                || !(Field(term, "bonus") is int bonus)) return null;
            return SpellDamageMath.MeanHitPoints(dice, Math.Max(1, sides), bonus,
                Equals(Field(term, "maximize"), true), Equals(Field(term, "empower"), true),
                Equals(Field(term, "effectiveHalf"), true), vulnerability: scale, bonusPercent: SpellTargetScaling.Percent(term));
        }
    }
}
