using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Abilities;
using UnityEngine;

namespace CombatPreview
{
    partial class HoverChance
    {
        AbilityData panelSpellAbility;
        string spellPanelWaitingReason;
        long spellPanelRevision;
        UnitEntityData spellLastHover;
        UnitEntityData spellAreaAim;
        string spellWorkContext;
        readonly PreviewWorkQueue<UnitEntityData> spellWork = new PreviewWorkQueue<UnitEntityData>();
        readonly Dictionary<UnitEntityData, SpellPanelEntry> spellEntries = new Dictionary<UnitEntityData, SpellPanelEntry>();
        SpellAimDisplayGrace aimGrace;
        void ClearSpellWork() { aimGrace.Reset(); spellWork.Clear(); spellEntries.Clear(); spellAreaAim = null; spellWorkContext = null; spellHeightValid = false; }
        readonly Dictionary<UnitEntityData, PreviewReadiness> spellReadiness = new Dictionary<UnitEntityData, PreviewReadiness>();
        static void PreliminaryEstimate(SpellPanelEntry entry)
        {
            var metadata = new Dictionary<string, object>();
            ApplyDisplayEstimate(entry, metadata, SpellDisplayEstimate.Read(metadata, null));
        }
        void ShowSpellWaiting(AbilityData ability, string reason)
        {
            SpellPreviewRuntime.PanelState(ability, null, reason);
            ClearSpellWork();
            spellArea = false;
            if (panelSpellAbility == ability && spellPanelWaitingReason == reason) return;
            panelSpellAbility = ability; spellPanelWaitingReason = reason;
            m_Target = null; panelSnapshot = null; panelAttacks.Clear(); spellRows.Clear();
            var entry = new SpellPanelEntry { Name = "주문 미리보기", Summary = new List<string> { reason }, Details = new List<string> { reason } };
            if (reason.Contains("오류") || reason.Contains("시전자 정보")) PreliminaryEstimate(entry);
            spellRows.Add(entry);
        }
        sealed class SpellPanelEntry
        {
            internal string Name;
            internal List<string> Summary, Details;
            internal long CurrentHp;
            internal int MaximumHp;
            internal double? ExpectedHpLoss, ExpectedTemporaryHpLoss;
            internal double? DisplayedLoss => ExpectedHpLoss + ExpectedTemporaryHpLoss;
            internal int TemporaryHp;
            internal string HealthCaption, EstimateCaption;
            internal SpellOutcomeTableView Table;
            internal bool ShieldApproximate;
            internal double? ApproximateDamage;
        }
        readonly List<SpellPanelEntry> spellRows = new List<SpellPanelEntry>();
        bool spellArea;
        void UpdateSpellPanel(AbilityData ability, UnitEntityData selected)
        {
            var caster = SpellPreviewRuntime.Caster(ability);
            if (caster == null) { ShowSpellWaiting(ability, "시전자 정보 확인 중"); return; }
            if (caster != selected && caster != BetaReader.Mount(selected) && caster != BetaReader.Rider(selected))
            { ShowSpellWaiting(ability, "현재 턴 시전자와 선택된 시전자가 다름"); return; }
            string context = BetaIdentity.Id(ability) + ":" + BetaIdentity.Id(caster) + ":" + BetaIdentity.Id(Game.Instance?.TurnBasedCombatController?.CurrentTurn)
                + ":" + caster.Progression.CharacterLevel + ":" + caster.Progression.MythicLevel;
            bool changed = panelSpellAbility != ability || spellWorkContext != context;
            if (changed) { ClearSpellWork(); spellWorkContext = context; nextRefresh = 0; panelScroll = Vector2.zero; spellReadiness.Clear(); }
            if (!changed && !aimGrace.Active && OverPanel() && spellRows.Count > 0) { panelHeld = true; return; }
            if (panelHeld) nextRefresh = 0;
            panelHeld = false;
            var hoverNow = HoveredTarget();
            bool hoverChanged = !ReferenceEquals(hoverNow, spellLastHover);
            long revision = SpellPreviewRuntime.Revision(ability);
            bool parametersChanged = spellPanelRevision != revision;
            bool hoverHealthChanged = hoverNow != null && spellEntries.TryGetValue(hoverNow, out var shown)
                && BetaReader.ReadHealth(hoverNow, out long current, out int maximum, out int temporary)
                && (shown.CurrentHp != current || shown.MaximumHp != maximum || shown.TemporaryHp != Math.Max(0, temporary));
            if (!changed && !hoverChanged && !parametersChanged && !hoverHealthChanged
                && spellWork.PendingCount == 0 && Time.unscaledTime < nextRefresh) return;
            spellLastHover = hoverNow;
            var cursorTarget = ability.MagicHackData != null ? hoverNow : null;
            var targetFilter = new SpellTargetFilter(ability, caster);
            var candidates = SpellPreviewRuntime.Targets(ability, out var areaPoint);
            var observedTargets = candidates.Where(targetFilter.Allows).ToArray();
            var aimedAreaUnit = SpellPreviewRuntime.AimedAreaUnit(ability, caster, areaPoint, out var impactArea);
            var impactTargets = SpellImpactArea.ReadTargets(impactArea, aimedAreaUnit);
            if (cursorTarget != null && !targetFilter.Allows(cursorTarget)) cursorTarget = null;
            var targets = impactTargets == null ? observedTargets : impactTargets
                .Where(unit => SpellImpactArea.Includes(impactArea, caster, unit, ability.Blueprint.CanTargetFriends, selective: null) != false)
                .ToArray();
            if (impactTargets != null && !targets.Contains(aimedAreaUnit))
                targets = targets.Append(aimedAreaUnit).ToArray();
            if (cursorTarget != null && cursorTarget.IsVisibleForPlayer && !cursorTarget.Descriptor.State.IsDead
                && !targets.Take(32).Any(target => ReferenceEquals(target, cursorTarget)))
                targets = targets.Take(31).Concat(new[] { cursorTarget }).ToArray();
            if (targets.Length == 0)
            {
                var hover = hoverNow;
                if (hover != null && hover.IsVisibleForPlayer && !hover.Descriptor.State.IsDead && targetFilter.Allows(hover)) targets = new[] { hover };
            }
            if (impactTargets == null && observedTargets.Length == 0 && !changed && spellArea && m_Target != null
                && (targets.Length == 0 || spellEntries.ContainsKey(targets[0]))
                && m_Target.IsVisibleForPlayer && !m_Target.Descriptor.State.IsDead
                && aimGrace.Hold(Time.unscaledTime))
            {
                // A cursor fallback for an existing member is not a new area snapshot.
                // Retain only the display; no calculations or diagnostics use stale targeting.
                spellWork.Clear();
                nextRefresh = Time.unscaledTime + .04f;
                return;
            }
            if (targets.Length == 0)
            {
                ShowSpellWaiting(ability, "대상을 가리키세요 · 현재 대상 판독 대기");
                spellWorkContext = context;
                spellPanelRevision = revision;
                nextRefresh = Time.unscaledTime + .1f;
                return;
            }
            aimGrace.Reset();
            bool areaAimChanged = !ReferenceEquals(spellAreaAim, aimedAreaUnit);
            if (areaAimChanged)
            {
                spellAreaAim = aimedAreaUnit;
                spellEntries.Clear();
                spellReadiness.Clear();
            }
            spellArea = impactTargets != null || observedTargets.Length > 0;
            var priorityTarget = aimedAreaUnit ?? hoverNow;
            targets = targets.Distinct().OrderBy(target => ReferenceEquals(target, priorityTarget) ? 0 : 1).Take(32).ToArray();
            foreach (var removed in spellEntries.Keys.Where(target => !targets.Contains(target)).ToArray()) spellEntries.Remove(removed);
            if (areaAimChanged || spellWork.PendingCount == 0) spellWork.Begin(targets, priorityTarget);
            else spellWork.Reconcile(targets, priorityTarget);
            if (hoverChanged || parametersChanged || hoverHealthChanged) spellWork.RefreshPriority(priorityTarget);
            foreach (var queued in targets)
            {
                if (!spellEntries.ContainsKey(queued))
                {
                    var waiting = new SpellPanelEntry {
                        Name = queued.CharacterName, Summary = new List<string>(), Details = new List<string>(),
                        HealthCaption = "예상 감소 계산 중"
                    };
                    if (!BetaReader.ReadHealth(queued, out waiting.CurrentHp, out waiting.MaximumHp, out waiting.TemporaryHp))
                        waiting.MaximumHp = 0;
                    PreliminaryEstimate(waiting);
                    spellEntries[queued] = waiting;
                }
                if (!spellReadiness.ContainsKey(queued))
                { if (spellReadiness.Count >= 64) spellReadiness.Clear(); spellReadiness[queued] = new PreviewReadiness(PreviewPerformance.NowSeconds, Time.frameCount); }
            }
            spellPanelWaitingReason = null;
            SpellPreviewRuntime.PanelState(ability, targets[0], "Shown");
            bool firstTarget = changed || !ReferenceEquals(m_Target, targets[0]);
            BetaRuntime.InvalidateDisplayed();
            panelSpellAbility = ability; panelSnapshot = null; panelReason = null; panelAttacks.Clear();
            m_Target = targets[0]; attacker = caster; panelHeld = false; retention.Clear();
            int processed = 0; double batchStart = PreviewPerformance.NowSeconds;
            bool logPreviews = Main.Settings.CompareBeta && Main.Diagnostics != null;
            PreviewPerformance.MarkFrameWork(PreviewFrameWork.Spell);
            using (ScopedReadMemo<UnitEntityData, string>.Begin())
            using (ScopedReadMemo<AbilityData, string>.Begin())
            using (ScopedReadMemo<UnitEntityData, ActiveD20Reader.PartyRollSources>.Begin())
            using (ScopedReadMemo<UnitEntityData, SpellParameterReader.SchoolInputs>.Begin())
            using (ScopedReadMemo<UnitEntityData, ActiveEffectIndex>.Begin())
            using (ScopedReadMemo<UnitEntityData, EquippedEffectIndex>.Begin())
            using (NearbyTeamworkReader.Begin())
            using (ScopedReadMemo<UnitEntityData, SpellBonusReader.DamageSources>.Begin())
            using (ScopedReadMemo<(AbilityData, UnitEntityData, Metamagic), SpellParameterReader.ReadResult>.Begin())
            using (ScopedReadMemo<(AbilityData, UnitEntityData, Metamagic), AutoMetamagicReader.Result>.Begin())
            using (ScopedReadMemo<(UnitEntityData, UnitEntityData, string, Kingmaker.EntitySystem.Stats.SavingThrowType, AbilityData), D20RollModel>.Begin())
            using (PreviewPerformance.Measure("spell-preview"))
            using (PreviewPerformance.Measure("spell-batch"))
            using (PreviewPerformance.Measure(firstTarget ? "spell-first-target" : "spell-refresh"))
            while (PreviewWorkQueue<UnitEntityData>.CanContinue(processed, PreviewPerformance.NowSeconds - batchStart) && spellWork.Take(out var target))
            {
                using (PreviewPerformance.Measure("spell-target"))
                {
                    double targetStart = PreviewPerformance.NowSeconds;
                    if (!spellReadiness.TryGetValue(target, out var readiness))
                    { if (spellReadiness.Count >= 64) spellReadiness.Clear(); spellReadiness[target] = readiness = new PreviewReadiness(PreviewPerformance.NowSeconds, Time.frameCount); }
                    processed++;
                    List<string> values;
                    List<SpellCheckRecord> checkDetails = null; Dictionary<string, object> metadata = null;
                    using var audit = EffectAudit.Begin(caster, target, ability, "spell", shareIndex: true);
                    try
                    {
                        using var energy = ScopedReadMemo<UnitEntityData, EnergyBypassReader>.Begin();
                        values = SpellPreviewRuntime.Describe(ability, target, out checkDetails, out metadata,
                            ReferenceEquals(target, cursorTarget), aimedAreaUnit, impactTargets?.Contains(target));
                    }
                    catch (NotSupportedException e) { EffectAudit.Skip(null, null, "spell", e.Message); values = new List<string> { e.Message }; }
                    catch (Exception e) { EffectAudit.Skip(null, null, "spell", e.GetType().Name, "readFailed"); Main.Error("Spell preview unavailable", e); values = new List<string> { "주문 정보 판독 불가 · " + e.GetType().Name }; }
                    if (metadata == null) metadata = new Dictionary<string, object>();
                    if (checkDetails == null) checkDetails = new List<SpellCheckRecord>();
                    var entry = new SpellPanelEntry { Name = spellEntries[target].Name, Details = values, Summary = new List<string>() };
                    try
                    {
                    var staged = metadata.TryGetValue("registeredSpellImmunity", out var immunity) && Equals(immunity, true)
                        || SpellEffectBlocks.Read(metadata) == SpellEffectBlock.Reflected
                        ? null : SpellLethalPreview.Describe(ability, target, checkDetails, metadata, values)
                            ?? SpellOutcome.DescribeSingleSave(checkDetails, metadata);
                    if (staged == null && metadata.TryGetValue("branchPreview", out var branch) && branch is Dictionary<string, object> branchData)
                        staged = ((string[])branchData["summary"]).ToList();
                    if (metadata.TryGetValue("pitPreview", out var pit) && pit is Dictionary<string, object> pitData)
                        staged = ((string[])pitData["summary"]).ToList();
                    var summary = staged ?? SummarizeSpell(checkDetails, metadata);
                    entry.Name = target.CharacterName + (target.IsPlayersEnemy ? "" : " · 아군/중립");
                    entry.Summary = summary;
                    var estimate = SpellDisplayEstimate.Read(metadata, checkDetails);
                    if (metadata.TryGetValue("castSpellFoolCheck", out var rawSpellFool)
                        && rawSpellFool is Dictionary<string, object> spellFool)
                        entry.Details.Add("SpellFool " + spellFool["stat"] + " 판정 통과 "
                            + (spellFool.TryGetValue("pass", out var rollPass) && rollPass is double statPass ? statPass.ToString("P0") : "미확인"));
                    if (metadata.TryGetValue("castSelfSaveCheck", out var rawSelfSave)
                        && rawSelfSave is Dictionary<string, object> selfSave)
                        entry.Details.Add(Equals(selfSave["status"], "BlockedWithoutRoll") ? "활성 효과로 시전 차단"
                            : "시전자 " + selfSave["saveType"] + " 내성 통과 "
                                + (selfSave.TryGetValue("pass", out var rawPass) && rawPass is double pass ? pass.ToString("P0") : "미확인"));
                    if (metadata.TryGetValue("castInterruptionCheck", out var rawInterruption)
                        && rawInterruption is Dictionary<string, object> interruption
                        && interruption.TryGetValue("defensivePass", out var rawDefensive))
                    {
                        entry.Details.Add(rawDefensive is double defensive
                            ? "방어적 시전 통과 " + defensive.ToString("P0")
                            : "방어적 시전 통과율 미확인");
                        if (Equals(interruption["counterstrikePossible"], true)) entry.Details.Add("방어적 시전 성공 시에도 반격 가능");
                    }
                    entry.ShieldApproximate = UsesShieldApproximation(metadata) && estimate.CastPass != 0;
                    if (entry.ShieldApproximate && metadata.TryGetValue("spellDamage", out var approximateDamage)
                        && approximateDamage is Dictionary<string, object> damageModel
                        && damageModel.TryGetValue("expectedApproximateTotal", out var approximateMean))
                        entry.ApproximateDamage = SpellCastProbability.Weight(approximateMean as double?, estimate.KnownCastPass);
                    if (BetaReader.ReadHealth(target, out entry.CurrentHp, out entry.MaximumHp, out int temporaryHp))
                        DescribeSpellHealth(entry, Math.Max(0, temporaryHp), metadata, estimate);
                    var issue = PreviewIssuePresentation.Build(metadata, checkDetails);
                    if (issue != null)
                    {
                        string sourceType = issue["sourceType"] as string;
                        var sources = sourceType == null ? new string[0] : caster.Facts.List.Where(fact => fact.Active
                            && fact.Components.Any(runtime => CombatFields.Component(runtime)?.GetType().Name == sourceType))
                            .Select(fact => CombatFields.Label(fact)).Distinct().Take(4).ToArray();
                        if (Equals(issue["code"], "SomePenetrationModifiersUnavailable")
                            && metadata.TryGetValue("penetrationSources", out var evidence)
                            && evidence is List<Dictionary<string, object>> rows)
                            sources = rows.Where(row => row.TryGetValue("unresolved", out var unresolved) && Equals(unresolved, true))
                                .Select(row => (row["fact"] as Dictionary<string, object>)?["label"] as string)
                                .Where(label => !string.IsNullOrEmpty(label)).Distinct().Take(4).ToArray();
                        issue["sourceLabels"] = sources;
                        metadata["unavailableDiagnostics"] = issue;
                        string reason = (string)issue["summary"] + (sources.Length > 0 ? " · " + sources[0] : "");
                        if (!entry.DisplayedLoss.HasValue) entry.HealthCaption = "미확인: " + reason;
                        else entry.Details.Add("미확인 판정: " + reason);
                    }
                    ApplyDisplayEstimate(entry, metadata, estimate, audit);
                    var outcomeTable = SpellOutcomePresentation.Build(metadata, checkDetails, estimate.KnownCastPass, estimate.CastPass.HasValue);
                    if (outcomeTable.Rows.Count > 0) entry.Table = PresentSpellTable(outcomeTable);
                    if (estimate.CastPass != 1)
                    {
                        const string conditional = "아래 판정은 시전 판정 통과 조건부";
                        entry.Details.Insert(0, conditional);
                        if (entry.Table == null && entry.Summary.Count > 0) entry.Summary.Insert(0, conditional);
                    }
                    spellEntries[target] = entry;
                    if (!logPreviews) continue;
                    try
                    {
                        metadata["areaTargetFilter"] = new Dictionary<string, object> {
                            { "observedCandidates", candidates.Length }, { "eligibleObserved", observedTargets.Length },
                            { "excludedObserved", candidates.Length - observedTargets.Length },
                            { "impactGeometryCandidates", impactTargets?.Length },
                            { "excludedObservationSamples", SpellPreviewRuntime.TargetExclusions(ability) },
                            { "scope", "audited delivery relationship/known condition exclusions before queue and 32-target cap; unknown filters retained" }
                        };
                        if (!metadata.ContainsKey("hcoReference") && Main.Settings.CompareBeta)
                            metadata["hcoReference"] = OverlayReference.Spell(ability, caster, target, checkDetails);
                        metadata["hoverReadiness"] = readiness.Observe(PreviewPerformance.NowSeconds,
                            metadata.TryGetValue("dc", out var knownDc) && knownDc is int, entry.DisplayedLoss.HasValue);
                        metadata["areaScheduling"] = new Dictionary<string, object> {
                            { "targetCount", targets.Length }, { "frame", Time.frameCount }, { "processedThisFrame", processed },
                            { "hoverChanged", hoverChanged }, { "parameterRevisionChanged", parametersChanged },
                            { "pendingAfterTarget", spellWork.PendingCount }, { "maximumPerFrame", PreviewWorkQueue<UnitEntityData>.MaximumPerFrame },
                            { "softBudgetMs", PreviewWorkQueue<UnitEntityData>.SoftBudgetSeconds * 1000 }
                        };
                        metadata["outcomeTable"] = new Dictionary<string, object> {
                            { "probabilityHeading", outcomeTable.ProbabilityHeading }, { "checksCaption", outcomeTable.ChecksCaption },
                            { "note", outcomeTable.Note }, { "rows", outcomeTable.Rows.Select(row => new Dictionary<string, object> {
                                { "path", row.Path }, { "chance", row.Chance }, { "displayedChance", row.ChanceText },
                                { "effect", row.Effect }, { "expectedHpLossContribution", row.ExpectedHpLoss }, { "lethal", row.Lethal }
                            }).ToArray() }
                        };
                        var loggedLines = staged == null ? values : staged.Concat(values).ToList();
                        ((Dictionary<string, object>)metadata["areaScheduling"])["computeMsBeforeLogging"] = (PreviewPerformance.NowSeconds - targetStart) * 1000;
                        using (PreviewPerformance.Measure("spell-preview-log"))
                        Main.Diagnostics?.SpellShown(new DiagnosticContext(BetaIdentity.Id(caster), BetaIdentity.Id(target), BetaIdentity.Id(ability),
                            BetaIdentity.Id(Game.Instance.TurnBasedCombatController.CurrentTurn), "unknown", 0, "", false), ability.Blueprint.Name, loggedLines, observedTargets.Contains(target), checkDetails, metadata);
                    }
                    catch (Exception e) { Main.Error("Spell preview diagnostic unavailable", e); }
                    }
                    catch (Exception e)
                    {
                        entry.Details.Add("주문 상세 판독 오류 · " + e.GetType().Name);
                        if (entry.MaximumHp <= 0)
                            BetaReader.ReadHealth(target, out entry.CurrentHp, out entry.MaximumHp, out entry.TemporaryHp);
                        if (entry.EstimateCaption == null)
                        {
                            try
                            {
                                var estimate = SpellDisplayEstimate.Read(metadata, checkDetails);
                                if (entry.MaximumHp > 0) DescribeSpellHealth(entry, entry.TemporaryHp, metadata, estimate);
                                ApplyDisplayEstimate(entry, metadata, estimate, audit);
                            }
                            catch (Exception) { PreliminaryEstimate(entry); }
                        }
                        spellEntries[target] = entry;
                        Main.Error("Spell target using basic estimate", e);
                    }
                }
            }
            spellRows.Clear();
            foreach (var target in targets)
                spellRows.Add(spellEntries[target]);
            spellHeightValid = false;
            if (spellWork.PendingCount == 0) nextRefresh = Time.unscaledTime + .25f;
            spellPanelRevision = revision;
        }
        static void ApplyDisplayEstimate(SpellPanelEntry entry, Dictionary<string, object> metadata, SpellDisplayEstimate estimate,
            EffectAudit audit = null)
        {
            var selection = new Dictionary<string, object> {
                { "source", estimate.Source }, { "expectedDamage", estimate.DamageUnavailable ? (double?)null : estimate.Damage },
                { "extraPacketsInSelectedTotal", estimate.ExtraPacketsInSelectedTotal },
                { "detectedExtraPacketsExcluded", estimate.ExtraPacketsExcluded },
                { "hit", estimate.Hit }, { "castPass", estimate.CastPass }, { "knownCastPass", estimate.KnownCastPass },
                { "conditionalExpectedDamage", estimate.DamageUnavailable ? (double?)null : estimate.ConditionalDamage }, { "approximate", estimate.Approximate }
            };
            if (estimate.WeaponDamageIncomplete) selection["preSpellWeaponDamageIncomplete"] = true;
            if (estimate.AssumedDeliveryCount.HasValue) selection["assumedDeliveryCount"] = estimate.AssumedDeliveryCount.Value;
            if (estimate.ConditionalDamageTermsExcluded > 0)
            {
                selection["conditionalDamageTermsExcluded"] = estimate.ConditionalDamageTermsExcluded;
                if (audit != null)
                    EffectAudit.Skip(null, null, "spell-branch", "ConditionalDamageOmittedFromFallback", "partial");
            }
            if (estimate.BetweenDeliveryEffectsUnmodeled) selection["betweenDeliveryEffectsUnmodeled"] = true;
            if (audit != null && estimate.ExtraPacketsExcluded)
                EffectAudit.Skip(null, null, "outgoingDamage", "AdditionalDamageNotInDisplayedTotal/" + estimate.Source, "partial");
            if (audit != null && EffectAudit.TraceSources)
            {
                var sources = estimate.RiderSources().Take(49).ToArray();
                if (sources.Length > 0) selection["extraPacketSources"] = sources.Take(48).ToArray();
                if (sources.Length > 48) selection["extraPacketSourcesTruncated"] = true;
            }
            metadata["displaySelection"] = selection;
            var coverage = audit?.Summary();
            if (coverage != null) metadata["ruleCoverage"] = coverage;
            entry.EstimateCaption = estimate.Source == "castFailure" ? "시전 실패 · 기대 피해 0"
                : estimate.Source == "preSpellWeaponUnresolved" ? estimate.Basis
                : estimate.DamageUnavailable ? "기대 피해 미확인"
                : estimate.Source == "registeredSpellImmunity" ? "대상 주문 면역 · 기대 피해 0"
                : estimate.Source == "spellResistanceBlocked" ? "주문 저항 차단 · 기대 피해 0"
                : estimate.Source == "spellReflected" ? "주문 반사 · 대상 기대 피해 0"
                : (estimate.Direct ? "전달 100% (명중 굴림 없음)" : "명중 " + (estimate.HitEstimated ? "≈ " : "") + estimate.Hit.ToString("P0"))
                    + (estimate.ConditionalDamageTermsExcluded > 0 ? " · 반영된 기대 피해 " : " · 기대 피해 ")
                    + (estimate.Approximate ? "≈ " : "") + estimate.Damage.ToString("0.##");
            if (estimate.Source == "spellReflected" && metadata.TryGetValue("reflectedPreview", out var reflected)
                && reflected is Dictionary<string, object> reflectedData)
            {
                entry.EstimateCaption += reflectedData.TryGetValue("expectedDamage", out var returned) && returned is double damage
                    ? " · 시전자 반사 피해 ≈ " + damage.ToString("0.##") : " · 시전자 반사 피해 미확인";
            }
            if (estimate.Approximate && estimate.Source != "preSpellWeaponUnresolved") entry.EstimateCaption += " · " + estimate.Basis;
            if (estimate.CastPass != 1 && estimate.CastPass != 0)
                entry.EstimateCaption += estimate.CastPass.HasValue ? " · 시전 판정 통과 " + estimate.CastPass.Value.ToString("P0")
                    : " · 확인된 시전 판정 " + estimate.KnownCastPass.ToString("P0") + " (미확인 판정 통과 조건부)";
            if (coverage != null && Equals(coverage["partial"], true))
            {
                estimate.Approximate = true;
                selection["approximate"] = true;
                entry.EstimateCaption += " · 일부 추정";
            }
            metadata["displayEstimate"] = new Dictionary<string, object> { { "hit", estimate.Hit },
                { "expectedDamage", estimate.Source == "preSpellWeaponUnresolved" || estimate.DamageUnavailable ? (double?)null : estimate.Damage },
                { "noAttackRoll", estimate.Direct }, { "hitEstimated", estimate.HitEstimated }, { "approximate", estimate.Approximate }, { "basis", estimate.Basis } };
        }
        void DrawSpellPanel()
        {
            var settings = Main.Settings;
            bool details = settings.PanelDetails;
            GUILayout.Label(panelSpellAbility?.Blueprint?.Name ?? "주문 미리보기", titleStyle);
            if (details) GUILayout.Label(spellArea ? "범위 판정 대상 및 커서 후보" : "커서 대상 · 사거리 미확인", mutedStyle);
            panelScroll = GUILayout.BeginScrollView(panelScroll);
            foreach (var entry in spellRows)
            {
                GUILayout.BeginVertical(cardStyle);
                GUILayout.Label(entry.Name, numberStyle);
                if (entry.ShieldApproximate) GUILayout.Label("≈ 보호막 근사" + (entry.ApproximateDamage.HasValue
                    ? " · 기대 피해 " + entry.ApproximateDamage.Value.ToString("0.##") : " · 평균 피해/잔량 기준"), mutedStyle);
                if (entry.MaximumHp > 0)
                    DrawHealthBar(entry.CurrentHp, entry.MaximumHp,
                        entry.DisplayedLoss, 22, entry.TemporaryHp);
                if (entry.EstimateCaption != null) GUILayout.Label(entry.EstimateCaption, textStyle);
                if (entry.HealthCaption != null) GUILayout.Label(entry.HealthCaption, mutedStyle);
                if (entry.Table != null) DrawSpellTable(entry.Table);
                else foreach (var value in entry.Summary) GUILayout.Label(value, textStyle);
                if (details)
                    foreach (var value in entry.Details) GUILayout.Label(value, textStyle);
                GUILayout.EndVertical();
            }
            GUILayout.EndScrollView();
            GUILayout.BeginHorizontal();
            string status = aimGrace.Active ? "조준 갱신 중 · 직전 결과"
                : spellWork.PendingCount > 0 ? "광역 계산 중 · 남은 대상 " + spellWork.PendingCount
                : panelHeld ? "보관 중  ·  ~ 추정" : "~ 추정 · 면역 별도";
            GUILayout.Label(status, mutedStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(settings.DetailsKey + (details ? " 접기" : " 상세"), GUILayout.Width(82)))
            {
                settings.PanelDetails = !details;
                panelScroll = Vector2.zero;
            }
            GUILayout.EndHorizontal();
            GUI.DragWindow(new Rect(0, 0, 10000, 28));
        }

