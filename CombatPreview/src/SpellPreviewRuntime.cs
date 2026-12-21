using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Kingmaker;
using Kingmaker.Blueprints.Items.Weapons;
using Kingmaker.RuleSystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Items;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Mechanics.Actions;
using Kingmaker.UnitLogic.Parts;
using UnityEngine;

namespace CombatPreview
{
    // Observe game-owned calculations/targeting. Never call CalculateParams,
    // WouldCurrentlyTarget, action evaluators or Rulebook.Trigger ourselves.
    internal static class SpellPreviewRuntime
    {
        internal static AbilityData SelectedAbility => Game.Instance?.TurnBasedCombatController?.CurrentTurn?.CurrentAbility
            ?? Game.Instance?.SelectedAbilityHandler?.SelectedAbility;
        static string lastPanelState;
        internal static void PanelState(AbilityData ability, UnitEntityData target, string state)
        {
            if (Main.Settings == null || !(Main.Settings.CompareBeta || Main.Settings.LocalDiagnostics)) return;
            string key = BetaIdentity.Id(ability) + "|" + BetaIdentity.Id(target) + "|" + state;
            if (key == lastPanelState) return;
            lastPanelState = key;
            try { Main.Log?.Log("Spell panel: " + ability?.Blueprint?.name + " / " + state
                + " / target=" + (target?.CharacterName ?? "none") + " / selection="
                + (Game.Instance?.TurnBasedCombatController?.CurrentTurn?.CurrentAbility != null ? "turn-current-ability" : "selected-ability-handler")); }
            catch (Exception e) { Main.Error("Spell panel state diagnostic unavailable", e); }
        }
        sealed class Parameters { internal int DC, Level, RankBonus; internal Metamagic Metamagic; internal string Stamp, Origin; internal float Time; }
        static readonly Dictionary<AbilityData, Parameters> parameters = new Dictionary<AbilityData, Parameters>();
        static readonly Dictionary<AbilityData, long> revisions = new Dictionary<AbilityData, long>();
        internal static long Revision(AbilityData ability) => ability != null && revisions.TryGetValue(ability, out long value) ? value : 0;
        static void Advance(AbilityData ability)
        { if (revisions.Count >= 64 && !revisions.ContainsKey(ability)) revisions.Clear(); revisions[ability] = Revision(ability) + 1; }
        sealed class AttackEstimate
        {
            internal int AB, AC, Edge, Multiplier;
            internal bool AutoHit;
            internal float Time;
            internal string Stamp;
            internal BlueprintItemWeapon Weapon;
            internal ItemEntityWeapon EquippedWeapon;
        }
        static readonly Dictionary<string, AttackEstimate> attacks = new Dictionary<string, AttackEstimate>();
        internal static void ObserveAttackEstimate(Kingmaker.RuleSystem.Rules.RuleAttackRoll evt)
        {
            var ability = SelectedAbility;
            if (OverlayReference.Active || !BetaRuntime.Enabled || ability == null || evt == null || !evt.IsFake || evt.Initiator == null || evt.Target == null
                || !new SpellAttackDelivery(evt.AttackType).Supported) return;
            using (PreviewPerformance.Measure("spell-game-estimate"))
            using (ScopedReadMemo<UnitEntityData, string>.Begin())
            try
            {
                var source = PassiveAttackDiagnostics.Source(evt);
                if (!ReferenceEquals(source.Ability, ability) || Caster(ability) != evt.Initiator
                    || !evt.AutoHit && GameRules.Die(evt) <= 0) return;
                if (attacks.Count > 64) attacks.Clear();
                string key = BetaIdentity.Id(ability) + "|" + BetaIdentity.Id(evt.Target) + "|" + evt.AttackType;
                string stamp = ParameterStamp(ability, evt.Initiator) + "|" + BetaReader.PairStamp(evt.Initiator, evt.Target);
                int edge = evt.WeaponStats?.CriticalEdge ?? 0;
                int multiplier = evt.WeaponStats == null ? 0 : GameRules.CriticalMultiplier(evt.WeaponStats);
                var weapon = evt.Weapon?.Blueprint;
                var equippedWeapon = evt.RuleAttackWithWeapon?.SkipMainDamage == true ? evt.Weapon : null;
                if (!attacks.TryGetValue(key, out var previous) || previous.Weapon != weapon || previous.EquippedWeapon != equippedWeapon || previous.Edge != edge || previous.Multiplier != multiplier || previous.AB != evt.AttackBonus || previous.AC != evt.TargetAC
                    || previous.AutoHit != evt.AutoHit || previous.Stamp != stamp) Advance(ability);
                attacks[key] = new AttackEstimate {
                    Edge = edge, Multiplier = multiplier, AB = evt.AttackBonus, AC = evt.TargetAC, AutoHit = evt.AutoHit, Time = Time.unscaledTime,
                    Stamp = stamp, Weapon = weapon, EquippedWeapon = equippedWeapon
                };
            }
            catch (Exception e) { Main.Error("Spell attack estimate unavailable", e); }
        }
        static AttackEstimate ObservedAttack(AbilityData ability, UnitEntityData caster, UnitEntityData target,
            SpellAttackDelivery delivery, BlueprintItemWeapon projectileWeapon, ItemEntityWeapon equippedWeapon)
        {
            AttackEstimate found;
            if (!attacks.TryGetValue(BetaIdentity.Id(ability) + "|" + BetaIdentity.Id(target) + "|" + delivery.Type, out found)
                || Time.unscaledTime < found.Time || Time.unscaledTime - found.Time > .25f
                || projectileWeapon != null && !ReferenceEquals(projectileWeapon, found.Weapon)
                || !ReferenceEquals(equippedWeapon, found.EquippedWeapon)) return null;
            return found.Stamp == ParameterStamp(ability, caster) + "|" + BetaReader.PairStamp(caster, target) ? found : null;
        }
        static readonly SpellTargetWindow<UnitEntityData> affected = new SpellTargetWindow<UnitEntityData>();
        static readonly Dictionary<AbilityData, long> targetExclusions = new Dictionary<AbilityData, long>();
        internal static long TargetExclusions(AbilityData ability) => targetExclusions.TryGetValue(ability, out var count) ? count : 0;
        internal static UnitEntityData Caster(AbilityData ability)
        {
            var reference = CombatFields.Read(ability, "m_CasterRef");
            var proxy = CombatFields.Read(reference, "m_Proxy");
            return CombatFields.Read(proxy, "<Entity>k__BackingField") as UnitEntityData;
        }
        static string ParameterStamp(AbilityData ability, UnitEntityData caster)
        {
            if (ScopedReadMemo<AbilityData, string>.TryGet(ability, out var cached)) return cached;
            var meta = CombatFields.Read(ability, "<MetamagicData>k__BackingField");
            string stamp = SpellParameterReader.DependencyStamp(ability, caster) + "|" + ability.IgnoreDCBonuses + "|" + string.Join(":", new[] {
                CombatFields.Read(ability, "<OverrideDC>k__BackingField"), CombatFields.Read(ability, "m_OverrideSpellLevel"),
                CombatFields.Read(ability, "<OverrideCasterLevel>k__BackingField"), CombatFields.Read(ability, "<OverrideCasterModifier>k__BackingField"),
                CombatFields.Read(meta, "<MetamagicMask>k__BackingField"), CombatFields.Read(meta, "<SpellLevelCost>k__BackingField"),
                CombatFields.Read(meta, "<HeightenLevel>k__BackingField") }.Select(value => value?.ToString() ?? "none"));
            ScopedReadMemo<AbilityData, string>.Put(ability, stamp); return stamp;
        }
        internal static string InputStamp(AbilityData ability, UnitEntityData caster, UnitEntityData target)
            => ParameterStamp(ability, caster) + "|" + BetaReader.PairStamp(caster, target)
                + "|target-stats:" + Cached(target.Stats.AC) + ":" + Cached(target.Stats.SaveFortitude)
                + ":" + Cached(target.Stats.SaveReflex) + ":" + Cached(target.Stats.SaveWill)
                + ":" + Cached(target.Stats.Strength) + ":" + Cached(target.Stats.Dexterity) + ":" + Cached(target.Stats.Constitution)
                + ":" + Cached(target.Stats.Intelligence) + ":" + Cached(target.Stats.Wisdom) + ":" + Cached(target.Stats.Charisma)
                + "|caster-attack:" + Cached(caster.Stats.AdditionalAttackBonus);
        sealed class ObservedRankValues
        {
            internal int[] Values;
            internal string Stamp, Origin;
            internal float Time;
        }
        static readonly Dictionary<string, ObservedRankValues> observedRanks = new Dictionary<string, ObservedRankValues>();

        internal static void ObserveRanks(Kingmaker.UnitLogic.Mechanics.MechanicsContext __instance)
        {
            if (OverlayReference.Active || !BetaRuntime.Enabled || !(__instance is AbilityExecutionContext execution)) return;
            try
            {
                var ability = execution.Ability;
                if (ability == null || SelectedAbility != ability
                    || ability.MagicHackData != null || __instance.AssociatedBlueprint != ability.Blueprint) return;
                var target = __instance.MainTarget?.Unit;
                var caster = Caster(ability);
                if (target == null || caster == null
                    || !(CombatFields.Read(__instance, "m_Ranks") is int[] values)
                    || values.Length == 0 || values.Length > 64) return;
                using (ScopedReadMemo<UnitEntityData, string>.Begin())
                {
                    if (observedRanks.Count >= 64) observedRanks.Clear();
                    string key = BetaIdentity.Id(ability) + "|" + BetaIdentity.Id(target);
                    string stamp = ParameterStamp(ability, caster) + "|" + BetaReader.PairStamp(caster, target);
                    if (!observedRanks.TryGetValue(key, out var previous) || previous.Stamp != stamp || !previous.Values.SequenceEqual(values)) Advance(ability);
                    observedRanks[key] = new ObservedRankValues
                    {
                        Values = (int[])values.Clone(), Time = Time.unscaledTime,
                        Stamp = stamp,
                        Origin = "existing-game-context"
                    };
                }
            }
            catch (Exception e) { Main.Error("Spell rank observer unavailable", e); }
        }

