using System.Collections.Generic;
using System.Linq;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;
using Kingmaker.UnitLogic.Abilities;

namespace CombatPreview
{
    internal static class SpellSequenceProjection
    {
        internal static void Append(Dictionary<string, object> metadata, UnitEntityData caster, UnitEntityData target, SpellDamageConditions conditions, SpellCriticalReader projectileCritical, List<string> rows, AbilityData ability, ItemEntityWeapon preSpellWeapon = null,
            ProjectileVulnerabilityTransition vulnerabilityTransition = null)
        {
            if (!metadata.TryGetValue("spellDamage", out var raw)
                || !(raw is Dictionary<string, object> model) || !(model["terms"] is List<Dictionary<string, object>> terms)
                || !BetaReader.ReadHealth(target, out long hp, out _, out int temporaryHp)) return;
            var hpTerms = terms.Where(term => Equals(term["hpDamage"], true)).ToArray();
            if (hpTerms.Length == 0 || model.TryGetValue("weaponActionCount", out var attacks) &&
                attacks is int weaponActions && weaponActions > 0) return;
            if (conditions == null)
            {
                metadata.TryGetValue("expectedDamageConditions", out var reason);
                EffectAudit.Skip(null, null, "sequence", reason as string ?? "MissingConditions", "partial");
                return;
            }
            if (!Equals(model["scanTruncated"], false)
                || !Equals(model["unloadedLinks"], 0) || !(model["deliveryCount"] is int count)) { EffectAudit.Skip(null, null, "sequence", "IncompleteScanOrDeliveryCount", "partial"); return; }
            var parts = new List<SpellRollPart>();
            int directMultiplier = SpellCriticalMultiplierReader.Read(caster, ability, projectileCritical);
            bool immune = false;
            bool poolOnlyIncomplete = false;
            var spellTerms = preSpellWeapon != null && conditions.Penetration == 0 && conditions.RepeatedResistance == null
                ? System.Array.Empty<Dictionary<string, object>>() : hpTerms;
            foreach (var term in spellTerms)
            {
                if (!Equals(term["branchCandidate"], false) || !Equals(term["path"], "cast")
                    || !Equals(term["meanRepeats"], 1.0) || Equals(term["alreadyHalved"], true)
                    || term["minimumHpAfterDamage"] != null
                    || !(term["dice"] is int dice) || !(term["sides"] is int sides) || !(term["bonus"] is int bonus)
                    || !Equals(term["usesSharedDefinition"], false)) { EffectAudit.Skip(null, null, "sequence", "UnsupportedTermOrMissingInput"); return; }
                if (!System.Enum.TryParse((string)term["damageType"], out DamageKind kind) || kind == DamageKind.Unknown) { EffectAudit.Skip(null, null, "sequence", "UnknownDamageKind"); return; }
                var traits = DefenseReader.ReadSpellTraits(term);
                var defense = AutomaticDefenseReader.ReadSpell(caster, target, traits, kind, out _,
                    weaponContextUnknown: DefenseReader.SpellWeaponContextUnknown(metadata, projectileCritical != null));
                if (defense.HardnessFor(kind) > 0 && hpTerms.Length > 1)
                    EffectAudit.Skip(null, null, "hardness", "SharedSpellPacketHardnessOrder", "partial");
                if (!defense.Complete && !defense.PoolApproximationAllowed || conditions.HasSave && !Equals(term["halfIfSaved"], true)) { EffectAudit.Skip(null, null, "sequence", "DefenseOrSave"); return; }
                immune |= defense.CriticalImmune;
                poolOnlyIncomplete |= !defense.Complete;
                parts.Add(new SpellRollPart { Origin = term["actionId"] as string, Kind = kind, Dice = dice, Sides = System.Math.Max(1, sides), Bonus = bonus,
                    FirstOnly = term.TryGetValue("firstRayBonus", out var first) && first is int extra ? extra : 0,
                    Multiplier = Equals(term["canCritical"], true) ? directMultiplier : 1,
                    SharedRoll = (int)term["sharedRollGroup"], Maximize = Equals(term["maximize"], true),
                    Empower = Equals(term["empower"], true), Half = Equals(term["effectiveHalf"], true),
                    Vulnerability = SpellTargetScaling.Factor(term),
                    BonusPercent = SpellTargetScaling.Percent(term),
                    FailedFactor = conditions.ImprovedEvasion ? conditions.SavedMultiplier : 1,
                    PassedFactor = !conditions.HasSave ? 1 : conditions.Evasion ? 0 : conditions.SavedMultiplier
                }.WithDefense(defense, Equals(term["ghostDamage"], true),
                    DefenseReader.GhostPacket(term, defense, kind, DefenseReader.SpellWeaponPresent(metadata, projectileCritical != null))));
            }
            var notes = new List<string>();
            bool bypassesImmunity = projectileCritical?.BypassesImmunity(target) == true;
            bool effectiveImmunity = immune && !bypassesImmunity;
            double critical = effectiveImmunity ? 0 : projectileCritical?.Critical ?? 0;
            Metamagic? triggerMetamagic = metadata.TryGetValue("effectiveMetamagic", out var mask) && mask is int flags
                ? (Metamagic?)flags : null;
            int unreadRiders = 0;
            int extras = parts.Count == 0 ? 0
                : OutgoingDamageReader.Append(parts, caster, target, notes, ability, projectileCritical, triggerMetamagic, out unreadRiders);
            var weaponDamage = ProjectileWeaponDamageReader.Read(caster, target, preSpellWeapon);
            int beforeResistance = weaponDamage.Prepend(parts, notes, ref poolOnlyIncomplete);
            bool weaponDamageIncomplete = count > 0 && conditions.Hit > 0 && weaponDamage.CoverageIncomplete(beforeResistance);
            if (parts.Count == 0) return;
            bool outgoingBonus = TargetCombatReader.AddOutgoingSpellDamage(caster, target, parts, notes,
                extras == 0 && unreadRiders == 0 && beforeResistance == 0 && !poolOnlyIncomplete && vulnerabilityTransition == null);
            if (notes.Count > 0) model["extraSources"] = notes.ToArray();
            using (PreviewPerformance.Measure("spell-sequence-distribution"))
            {
                var rerolls = !effectiveImmunity || projectileCritical?.ThreatsAllowed == false ? conditions.Rerolls : null;
                var packets = parts.ToArray();
                var projectedVulnerability = vulnerabilityTransition != null && extras == 0 && unreadRiders == 0
                    && beforeResistance == 0 && packets.All(part => part.FirstOnly == 0)
                    && (conditions.Rerolls == null || rerolls != null)
                    ? spellTerms.Select(term => vulnerabilityTransition.DamageScale(term, target)).ToArray() : null;
                SpellSequenceResult result = null;
                if (!poolOnlyIncomplete && projectedVulnerability != null)
                {
                    result = conditions.Project(packets, count, vulnerabilityTransition.Failure, hp, temporaryHp,
                        critical, rerolls, projectedVulnerability, vulnerabilityTransition.RepeatedSave);
                    if (result != null)
                    {
                        metadata["modeledBetweenDeliveryEffects"] = vulnerabilityTransition.Buff;
                        if (vulnerabilityTransition.RepeatedSave != null)
                            metadata["trackedProjectileVulnerabilitySave"] = true;
                        if (vulnerabilityTransition.Failure > 0 || vulnerabilityTransition.RepeatedSave != null)
                            rows.Add("내성 실패 시 후속 명중에 원소 취약 반영 · " + vulnerabilityTransition.Buff);
                    }
                }
                if (result == null && vulnerabilityTransition != null)
                    EffectAudit.Skip(ability, null, "sequence", "BetweenDeliveryVulnerabilityNotModeled", "partial");
                if (!poolOnlyIncomplete && result == null && (conditions.Rerolls == null || rerolls != null))
                    result = conditions.Project(packets, count, conditions.SaveFailure, hp, temporaryHp, critical, rerolls);
                var gateEvidence = result;
                double fallbackCritical = critical;
                if (result == null)
                    result = conditions.ProjectApproximation(packets, count, hp, temporaryHp, critical, rerolls,
                        projectileCritical != null || extras > 0 || beforeResistance > 0 || outgoingBonus, out gateEvidence, out fallbackCritical);
                bool trackedRerolls = rerolls != null && gateEvidence != null;
                bool trackedResistance = gateEvidence?.MeanTrackedPenetration.HasValue == true;
                double meanHit = trackedRerolls || trackedResistance ? gateEvidence.MeanTrackedHit : 0;
                if (trackedRerolls || trackedResistance) metadata["projectileMeanHit"] = meanHit;
                if (trackedResistance)
                {
                    metadata["projectileMeanPenetration"] = gateEvidence.MeanTrackedPenetration.Value;
                    rows.Add("소모형 SR 관통 · 저항 판정당 평균 반영");
                }
                if (trackedRerolls)
                {
                    metadata.Remove("rayRerollApproximation");
                    metadata.Remove("projectileRerollApproximation");
                    rows.Add(conditions.MirrorImages > 0 ? "소모형 재굴림·거울상 · 발사별 소모 반영" : "소모형 재굴림 · 발사별 적용 반영");
                }
                if (beforeResistance > 0 && result == null)
                    EffectAudit.Skip(null, preSpellWeapon, "projectile-weapon-damage", "PreSpellDamageDistributionUnavailable", "partial");
                if (result == null || result.Approximate)
                    EffectAudit.Skip(null, null, "sequence", result == null ? "DistributionUnavailable" : "MeanFallback", "partial");
                int omitted = result?.OmittedConditionalRiders ?? 0;
                if (omitted > 0)
                {
                    rows.Add("분포 계산 한도 · 실제 피해량 조건이 있는 추가 피해 미반영");
                    EffectAudit.Skip(null, null, "outgoingDamage", "ConditionalRiderOmittedFromMean", "partial");
                }
                if (result != null) rows.AddRange(notes);
                if (projectileCritical != null)
                {
                    bool applied = result != null;
                    string source = projectileCritical.Observed ? "게임 관측" : "기본값·재주 추정";
                    string delivery = projectileCritical.IsRay ? "광선" : "투사체";
                    int multiplier = directMultiplier;
                    double displayedCritical = meanHit > 0 ? gateEvidence.MeanTrackedCritical / meanHit : fallbackCritical;
                    bool ghostCriticalSuppressed = packets.Any(part => part.GhostCriticalSuppressed);
                    string multiplierLabel = packets.Any(part => part.CriticalDamageRule == CriticalDamageMode.Weak && part.Multiplier > 1)
                        ? "주사위 ×" + multiplier + " · 약화 치명타" : "×" + multiplier;
                    rows.Add(projectileCritical.ThreatsAllowed == false ? delivery + " · 치명타 확인 굴림 없음"
                        : applied && ghostCriticalSuppressed && packets.All(part => part.Multiplier == 1)
                            ? $"{delivery} · 명중 시 치명타 확인 {displayedCritical:P1} 추정 · 비실체로 피해 배율 제거"
                        : applied ? $"{delivery} {projectileCritical.Edge}–20 {multiplierLabel} ({source}) · 명중 시 치명타 {displayedCritical:P1} 추정"
                        : delivery + " 분포 계산 제한 · 치명타 및 추가 피해 미반영 가능");
                    if (applied && ghostCriticalSuppressed && packets.Any(part => part.Multiplier > 1))
                        rows.Add("비실체 방어 · 일부 피해 성분의 치명타 배율 제거");
                    if (result?.Approximate == true) rows.Add("분포 계산 한도 · 방어와 체력 상한은 평균으로 근사");
                    model[projectileCritical.IsRay ? "ray" : "projectileCritical"] = new Dictionary<string, object> {
                        { "edge", projectileCritical.Edge }, { "multiplier", multiplier }, { "observedStats", projectileCritical.Observed },
                        { "conditionalCritical", displayedCritical }, { "confirmationBonus", projectileCritical.ConfirmationBonus }, { "confirmationArmor", projectileCritical.ConfirmationArmor }, { "automaticConfirmation", projectileCritical.AutomaticConfirmation }, { "fortificationChance", projectileCritical.FortificationChance }, { "immune", effectiveImmunity }, { "extraSources", notes.ToArray() },
                        { "immunityBypassed", bypassesImmunity }, { "criticalThreatsAllowed", projectileCritical.ThreatsAllowed },
                        { "ghostCriticalSuppressed", ghostCriticalSuppressed },
                        { "criticalApplied", applied }
                    };
                }
                var projection = new Dictionary<string, object> {
                    { "status", result == null ? "DistributionBudgetOrUnsupportedInputs" : result.Approximate ? "ApproximateShieldMean" : "Computed" },
                    { "approximate", result?.Approximate }, { "assumptions", result?.Approximate == true ? MeanWeaponShieldApproximation.Assumptions + " · 공유 굴림/내성 상관 및 HP 상한 근사" : null },
                    { "expectedHpLoss", result?.HpLoss }, { "expectedTemporaryHpLoss", result?.TemporaryHpLoss }, { "killChanceFromDamage", result != null && !result.Approximate && !weaponDamageIncomplete ? (object)result.KillChance : null },
                    { "expectedDamage", result?.ExpectedDamage }, { "preSpellWeaponPackets", beforeResistance },
                    { "preSpellWeaponIncluded", beforeResistance > 0 && result != null },
                    { "preSpellWeaponDamageIncomplete", weaponDamageIncomplete },
                    { "inputs", parts.Select(part => new Dictionary<string, object> {
                        { "origin", part.Origin }, { "actionContext", part.ActionContext }, { "beforeSpellResistance", part.BeforeSpellResistance },
                        { "sourceEvidence", part.BeforeSpellResistance ? part.SourceEvidence : null }, { "triggered", part.Triggered }, { "requiresPositivePrimary", part.RequiresPositivePrimary },
                        { "primaryComparison", part.PrimaryComparison?.ToString() },
                        { "primaryThreshold", part.PrimaryComparison.HasValue ? (int?)part.PrimaryThreshold : null }, { "kind", part.Kind.ToString() }, { "group", part.SharedRoll }, { "dice", part.Dice },
                        { "sides", part.Sides }, { "bonus", part.Bonus }, { "firstOnly", part.FirstOnly },
                        { "multiplier", part.Multiplier }, { "ghostCriticalSuppressed", part.GhostCriticalSuppressed },
                        { "criticalDamageRule", part.CriticalDamageRule.ToString() },
                        { "immune", part.Immune }, { "reduction", part.Reduction },
                        { "ascendantSource", part.EnergyBypassSource }
                    }).ToArray() },
                    { "protectionSources", parts.Select((part, index) => new Dictionary<string, object> {
                        { "part", index }, { "sources", (part.Protections ?? new SpellProtection[0]).Select(source =>
                            new Dictionary<string, object> { { "order", source.Order }, { "remaining", source.Remaining }, { "perHit", source.PerHit } }).ToArray() }
                    }).ToArray() },
                    { "operations", result?.Operations }, { "trackedProjectileReroll", trackedRerolls },
                    { "trackedProjectileResistance", trackedResistance },
                    { "trackedProjectileMirrorImages", trackedRerolls && conditions.MirrorImages > 0 },
                    { "scope", trackedRerolls || trackedResistance ? "ordered projectile checks; known defenses and damage coverage"
                        : "supported direct damage; shared rolls and save within each delivery; independent delivery gates; current defenses" }
                };
                SpellRiderCoverage.Write(projection, parts, result, selected: true,
                    includeDetails: EffectAudit.TraceSources,
                    reachable: conditions.Hit > 0 && (gateEvidence?.MeanTrackedPenetration ?? conditions.Penetration) > 0, unread: unreadRiders);
                model["sequenceProjection"] = projection;
                bool approximateDamage = result?.Approximate == true || weaponDamageIncomplete;
                if (approximateDamage) model.Remove("expectedSupportedTotal");
                if (result != null) model[approximateDamage ? "expectedApproximateTotal" : "expectedSupportedTotal"] = result.ExpectedDamage;
            }
        }
    }
}