        bool spellHeightValid;
        float cachedSpellHeight, cachedSpellWidth;
        float SpellPanelHeight(bool details)
        {
            if (details) return 420;
            if (spellHeightValid && cachedSpellWidth == panelWidth) return cachedSpellHeight;
            float width = Mathf.Max(80, panelWidth - 55);
            float height = 64;
            foreach (var entry in spellRows)
            {
                height += EntryHeight(entry.Name, numberStyle);
                if (entry.MaximumHp > 0) height += 22;
                if (entry.EstimateCaption != null) height += EntryHeight(entry.EstimateCaption, textStyle);
                if (entry.HealthCaption != null) height += EntryHeight(entry.HealthCaption, mutedStyle);
                height += (entry.Table != null ? SpellTableHeight(entry.Table, Mathf.Max(160, panelWidth - 56))
                    : entry.Summary.Sum(line => EntryHeight(line, textStyle))) + 12;
                if (height >= 360) { height = 360; break; }
            }
            cachedSpellWidth = panelWidth; cachedSpellHeight = height; spellHeightValid = true;
            return cachedSpellHeight;

            float EntryHeight(string line, GUIStyle style) => style.CalcHeight(new GUIContent(line), width);
        }

        static void DescribeSpellHealth(SpellPanelEntry entry, int temporaryHp, Dictionary<string, object> metadata,
            SpellDisplayEstimate estimate)
        {
            entry.TemporaryHp = temporaryHp;
            var health = HealthProjectionSelection.SpellDisplay(metadata, entry.CurrentHp, entry.MaximumHp, temporaryHp,
                estimate, entry.ShieldApproximate, out entry.ExpectedHpLoss, out entry.ExpectedTemporaryHpLoss);
            if (entry.DisplayedLoss is double displayedLoss)
                entry.HealthCaption = (Equals(health["approximate"], true) ? "예상 감소 ≈ " : "예상 감소 ")
                    + displayedLoss.ToString("0.##") + " HP";
            else if (Equals(health["hasDamage"], true)) entry.HealthCaption = "예상 감소 미확인";
            metadata["healthProjection"] = health;
        }