        internal static void Clear() { parameters.Clear(); revisions.Clear(); observedRanks.Clear(); affected.Clear(); targetExclusions.Clear(); attacks.Clear(); lastComponents = null; lastScan = null; lastPanelState = null; SpellDamagePreview.Clear(); }
        internal static void ObserveParameters(AbilityData __instance, AbilityParams __result)
        {
            if (OverlayReference.Active || !BetaRuntime.Enabled || __result == null) return;
            try
            {
                var caster = Caster(__instance); if (caster == null) return;
                if (parameters.Count >= 64 && !parameters.ContainsKey(__instance)) parameters.Clear();
                string stamp = ParameterStamp(__instance, caster);
                if (!parameters.TryGetValue(__instance, out var previous) || previous.DC != __result.DC || previous.Level != __result.CasterLevel
                    || previous.RankBonus != __result.RankBonus || previous.Metamagic != __result.Metamagic || previous.Stamp != stamp) Advance(__instance);
                parameters[__instance] = new Parameters { DC = __result.DC, Level = __result.CasterLevel, RankBonus = __result.RankBonus, Metamagic = __result.Metamagic,
                    Stamp = stamp, Origin = "game-calculation", Time = Time.unscaledTime };
            }
            catch (Exception e) { Main.Error("Spell parameter observer", e); }
        }
        internal static void ObserveTarget(AbilityData __instance, Vector3 __0, UnitEntityData __1, bool __result)
        {
            if (OverlayReference.Active || !BetaRuntime.Enabled || SelectedAbility != __instance || __1 == null) return;
            bool eligible = __result;
            if (eligible)
            {
                var caster = Caster(__instance);
                if (caster != null) eligible = new SpellTargetFilter(__instance, caster).Allows(__1);
            }
            if (__result && !eligible)
            {
                if (targetExclusions.Count >= 64 && !targetExclusions.ContainsKey(__instance)) targetExclusions.Clear();
                targetExclusions[__instance] = TargetExclusions(__instance) + 1;
            }
            affected.Observe(__instance, __0, __1, eligible, Time.unscaledTime);
        }
        internal static UnitEntityData[] Targets(AbilityData ability, out Vector3? aim)
        {
            var targets = affected.Read(ability, Time.unscaledTime, out var point);
            aim = point is Vector3 center ? center : (Vector3?)null;
            return targets.Where(unit => unit.IsVisibleForPlayer && !unit.Descriptor.State.IsDead).ToArray();
        }
        internal static UnitEntityData AimedAreaUnit(AbilityData ability, UnitEntityData caster, Vector3? aim,
            out AbilityTargetsAround impactArea)
        {
            impactArea = null;
            if (!aim.HasValue || ability.MagicHackData != null || ability.Blueprint.CanTargetPoint
                || ability.TargetAnchor != Kingmaker.UnitLogic.Abilities.Blueprints.AbilityTargetAnchor.Unit
                || Kingmaker.Armies.TacticalCombat.TacticalCombatHelper.IsActive) return null;
            var components = ability.Blueprint.ComponentsArray;
            if (!components.Any(component => component is AbilityTargetsAround)) return null;
            var projectile = SpellProjectileDamageDelivery.Projectile(ability);
            impactArea = SpellDeliveryContext.DirectProjectile(components, projectile,
                projectile?.NeedAttackRoll == true && !components.Any(component => component is AbilityDeliverTouch), false).ImpactArea;
            if (impactArea == null && (projectile != null
                || components.Count(component => component is Kingmaker.UnitLogic.Abilities.Components.Base.AbilitySelectTarget) != 1
                || components.Any(component => component is Kingmaker.UnitLogic.Abilities.Components.Base.AbilityDeliverEffect
                    && !(component is AbilityDeliverDelay)))) return null;
            var pointer = Game.Instance?.ClickEventsController?.PointerOn;
            var view = pointer == null ? null : pointer.GetComponent<Kingmaker.View.UnitEntityView>();
            var unit = view == null ? null : view.EntityData;
            if (unit == null || !unit.IsInGame || !unit.IsVisibleForPlayer || unit.State.IsDead || !aim.Value.Equals(unit.Position)) return null;
            var blueprint = ability.Blueprint;
            return SpellTargetEligibility.Allows(null, caster.IsEnemy(unit), caster.IsAlly(unit), ReferenceEquals(caster, unit),
                false, blueprint.CanTargetEnemies, blueprint.CanTargetFriends, blueprint.CanTargetSelf, false) ? unit : null;
        }

        static int Cached(ModifiableValue value)
        { var v = CombatFields.CachedStat(value); if (!v.HasValue) throw new NotSupportedException("능력치 캐시 미확인"); return v.Value; }
        internal static List<string> Describe(AbilityData ability, UnitEntityData target)
        { List<SpellCheckRecord> checks; Dictionary<string, object> metadata; return Describe(ability, target, out checks, out metadata); }
        static SpellCheckRecord Check(string kind, string type, string status, string reason = null, double? probability = null, int? bonus = null, int? threshold = null)
        { return new SpellCheckRecord { Kind = kind, Type = type, Status = status, Reason = reason, Probability = probability, Bonus = bonus, Threshold = threshold, Source = "cached-basic-partial-model" }; }
        internal static List<string> Describe(AbilityData ability, UnitEntityData target, out List<SpellCheckRecord> checks,
            out Dictionary<string, object> metadata, bool cursorTarget = false, UnitEntityData aimedAreaUnit = null,
            bool? inImpactArea = null)
            => DescribeCore(ability, target, out checks, out metadata, cursorTarget, aimedAreaUnit, inImpactArea);