        static bool UsesShieldApproximation(Dictionary<string, object> metadata)
        {
            foreach (string key in new[] { "stagedOutcome", "branchPreview" })
                if (metadata.TryGetValue(key, out var value) && value is Dictionary<string, object> model
                    && model.TryGetValue("approximate", out var flag) && Equals(flag, true)) return true;
            return metadata.TryGetValue("spellDamage", out var damage) && damage is Dictionary<string, object> data
                && data.TryGetValue("sequenceProjection", out var raw) && raw is Dictionary<string, object> projection
                && projection.TryGetValue("approximate", out var approximate) && Equals(approximate, true);
        }

        static List<string> SummarizeSpell(List<SpellCheckRecord> checks, Dictionary<string, object> metadata)
        {
            var summary = new List<string>();
            if (checks.Any(check => check.Kind == "sr" && check.Status == "Immune")) return summary;
            if (metadata.TryGetValue("directDamageNoAttackRoll", out var noRoll) && Equals(noRoll, true))
                summary.Add("피해 전달 · 명중 굴림 없음");
            bool tracksDeliveryAverage = metadata.TryGetValue("projectileMeanHit", out var meanHit) && meanHit is double;
            bool tracksResistanceAverage = metadata.TryGetValue("projectileMeanPenetration", out var meanPenetration) && meanPenetration is double;
            var labels = checks.Where(check => check.Status != "NotIdentified" && check.Status != "NotRequired"
                && check.Status != "NoRegisteredSR" && check.Status != "Bypassed").Select(check =>
                      check.Status == "Immune" ? "주문 면역" : (check.Kind == "attack" ? (check.AutomaticHit ? "자동 명중 " : "명중 ") : check.Kind == "sr" ? (tracksResistanceAverage ? "SR 관통 평균 " : "SR 관통 ") : SpellLethalPreview.SaveLabel(check.Type) + " 실패 ")
                    + SpellLethalPreview.Percent(check.Probability)
                    + (check.Kind == "attack" && check.VisibilityMiss > 0 ? " (빗나감 " + check.VisibilityMiss.Value.ToString("P0") + ")" : "")
                    + (check.Kind == "attack" && check.MirrorImages > 0 ? " · 거울상 " + check.MirrorImages + "개"
                        + (tracksDeliveryAverage ? " · 타격당 평균" : " · 첫 타격") : "")).ToArray();
            if (labels.Length > 0) summary.Add(string.Join("  ·  ", labels));
            if (metadata.TryGetValue("spellDamage", out var damage) && damage is Dictionary<string, object> model
                && model["terms"] is List<Dictionary<string, object>> terms && terms.Count > 0)
            {
                bool conditional = terms.Any(term => Equals(term["branchCandidate"], true));
                var formulas = string.Join(conditional ? " / " : " + ", terms.Take(3).Select(term => term["formula"]
                    + (Equals(term["effectiveHalf"], true) ? "÷2" : "")
                    + (terms.Count > 1 ? " " + term["damageType"] : "")));
                if (terms.Count > 3) formulas += " 외 " + (terms.Count - 3) + "개";
                string line = (conditional ? "피해 분기 " : "피해 ") + formulas;
                if (model["deliveryCount"] is int count && count > 1) line += " ×" + count;
                if (terms.Count == 1 && terms[0]["meanRepeats"] is double repeats && repeats > 1)
                    line += " · 반복 " + repeats.ToString("0.##") + "회";
                if (terms.Any(term => Equals(term["branchCandidate"], true))) line += " · 조건부";
                if (terms.Any(term => term.TryGetValue("targetVulnerability", out var factor) && factor is double scale && scale > 1))
                    line += " · 군체 범위 취약 반영";
                if (terms.Any(term => term.TryGetValue("targetDurability", out var durability) && durability is double scale && scale < 1))
                    line += " · 범위 피해 반감 반영";
                if (terms.Any(term => SpellTargetScaling.Percent(term) != 0 && !double.IsNaN(SpellTargetScaling.Factor(term)))) line += " · 에너지 피해 보정 반영";
                if (terms.Any(term => term.TryGetValue("energyVulnerability", out var energy) && energy is double scale && scale > 1
                    && !double.IsNaN(SpellTargetScaling.Factor(term))))
                    line += " · 에너지 취약 반영";
                if (terms.Any(term => term.TryGetValue("targetScalingUnavailableReason", out var reason) && reason != null))
                    line += " · 배율 미확인";
                summary.Add(line);
            }
            if (summary.Count == 0) summary.Add("표시할 판정 없음");
            return summary;
        }
    }
}