        static List<string> DescribeCore(AbilityData ability, UnitEntityData target, out List<SpellCheckRecord> checks,
            out Dictionary<string, object> metadata, bool cursorTarget, UnitEntityData aimedAreaUnit, bool? inImpactArea,
            UnitEntityData reflectedCaster = null, Parameters reflectedParameters = null)
        {
            checks = new List<SpellCheckRecord>(); metadata = new Dictionary<string, object>();
            var rows = new List<string>(); var caster = reflectedCaster ?? Caster(ability);
            if (caster == null) { rows.Add("시전자 정보 미확인"); return rows; }
            bool reflected = reflectedCaster != null;
            Parameters p = reflectedParameters;
            bool current = reflected ? p != null : parameters.TryGetValue(ability, out p) && Time.unscaledTime >= p.Time
                && p.Stamp == ParameterStamp(ability, caster);
            metadata["blueprintId"] = ability.Blueprint.AssetGuid.ToString();
            if (Main.Settings.CompareBeta || Main.Settings.LocalDiagnostics)
                metadata["negativeLevelSources"] = SpellParameterReader.NegativeLevelSources(caster);
            metadata["parameterStatus"] = current ? "Current" : p == null ? "NotObserved" : Time.unscaledTime < p.Time ? "ClockRegression" : "StateChanged";
            metadata["parameterSource"] = p == null ? null : p.Origin;
            metadata["parameterAgeMs"] = p == null ? null : (object)((Time.unscaledTime - p.Time) * 1000);
            metadata["dc"] = current ? (object)p.DC : null; metadata["casterLevel"] = current ? (object)p.Level : null;
            var meta = CombatFields.Read(ability, "<MetamagicData>k__BackingField");
            var mask = CombatFields.Read(meta, "<MetamagicMask>k__BackingField");
            Metamagic? selectedMeta = reflected && current ? p.Metamagic
                : meta == null ? (Metamagic)0 : mask is Metamagic ? (Metamagic?)mask : null;
            if (!reflected && ItemSpellParameterReader.Item(ability) != null)
            {
                bool itemReady = ItemSpellParameterReader.TryRead(ability, caster, out int itemDc, out int itemLevel,
                    out Metamagic itemMeta, out var itemEvidence, out var itemReason, allowPartial: true);
                metadata["itemParameters"] = itemEvidence;
                metadata["itemParameterStatus"] = itemReady && itemReason == null ? "ReadOnlyCalculated" : itemReason;
                if (!current && itemReady)
                {
                    current = true; selectedMeta = itemMeta;
                    p = new Parameters { DC = itemDc, Level = itemLevel, RankBonus = 0, Metamagic = itemMeta,
                        Origin = "readonly-item-parameters", Time = Time.unscaledTime };
                    metadata["parameterStatus"] = itemReason == null ? "ReadOnlyCalculated" : "ReadOnlyPartial";
                    metadata["parameterSource"] = p.Origin;
                    metadata["dc"] = itemDc; metadata["parameterAgeMs"] = 0;
                    if (itemReason != null)
                    {
                        metadata["parameterFallbackReason"] = itemReason;
                        metadata["omittedParameterEffects"] = new[] { itemReason };
                        rows.Add("일부 아이템 주문 보정 미반영 · 추정 수치");
                    }
                }
            }
            if (!reflected && selectedMeta.HasValue && ItemSpellParameterReader.Item(ability) == null)
            {
                bool autoKnown = AutoMetamagicReader.Resolve(ability, caster, selectedMeta.Value, out var resolvedAuto,
                    out var autoSources, out var autoReason);
                metadata["automaticMetamagicSources"] = autoSources;
                metadata["automaticMetamagicStatus"] = autoKnown ? "Resolved" : autoReason;
                selectedMeta = resolvedAuto;
            }
            Metamagic? commandMeta = selectedMeta;
            if (!reflected && selectedMeta.HasValue && ItemSpellParameterReader.Item(ability) == null)
            {
                bool rodsKnown = RodMetamagicReader.Resolve(ability, caster, selectedMeta.Value, out var resolvedMeta,
                    out bool ignoreSr, out var rodSources, out var rodReason);
                metadata["rodMetamagic"] = rodSources; metadata["rodMetamagicStatus"] = rodsKnown ? "Resolved" : rodReason;
                metadata["rodIgnoreSpellResistance"] = ignoreSr;
                selectedMeta = resolvedMeta;
            }
            if (!reflected && current && selectedMeta.HasValue && (Main.Settings.LocalDiagnostics || Main.Settings.CompareBeta))
            {
                bool available = SpellParameterReader.TryRead(ability, caster, selectedMeta.Value, out int ownDc, out int ownLevel, out int ownRankBonus, out string reason);
                metadata["readonlyParameterComparison"] = new Dictionary<string, object> {
                    { "available", available }, { "reason", reason },
                    { "source", available ? SpellParameterReader.Source(ability) : null },
                    { "dcDelta", available ? (object)((long)ownDc - p.DC) : null },
                    { "casterLevelDelta", available ? (object)((long)ownLevel - p.Level) : null },
                    { "rankBonusDelta", available ? (object)((long)ownRankBonus - p.RankBonus) : null },
                    { "scope", "independent readonly model minus observed game parameters at tracked state" }
                };
            }
            if (!reflected && !current && selectedMeta.HasValue)
            {
                SpellParameterReader.ReadResult model;
                using (PreviewPerformance.Measure("spell-parameter-read"))
                    model = SpellParameterReader.Read(ability, caster, selectedMeta.Value);
                if (model.Available)
                {
                    current = true;
                    p = new Parameters { DC = model.Dc, Level = model.Level, Metamagic = selectedMeta.Value, RankBonus = model.RankBonus,
                        Origin = SpellParameterReader.Source(ability), Time = Time.unscaledTime };
                    metadata["parameterStatus"] = model.Partial ? "ReadOnlyPartial" : "ReadOnlyCalculated";
                    metadata["parameterSource"] = p.Origin;
                    metadata["dc"] = model.Dc; metadata["parameterAgeMs"] = 0;
                    if (model.Partial)
                    {
                        metadata["parameterFallbackReason"] = model.Omitted[0];
                        metadata["omittedParameterEffects"] = model.Omitted.Distinct().ToArray();
                        rows.Add("일부 주문 보정 미반영 · 추정 수치");
                    }
                }
                else metadata["parameterFallbackReason"] = model.Reason;
            }
            Metamagic? previewMeta = current ? p.Metamagic : selectedMeta;
            int? casterLevel = current ? p.Level : reflected ? (int?)null : SpellCasterLevelReader.Read(ability, caster);
            metadata["rankBonus"] = current ? (object)p.RankBonus : null;
            metadata["parameterKeyScope"] = p?.Stamp?.StartsWith("strict:", StringComparison.Ordinal) == true
                ? "strict-combat-state-for-unhandled-parameter-dependencies" : "audited-parameter-dependencies";
            metadata["casterLevel"] = casterLevel;
            metadata["casterLevelSource"] = current ? p.Origin : "readonly-base-caster-level; per-ability modifiers separate";
            metadata["persistentSave"] = previewMeta.HasValue ? (object)((previewMeta.Value & Metamagic.Persistent) != 0) : null;
            metadata["damageMetamagicKnown"] = previewMeta.HasValue;
            metadata["effectiveMetamagic"] = previewMeta.HasValue ? (object)(int)previewMeta.Value : null;
            var selectedMetamagicData = CombatFields.Read(ability, "<MetamagicData>k__BackingField");
            metadata["selectedSpellLevelInputs"] = new Dictionary<string, object> {
                { "spellLevelInSpellbook", CombatFields.Read(ability, "<SpellLevelInSpellbook>k__BackingField") },
                { "overrideSpellLevel", CombatFields.Read(ability, "m_OverrideSpellLevel") },
                { "spellLevelCost", CombatFields.Read(selectedMetamagicData, "<SpellLevelCost>k__BackingField") },
                { "heightenLevelAdjustment", CombatFields.Read(selectedMetamagicData, "<HeightenLevel>k__BackingField") }
            };
            if (ability.ConvertedFrom != null && EffectAudit.TraceSources)
                ((Dictionary<string, object>)metadata["selectedSpellLevelInputs"])["sourceCommandLevel"] =
                    SpellCommandLevelReader.Read(ability, caster);
            var castD20 = !reflected && !ReferenceEquals(caster, target) && ability.MagicHackData == null ? new SpellCastD20State() : null;
            if (!reflected)
            {
            CastingInterruptionReader.Append(ability, caster, selectedMeta, metadata, castD20);
            if (!SpellCastProbability.GateResolved(metadata, "castInterruptionCheck")) castD20 = null;
            if (!SpellCasterSaveReader.Append(ability, caster, metadata, castD20)) castD20 = null;
            SpellFoolCheckReader.Append(ability, caster, metadata, castD20);
            if (!SpellCastProbability.GateResolved(metadata, "castSpellFoolCheck")) castD20 = null;
            if (SpellCastResistanceReader.Applies(ability, caster))
            {
                SpellConcentrationReader.Append(ability, caster, commandMeta, metadata, castD20, SpellConcentrationReader.Phase.Impeded);
                if (!SpellCastProbability.GateResolved(metadata, "castImpededMagicCheck")) castD20 = null;
                if (!SpellCastResistanceReader.Append(ability, caster, current ? (int?)p.Level : null, commandMeta, metadata, castD20))
                    castD20 = null;
                SpellConcentrationReader.Append(ability, caster, commandMeta, metadata, castD20, SpellConcentrationReader.Phase.Ordinary);
            }
            else SpellConcentrationReader.Append(ability, caster, selectedMeta, metadata, castD20);
            castD20?.PrepareDelivery();
            if (EffectAudit.TraceSources && castD20?.DeliveryStateCount > 0)
            {
                metadata["preDeliveryD20Spent"] = castD20.Spent;
                metadata["preDeliveryD20StateCount"] = castD20.DeliveryStateCount;
            }
            SpellFailureReader.Append(ability, caster, target, metadata);
            }

            var components = ability.Blueprint.ComponentsArray;
            var resistanceAbility = ability.GetDeliverBlueprint(false) ?? ability.Blueprint;
            bool mainTarget = ability.TargetAnchor == Kingmaker.UnitLogic.Abilities.Blueprints.AbilityTargetAnchor.Unit
                && !ability.Blueprint.CanTargetPoint && (aimedAreaUnit == target ||
                    !components.Any(component => component is Kingmaker.UnitLogic.Abilities.Components.Base.AbilitySelectTarget));
            if (!reflected && SpellTurningReader.Applies(ability, target, mainTarget, out string turningLabel))
            {
                metadata["spellEffectBlock"] = "Reflected";
                metadata["spellTurningSource"] = turningLabel;
                rows.Add("주문 반사 · 대상 효과 없음 · 시전자에게 전달");
                var reverse = new Dictionary<string, object> { { "scope", "reverse delivery using original parameters; reflected caster modifiers estimated" },
                    { "casterId", BetaIdentity.Id(target) }, { "targetId", BetaIdentity.Id(caster) }, { "expectedDamage", null } };
                metadata["reflectedPreview"] = reverse;
                if (current && ability.MagicHackData == null && !components.Any(component =>
                    component is Kingmaker.UnitLogic.Abilities.Components.Base.AbilitySelectTarget || component is AbilityEffectStickyTouch))
                {
                    try
                    {
                        List<SpellCheckRecord> reverseChecks;
                        Dictionary<string, object> reverseMetadata;
                        using (PreviewPerformance.Measure("spell-reflected-delivery"))
                            DescribeCore(ability, caster, out reverseChecks, out reverseMetadata, false, null, null, target, p);
                        var estimate = SpellDisplayEstimate.Read(reverseMetadata, reverseChecks);
                        reverse["expectedDamage"] = estimate.DamageUnavailable ? null : (object)(estimate.Damage * SpellCastProbability.ReadKnown(metadata, out _));
                        reverse["checks"] = reverseChecks.Select(check => check.Data()).ToArray();
                        reverse["approximate"] = true;
                        if (!estimate.DamageUnavailable) rows.Add("시전자 반사 기대 피해 ≈ " + ((double)reverse["expectedDamage"]).ToString("0.##"));
                    }
                    catch (Exception e) { EffectAudit.Skip(null, null, "spell-turning", "ReflectedDelivery:" + e.GetType().Name, "partial"); }
                }
                if (!reflected) metadata["inputStamp"] = InputStamp(ability, caster, target);
                return rows;
            }
            var sticky = components.OfType<AbilityEffectStickyTouch>().FirstOrDefault();
            if (sticky != null)
            {
                var reference = CombatFields.Read(sticky, "m_TouchDeliveryAbility");
                var delivery = LoadedBlueprintReader.Read(reference) as Kingmaker.UnitLogic.Abilities.Blueprints.BlueprintAbility;
                if (delivery != null)
                {
                    components = delivery.ComponentsArray;
                    resistanceAbility = delivery;
                }
                else rows.Add("접촉 전달 주문의 상세 효과가 아직 로드되지 않았습니다.");
            }
            if (ability.MagicHackData != null)
            {
                var parts = new List<Dictionary<string, object>>();
                metadata["compositeParts"] = parts;
                var composite = ability.MagicHackData;
                metadata["compositeSaveType"] = composite.SavingThrowType.ToString();
                if (composite.AdditionalAoeBlueprint != null)
                {
                    metadata["compositeAdditionalAreaBlueprint"] = composite.AdditionalAoeBlueprint.AssetGuid.ToString();
                    rows.Add("추가 범위 조준 · " + composite.AdditionalAoeBlueprint.Name);
                }
                var clickedParts = new List<Dictionary<string, object>>();
                metadata["compositeClickedEffects"] = clickedParts;
                metadata["compositeCursorTargetCandidate"] = cursorTarget;
                rows.Add("합성 주문 · 내성 " + composite.SavingThrowType);
                ModifiableValue compositeSave = composite.SavingThrowType == SavingThrowType.Fortitude ? target.Stats.SaveFortitude
                    : composite.SavingThrowType == SavingThrowType.Reflex ? target.Stats.SaveReflex
                    : composite.SavingThrowType == SavingThrowType.Will ? target.Stats.SaveWill : null;
                if (current && compositeSave != null)
                {
                    SpellSaveDcReader.ExcludeNonSource(caster, target);
                    int bonus = Cached(compositeSave);
                    int dc = SpellSaveDcReader.Effective(p.DC, SpellSaveDcReader.Modifier(caster, composite.SavingThrowType));
                    var failure = ActiveD20Reader.SaveFailure(target, caster, ability, composite.SavingThrowType, bonus, dc,
                        (p.Metamagic & Metamagic.Persistent) != 0, out var rolls);
                    var check = Check("save", composite.SavingThrowType.ToString(), failure.HasValue ? "Estimated" : "Unavailable",
                        "CompositeConfiguredSaveType", failure, bonus, dc);
                    check.SaveBaseDc = p.DC;
                    check.D20Model = rolls.Data(); checks.Add(check);
                    rows.Add("합성 기본 내성 실패 " + SpellLethalPreview.Percent(failure) + " · DC " + dc + " / 보정 " + bonus);
                }
                metadata["compositeSaveScope"] = "shared-by-components-within-effect-application";
                int order = 0;
                foreach (var spell in new[] { composite.Spell1, composite.Spell2 })
                {
                    order++;
                    if (spell == null) continue;
                    var effectComponents = spell.ComponentsArray;
                    if (!effectComponents.OfType<AbilityEffectRunAction>().Any())
                    {
                        var stickyEffect = effectComponents.OfType<AbilityEffectStickyTouch>().FirstOrDefault();
                        var deliveryEffect = LoadedBlueprintReader.Read(CombatFields.Read(stickyEffect, "m_TouchDeliveryAbility"))
                            as Kingmaker.UnitLogic.Abilities.Blueprints.BlueprintAbility;
                        if (deliveryEffect != null) effectComponents = deliveryEffect.ComponentsArray;
                    }
                    var part = new Dictionary<string, object> { { "blueprintId", spell.AssetGuid.ToString() }, { "name", spell.Name }, { "applicationOrder", order } };
                    rows.Add("적용 " + order + " · " + spell.Name);
                    SpellDamagePreview.Append(effectComponents, casterLevel,
                        current ? (Metamagic?)p.Metamagic : selectedMeta, rows, part,
                        caster: caster, rankBonus: current ? (int?)p.RankBonus : null, compositeApplication: true);
                    var run = effectComponents.OfType<AbilityEffectRunAction>().FirstOrDefault();
                    if (run != null)
                        part["nestedSaves"] = DescribeNestedSaves(run.Actions, target, caster, effectComponents, current ? p : null,
                            current ? (Metamagic?)p.Metamagic : selectedMeta, composite.SavingThrowType, true, rows, ability);
                    parts.Add(part);

                    var clicked = spell.ComponentsArray.OfType<AdditionalAbilityEffectRunActionOnClickedTarget>().FirstOrDefault();
                    if (clicked?.Action != null)
                    {
                        var clickedPart = new Dictionary<string, object> {
                            { "blueprintId", spell.AssetGuid.ToString() }, { "orderAfterDelivery", order },
                            { "target", "clicked-target-only" }, { "cursorTargetCandidate", cursorTarget } };
                        clickedParts.Add(clickedPart);
                        if (cursorTarget)
                        {
                            var clickedRows = new List<string>();
                            SpellDamagePreview.Append(spell.ComponentsArray, casterLevel,
                                current ? (Metamagic?)p.Metamagic : selectedMeta, clickedRows, clickedPart,
                                caster: caster, rankBonus: current ? (int?)p.RankBonus : null, clickedActions: clicked.Action);
                            clickedPart["lines"] = clickedRows;
                            clickedPart["nestedSaves"] = DescribeNestedSaves(clicked.Action, target, caster, spell.ComponentsArray, current ? p : null,
                                current ? (Metamagic?)p.Metamagic : selectedMeta, SavingThrowType.Unknown, true, clickedRows, ability);
                        }
                    }
                }
                foreach (var clickedPart in clickedParts)
                {
                    if (!(clickedPart.TryGetValue("lines", out object clickedLines) && clickedLines is List<string> details)) continue;
                    rows.Add("기본 전달 뒤 클릭 대상 후속 " + clickedPart["orderAfterDelivery"] + " · 커서 대상 후보");
                    rows.AddRange(details);
                }
                rows.Add("같은 효과 적용의 두 구성은 기본 내성 결과를 공유");
                if (!cursorTarget && clickedParts.Count > 0)
                    rows.Add("클릭 대상 후속 효과 " + clickedParts.Count + "개");
                return rows;
            }
            var projectile = ReferenceEquals(components, ability.Blueprint.ComponentsArray)
                ? SpellProjectileDamageDelivery.Projectile(ability)
                : components.OfType<AbilityDeliverProjectile>().FirstOrDefault();
            ObservedRankValues rankSnapshot = null;
            if (ReferenceEquals(components, ability.Blueprint.ComponentsArray)
                && observedRanks.TryGetValue(BetaIdentity.Id(ability) + "|" + BetaIdentity.Id(target), out var observedRank)
                && Time.unscaledTime >= observedRank.Time && Time.unscaledTime - observedRank.Time <= .35f
                && observedRank.Stamp == ParameterStamp(ability, caster) + "|" + BetaReader.PairStamp(caster, target))
                rankSnapshot = observedRank;
            int? damageRankBonus = current ? (int?)p.RankBonus : null;
            var deliveryPlan = SpellDamagePreview.ReadDelivery(components, casterLevel, previewMeta, caster, damageRankBonus, rankSnapshot?.Values);
            bool matchingSimpleDelivery = deliveryPlan.MatchesSimple(projectile);
            bool singleDelivery = matchingSimpleDelivery && deliveryPlan.Count == 1;
            bool touch = components.OfType<AbilityDeliverTouch>().Any();
            var weaponReference = CombatFields.Read(projectile, "m_Weapon");
            var projectileWeapon = LoadedBlueprintReader.Read(weaponReference) as Kingmaker.Blueprints.Items.Weapons.BlueprintItemWeapon;
            var weaponType = SpellProjectileDamageDelivery.WeaponType(projectileWeapon);
            var attackType = weaponType?.AttackType;
            SpellCriticalReader projectileCritical = null;
            var projectileGate = projectile == null ? ProjectileAttackGate.NoRoll : SpellAttackDelivery.Gate(
                projectile.NeedAttackRoll, projectile.Type, SpellProjectileDamageDelivery.LaunchesAtGridPoint(projectile),
                components.Any(component => component is AbilityIsBomb));
            var deliveryContext = ReferenceEquals(components, ability.Blueprint.ComponentsArray)
                && !Kingmaker.Armies.TacticalCombat.TacticalCombatHelper.IsActive
                ? SpellDeliveryContext.DirectProjectile(components, projectile,
                    projectileGate == ProjectileAttackGate.UnitRoll && !touch, ability.Blueprint.CanTargetPoint,
                    aimedAreaUnit == null ? (bool?)null : new Kingmaker.Utility.TargetWrapper(aimedAreaUnit)
                        .Equals(new Kingmaker.Utility.TargetWrapper(target)))
                : default;
            if (aimedAreaUnit != null && projectile == null && !touch && ReferenceEquals(components, ability.Blueprint.ComponentsArray))
                deliveryContext = SpellDeliveryContext.DirectArea(new Kingmaker.Utility.TargetWrapper(aimedAreaUnit)
                    .Equals(new Kingmaker.Utility.TargetWrapper(target)));
            var attackTarget = deliveryContext.AttackTarget(target, aimedAreaUnit);
            bool? impactEligibility = true;
            if (deliveryContext.HasImpactArea)
            {
                metadata["impactAreaAttackTarget"] = BetaIdentity.Id(attackTarget);
                metadata["impactAreaMainTarget"] = deliveryContext.IsMainTarget;
                bool? selective = previewMeta.HasValue ? (bool?)((previewMeta.Value & Metamagic.Selective) != 0) : null;
                var eligible = SpellImpactArea.Includes(deliveryContext.ImpactArea, caster, target, ability.Blueprint.CanTargetFriends,
                    selective, conditions => ReadSaveCondition(conditions, target, caster, delivery: deliveryContext));
                impactEligibility = inImpactArea == false || eligible == false ? false : inImpactArea == true ? eligible : null;
                metadata["impactAreaEffectEligible"] = impactEligibility;
                metadata["impactAreaGeometryEligible"] = inImpactArea;
                if (attackTarget == null)
                    rows.Add("폭발 중심 대상 미확인");
                if (!impactEligibility.HasValue)
                {
                    rows.Add("폭발 범위 조건 확인 시의 피해");
                    EffectAudit.Skip(ability, deliveryContext.ImpactArea, "spell-target-selection",
                        inImpactArea.HasValue ? "ImpactTargetSelectionUnresolved" : "ImpactGeometryUnresolved", "partial");
                }
            }
            bool projectileRoll = projectileGate != ProjectileAttackGate.NoRoll;
            SpellAttackDelivery? projectileDelivery = attackType.HasValue ? new SpellAttackDelivery(attackType.Value) : (SpellAttackDelivery?)null;
            string category = weaponType?.Category.ToString();
            metadata["projectileNeedsAttackRoll"] = projectile == null ? (bool?)null : projectileRoll;
            metadata["projectileAttackType"] = attackType?.ToString();
            if (projectile != null) metadata["projectileAttackGate"] = projectileGate.ToString();
            metadata["deliveryWeaponStatus"] = projectileWeapon == null ? "NotLoadedOrBusy" : weaponType == null ? "TypeNotLoaded" : "ResolvedExisting";
            metadata["componentTypes"] = components.Take(32).Select(c => c?.GetType().Name).ToArray();
            string replacementStat = null;
            if (projectile?.ReplaceAttackRollBonusStat == true)
            {
                replacementStat = caster.State.Features.DomainsByIntelligenceFeature
                    ? "Intelligence" : projectile.AttackRollBonusStat.ToString();
            }
            bool? archer = projectileGate == ProjectileAttackGate.UnitRoll && projectile.Type == AbilityProjectileType.Simple
                ? SpellProjectileDamageDelivery.UsesArcherWeapon(ability, caster) : false;
            var equippedProjectile = archer == true ? SpellProjectileDamageDelivery.ArcherMainWeapon(caster) : null;
            var weaponDamageOnTarget = deliveryContext.AppliesWeaponDamageTo(target, aimedAreaUnit) ? equippedProjectile : null;
            var rollWeapon = equippedProjectile?.Blueprint ?? projectileWeapon;
            if (equippedProjectile != null && attackType.HasValue)
            {
                projectileDelivery = SpellAttackDelivery.ArcherBlast(rollWeapon.AttackType, attackType.Value);
                metadata["projectileAttackType"] = projectileDelivery.Value.Type.ToString();
                metadata["projectileWeapon"] = BetaIdentity.Id(equippedProjectile);
                EffectAudit.Skip(null, equippedProjectile, "projectile-attack", "EquippedWeaponOnHitActionsUnmodeled", "partial");
            }
            string weaponStat = equippedProjectile != null ? rollWeapon.AttackBonusStat.ToString() : weaponType?.AttackBonusStat.ToString();
            string forcedAttribute = replacementStat;
            if (replacementStat == null) replacementStat = weaponStat;
            bool supportedAttackStat = replacementStat == null || replacementStat is "Unknown" or "Strength" or "Dexterity"
                or "Constitution" or "Intelligence" or "Wisdom" or "Charisma";
            if (replacementStat == "Unknown") replacementStat = null;
            bool canReadProjectile = projectileGate == ProjectileAttackGate.UnitRoll && projectileDelivery?.Supported == true
                && attackTarget != null && !projectile.IsHandOfTheApprentice
                && (archer == false || equippedProjectile != null) && supportedAttackStat;
            bool orderedProjectile = canReadProjectile && !touch && !Kingmaker.Armies.TacticalCombat.TacticalCombatHelper.IsActive
                && matchingSimpleDelivery && deliveryPlan.Count > 1
                && !components.Any(component => component is Kingmaker.UnitLogic.Abilities.Components.Base.AbilitySelectTarget)
                && SpellProjectileDamageDelivery.UniformProjectileSequence(projectile);
            var vulnerabilityRule = orderedProjectile && weaponDamageOnTarget == null && !deliveryContext.HasDependentDelivery
                ? ProjectileVulnerabilityTransition.Match(components, caster, target) : null;
            bool orderedDamageActions = vulnerabilityRule != null
                || components.OfType<AbilityEffectRunAction>().All(run => run.Actions?.Actions?.All(action =>
                    action?.GetType() == typeof(ContextActionDealDamage)
                    || action?.GetType() == typeof(ContextActionDisableBonusForDamage)) == true);
            bool orderedDamageDelivery = orderedProjectile && !deliveryContext.HasDependentDelivery && orderedDamageActions;
            bool separateRollOwners = !ReferenceEquals(caster, target);
            bool directAttackResistanceDelivery = (singleDelivery || orderedDamageDelivery) && canReadProjectile && separateRollOwners
                && !touch && !Kingmaker.Armies.TacticalCombat.TacticalCombatHelper.IsActive
                && deliveryContext.IsMainTarget == true && !deliveryContext.HasDependentDelivery
                && !deliveryContext.HasImpactArea && weaponDamageOnTarget == null && orderedDamageActions
                && components.OfType<AbilityEffectRunAction>().All(run => run.SavingThrowType == SavingThrowType.Unknown);
            string sharedAttackFact = null;
            Dictionary<string, D20RollLifecycle.FactSlot> sharedAttackSlots = null;
            if (!touch && projectileRoll && !canReadProjectile)
            {
                rows.Add("주문 공격 명중 — 투사체 무기 또는 특수 판정 미확인");
                string reason = attackTarget == null ? "ImpactAreaAttackTargetUnconfirmed"
                    : projectileGate == ProjectileAttackGate.PointWithoutUnit ? "ProjectilePointWithoutAttackTarget"
                    : archer != false && equippedProjectile == null ? "ArcherBlastMainWeaponUnavailable"
                    : !attackType.HasValue ? "DeliveryWeaponNotResolved" : "SpecialProjectileWeaponOrAttackStat";
                checks.Add(Check("attack", attackType?.ToString() ?? "Projectile", "Unavailable", reason));
                EffectAudit.Skip(null, projectile, "projectile-attack", reason, "partial");
            }
            if (touch && !selectedMeta.HasValue) { rows.Add("접촉 명중 — 선택된 메타매직 판독 대기"); checks.Add(Check("attack", "Touch", "Unavailable", "MetamagicUnknown")); }
            if (touch && selectedMeta.HasValue || !touch && canReadProjectile)
            {
                var delivery = touch
                    ? new SpellAttackDelivery((selectedMeta.Value & Metamagic.Reach) != 0 ? AttackType.RangedTouch : AttackType.Touch)
                    : projectileDelivery.Value;
                bool ranged = delivery.Ranged;
                string attackKind = delivery.Type.ToString();
                string attackLabel = equippedProjectile != null && !touch ? "활 폭발"
                    : !delivery.Touch ? "원거리" : ranged ? "원거리 접촉" : "근접 접촉";
                if (deliveryContext.HasImpactArea && !ReferenceEquals(target, attackTarget)) attackLabel += " · 중심 대상";
                string armorLabel = delivery.Touch ? "접촉 AC" : "일반 AC";
                string stat = (!touch ? replacementStat : null) ??
                    (equippedProjectile != null && rollWeapon.IsRanged ? "Dexterity" : delivery.DefaultAttribute);
                metadata["attackAbilityStat"] = stat;
                var targetNotes = new List<string>();
                var estimate = reflected ? null : ObservedAttack(ability, caster, attackTarget, delivery, !touch ? rollWeapon : null, !touch ? equippedProjectile : null);
                int ab = estimate?.AB ?? 0;
                int? ac = estimate?.AC;
                if (equippedProjectile != null && !touch)
                {
                    if (estimate == null)
                    {
                        try
                        {
                            var weaponAttack = BetaReader.ReadWeaponAttack(caster, attackTarget, equippedProjectile, false, delivery, forcedAttribute);
                            ab = checked(weaponAttack.Bab + weaponAttack.Modifiers.Ability + weaponAttack.Extra);
                            ac = weaponAttack.Armor;
                            targetNotes.AddRange(weaponAttack.Modifiers.Notes);
                        }
                        catch (NotSupportedException e) { EffectAudit.Skip(null, equippedProjectile, "projectile-attack", e.Message, "readFailed"); }
                    }
                }
                else
                {
                    var favored = FavoredEnemyReader.Read(caster, attackTarget);
                    favored.Report(targetNotes, damage: false);
                    int adjustment = TargetCombatReader.Attack(caster, attackTarget, null, ranged, targetNotes, projectileWeapon != null) + favored.Attack;
                    if (projectileWeapon != null && !touch || ranged && category == "Ray")
                        adjustment += AttackEffectReader.Active(caster, attackTarget, category, ranged, false, targetNotes, estimate != null);
                    if (estimate == null)
                        ab = checked(Cached(caster.Stats.BaseAttackBonus) + BetaReader.AbilityModifier(caster, stat)
                            + Cached(caster.Stats.AdditionalAttackBonus) + adjustment);
                    if (!ac.HasValue)
                        try { ac = TargetCombatReader.Armor(caster, attackTarget, ranged, delivery.Touch, targetNotes); }
                        catch (NotSupportedException e) { EffectAudit.Skip(null, projectile, "projectile-attack", e.Message, "readFailed"); }
                }
                metadata["targetAttackModifiers"] = targetNotes.ToArray();
                bool observed = estimate != null;
                metadata["attackBasis"] = observed ? "observed-game-estimate/AC-only"
                    : equippedProjectile != null && !touch ? "cached-stats/equipped-projectile-weapon"
                    : delivery.Touch ? "cached-stats/basic-touch" : "cached-stats/basic-projectile";
                if (!observed && !delivery.Touch && equippedProjectile == null)
                    EffectAudit.Skip(null, projectile, "projectile-attack", "ProjectileWeaponRulesPartiallyModeled", "partial");
                if (estimate?.AutoHit == true)
                {
                    var automatic = Check("attack", attackKind, "Estimated", "ObservedGameAutomaticHit", 1);
                    automatic.AutomaticHit = true;
                    automatic.Source = "observed-game-estimate";
                    checks.Add(automatic);
                    rows.Add("게임 관측 · 자동 명중");
                }
                else if (ac.HasValue) {
                    var initialRollModel = ActiveD20Reader.Read(caster, attackTarget, "attack", ability: ability);
                    var rollModel = castD20?.Apply(initialRollModel) ?? initialRollModel;
                    double? miss = AttackConcealment.MissChance(caster, attackTarget);
                    var check = delivery.Estimate(rollModel, ab, ac.Value, GameRules.AlwaysChance(caster), miss,
                        (string)metadata["attackBasis"], out var attackOutcomes);
                    double? hit = check.AcOnlyProbability;
                    bool trackedSingle = SpellAttackDelivery.RetainSingleProjectileHit(check, rollModel,
                        canReadProjectile && !touch && !Kingmaker.Armies.TacticalCombat.TacticalCombatHelper.IsActive && singleDelivery,
                        separateRollOwners: directAttackResistanceDelivery);
                    if ((directAttackResistanceDelivery || orderedDamageDelivery && separateRollOwners)
                        && hit.HasValue && miss.HasValue)
                        sharedAttackFact = rollModel.SharedProjectileAttackResistanceFact();
                    bool trackIndependentFacts = deliveryPlan.Count is > 0 and <= 32
                        && (directAttackResistanceDelivery || orderedDamageDelivery)
                        && rollModel.CanResolveIndependentAttackFacts(separateRollOwners,
                            allowSharedResistance: directAttackResistanceDelivery);
                    if (trackIndependentFacts && directAttackResistanceDelivery
                        && rollModel.Modifiers.Any(modifier => D20RollLifecycle.Consumes(modifier)
                            && D20RollModel.SharesProjectileResistance(modifier)))
                        sharedAttackSlots = D20RollLifecycle.ReadSlots(new[] { rollModel });
                    bool castSeedEligible = castD20?.MixedDelivery == true && directAttackResistanceDelivery
                        && deliveryPlan.Count is > 0 and <= 32 && initialRollModel.Complete
                        && (!initialRollModel.ConsumesEffect || initialRollModel.CanResolveIndependentAttackFacts(separateRollOwners,
                            allowSharedResistance: true, allowSingleFact: true));
                    bool legacyTrack = sharedAttackFact != null || trackIndependentFacts
                        || orderedDamageDelivery && rollModel.CanResolveProjectileConsumption(separateRollOwners);
                    bool trackSequence = miss.HasValue && (legacyTrack || castSeedEligible);
                    if (trackSequence) check.MirrorImages = AttackConcealment.MirrorImages(caster, attackTarget);
                    if (hit.HasValue && canReadProjectile && !touch)
                        projectileCritical = SpellCriticalReader.Read(caster, attackTarget, estimate?.Edge ?? 0, estimate?.Multiplier ?? 0,
                            rollModel, ab, (int)ac, hit.Value, rollWeapon, equippedProjectile, trackSingleConsumption: trackedSingle,
                            orderedVisibility: trackSequence ? 1 - miss : null, attackOutcomes: attackOutcomes,
                            trackIndependentFacts: trackIndependentFacts, castD20: castSeedEligible ? castD20 : null,
                            initialRolls: initialRollModel, trackLegacySequence: legacyTrack);
                    bool castSeeded = projectileCritical?.Rerolls?.InitialRemoved != null;
                    if (castSeeded)
                    {
                        var sequence = projectileCritical.Rerolls;
                        sharedAttackFact = null;
                        sharedAttackSlots = sequence.FactSlots;
                        hit = check.AcOnlyProbability = DamageMath.NormalizeProbability(sequence.InitialRemoved.Sum(
                            entry => entry.Value * sequence.ArmorHitByRemoved[entry.Key]));
                    }
                    rows.Add(attackLabel + " 명중 " + SpellLethalPreview.Percent(hit) + " (" + (observed ? "게임 관측 AB " : "기본 AB ") + ab + " / " + armorLabel + " " + ac + ")");
                    if (castSeeded || rollModel.ConsumesEffect && projectile != null && !trackedSingle)
                    {
                        check.Probability = null; check.Status = "Unavailable"; check.Reason = "ConsumableRerollAcrossDeliverySequence";
                        if (!trackSequence) EffectAudit.Skip(ability, projectile, "projectile-attack", check.Reason, "partial");
                        var source = castSeeded ? null : rollModel.ReadSingleConsumableAttackFact();
                        if (source != null)
                        {
                            var attack = new AttackRollProjection(ab, (int)ac, GameRules.AlwaysChance(caster));
                            var outcomes = attack.Outcomes(rollModel, trackLifecycle: true);
                            var depleted = attack.OutcomesWithoutConsumption(rollModel.AttackModifiersAfterConsumption(source.FactKey));
                            check.RerollSpentPerAttack = DamageMath.NormalizeProbability(outcomes.Where(o => o.ConsumedMask != 0).Sum(o => o.P));
                            check.HitWithoutReroll = DamageMath.NormalizeProbability(attack.Evaluate(depleted, 21).Hit);
                        }
                    }
                    checks.Add(check);
                }
                else
                {
                    rows.Add(attackLabel + " 명중 — " + armorLabel + " 미확인");
                    checks.Add(Check("attack", attackKind, "Unavailable", "TargetArmorUnavailable"));
                }
            }
            if (!checks.Any(c => c.Kind == "attack"))
            {
                bool directNoAttack = !touch && !projectileRoll
                    && components.OfType<AbilityEffectRunAction>().Any()
                    && !components.Any(component => component != null && component.GetType().Name.StartsWith("AbilityDeliver", StringComparison.Ordinal)
                        && !(component is AbilityDeliverProjectile) && !(component is AbilityDeliverDelay));
                metadata["directDamageNoAttackRoll"] = directNoAttack;
                rows.Add(directNoAttack ? "피해 전달 · 명중 굴림 없음 (내성은 각 효과별 판정)"
                    : "명중 굴림 — 직접 공격 판정 미발견 · 내성/SR 판정과 별개");
                checks.Add(Check("attack", directNoAttack ? "NoAttackRoll" : "Unidentified",
                    "NotIdentified", directNoAttack ? "NoAttackRollRequiredByDirectDelivery" : "NoDirectAttackComponent"));
            }
            bool singleDirectResistance = castD20?.MixedDelivery == true && projectile == null
                && deliveryPlan.Count == 1 && !ability.Blueprint.CanTargetPoint
                && !Kingmaker.Armies.TacticalCombat.TacticalCombatHelper.IsActive
                && ReferenceEquals(components, ability.Blueprint.ComponentsArray)
                && components.OfType<Kingmaker.UnitLogic.Abilities.Components.Base.AbilityApplyEffect>().Count() == 1
                && !components.Any(component => component is Kingmaker.UnitLogic.Abilities.Components.Base.AbilityDeliverEffect
                    || component is Kingmaker.UnitLogic.Abilities.Components.Base.AbilitySelectTarget)
                && SpellBranchPreview.OnlyTargetRolls(components.OfType<AbilityEffectRunAction>().FirstOrDefault());
            var attackCheck = checks.FirstOrDefault(check => check.Kind == "attack" && check.AcOnlyProbability.HasValue);
            if (attackCheck != null)
            {
                int images = attackCheck.MirrorImages ?? AttackConcealment.MirrorImages(caster, attackTarget);
                attackCheck.MirrorImages = images;
                attackCheck.HitBeforeImages = attackCheck.Probability;
                if (images > 0 && attackCheck.Bonus.HasValue && attackCheck.Threshold.HasValue)
                {
                    attackCheck.Probability *= AttackOutcome.BodyShare(images);
                    attackCheck.MirrorNearMiss = attackCheck.NearMissBeforeImages;
                }
                rows.Add("AC 기준 " + attackCheck.AcOnlyProbability.Value.ToString("P0")
                    + " · 빗나감 " + SpellLethalPreview.Percent(attackCheck.VisibilityMiss)
                    + (images > 0 ? " · 거울상 " + images + "개 · 첫 타격" : "")
                    + " · 적용 명중률 " + SpellLethalPreview.Percent(attackCheck.Probability));
            }
            bool readMultiProjectileResistance = directAttackResistanceDelivery && !singleDelivery
                && (sharedAttackFact != null || sharedAttackSlots != null)
                && projectileCritical?.Rerolls != null
                && ProjectileRerollSequence.CanResolveSimultaneousLaunches(deliveryPlan.Count.GetValueOrDefault());
            bool launchBeforeResistance = readMultiProjectileResistance && projectile.DelayBetweenProjectiles == 0;
            bool impactTimingIndependent = false;
            bool allyExcluded = resistanceAbility.IgnoreSpellResistanceForAlly && !caster.Group.IsEnemy(target.Group);
            string bypass = ReferenceEquals(caster, target) ? "SelfApplication"
                : caster.State.Features.PrimalMagicEssence ? "PrimalMagicEssence"
                : metadata.TryGetValue("rodIgnoreSpellResistance", out var ignoreByRod) && Equals(ignoreByRod, true) ? "ActiveMetamagicRod"
                : null;
            bool ownerMainTarget = sticky == null && ability.TargetAnchor == Kingmaker.UnitLogic.Abilities.Blueprints.AbilityTargetAnchor.Owner;
            bool? spellImmune = bypass != null ? false : SpellResistanceReader.Immune(resistanceAbility, ability.SpellDescriptor, caster, target, allyExcluded || ownerMainTarget);
            bool? activeBypass = bypass == null && (spellImmune != false || resistanceAbility.SpellResistance && !allyExcluded)
                ? SpellPenetrationPreview.Bypasses(caster, resistanceAbility) : false;
            if (activeBypass == true) bypass = "ActiveAbilityResistanceBypass";
            var srGate = SpellPreviewMath.ResistanceGate(bypass != null ? true : activeBypass, spellImmune, resistanceAbility.SpellResistance, allyExcluded);
            metadata["registeredSpellImmunity"] = impactEligibility == false || srGate == SpellResistanceGate.Bypassed
                ? false : activeBypass.HasValue ? spellImmune : null;
            if (impactEligibility == false || srGate == SpellResistanceGate.Immune)
            {
                bool excluded = impactEligibility == false;
                checks.Add(excluded
                    ? Check("sr", "SpellResistance", "TargetExcluded", "ImpactAreaTargetExcluded", 0)
                    : Check("sr", "SpellResistance", "Immune", "RegisteredSpellImmunity", 0));
            }
            else if (srGate == SpellResistanceGate.BypassUnknown)
            {
                checks.Add(Check("sr", "SpellResistance", "Unavailable", "UnresolvedAbilityResistanceBypass"));
                rows.Add("주문 저항 무시 조건 미확인");
            }
            else if (srGate == SpellResistanceGate.ImmunityUnknown)
            {
                EffectAudit.Skip(null, null, "spell-immunity", "UnresolvedSpellImmunity", "readFailed");
                checks.Add(Check("sr", "SpellResistance", "Unavailable", "UnresolvedSpellImmunity"));
                rows.Add("주문 면역 여부 미확인");
            }
            else if (srGate == SpellResistanceGate.Bypassed)
            {
                rows.Add(bypass == "SelfApplication" ? "자신에게 적용 · 주문 저항 생략" : "주문 저항 무시 · 활성 효과");
                checks.Add(Check("sr", "SpellResistance", bypass == "SelfApplication" ? "NotRequired" : "Bypassed", bypass, 1));
            }
            else if (srGate == SpellResistanceGate.AllyExcluded)
            {
                rows.Add("비적대 대상 예외 · 주문 저항 생략");
                checks.Add(Check("sr", "SpellResistance", "Bypassed", "DeliveryAbilityIgnoresAllyResistance", 1));
            }
            else if (srGate == SpellResistanceGate.NotRequired)
            {
                rows.Add("주문 저항을 판정하지 않는 주문");
                checks.Add(Check("sr", "SpellResistance", "NotRequired", "AbilityDoesNotCheckSR", 1));
            }
            else
            {
                int? threshold = SpellResistanceReader.Threshold(ability, caster, target,
                    previewMeta.HasValue && (previewMeta.Value & Metamagic.Piercing) != 0, metadata);
                if (!threshold.HasValue)
                    checks.Add(Check("sr", "SpellResistance", "Unavailable", "ConditionalSRUnknown"));
                else if (threshold.Value == 0)
                    checks.Add(Check("sr", "SpellResistance", "NoRegisteredSR", "NoPositiveResistance", 1));
                else if (!current)
                    checks.Add(Check("sr", "SpellResistance", "Unavailable", "CasterLevelNotObserved", threshold: threshold));
                else
                {
                    var srCheck = SpellResistanceReader.Roll(ability, caster, target, p.Level, threshold.Value, metadata,
                        trackRepeated: orderedDamageDelivery, sharedAttackFact: sharedAttackFact,
                        allowSharedAttackLifecycle: directAttackResistanceDelivery && (singleDelivery || readMultiProjectileResistance),
                        sharedSlots: sharedAttackSlots, attackSequence: projectileCritical?.Rerolls, castD20: castD20,
                        allowSingleRollCastAverage: singleDirectResistance);
                    if (srCheck.RepeatedResistance?.DependsOnAttack == true)
                    {
                        var attackSequence = projectileCritical?.Rerolls;
                        impactTimingIndependent = readMultiProjectileResistance && !launchBeforeResistance
                            && attackSequence.CanIgnoreLaunchImpactInterleaving(srCheck.RepeatedResistance);
                        if (attackSequence == null || !singleDelivery && !launchBeforeResistance && !impactTimingIndependent)
                        {
                            srCheck.RepeatedResistance = null;
                            srCheck.Probability = null;
                            srCheck.Status = "Unavailable";
                            srCheck.Reason = attackSequence == null ? "SharedProjectileAttackLifecycleUnavailable"
                                : "SharedProjectileImpactOrderUnresolved";
                            srCheck.UnresolvedSharedAttackResistance = true;
                            EffectAudit.Skip(ability, projectile, "sequence", srCheck.Reason, "partial");
                        }
                    }
                    checks.Add(srCheck);
                    rows.Add("SR " + threshold.Value + (srCheck.Source == "ReadOnlySkillResistance" ? " · 기술 판정 " + srCheck.Type : "")
                        + (srCheck.RepeatedResistance?.DependsOnAttack == true ? " · 공격 전 관통 "
                            : srCheck.RepeatedResistance != null ? " · 첫 관통 " : " · 관통 ")
                        + SpellLethalPreview.Percent(srCheck.Probability));
                }
            }

            var resistance = checks.FirstOrDefault(check => check.Kind == "sr");
            bool unresolvedCastDelivery = castD20?.MixedDelivery == true && !metadata.ContainsKey("preDeliveryD20Averaged")
                && !(singleDirectResistance && resistance?.Probability == 1 &&
                    (resistance.Status == "NoRegisteredSR" || resistance.Status == "NotRequired" || resistance.Status == "Bypassed"));
            bool seededProjectiles = projectileCritical?.Rerolls?.InitialRemoved != null;
            if (unresolvedCastDelivery && !seededProjectiles) FlagUnresolvedCastDelivery(metadata);
            void FlagUnresolvedCastDelivery(Dictionary<string, object> resultMetadata)
            {
                const string reason = "PreDeliveryD20StatesDiverge";
                resultMetadata["unresolvedPreDeliveryD20"] = reason;
                if (resistance?.Status == "Estimated")
                {
                    resistance.Status = "Partial";
                    resistance.Reason = reason;
                }
                EffectAudit.Skip(ability, null, "sequence", reason, "partial");
            }
            if (resistance?.UnresolvedSharedAttackResistance == true && attackCheck != null)
            {
                metadata["unresolvedSharedProjectileResistance"] = resistance.Reason;
                metadata["projectileLaunchIntervalSeconds"] = projectile?.DelayBetweenProjectiles;
                attackCheck.RerollSpentPerAttack = null;
                attackCheck.HitWithoutReroll = null;
                rows.Add("공격·관통 공유 효과 · 판정 순서 일부 미확인");
            }
            var spellBlock = SpellEffectBlocks.FromCheck(resistance);
            double? weaponHit = weaponDamageOnTarget != null && singleDelivery
                ? checks.FirstOrDefault(check => check.Kind == "attack" && check.Status != "NotIdentified")?.Probability
                : null;
            if (spellBlock != SpellEffectBlock.None)
            {
                string blocked = SpellEffectBlocks.Label(spellBlock);
                metadata["spellEffectBlock"] = spellBlock.ToString();
                rows.Add(blocked + " · 주문 효과 0%");
                if (weaponDamageOnTarget != null)
                {
                    long? hp = BetaReader.ReadHealth(target, out long currentHp, out _, out int temporaryHp) ? currentHp : (long?)null;
                    var weaponDamage = ProjectileWeaponDamageReader.Read(caster, target, weaponDamageOnTarget);
                    weaponDamage.AppendBlockedSpell(metadata, blocked, weaponHit, hp, temporaryHp, singleDelivery);
                }
                if (!reflected) metadata["inputStamp"] = InputStamp(ability, caster, target);
                return rows;
            }

            var scan = ScanEffects(components);
            var stages = scan.Stages;
            var saves = stages.Direct;
            var linked = scan.Linked; var linkedUnsafe = scan.LinkedUnsafe;
            int budget = stages.Budget, missing = scan.Missing;
            bool entryTypeRepeats = stages.IsEntry(stages.EntryType) && stages.HasRepeat(stages.EntryType);
            if (entryTypeRepeats) metadata["hasEntryAndSameTypeFollowUp"] = true;
            metadata["effectScanTruncated"] = budget <= 0;
            metadata["linkedScanTruncated"] = scan.LinkedBudget <= 0;
            metadata["linkedSaveTypes"] = linked.Distinct().Select(t => t.ToString()).ToArray();
            metadata["unloadedEffectReferences"] = missing;
            if (current && (saves.Count > 0 || linked.Count > 0)) SpellSaveDcReader.ExcludeNonSource(caster, target);
            foreach (var type in linked.Distinct().Where(t => !saves.Contains(t))) {
                string label = type == SavingThrowType.Fortitude ? "인내" : type == SavingThrowType.Reflex ? "반사" : type == SavingThrowType.Will ? "의지" : type.ToString();
                if (!current || linkedUnsafe.Contains(type)) {
                    rows.Add(label + " 내성: 장판/버프의 후속 판정 · DC 또는 조건 미확인");
                    var check = Check("save", type.ToString(), "Unavailable", "LinkedEffectDCOrConditionUnverified");
                    check.SaveTypeMayRepeat = linked.Count(candidate => candidate == type) > 1 || scan.LinkedBudget <= 0;
                    checks.Add(check);
                } else {
                    ModifiableValue stat = type == SavingThrowType.Fortitude ? target.Stats.SaveFortitude : type == SavingThrowType.Reflex ? target.Stats.SaveReflex : target.Stats.SaveWill;
                    int bonus = Cached(stat);
                    int dc = SpellSaveDcReader.Effective(p.DC, SpellSaveDcReader.Modifier(caster, type));
                    var failure = ActiveD20Reader.SaveFailure(target, caster, ability, type, bonus, dc, (p.Metamagic & Metamagic.Persistent) != 0, out var rolls);
                    rows.Add(label + " 후속 내성 실패 " + SpellLethalPreview.Percent(failure) + " (장판/버프 분기 후보 · DC " + dc + ")");
                    var check = Check("save", type.ToString(), failure.HasValue ? "Estimated" : "Unavailable", "LinkedEffectBranchCandidateNotImmediateCast", failure, bonus, dc);
                    check.SaveBaseDc = p.DC;
                    check.SaveTypeMayRepeat = linked.Count(candidate => candidate == type) > 1 || scan.LinkedBudget <= 0;
                    check.D20Model = rolls.Data(); checks.Add(check);
                }
            }
            if (budget <= 0) rows.Add("내성 효과 탐색 한도 초과 · 일부 분기 미확인");
            if (saves.Count == 0 && linked.Count == 0) { rows.Add("내성 — 직접 내성 판정을 찾지 못함 (없음으로 확정하지 않음)"); checks.Add(Check("save", "Unidentified", "NotIdentified", "NoDirectSaveFound")); }
            foreach (var type in saves.Distinct())
            {
                ModifiableValue stat = type == SavingThrowType.Fortitude ? target.Stats.SaveFortitude : type == SavingThrowType.Reflex ? target.Stats.SaveReflex : type == SavingThrowType.Will ? target.Stats.SaveWill : null;
                string label = type == SavingThrowType.Fortitude ? "인내" : type == SavingThrowType.Reflex ? "반사" : type == SavingThrowType.Will ? "의지" : type.ToString();
                bool entry = stages.IsEntry(type);
                bool sameTypeUnresolved = stages.HasRepeat(type) || linked.Contains(type) || budget <= 0;
                SpellCheckRecord SaveCheck(string status, string reason, double? probability = null, int? bonus = null, int? threshold = null)
                {
                    var check = Check("save", type.ToString(), status, reason, probability, bonus, threshold);
                    check.IsEntrySave = entry;
                    check.SaveTypeMayRepeat = sameTypeUnresolved;
                    return check;
                }
                string stageLabel = label + (entry && sameTypeUnresolved ? " 첫 내성" : " 내성");
                if (!stages.CanUseAbilityDc(type))
                {
                    rows.Add(stageLabel + " 실패 — 별도/조건부 DC 미확인");
                    checks.Add(SaveCheck("Unavailable", "ConditionalOrCustomDC"));
                    continue;
                }
                if (!current || stat == null)
                {
                    rows.Add(stageLabel + " 실패 — 주문 DC의 최신 게임 계산 결과 대기");
                    checks.Add(SaveCheck("Unavailable", !current ? (string)metadata["parameterStatus"] : "SaveBonusUnknown"));
                    continue;
                }
                int bonus = Cached(stat);
                int dc = SpellSaveDcReader.Effective(p.DC, SpellSaveDcReader.Modifier(caster, type));
                var failure = ActiveD20Reader.SaveFailure(target, caster, ability, type, bonus, dc, (p.Metamagic & Metamagic.Persistent) != 0, out var rollModel);
                rows.Add(stageLabel + " 실패 " + SpellLethalPreview.Percent(failure) + " (DC " + dc + " / 내성 " + bonus.ToString("+0;-0;0") + ")");
                string saveReason = failure.HasValue ? !rollModel.Complete ? "SupportedD20EffectsOnly"
                    : rollModel.TracksSaveConsumption ? "TrackedSingleSaveConsumption" : "ActiveD20Model"
                    : !rollModel.Complete ? "UnsupportedActiveD20Effects" : "UnavailableSaveLifecycleOrBudget";
                var saveCheck = SaveCheck(failure.HasValue ? "Estimated" : "Unavailable", saveReason, failure, bonus, dc);
                saveCheck.SaveBaseDc = p.DC;
                saveCheck.D20Model = rollModel.Data();
                saveCheck.SaveRolls = rollModel;
                if (vulnerabilityRule?.Save == type && failure.HasValue && rollModel.TracksSaveConsumption)
                    saveCheck.RepeatedSave = D20SaveSequence.ReadRepeated(rollModel, bonus, dc,
                        (p.Metamagic & Metamagic.Persistent) != 0, separateRollOwners);
                checks.Add(saveCheck);
            }

            var nestedSaves = new List<Dictionary<string, object>>();
            foreach (var run in components.OfType<AbilityEffectRunAction>())
                nestedSaves.AddRange(DescribeNestedSaves(run.Actions, target, caster, components, current ? p : null,
                    current ? (Metamagic?)p.Metamagic : selectedMeta, run.SavingThrowType, false, rows, ability, deliveryContext,
                    stages, rankSnapshot?.Values));
            if (nestedSaves.Count > 0) metadata["nestedSaves"] = nestedSaves;

            if (Main.Settings.CompareBeta)
                metadata["hcoReference"] = OverlayReference.Spell(ability, caster, target, checks);
            var damageRows = new List<string>();
            var resolvedDamage = EarPiercingScreamDamage.Resolve(ability, caster, components, out bool enhancedDamage, out int dazeBaseRounds);
            if (resolvedDamage != null)
            {
                metadata["resolvedDamageBranch"] = enhancedDamage ? "caster-fact-present" : "standard";
                metadata["dazeBaseRounds"] = dazeBaseRounds;
                rows.Add(enhancedDamage ? "시전자 특성 피해식 적용" : "기본 피해식 적용");
            }
            else if (missing > 0) rows.Add("장판/버프 효과 일부 미로드 · 후속 내성 탐색 미완료");
            if ((missing == 0 || resolvedDamage != null) && saves.Distinct().Count() == 1 && linked.Count == 0 && budget > 0)
                SpellOutcome.ReadDirectSaveEffects(components, metadata);
            bool otherCheckConsumes = resistance?.UnresolvedSharedAttackResistance == true
                || checks.Any(check => (check.Kind == "sr" || check.Kind == "save")
                    && check.ConsumesRollEffect && check.RepeatedSave == null && check.RepeatedResistance == null);
            var orderedRerolls = otherCheckConsumes ? null : projectileCritical?.Rerolls;
            if (otherCheckConsumes && resistance?.RepeatedResistance != null)
                resistance.RepeatedResistance = null;
            bool stableAttack = orderedRerolls != null || attackCheck?.Probability.HasValue == true
                && (attackCheck.MirrorImages.GetValueOrDefault() == 0 ||
                    attackCheck.HitBeforeImages.HasValue && attackCheck.MirrorNearMiss.HasValue && attackCheck.VisibilityMiss.HasValue);
            var vulnerabilityTransition = vulnerabilityRule != null && !otherCheckConsumes && stableAttack
                && linked.Count == 0 && budget > 0 && scan.LinkedBudget > 0 && missing == 0
                ? ProjectileVulnerabilityTransition.Read(vulnerabilityRule, ability, caster, target, checks, metadata) : null;
            if (vulnerabilityRule != null && otherCheckConsumes)
                EffectAudit.Skip(ability, projectile, "sequence", "VulnerabilitySaveOrResistanceConsumesEffect", "partial");
            var damageSaves = vulnerabilityTransition == null ? saves : new List<SavingThrowType>();
            var conditions = SpellDamageConditions.Create(caster, target, checks, components,
                touch || projectileRoll, damageSaves,
                linked.Count > 0 || budget <= 0 || missing > 0 && resolvedDamage == null,
                out string expectedStatus, damageBeforeResistance: weaponDamageOnTarget != null);
            metadata["expectedDamageConditions"] = expectedStatus;
            metadata["damageRankSource"] = rankSnapshot?.Origin ?? "static-rank-definition";
            SpellDamagePreview.Append(components, casterLevel, previewMeta, damageRows, metadata, target, conditions, caster,
                damageRankBonus, rankSnapshot?.Values, resolvedDamage: resolvedDamage, sourceAbility: ability,
                rayAttack: category == "Ray", deliveryPlan: deliveryPlan);
            // Preserve the original unavailable attack record. Only the projection
            // uses the mean delivery chance for a tracked single-use reroll.
            if (projectileCritical != null && conditions == null && expectedStatus == "AttackRollUnavailable"
                && attackCheck?.VisibilityMiss.HasValue == true
                && (orderedRerolls != null || attackCheck.RerollSpentPerAttack.HasValue
                    && attackCheck.HitWithoutReroll.HasValue && attackCheck.MirrorImages.GetValueOrDefault() == 0))
            {
                int count = deliveryPlan.Count.GetValueOrDefault(1);
                int images = attackCheck.MirrorImages.GetValueOrDefault();
                double hit = orderedRerolls != null ? orderedRerolls.MeanHit(count, images) : SpellDisplayEstimate.Read(metadata, checks).Hit;
                var projected = checks.Where(c => c != attackCheck).ToList();
                projected.Add(new SpellCheckRecord { Kind = "attack", Probability = hit, MirrorImages = images,
                    HitBeforeImages = images > 0 ? orderedRerolls.MeanHit(count) : hit });
                conditions = SpellDamageConditions.Create(caster, target, projected, components,
                    true, damageSaves, false, out _);
                if (conditions != null)
                {
                    metadata[projectileCritical.IsRay ? "rayRerollApproximation" : "projectileRerollApproximation"] = true;
                    conditions.Rerolls = orderedRerolls;
                    conditions.LaunchBeforeResistance = (launchBeforeResistance || impactTimingIndependent)
                        && conditions.RepeatedResistance?.DependsOnAttack == true;
                }
            }
            WeaponActionPreview.Append(ability, components, caster, target, metadata, damageRows);
            var preSpellWeapon = components.OfType<AbilityEffectRunAction>().Any(SpellBranchPreview.HasBranchActions)
                ? null : weaponDamageOnTarget;
            bool deferSequenceToSaveBranches = conditions == null && saves.Count > 1 && vulnerabilityTransition == null;
            if (!deferSequenceToSaveBranches)
                SpellSequenceProjection.Append(metadata, caster, target, conditions, projectileCritical, damageRows, ability, preSpellWeapon,
                    vulnerabilityTransition: vulnerabilityTransition);
            if (seededProjectiles)
            {
                if (conditions?.Rerolls?.InitialRemoved != null && metadata.ContainsKey("projectileMeanHit"))
                    metadata["preDeliveryD20SeededProjectiles"] = true;
                else if (unresolvedCastDelivery) FlagUnresolvedCastDelivery(metadata);
            }
            if (orderedProjectile && resistance?.ConsumesRollEffect == true && !metadata.ContainsKey("projectileMeanPenetration"))
                EffectAudit.Skip(ability, projectile, "sequence", "ProjectileResistanceConsumptionUnmodeled", "partial");
            if (metadata.TryGetValue("projectileMeanPenetration", out var meanPenetration) && meanPenetration is double trackedPenetration
                && resistance != null)
            {
                resistance.Probability = trackedPenetration;
                resistance.Reason = impactTimingIndependent ? "TrackedProjectileImpactOrderIndependent"
                    : conditions?.LaunchBeforeResistance == true ? "TrackedProjectileLaunchesBeforeResistance"
                    : "TrackedProjectileResistanceSequence";
                if (impactTimingIndependent) metadata["projectileImpactTimingIndependent"] = true;
                else if (conditions?.LaunchBeforeResistance == true)
                    metadata["projectileLaunchesBeforeResistance"] = true;
            }
            else if ((launchBeforeResistance || impactTimingIndependent) && resistance?.RepeatedResistance?.DependsOnAttack == true)
            {
                resistance.Status = "Unavailable";
                resistance.Probability = null;
                resistance.Reason = impactTimingIndependent ? "ProjectileImpactDistributionUnavailable"
                    : "SimultaneousProjectileResistanceDistributionUnavailable";
                metadata["unresolvedSharedProjectileResistance"] = resistance.Reason;
                metadata["projectileLaunchIntervalSeconds"] = projectile.DelayBetweenProjectiles;
                // The known attack probabilities do not depend on the
                // unresolved resistance and damage distribution.
                metadata["projectileMeanHit"] = projectileCritical.Rerolls.MeanHit(deliveryPlan.Count.Value,
                    attackCheck?.MirrorImages ?? 0);
                EffectAudit.Skip(ability, projectile, "sequence", resistance.Reason, "partial");
            }
            if (metadata.TryGetValue("projectileMeanHit", out var meanHit) && meanHit is double trackedHit && attackCheck != null)
            {
                attackCheck.Probability = trackedHit;
                attackCheck.Status = "Estimated";
                attackCheck.Reason = conditions?.Rerolls != null ? "TrackedProjectileConsumptionSequence" : "ProjectileDeliveryAverage";
            }
            else if (attackCheck?.Reason == "ConsumableRerollAcrossDeliverySequence")
            {
                EffectAudit.Skip(ability, projectile, "projectile-attack", attackCheck.Reason, "partial");
                if (conditions != null) damageRows.Add("소모형 재굴림 · 소모 상태 일부 미반영");
            }
            SpellBranchPreview.Append(ability, caster, target, components, checks, metadata, stages,
                slot => SpellDamagePreview.InitialSharedValue(slot, components, casterLevel, previewMeta, caster, damageRankBonus, rankSnapshot?.Values),
                slot => SpellDamagePreview.InitialSharedDamage(slot, components, casterLevel, previewMeta, caster, damageRankBonus, rankSnapshot?.Values),
                value => SpellDamagePreview.Value(value, components, casterLevel, previewMeta, caster, damageRankBonus, rankSnapshot?.Values, target: target),
                projectileCritical, weaponDamageOnTarget, deliveryContext);
            if (weaponHit.HasValue &&
                BetaReader.ReadHealth(target, out long fallbackHp, out _, out int fallbackTemporaryHp))
                ProjectileWeaponDamageReader.AppendKnownFallback(metadata, caster, target, weaponDamageOnTarget,
                    singleDelivery, weaponHit, fallbackHp, fallbackTemporaryHp);
            if (deferSequenceToSaveBranches && !metadata.ContainsKey("branchPreview"))
                EffectAudit.Skip(ability, null, "sequence", expectedStatus, "partial");
            if (!reflected) metadata["inputStamp"] = InputStamp(ability, caster, target);
            PitSpellPreview.Append(ability, caster, target, components, current ? (int?)p.DC : null,
                casterLevel, previewMeta, current ? (int?)p.RankBonus : null, metadata);
            rows.InsertRange(0, damageRows);
            foreach (var check in checks.Where(check => check.Kind == "save"))
                check.PersistentSave = previewMeta.HasValue ? (bool?)((previewMeta.Value & Metamagic.Persistent) != 0) : null;
            return rows;
        }
        static List<Dictionary<string, object>> DescribeNestedSaves(Kingmaker.ElementsSystem.ActionList actions,
            UnitEntityData target, UnitEntityData caster, Kingmaker.Blueprints.BlueprintComponent[] components,
            Parameters parameters, Metamagic? metamagic, SavingThrowType rootType, bool composite, List<string> lines,
            AbilityData sourceAbility = null, SpellDeliveryContext delivery = default, SpellSaveStages stages = null, int[] observedRanks = null)
        {
            var result = new List<Dictionary<string, object>>();
            int remaining = 512;
            int? baseDc = parameters?.DC;
            int? rootDc = baseDc.HasValue && rootType != SavingThrowType.Unknown
                ? SpellSaveDcReader.Effective(baseDc, SpellSaveDcReader.Modifier(caster, rootType)) : null;
            Scan(actions, 0, rootType, rootDc, true);
            return result;

            int? ResolveDcValue(object value, bool sameTarget)
                => SpellDamagePreview.SaveDcValue(value as Kingmaker.UnitLogic.Mechanics.ContextValue, components,
                    parameters?.Level, metamagic, caster, parameters?.RankBonus, sameTarget ? observedRanks : null,
                    sameTarget ? target : null, sameTarget, stages);

            void Scan(Kingmaker.ElementsSystem.ActionList list, int depth, SavingThrowType parentType, int? parentDc, bool sameTarget)
            {
                if (list?.Actions == null || depth > 12 || remaining <= 0) return;
                foreach (var action in list.Actions)
                {
                    if (--remaining <= 0) return;
                    if (action == null) continue;
                    bool hasParentSave = parentType != SavingThrowType.Unknown;
                    var nestedType = parentType;
                    int? nestedDc = parentDc;
                    if (action is ContextActionSavingThrow save)
                    {
                        bool shared = composite && hasParentSave && !save.MakeSaveAlsoForMagicHack;
                        var increases = CombatFields.Read(save, "m_ConditionalDCIncrease") as Array;
                        bool hasConditions = increases != null && increases.Length > 0;
                        var dc = shared ? parentDc
                            : save.UseDCFromContextSavingThrow && hasParentSave ? parentDc
                            : save.HasCustomDC ? ResolveDcValue(save.CustomDC, sameTarget) : baseDc;
                        int? lower = dc, upper = dc;
                        var conditionResults = new List<Dictionary<string, object>>();
                        if (!shared && !(save.UseDCFromContextSavingThrow && hasParentSave) && hasConditions)
                        {
                            foreach (var increase in increases)
                            {
                                bool? active = ReadSaveCondition(CombatFields.Read(increase, "Condition")
                                    as Kingmaker.ElementsSystem.ConditionsChecker, sameTarget ? target : null, caster,
                                    delivery: sameTarget ? delivery : default);
                                int? definedAdjustment = ResolveDcValue(CombatFields.Read(increase, "Value"), sameTarget);
                                int? adjustment = active == false ? 0 : definedAdjustment;
                                conditionResults.Add(new Dictionary<string, object> { { "active", active }, { "adjustment", adjustment }, { "definedAdjustment", definedAdjustment } });
                                if (!adjustment.HasValue) { lower = upper = null; continue; }
                                lower = AddDc(lower, active == true ? adjustment.Value : Math.Min(0, adjustment.Value));
                                upper = AddDc(upper, active == true ? adjustment.Value : Math.Max(0, adjustment.Value));
                            }
                        }

                        var type = shared ? parentType : save.Type;
                        bool exactBaseDc = lower.HasValue && lower == upper;
                        int modifier = !shared && lower.HasValue ? SpellSaveDcReader.Modifier(caster, type) : 0;
                        int? effectiveLower = SpellSaveDcReader.Effective(lower, modifier);
                        int? effectiveUpper = SpellSaveDcReader.Effective(upper, modifier);
                        {
                            var entry = new Dictionary<string, object> {
                                { "actionId", BetaIdentity.Id(save) },
                                { "type", type.ToString() }, { "source", shared ? "existing-shared-save" : "nested-save" },
                                { "customDc", save.HasCustomDC }, { "usesExistingSaveDc", save.UseDCFromContextSavingThrow },
                                { "customDcSharedSlot", save.HasCustomDC && save.CustomDC?.ValueType == Kingmaker.UnitLogic.Mechanics.ContextValueType.Shared
                                    ? save.CustomDC.ValueShared.ToString() : null },
                                { "baseDcMinimum", lower }, { "baseDcMaximum", upper },
                                { "eventDcModifier", modifier }, { "dcMinimum", effectiveLower }, { "dcMaximum", effectiveUpper },
                                { "unadjustedDc", dc },
                                { "conditionalDc", hasConditions }, { "conditionResults", conditionResults },
                                { "sameTargetKnown", sameTarget }, { "branchCandidate", true } };
                            result.Add(entry);
                            if (!shared)
                            {
                                string label = "내부 내성 후보 · " + type;
                                if (conditionResults.Any(condition => condition["active"] is bool)) label += " · 현재 상태 기준";
                                if (effectiveLower.HasValue && effectiveUpper.HasValue)
                                    label += exactBaseDc ? " · DC " + effectiveLower.Value : " · 조건별 DC " + effectiveLower.Value + "–" + effectiveUpper.Value;
                                else label += " · 동적 DC";
                                var stat = type == SavingThrowType.Fortitude ? target.Stats.SaveFortitude
                                    : type == SavingThrowType.Reflex ? target.Stats.SaveReflex
                                    : type == SavingThrowType.Will ? target.Stats.SaveWill : null;
                                if (sameTarget && stat != null && lower.HasValue && upper.HasValue && metamagic.HasValue)
                                {
                                    int bonus = Cached(stat);
                                    var actualAbility = sourceAbility ?? SelectedAbility;
                                    double? failure = ActiveD20Reader.SaveFailure(target, caster, actualAbility, type, bonus, effectiveLower.Value,
                                        (metamagic.Value & Metamagic.Persistent) != 0, out var rollModel);
                                    if (hasParentSave && rollModel.TracksSaveConsumption) failure = null;
                                    entry["d20Model"] = rollModel.Data();
                                    entry["bonus"] = bonus;
                                    if (exactBaseDc)
                                    {
                                        entry["failureChance"] = failure;
                                        label += " · 실패 " + SpellLethalPreview.Percent(failure);
                                    }
                                    else
                                    {
                                        double? upperFailure = failure.HasValue && rollModel.Complete ? rollModel.PredictedSaveFailure(bonus, effectiveUpper.Value,
                                            (metamagic.Value & Metamagic.Persistent) != 0) : null;
                                        entry["failureChanceMinimum"] = failure;
                                        entry["failureChanceMaximum"] = upperFailure;
                                        label += " · 실패 " + SpellLethalPreview.Percent(failure) + "–" + SpellLethalPreview.Percent(upperFailure);
                                    }
                                }
                                lines.Add(label);
                            }
                        }
                        nestedType = type;
                        nestedDc = exactBaseDc ? effectiveLower : null;
                    }
                    foreach (var field in action.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
                        if (field.FieldType == typeof(Kingmaker.ElementsSystem.ActionList))
                            Scan(field.GetValue(action) as Kingmaker.ElementsSystem.ActionList, depth + 1, nestedType, nestedDc,
                                sameTarget && SpellDamagePreview.PreservesTarget(action));
                }
            }
        }

        internal static bool? ReadSaveCondition(Kingmaker.ElementsSystem.ConditionsChecker checker, UnitEntityData target, UnitEntityData caster = null,
            ProjectedEffectState projectedTarget = null, ProjectedEffectState projectedCaster = null,
            SpellDeliveryContext delivery = default, Func<AbilitySharedValue, int?> sharedValue = null)
        {
            if (checker == null) return null;
            var conditions = checker.Conditions;
            if (conditions == null || conditions.Length == 0) return true;
            if (conditions.Length > 32) return null;
            int operation = (int)checker.Operation;
            if (operation != 0 && operation != 1) return null;
            bool hasUnknown = false;
            foreach (var condition in conditions)
            {
                if (condition == null) continue;
                bool? value = delivery.Read(condition);
                if (condition.GetType() == typeof(Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionIsAlly))
                    value = caster != null && target != null && caster.IsAlly(target);
                if (caster != null && condition.GetType() == typeof(Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionCasterHasFact))
                    value = projectedCaster != null ? projectedCaster.HasFact(caster, CombatFields.Read(condition, "m_Fact"))
                        : CombatFields.HasFact(caster, CombatFields.Read(condition, "m_Fact"));
                if (condition is Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionAlignment alignment)
                {
                    var unit = alignment.CheckCaster ? caster : target;
                    if (unit != null) value = Kingmaker.Enums.AlignmentExtension.HasComponent(unit.Alignment.ValueRaw, alignment.Alignment);
                }
                else if (condition is Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionCharacterClass characterClass)
                {
                    var unit = characterClass.CheckCaster ? caster : target;
                    if (unit != null) value = unit.Progression.Classes.Any(entry => entry.Level >= characterClass.MinLevel
                        && CombatFields.Reference(CombatFields.Read(characterClass, "m_Class"), entry.CharacterClass));
                }
                else if (target != null && condition is Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionHitDice hitDice)
                {
                    int? shared = hitDice.AddSharedValue ? sharedValue?.Invoke(hitDice.SharedValue) : 0;
                    int? limit = unchecked(hitDice.HitDice + shared);
                    value = SpellSharedValueState.MeetsHitDice(target.Progression.CharacterLevel, limit);
                }
                else if (target != null && condition is Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionSharedValueHitDice sharedHitDice)
                {
                    value = SpellSharedValueState.MeetsHitDice(target.Progression.CharacterLevel,
                        sharedValue?.Invoke(sharedHitDice.SharedValue), sharedHitDice.Inverted);
                }
                else if (target != null && condition.GetType() == typeof(Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionHasFact))
                {
                    var fact = CombatFields.Read(condition, "m_Fact");
                    if (fact != null) value = projectedTarget != null ? projectedTarget.HasFact(target, fact) : CombatFields.HasFact(target, fact);
                }
                else if (target != null && condition.GetType() == typeof(Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionHasBuff))
                {
                    var buff = CombatFields.Read(condition, "m_Buff");
                    if (buff != null) value = projectedTarget != null ? projectedTarget.HasFact(target, buff) : CombatFields.HasFact(target, buff);
                }

                if (!value.HasValue) { hasUnknown = true; continue; }
                bool passed = condition.Not ? !value.Value : value.Value;
                if (operation == 0 && !passed) return false;
                if (operation == 1 && passed) return true;
            }
            return hasUnknown ? (bool?)null : operation == 0;
        }

        static int? AddDc(int? dc, int adjustment)
        {
            if (!dc.HasValue) return null;
            long result = (long)dc.Value + adjustment;
            return result < int.MinValue || result > int.MaxValue ? (int?)null : (int)result;
        }

        sealed class EffectScan
        {
            internal SpellSaveStages Stages;
            internal readonly List<SavingThrowType> Linked = new List<SavingThrowType>();
            internal readonly HashSet<SavingThrowType> LinkedUnsafe = new HashSet<SavingThrowType>();
            internal int LinkedBudget = 512, Missing;
        }
        static object lastComponents;
        static float lastScanTime;
        static EffectScan lastScan;
        static EffectScan ScanEffects(Kingmaker.Blueprints.BlueprintComponent[] components)
        {
            float now = Time.unscaledTime;
            // Static definitions only; no target stats/DC are cached. Retry missing
            // loaded references after 100ms, share one scan across area targets.
            if (ReferenceEquals(lastComponents, components) && lastScan != null && now >= lastScanTime &&
                (lastScan.Missing == 0 && lastScan.LinkedBudget > 0 && lastScan.Stages.Budget > 0 || now - lastScanTime < .1f)) return lastScan;
            var result = new EffectScan { Stages = SpellSaveStages.Read(components) };
            var visited = new HashSet<(object Node, bool Linked)>();
            foreach (var component in components)
                FindLinkedSaves(component, result.Linked, result.LinkedUnsafe, visited, 0, ref result.LinkedBudget, ref result.Missing,
                    linked: component is not AbilityEffectRunAction);
            if (result.LinkedBudget <= 0) foreach (var type in result.Linked) result.LinkedUnsafe.Add(type);
            lastComponents = components; lastScanTime = now; lastScan = result;
            return result;
        }
        static void FindLinkedSaves(object node, List<SavingThrowType> saves, HashSet<SavingThrowType> unsafeSaves,
            HashSet<(object Node, bool Linked)> visited, int depth, ref int budget, ref int missing, bool linked)
        {
            if (node == null || !visited.Add((node, linked))) return;
            if (--budget <= 0 || depth > 10) { budget = 0; return; }
            var actionList = node as Kingmaker.ElementsSystem.ActionList;
            if (actionList != null) {
                foreach (var action in actionList.Actions ?? new Kingmaker.ElementsSystem.GameAction[0])
                    FindLinkedSaves(action, saves, unsafeSaves, visited, depth + 1, ref budget, ref missing, linked);
                return;
            }
            var save = node as ContextActionSavingThrow;
            if (save != null && linked) {
                var conditional = CombatFields.Read(save, "m_ConditionalDCIncrease") as Array;
                saves.Add(save.Type);
                if (save.HasCustomDC || save.FromBuff || save.UseDCFromContextSavingThrow || conditional?.Length > 0)
                    unsafeSaves.Add(save.Type);
            }
            string name = node.GetType().Name;
            string referenceField = name == "ContextActionApplyBuff" || name == "AbilityAreaEffectBuff" ? "m_Buff"
                : name == "ContextActionSpawnAreaEffect" || name == "AddAreaEffect" ? "m_AreaEffect" : null;
            if (referenceField != null) {
                var bp = LoadedBlueprintReader.Read(CombatFields.Read(node, referenceField)) as Kingmaker.Blueprints.BlueprintScriptableObject;
                if (bp == null) missing++;
                else foreach (var component in bp.ComponentsArray)
                    FindLinkedSaves(component, saves, unsafeSaves, visited, depth + 1, ref budget, ref missing, linked: true);
                if (name == "ContextActionApplyBuff" && (bool)(CombatFields.Read(node, "IgnoreParentContext") ?? false))
                    foreach (var type in saves) unsafeSaves.Add(type);
            }
            foreach (var field in node.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
                if (field.FieldType == typeof(Kingmaker.ElementsSystem.ActionList))
                    FindLinkedSaves(field.GetValue(node), saves, unsafeSaves, visited, depth + 1, ref budget, ref missing, linked);
        }
    }
}
