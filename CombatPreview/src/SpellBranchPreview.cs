using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints;
using Kingmaker.ElementsSystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Items;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Mechanics.Actions;
using Kingmaker.UnitLogic.Abilities.Components.Base;
using Kingmaker.Designers.EventConditionActionSystem.Actions;

namespace CombatPreview
{
    internal static class SpellBranchPreview
    {
        sealed class DamageEffect
        {
            internal ContextActionDealDamage Action;
            internal bool Saved, StateUnresolved, FormulaStale;
            internal int? ProjectedDice, ProjectedBonus, PreRolledBase;
            internal KeyValuePair<int, double>[] SharedDamage;
            internal ProjectedEffectState DefenseState;
            internal SavingThrowType Type;
        }
        sealed class Branch
        {
            internal double Probability;
            internal bool Saved, Killed, SecondaryEffectsUnresolved;
            internal SavingThrowType SaveType;
            internal int? SaveDc;
            internal D20SaveSequence.History SaveHistory;
            internal bool SaveHistoryUnknown, UnresolvedSharedRead;
            internal SpellSharedValueState Shared;
            internal string Path = "";
            internal readonly List<string> Effects = new List<string>();
            internal readonly List<DamageEffect> Damage = new List<DamageEffect>();
            internal readonly Dictionary<string, bool> Unknown = new Dictionary<string, bool>();
            internal ProjectedEffectState State = new ProjectedEffectState(), CasterState = new ProjectedEffectState();
            internal Branch Copy()
            { var copy = new Branch { Probability = Probability, Saved = Saved, Killed = Killed, SecondaryEffectsUnresolved = SecondaryEffectsUnresolved, SaveType = SaveType, SaveDc = SaveDc, Path = Path,
                    SaveHistory = SaveHistory, SaveHistoryUnknown = SaveHistoryUnknown,
                    UnresolvedSharedRead = UnresolvedSharedRead, Shared = Shared.Copy(),
                    State = State.Copy(), CasterState = CasterState.Copy() };
                if (ReferenceEquals(State, CasterState)) copy.CasterState = copy.State;
                copy.Effects.AddRange(Effects); copy.Damage.AddRange(Damage);
                foreach (var entry in Unknown) copy.Unknown[entry.Key] = entry.Value; return copy; }
        }
        internal static bool HasBranchActions(AbilityEffectRunAction run)
            => run?.Actions?.Actions?.Any(action => action is Conditional || action is ContextActionConditionalSaved
                || action is ContextActionSavingThrow || action is ContextActionChangeSharedValue) == true;

        internal static bool OnlyTargetRolls(AbilityEffectRunAction run)
        {
            if (run?.GetType() != typeof(AbilityEffectRunAction) || run.Actions?.Actions == null) return false;
            bool recognized = true;
            bool complete = ActionGraphScan.Visit(run.Actions.Actions, Children, _ => { }, out _,
                maximumDepth: 8, maximumNodes: 64);
            return complete && recognized;

            IEnumerable<GameAction> Children(GameAction action)
            {
                var type = action.GetType();
                if (type == typeof(ContextActionSavingThrow))
                    return ((ContextActionSavingThrow)action).Actions?.Actions ?? Array.Empty<GameAction>();
                if (type == typeof(ContextActionConditionalSaved))
                {
                    var saved = (ContextActionConditionalSaved)action;
                    return (saved.Succeed?.Actions ?? Array.Empty<GameAction>()).Concat(saved.Failed?.Actions ?? Array.Empty<GameAction>());
                }
                recognized &= type == typeof(ContextActionDealDamage) || type == typeof(ContextActionDisableBonusForDamage)
                    || type == typeof(ContextActionKill) || type == typeof(ContextActionSpawnFx);
                return Array.Empty<GameAction>();
            }
        }

        internal static void Append(AbilityData ability, UnitEntityData caster, UnitEntityData target,
            BlueprintComponent[] components, List<SpellCheckRecord> checks, Dictionary<string, object> metadata,
            SpellSaveStages saveStages, Func<AbilitySharedValue, int?> initialSharedValue,
            Func<AbilitySharedValue, KeyValuePair<int, double>[]> initialSharedDamage, Func<ContextValue, int?> actionValue,
            SpellCriticalReader projectileCritical = null, ItemEntityWeapon preSpellWeapon = null, SpellDeliveryContext delivery = default)
        {
            var runs = components.OfType<AbilityEffectRunAction>().Take(2).ToArray();
            if (runs.Length != 1 || !metadata.TryGetValue("spellDamage", out var raw)
                || !(raw is Dictionary<string, object> model)
                || !(model["terms"] is List<Dictionary<string, object>> terms)) return;
            // A plain single-save damage spell already has a shorter presentation.
            if (!HasBranchActions(runs[0])) return;
            var unsupportedNodes = new HashSet<string>();
            var secondaryNodes = new HashSet<string>();
            var analysis = new Dictionary<string, object> { { "status", "ReadingActionTree" }, { "unsupportedNodes", new string[0] } };
            metadata["branchAnalysis"] = analysis;
            if (!Equals(model["deliveryCount"], 1))
            {
                if (Equals(model["deliveryCount"], 0)) { analysis["status"] = "NoDelivery"; return; }
                if (metadata.ContainsKey("modeledBetweenDeliveryEffects"))
                { analysis["status"] = "ComputedDeliveryVulnerabilityTransition"; return; }
                string reason = model["deliveryCount"] is int ? "MultipleDeliveriesWithBranchActions"
                    : "BranchDeliveryCountUnavailable";
                analysis["status"] = reason;
                EffectAudit.Skip(ability, runs[0], "spell-branch", reason, "partial");
                if (preSpellWeapon != null)
                    EffectAudit.Skip(preSpellWeapon, preSpellWeapon, "projectile-weapon-damage", reason, "partial");
                return;
            }
            if (delivery.Layer.HasValue) analysis["deliveryLayer"] = delivery.Layer.Value;
            if (delivery.IsMainTarget.HasValue) analysis["mainTarget"] = delivery.IsMainTarget;
            if (delivery.HasImpactArea) analysis["impactAreaMainTarget"] = delivery.IsMainTarget;
            var sr = checks.FirstOrDefault(check => check.Kind == "sr");
            double? pass = sr?.Status == "NotRequired" || sr?.Status == "NoRegisteredSR" ? 1 : sr?.Probability;
            var attack = checks.Where(check => check.Kind == "attack" && check.Status != "NotIdentified").Take(2).ToArray();
            if (attack.Length > 1 || attack.Length == 1 && !attack[0].Probability.HasValue)
            {
                analysis["status"] = "DeliveryProbabilityUnavailable";
                if (preSpellWeapon != null)
                    EffectAudit.Skip(preSpellWeapon, preSpellWeapon, "projectile-weapon-damage", "DeliveryBranchProbabilityUnavailable", "partial");
                return;
            }
            double hit = attack.Length == 0 ? 1 : attack[0].Probability.Value;
            var weaponDamage = ProjectileWeaponDamageReader.Read(caster, target, preSpellWeapon);
            bool exactDamage = BetaReader.ReadHealth(target, out long hp, out _, out int temp);
            if (!pass.HasValue)
            {
                analysis["status"] = "SpellResistanceProbabilityUnavailable";
                if (weaponDamage.HasDamage)
                    EffectAudit.Skip(preSpellWeapon, preSpellWeapon, "projectile-weapon-damage", "SpellBranchResistanceUnavailable", "partial");
                return;
            }
            var (gate, resistedWithWeapon) = weaponDamage.Delivery(hit, pass.Value);
            bool mayExhaustProtection = weaponDamage.MayDepleteProtection;
            Metamagic? triggerMetamagic = metadata.TryGetValue("effectiveMetamagic", out var mask) && mask is int flags
                ? (Metamagic?)flags : null;
            bool bolstered = triggerMetamagic.HasValue && (triggerMetamagic.Value & Metamagic.Bolstered) != 0;
            bool singleTargetContext = !ability.Blueprint.CanTargetPoint && !delivery.HasImpactArea && !delivery.HasDependentDelivery
                && !components.Any(component => component is AbilitySelectTarget || component is AbilityDeliverEffect
                    && !(component is AbilityDeliverTouch || component is AbilityDeliverDelay
                        || component.GetType() == typeof(AbilityDeliverProjectile)
                            && ((AbilityDeliverProjectile)component).Type == AbilityProjectileType.Simple));
            Dictionary<AbilitySharedValue, int?> initialValues = null;
            Dictionary<AbilitySharedValue, KeyValuePair<int, double>[]> initialDamage = null;
            var initial = new Branch { Probability = gate, Shared = new SpellSharedValueState(ReadInitialShared) };
            if (delivery.HasImpactArea && delivery.IsMainTarget.HasValue)
                initial.Path = delivery.IsMainTarget.Value ? "직격 대상" : "중심 명중 후 주변 효과";
            if (ReferenceEquals(caster, target)) initial.CasterState = initial.State;
            var branches = new List<Branch> { initial };
            bool supported = true;
            int budget = 512, unknownStages = 0, saveWork = 0;
            bool? saveEventsTrackable = null;
            bool? mayHaveDamageRiders = null;
            bool? preRolledTargetBonusAbsent = null;
            var projectedStages = new List<Dictionary<string, object>>();
            metadata["projectedSaveStages"] = projectedStages;
            if (gate > 0 || !weaponDamage.HasDamage)
            {
                if (runs[0].SavingThrowType != SavingThrowType.Unknown)
                {
                    var root = checks.FirstOrDefault(check => check.IsEntrySave);
                    D20SaveSequence.Branches tracked = null;
                    bool needsHistory = root?.SaveRolls?.TracksSaveConsumption == true;
                    if (needsHistory && root.Bonus is int rootBonus && root.Threshold is int rootDc
                        && metadata["persistentSave"] is bool persistent)
                        tracked = TrackSave(initial, root.SaveRolls, rootBonus, rootDc, persistent);
                    if (needsHistory && tracked == null)
                        EffectAudit.Skip(ability, runs[0], "save-d20", "BranchSaveConsumptionStateUnavailable", "partial");
                    branches = Split(branches, tracked?.Failure ?? root?.Probability, runs[0].SavingThrowType,
                        tracked, needsHistory || root?.Probability == null);
                    foreach (var branch in branches) branch.SaveDc = root?.Threshold;
                }
                branches = Walk(runs[0].Actions, branches, 0);
            }
            else branches.Clear();
            if (!supported || branches.Count + (resistedWithWeapon > 0 ? 1 : 0) > 32)
            {
                analysis["status"] = "UnsupportedActionConditionOrBudget";
                analysis["unsupportedNodes"] = unsupportedNodes.ToArray();
                if (weaponDamage.HasDamage)
                    EffectAudit.Skip(preSpellWeapon, preSpellWeapon, "projectile-weapon-damage", "UnsupportedWeaponAndSpellBranch", "partial");
                return;
            }
            if (resistedWithWeapon > 0)
                branches.Add(new Branch { Probability = resistedWithWeapon,
                    Shared = new SpellSharedValueState(ReadInitialShared),
                    Path = sr?.Status == "TargetExcluded" ? "명중 · 폭발 적용 대상 제외" : "명중 · 주문 저항" });
            var summaries = new List<string>();
            if (gate > 0 && delivery.HasDependentDelivery)
            {
                analysis["dependentDeliveryUnmodeled"] = true;
                summaries.Add("첫 전달 기준 · 연쇄 전달 미반영");
                EffectAudit.Skip(ability, null, "spell-branch", "DependentDeliveryUnmodeled", "partial");
            }
            var temporaryContributions = new List<BranchContribution>();
            if (metadata.TryGetValue("directDamageNoAttackRoll", out var noAttackRoll) && Equals(noAttackRoll, true))
                summaries.Add("피해 전달 · 명중 굴림 없음");
            double noEffect = Math.Max(0, 1 - gate - resistedWithWeapon);
            if (noEffect > 0) summaries.Add((weaponDamage.HasDamage ? "빗나감 " : "명중·SR 미통과 ") + noEffect.ToString("P0") + " · 효과 없음");
            var outcomes = new List<Dictionary<string, object>>();
            var contributions = new List<BranchContribution>();
            var damageContributions = new List<BranchContribution>();
            bool weaponDamageIncomplete = false;
            int directMultiplier = SpellCriticalMultiplierReader.Read(caster, ability, projectileCritical);
            foreach (var branch in branches)
            {
                var parts = new List<SpellRollPart>();
                List<Dictionary<string, object>> projectedDefenses = null;
                Dictionary<SpellRollPart, ProjectedEffectState> packetDefenses = null;
                var formulas = new List<string>();
                bool branchSupported = branch.Damage.Count == 0 || Equals(metadata["damageMetamagicKnown"], true);
                bool criticalImmune = false;
                bool poolOnlyIncomplete = false;
                foreach (var effect in branch.Damage)
                {
                    var action = effect.Action;
                    if (effect.FormulaStale)
                    {
                        branchSupported = false;
                        formulas.Add("피해식 미확인 · 선행 상태 변경");
                        continue;
                    }
                    if (effect.StateUnresolved) branchSupported = false;
                    bool knownPreRolled = effect.PreRolledBase.HasValue
                        && (effect.SharedDamage == null || !branch.UnresolvedSharedRead);
                    if (action.AlreadyHalved && !knownPreRolled || action.UseMinHPAfterDamage) branchSupported = false;
                    var term = terms.FirstOrDefault(entry => Equals(entry["actionId"], BetaIdentity.Id(action)));
                    if (term == null || !Equals(term["hpDamage"], true) || !(term["sides"] is int sides)
                        || Equals(term["usesSharedDefinition"], true) && !knownPreRolled)
                    {
                        if (action.ReadPreRolledFromSharedValue && branch.Probability > 0)
                            EffectAudit.Skip(ability, action, "spellFormula", "PreRolledSharedBranchDamageUnavailable", "partial");
                        branchSupported = false;
                        continue;
                    }
                    int? dice = knownPreRolled ? 0 : effect.ProjectedDice ?? term["dice"] as int?;
                    int? bonus = knownPreRolled ? effect.PreRolledBase : effect.ProjectedBonus ?? term["bonus"] as int?;
                    if (!dice.HasValue || !bonus.HasValue || dice.Value > 0 && sides <= 0)
                    { branchSupported = false; continue; }
                    formulas.Add(knownPreRolled && effect.SharedDamage != null
                        ? action.PreRolledSharedValue + " 공유 굴림"
                        : knownPreRolled || effect.ProjectedDice.HasValue
                            ? SpellDamagePreview.DiceText(dice.Value, sides, bonus.Value) : (string)term["formula"]);
                    var kind = DefenseReader.Classify(action.DamageType);
                    var traits = DefenseReader.SpellTraits(action.DamageType);
                    var defense = AutomaticDefenseReader.ReadSpell(caster, target, traits, kind, out var defenseNotes,
                        singleApplication: branch.Damage.Count == 1 && !weaponDamage.HasDamage, projected: effect.DefenseState,
                        weaponContextUnknown: DefenseReader.SpellWeaponContextUnknown(metadata, projectileCritical != null));
                    double vulnerability = effect.DefenseState?.EnergyVulnerabilityChanged == true
                        ? SpellTargetScaling.Factor(term, SpellEnergyScalingReader.VulnerabilityAt(action.DamageType, target, effect.DefenseState))
                        : SpellTargetScaling.Factor(term);
                    if (double.IsNaN(vulnerability) && effect.DefenseState?.EnergyVulnerabilityChanged == true)
                    {
                        EffectAudit.Skip(ability, action, "spell-branch", "ProjectedEnergyScalingUnavailable", "partial");
                        branchSupported = false;
                    }
                    if (effect.DefenseState != null)
                    {
                        if (!defense.Complete) EffectAudit.Skip(null, action, "defense", "ProjectedEnergyDefenseIncomplete", "partial");
                        if (EffectAudit.TraceSources)
                            (projectedDefenses ??= new List<Dictionary<string, object>>()).Add(new Dictionary<string, object> {
                                { "actionId", BetaIdentity.Id(action) }, { "kind", kind.ToString() },
                                { "resistance", defense.Reduction.TryGetValue(kind, out int applied) ? applied : 0 },
                                { "immune", defense.Immunities.Contains(kind) },
                                { "damageScale", double.IsNaN(vulnerability) ? (double?)null : vulnerability }, { "details", defenseNotes }
                            });
                    }
                    if (defense.HardnessFor(kind) > 0 && branch.Damage.Count > 1)
                        EffectAudit.Skip(ability, action, "hardness", "SharedBranchPacketHardnessOrder", "partial");
                    if (!defense.Complete && !defense.PoolApproximationAllowed)
                    { branchSupported = false; continue; }
                    criticalImmune |= defense.CriticalImmune;
                    poolOnlyIncomplete |= !defense.Complete;
                    double factor = effect.Saved && action.HalfIfSaved ? caster.State.Features.AzataFavorableMagic ? .75 : .5 : 1;
                    if (action.HalfIfSaved)
                        foreach (var fact in target.Facts.List.Where(fact => fact.Active))
                            foreach (var runtime in fact.Components)
                            {
                                var component = CombatFields.Component(runtime);
                                string name = component?.GetType().Name;
                                if (name == "EvasionAgainstDescriptor" || name == "EvasionWithTowerShield") branchSupported = false;
                                if (!Equals(CombatFields.Read(component, "SavingThrow"), effect.Type)) continue;
                                if (effect.Saved && name == "Evasion") factor = 0;
                                if (!effect.Saved && name == "ImprovedEvasion") factor = caster.State.Features.AzataFavorableMagic ? .75 : .5;
                            }
                    var part = new SpellRollPart { Origin = BetaIdentity.Id(action), Kind = kind, Dice = dice.Value, Sides = Math.Max(1, sides), Bonus = bonus.Value,
                        Multiplier = Equals(term["canCritical"], true) ? directMultiplier : 1,
                        SharedRoll = (int)term["sharedRollGroup"], Half = Equals(term["effectiveHalf"], true),
                        Empower = Equals(term["empower"], true), Maximize = Equals(term["maximize"], true),
                        FailedFactor = factor, PassedFactor = factor,
                        Vulnerability = vulnerability,
                        BonusPercent = SpellTargetScaling.Percent(term) };
                    if (knownPreRolled)
                    {
                        SpellBranchMath.UsePreRolled(part, effect.PreRolledBase.Value);
                        if (effect.SharedDamage != null)
                        {
                            part.SharedDamage = effect.SharedDamage;
                            part.SharedRoll = -100 - (int)action.PreRolledSharedValue;
                        }
                    }
                    part.WithDefense(defense, DefenseReader.IsGhostDamage(action.DamageType),
                        DefenseReader.GhostPacket(action.DamageType, defense, kind, DefenseReader.SpellWeaponPresent(metadata, projectileCritical != null), action));
                    parts.Add(part);
                    if (effect.DefenseState != null)
                        (packetDefenses ??= new Dictionary<SpellRollPart, ProjectedEffectState>()).Add(part, effect.DefenseState);
                }
                int unreadRiders = 0;
                int extras = parts.Count == 0 ? 0 : OutgoingDamageReader.Append(parts, caster, target, formulas, ability, projectileCritical, triggerMetamagic,
                    out unreadRiders, defenseAtPacket: primary => packetDefenses != null
                        && packetDefenses.TryGetValue(primary, out var snapshot) ? snapshot : null);
                int weaponCount = weaponDamage.Prepend(parts, formulas, ref poolOnlyIncomplete);
                bool outgoingBonus = parts.Count > 0 && TargetCombatReader.AddOutgoingSpellDamage(caster, target, parts, formulas,
                    extras == 0 && unreadRiders == 0 && weaponCount == 0 && !poolOnlyIncomplete && packetDefenses == null);
                weaponDamageIncomplete |= branch.Probability > 0 && weaponDamage.CoverageIncomplete(weaponCount);
                double critical = criticalImmune && projectileCritical?.BypassesImmunity(target) != true ? 0 : projectileCritical?.Critical ?? 0;
                var (result, branchMean) = SpellBranchMath.Damage(parts.ToArray(), hp, temp, critical,
                    branchSupported, poolOnlyIncomplete, allowFixedApproximation: extras > 0 || projectileCritical != null || weaponCount > 0 || outgoingBonus);
                if (result == null && parts.Any(part => part.SharedDamage != null) && branch.Probability > 0)
                    EffectAudit.Skip(ability, null, "spellFormula", "SharedDamageHealthDistributionUnavailable", "partial");
                int omitted = result?.OmittedConditionalRiders ?? 0;
                if (omitted > 0)
                {
                    EffectAudit.Skip(null, null, "outgoingDamage", "ConditionalRiderOmittedFromMean", "partial");
                    formulas.Add("실제 피해량 조건이 있는 추가 피해 미반영");
                }
                double? loss = branch.Damage.Count == 0 && weaponCount == 0 ? 0 : branchSupported ? result?.HpLoss : null;
                if (branch.Killed) loss = target.IsPlayersEnemy ? hp : (double?)null;
                if (branch.Killed) branchMean = loss;
                if (branch.SecondaryEffectsUnresolved) { loss = null; branchMean = null; }
                double? temporaryLoss = branch.Damage.Count == 0 && weaponCount == 0 ? 0 : branchSupported ? result?.TemporaryHpLoss : null;
                if (branch.SecondaryEffectsUnresolved) temporaryLoss = null;
                if (branch.Probability == 0) { loss = 0; temporaryLoss = 0; }
                temporaryContributions.Add(new BranchContribution { Weight = branch.Probability, Value = temporaryLoss, UnknownChoices = branch.Unknown });
                contributions.Add(new BranchContribution { Weight = branch.Probability, Value = loss, UnknownChoices = branch.Unknown });
                damageContributions.Add(new BranchContribution { Weight = branch.Probability, Value = branchMean, UnknownChoices = branch.Unknown });
                string effects = string.Join(" · ", formulas.Concat(branch.Effects));
                if (effects.Length == 0) effects = "피해·상태 효과 없음";
                double? chancePerCast = branch.Unknown.Count == 0 ? (double?)branch.Probability : branch.Probability == 0 ? 0 : (double?)null;
                summaries.Add(branch.Path.Trim(' ', '→') + " " + SpellLethalPreview.Percent(chancePerCast) + " · " + effects);
                var outcome = new Dictionary<string, object> { { "path", branch.Path }, { "chancePerCast", chancePerCast },
                    { "damageFormula", formulas.ToArray() }, { "effectAttempts", branch.Effects.ToArray() }, { "hpLossIfReached", loss }, { "temporaryHpLossIfReached", temporaryLoss },
                    { "approximate", (result?.Approximate == true || extras > 0 || projectileCritical != null) && !branch.Killed },
                    { "criticalGivenHit", critical }, { "damageIfReached", branchMean },
                    { "preSpellWeaponPackets", weaponCount },
                    { "damageActionIds", branch.Damage.Select(effect => BetaIdentity.Id(effect.Action)).ToArray() }, { "killed", branch.Killed },
                    { "targetProjectionReasons", branch.State.Reasons.ToArray() }, { "casterProjectionReasons", branch.CasterState.Reasons.ToArray() } };
                if (projectedDefenses != null) outcome["projectedDefenseSources"] = projectedDefenses;
                if (EffectAudit.TraceSources && weaponCount > 0)
                    outcome["preSpellWeaponSources"] = parts.Take(weaponCount).Select(part => part.SourceEvidence).ToArray();
                if (EffectAudit.TraceSources && parts.Any(part => part.EnergyBypassSource != null))
                    outcome["energyBypassSources"] = parts.Where(part => part.EnergyBypassSource != null).Select(part => new Dictionary<string, object>
                        { { "origin", part.Origin }, { "kind", part.Kind.ToString() }, { "source", part.EnergyBypassSource } }).ToArray();
                SpellRiderCoverage.Write(outcome, parts, result, branchMean.HasValue && !branch.Killed,
                    EffectAudit.TraceSources, reachable: branch.Probability > 0, unread: unreadRiders);
                outcomes.Add(outcome);
            }
            double? expected = exactDamage ? SpellBranchMath.IndependentExpectation(contributions) : null;
            double? expectedDamage = SpellBranchMath.IndependentExpectation(damageContributions);
            analysis["status"] = secondaryNodes.Count > 0 ? "PartialSecondaryTargetEffects"
                : expected.HasValue ? "ComputedTrackedHpProjection" : "PartialDamageOrDefense";
            if (secondaryNodes.Count > 0) metadata["secondaryTargetEffects"] = new Dictionary<string, object> {
                { "status", "Unmodeled" }, { "nodes", secondaryNodes.ToArray() },
                { "scope", "Displayed odds describe the tracked direct-target branches before secondary random-target effects; additional effects and HP impact are unresolved." }
            };
            analysis["unknownSaveStages"] = unknownStages;
            if (expectedDamage.HasValue) summaries.Insert(0, "기대 피해 ~" + expectedDamage.Value.ToString("0.##"));
            var projection = SpellBranchMath.Projection(expected,
                exactDamage ? SpellBranchMath.IndependentExpectation(temporaryContributions) : null, expectedDamage);
            projection["summary"] = summaries.ToArray();
            projection["approximate"] = outcomes.Any(outcome => Equals(outcome["approximate"], true));
            projection["preSpellWeaponDamageIncomplete"] = weaponDamageIncomplete;
            projection["primaryDeliveryOnly"] = gate > 0 && delivery.HasDependentDelivery;
            projection["weaponOnlyAfterSpellBlock"] = resistedWithWeapon > 0;
            projection["extraPackets"] = outcomes.Sum(outcome => (int)outcome["extraPackets"]);
            projection["omittedExtraPackets"] = outcomes.Sum(outcome => (int)outcome["omittedExtraPackets"]);
            projection["extrasInTotal"] = expectedDamage.HasValue && outcomes.Any(outcome => Equals(outcome["extrasInTotal"], true));
            projection["preSpellWeaponIncluded"] = expectedDamage.HasValue && outcomes.Any(outcome => (int)outcome["preSpellWeaponPackets"] > 0);
            projection["outcomes"] = outcomes.ToArray();
            projection["scope"] = "recognized same-target action tree; state-effect application still subject to buff immunity";
            metadata["branchPreview"] = projection;

            int? ReadInitialShared(AbilitySharedValue slot)
            {
                if (!singleTargetContext && !saveStages.PreservesInitialSharedValue(slot)) return null;
                initialValues ??= new Dictionary<AbilitySharedValue, int?>();
                if (!initialValues.TryGetValue(slot, out var value))
                    initialValues.Add(slot, value = initialSharedValue(slot));
                return value;
            }

            int? ReadShared(Branch branch, AbilitySharedValue slot)
            {
                var value = branch.Shared.Read(slot);
                if (!value.HasValue) branch.UnresolvedSharedRead = true;
                return value;
            }

            int? ReadActionValue(ContextValue value, Branch branch)
                => value?.ValueType == ContextValueType.Shared ? ReadShared(branch, value.ValueShared)
                    : UnitContextValueReader.ReadProjected(value, actionValue(value), caster, target, branch.CasterState, branch.State);

            bool? ReadCondition(ConditionsChecker conditions, Branch branch)
            {
                if (mayExhaustProtection && conditions?.Conditions?.Any(condition =>
                    condition is Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionHasFact
                        or Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionHasBuff) == true)
                {
                    EffectAudit.Skip(preSpellWeapon, preSpellWeapon, "projectile-weapon-damage", "ConditionAfterPossiblePoolDepletion", "partial");
                    return null;
                }
                var selected = SpellPreviewRuntime.ReadSaveCondition(conditions, target, caster, branch?.State, branch?.CasterState,
                    delivery, branch == null ? (Func<AbilitySharedValue, int?>)null : slot => ReadShared(branch, slot));
                if (!selected.HasValue && conditions?.Conditions != null)
                {
                    foreach (var condition in conditions.Conditions)
                        if (condition != null) unsupportedNodes.Add(condition.GetType().Name);
                    EffectAudit.Skip(ability, conditions, "spell-branch", "UnresolvedConditionGroup", "partial");
                }
                return selected;
            }

            D20SaveSequence.Branches TrackSave(Branch input, D20RollModel model, int bonus, int dc, bool persistent)
            {
                if (input.SaveHistoryUnknown || input.State.HasLiveProjectionChanges || input.CasterState.HasLiveProjectionChanges)
                    return null;
                saveEventsTrackable ??= !ReferenceEquals(caster, target) && !weaponDamage.HasDamage
                    && !ActiveEffectIndex.Read(target).Any(entry => entry.IsSubscribedOnEventBus
                        && entry.SourceBlueprintComponent is Kingmaker.UnitLogic.Mechanics.Components.AddInitiatorSavingThrowTrigger);
                return saveEventsTrackable == true
                    ? D20SaveSequence.Split(model, bonus, dc, persistent, input.SaveHistory, ref saveWork) : null;
            }

            List<Branch> Split(List<Branch> inputs, double? failure, SavingThrowType type,
                D20SaveSequence.Branches tracked = null, bool needsHistory = false)
            {
                var output = new List<Branch>();
                string unknownKey = failure.HasValue ? null : "save-" + (++unknownStages);
                foreach (var input in inputs)
                    foreach (bool saved in new[] { false, true })
                    {
                        var copy = input.Copy(); copy.Saved = saved; copy.SaveType = type;
                        if (tracked != null)
                        {
                            copy.SaveHistory = saved ? tracked.Passed : tracked.Failed;
                            copy.SaveHistoryUnknown = false;
                        }
                        else if (needsHistory || !failure.HasValue)
                        {
                            copy.SaveHistory = null;
                            copy.SaveHistoryUnknown = true;
                        }
                        if (failure.HasValue) copy.Probability *= saved ? 1 - failure.Value : failure.Value;
                        else copy.Unknown[unknownKey] = saved;
                        copy.Path += " → " + SpellLethalPreview.SaveLabel(type.ToString()) + (saved ? " 성공" : " 실패");
                        output.Add(copy);
                    }
                return output;
            }
            List<Branch> Walk(ActionList list, List<Branch> inputs, int depth)
            {
                if (list?.Actions == null) return inputs;
                if (depth > 12 || inputs.Count > 32) { supported = false; return inputs; }
                foreach (var action in list.Actions)
                {
                    if (action == null) continue;
                    if (--budget < 0) { supported = false; return inputs; }
                    if (action is ContextActionConditionalSaved conditionalSaved)
                        inputs = inputs.SelectMany(input => input.SaveType == SavingThrowType.Unknown
                            ? new List<Branch> { input } : Walk(input.Saved ? conditionalSaved.Succeed : conditionalSaved.Failed,
                                new List<Branch> { input }, depth + 1)).ToList();
                    else if (action is Conditional conditional)
                    {
                        if (inputs.Count > 1)
                        {
                            inputs = inputs.SelectMany(input => {
                                var selected = ReadCondition(conditional.ConditionsChecker, input);
                                if (!selected.HasValue) { supported = false; return new List<Branch> { input }; }
                                return Walk(selected.Value ? conditional.IfTrue : conditional.IfFalse, new List<Branch> { input }, depth + 1);
                            }).ToList();
                            continue;
                        }
                        var active = ReadCondition(conditional.ConditionsChecker, inputs.FirstOrDefault());
                        if (!active.HasValue) { supported = false; return inputs; }
                        inputs = Walk(active.Value ? conditional.IfTrue : conditional.IfFalse, inputs, depth + 1);
                    }
                    else if (action is ContextActionSavingThrow save)
                    {
                        var data = metadata.TryGetValue("nestedSaves", out var nested) ? nested as List<Dictionary<string, object>> : null;
                        var matching = data?.FirstOrDefault(entry => Equals(entry["actionId"], BetaIdentity.Id(save)));
                        double? failure = matching != null && matching.TryGetValue("failureChance", out var chance)
                            && chance is double probability ? probability : (double?)null;
                        inputs = inputs.SelectMany(input => {
                            if (matching != null && Equals(matching["source"], "existing-shared-save"))
                                return Walk(save.Actions, new List<Branch> { input }, depth + 1);
                            double? projectedFailure = failure;
                            var projectedSave = input.State.Save(target, save.Type);
                            if (!projectedSave.HasValue) projectedFailure = null;
                            int? projectedDc = matching?["unadjustedDc"] as int?;
                            bool inherit = save.UseDCFromContextSavingThrow && input.SaveType != SavingThrowType.Unknown;
                            if (inherit) projectedDc = input.SaveDc;
                            else if (save.HasCustomDC)
                            {
                                projectedDc = save.CustomDC?.ValueType == ContextValueType.Shared
                                    ? ReadShared(input, save.CustomDC.ValueShared)
                                    : UnitContextValueReader.ReadProjected(save.CustomDC, projectedDc, caster, target, input.CasterState, input.State);
                                if (!projectedDc.HasValue &&
                                    UnitContextValueReader.NeedsUpdatedUnit(save.CustomDC, input.CasterState.HasLiveProjectionChanges, input.State.HasLiveProjectionChanges))
                                {
                                    input.State.Reasons.Add("LiveSaveDcAfterProjectedStateChange");
                                    EffectAudit.Skip(null, save, "spellFormula", "LiveSaveDcAfterProjectedStateChange", "partial");
                                }
                            }
                            if (!inherit && matching != null && matching["conditionResults"] is List<Dictionary<string, object>> adjustments)
                            {
                                var increases = CombatFields.Read(save, "m_ConditionalDCIncrease") as Array;
                                if ((increases?.Length ?? 0) != adjustments.Count) projectedDc = null;
                                else for (int index = 0; index < adjustments.Count; index++)
                                {
                                    bool? active = ReadCondition(CombatFields.Read(increases.GetValue(index), "Condition") as ConditionsChecker, input);
                                    if (active == false) continue;
                                    if (active != true) { projectedDc = null; break; }
                                    var adjustmentValue = CombatFields.Read(increases.GetValue(index), "Value") as Kingmaker.UnitLogic.Mechanics.ContextValue;
                                    var amount = adjustmentValue?.ValueType == ContextValueType.Shared
                                        ? ReadShared(input, adjustmentValue.ValueShared)
                                        : UnitContextValueReader.ReadProjected(adjustmentValue, adjustments[index]["definedAdjustment"] as int?,
                                            caster, target, input.CasterState, input.State);
                                    if (!amount.HasValue)
                                    {
                                        projectedDc = null;
                                        input.State.Reasons.Add("LiveSaveDcAdjustmentUnavailable");
                                        EffectAudit.Skip(null, save, "spellFormula", "LiveSaveDcAdjustmentUnavailable", "partial");
                                        break;
                                    }
                                    long? sum = (long?)projectedDc + amount.Value;
                                    projectedDc = sum >= int.MinValue && sum <= int.MaxValue ? (int?)sum : null;
                                }
                            }
                            int? projectedBaseDc = projectedDc;
                            int? eventDcModifier = null;
                            if (projectedDc.HasValue && !input.CasterState.Unresolved)
                            {
                                eventDcModifier = SpellSaveDcReader.Modifier(caster, save.Type, input.CasterState.HasLiveProjectionChanges
                                    ? input.CasterState.EventComponents(caster) : null);
                                projectedDc = SpellSaveDcReader.Effective(projectedDc, eventDcModifier.Value);
                            }
                            else if (projectedDc.HasValue)
                            {
                                projectedDc = null;
                                EffectAudit.Skip(ability, save, "save-event-dc", "CasterSaveDcAfterUnresolvedStateChange", "partial");
                            }
                            else if (input.Probability > 0)
                                EffectAudit.Skip(ability, save, "save-event-dc", "BranchSaveDcUnavailable", "partial");
                            D20SaveSequence.Branches tracked = null;
                            bool needsHistory = input.SaveHistory != null || input.SaveHistoryUnknown;
                            if (projectedSave.HasValue && projectedDc.HasValue && metadata["persistentSave"] is bool persistent)
                            {
                                projectedFailure = ActiveD20Reader.SaveFailure(target, caster, ability, save.Type,
                                    projectedSave.Value, projectedDc.Value, persistent, out var rolls);
                                needsHistory |= rolls.TracksSaveConsumption;
                                if (projectedFailure.HasValue && needsHistory)
                                {
                                    tracked = TrackSave(input, rolls, projectedSave.Value, projectedDc.Value, persistent);
                                    if (tracked != null) projectedFailure = tracked.Failure;
                                    else if (input.SaveHistory != null || input.SaveHistoryUnknown) projectedFailure = null;
                                }
                                if (input.State.HasStatProjectionChanges && rolls.Modifiers.Any(modifier => modifier.SaveBonusDescriptor.HasValue))
                                {
                                    projectedFailure = null;
                                    input.State.Reasons.Add("TypedConditionalSaveBonusAfterProjectedStateChange");
                                }
                                if (input.State.HasLiveProjectionChanges && (rolls.SaveSuccessFact != null
                                    || input.State.EventComponents(target).Any(component => component is Kingmaker.Designers.Mechanics.Buffs.SaveSuccessIfBonus)))
                                {
                                    projectedFailure = null;
                                    input.State.Reasons.Add("SaveSuccessBonusAfterProjectedStateChange");
                                    EffectAudit.Skip(null, save, "save-d20", "SaveSuccessBonusAfterProjectedStateChange", "partial");
                                }
                            }
                            else projectedFailure = null;
                            if (!projectedFailure.HasValue) tracked = null;
                            if (needsHistory && tracked == null)
                                EffectAudit.Skip(ability, save, "save-d20", "BranchSaveConsumptionStateUnavailable", "partial");
                            projectedStages.Add(new Dictionary<string, object> {
                                { "actionId", BetaIdentity.Id(save) }, { "precedingPath", input.Path }, { "type", save.Type.ToString() },
                                { "bonus", projectedSave }, { "baseDc", projectedBaseDc }, { "eventDcModifier", eventDcModifier },
                                { "dc", projectedDc }, { "conditionalFailureChance", projectedFailure },
                                { "trackedSaveHistory", tracked != null },
                                { "reachChancePerCast", input.Unknown.Count == 0 ? (double?)input.Probability : null },
                                { "targetProjectionReasons", input.State.Reasons.ToArray() }, { "casterProjectionReasons", input.CasterState.Reasons.ToArray() },
                                { "targetProjectedBuffState", input.State.Diagnostics() }, { "casterProjectedBuffState", input.CasterState.Diagnostics() }
                            });
                            var split = Split(new List<Branch> { input }, projectedFailure, save.Type, tracked, needsHistory);
                            foreach (var nestedBranch in split) nestedBranch.SaveDc = projectedDc;
                            var nestedBranches = Walk(save.Actions, split, depth + 1);
                            foreach (var nestedBranch in nestedBranches) { nestedBranch.Saved = input.Saved; nestedBranch.SaveType = input.SaveType; nestedBranch.SaveDc = input.SaveDc; }
                            return nestedBranches;
                        }).ToList();
                    }
                    else if (action.GetType() == typeof(ContextActionOnRandomTargetsAround))
                    {
                        var random = (ContextActionOnRandomTargetsAround)action;
                        if (random.NumberOfTargets <= 0 || random.Actions?.Actions == null || random.Actions.Actions.Length == 0) continue;
                        foreach (var input in inputs)
                        {
                            if (input.Probability == 0 && input.Unknown.Count == 0) continue;
                            secondaryNodes.Add(action.GetType().Name);
                            // Keep known earlier direct branches. Never execute
                            // the random picker or assign collateral odds/HP.
                            input.SecondaryEffectsUnresolved = true;
                            input.State.Invalidate("RandomSecondaryTargetEffects");
                            input.CasterState.Invalidate("RandomSecondaryTargetEffects");
                            input.Effects.Add("주변 무작위 효과 · 추가 판정 미확인");
                        }
                    }
                    else if (action is ContextActionChangeSharedValue change)
                    {
                        foreach (var input in inputs)
                            input.Shared.Apply(change, value => ReadActionValue(value, input), target.Progression.CharacterLevel);
                    }
                    else if (action is ContextActionDealDamage damage)
                    {
                        foreach (var input in inputs)
                        {
                            int? preRolled = null;
                            KeyValuePair<int, double>[] sharedDamage = null;
                            if (damage.ReadPreRolledFromSharedValue && damage.Value?.DiceCountValue != null && damage.Value.BonusValue != null)
                            {
                                var slot = damage.PreRolledSharedValue;
                                var sharedValue = input.Shared.Read(damage.PreRolledSharedValue);
                                if (!sharedValue.HasValue && saveStages.PreservesInitialSharedValue(slot))
                                {
                                    initialDamage ??= new Dictionary<AbilitySharedValue, KeyValuePair<int, double>[]>();
                                    if (!initialDamage.TryGetValue(slot, out sharedDamage))
                                        initialDamage.Add(slot, sharedDamage = initialSharedDamage(slot));
                                }
                                if (sharedValue.HasValue || sharedDamage != null)
                                {
                                    preRolledTargetBonusAbsent ??= SpellBonusReader.TargetBonus(caster, target, new List<string>()) == 0;
                                    if (preRolledTargetBonusAbsent == true && !input.State.HasLiveProjectionChanges
                                        && !input.CasterState.HasLiveProjectionChanges)
                                        preRolled = SpellBranchMath.PreRolledBase(sharedDamage == null ? sharedValue : 0,
                                            bolstered ? ReadActionValue(damage.Value.DiceCountValue, input) : null,
                                            (int)damage.Value.DiceType,
                                            triggerMetamagic.HasValue ? (bool?)bolstered : null, damage.Half && damage.AlreadyHalved);
                                    else if (input.Probability > 0)
                                        EffectAudit.Skip(ability, damage, "spellFormula", "PreRolledTargetModifiersUnavailable", "partial");
                                }
                            }
                            if (sharedDamage != null && (!preRolled.HasValue || sharedDamage.Any(sample => (long)sample.Key + preRolled.Value > int.MaxValue)))
                                preRolled = null;
                            if (damage.WriteResultToSharedValue) input.Shared.Write(damage.ResultSharedValue, null);
                            if (damage.WriteCriticalToSharedValue) input.Shared.Write(damage.CriticalSharedValue, null);
                            // Stat damage can affect later saves. Strength damage itself does not subtract HP.
                            if (damage.AbilityType == StatType.Strength && CombatFields.Read(damage, "m_Type")?.ToString() == "AbilityDamage")
                            {
                                input.Effects.Add("힘 피해 시도");
                                input.State.Invalidate("ProjectedStrengthDamage");
                                continue;
                            }
                            bool casterChanged = input.CasterState.HasLiveProjectionChanges;
                            bool targetChanged = input.State.HasLiveProjectionChanges;
                            bool staleFormula = !preRolled.HasValue && (
                                UnitContextValueReader.NeedsUpdatedUnit(damage.Value?.DiceCountValue, casterChanged, targetChanged)
                                || UnitContextValueReader.NeedsUpdatedUnit(damage.Value?.BonusValue, casterChanged, targetChanged));
                            int? projectedDice = null, projectedBonus = null;
                            if (staleFormula && projectileCritical == null && damage.IgnoreUnitModifiers && !damage.ReadPreRolledFromSharedValue
                                && !damage.AddAdditionalDamage && !damage.AddFavoredEnemyDamage)
                            {
                                var term = terms.FirstOrDefault(entry => Equals(entry["actionId"], BetaIdentity.Id(damage)));
                                if (term != null)
                                {
                                    projectedDice = UnitContextValueReader.ReadProjected(damage.Value?.DiceCountValue, (term.TryGetValue("baseDice", out var baseDice) ? baseDice : term["dice"]) as int?,
                                        caster, target, input.CasterState, input.State);
                                    projectedBonus = UnitContextValueReader.ReadProjected(damage.Value?.BonusValue, term["baseBonus"] as int?,
                                        caster, target, input.CasterState, input.State);
                                    staleFormula = !projectedDice.HasValue || !projectedBonus.HasValue ||
                                        projectedDice < 0 || projectedDice > 1000;
                                    if (!staleFormula && bolstered)
                                    {
                                        long combined = (long)projectedBonus.Value + SpellDamageMath.BolsteredBonus(projectedDice.Value);
                                        staleFormula = combined < int.MinValue || combined > int.MaxValue;
                                        if (!staleFormula) projectedBonus = (int)combined;
                                    }
                                    if (!staleFormula)
                                    {
                                        if (term.TryGetValue("spellDiceModifier", out var diceModifier) && diceModifier is int extraDice) projectedDice += extraDice;
                                        if (term.TryGetValue("spellDiceFixedBonus", out var diceBonus) && diceBonus is int extraBonus) projectedBonus += extraBonus;
                                    }
                                }
                            }
                            if (staleFormula)
                                EffectAudit.Skip(null, damage, "spellFormula", "LiveDamageValueAfterProjectedStateChange", "partial");
                            input.Damage.Add(new DamageEffect { Action = damage, Saved = input.Saved, Type = input.SaveType,
                                ProjectedDice = projectedDice, ProjectedBonus = projectedBonus, PreRolledBase = preRolled, SharedDamage = sharedDamage,
                                DefenseState = input.State.EnergyDefensesChanged || input.State.EnergyVulnerabilityChanged
                                    ? input.State.Copy() : null,
                                FormulaStale = staleFormula, StateUnresolved = input.State.Unresolved || input.CasterState.Unresolved });
                            if (input.State.HasProjectedProtection)
                            {
                                mayHaveDamageRiders ??= ActiveEffectIndex.Read(caster).Any(entry =>
                                    entry.IsSubscribedOnEventBus && OutgoingDamageReader.Handles(entry.SourceBlueprintComponent));
                                input.State.RecordDamageAgainstProtection(mayHaveDamageRiders.Value
                                    ? DamageKind.Unknown : DefenseReader.Classify(damage.DamageType));
                            }
                        }
                    }
                    else if (action is ContextActionKill) foreach (var input in inputs)
                        { input.Killed = true; input.Effects.Add("즉사"); }
                    else if (action is ContextActionApplyBuff buff)
                    {
                        var blueprint = LoadedBlueprintReader.Read(CombatFields.Read(buff, "m_Buff")) as Kingmaker.UnitLogic.Buffs.Blueprints.BlueprintBuff;
                        var recipient = buff.ToCaster ? caster : target;
                        foreach (var input in inputs)
                        {
                            var state = buff.ToCaster ? input.CasterState : input.State;
                            input.Effects.AddRange(BuffApplicationReader.Apply(ability, caster, recipient, blueprint, state, input.CasterState,
                                ProjectedBuffContext.Read(ability, caster, metadata))
                                .Select(description => (buff.ToCaster ? "시전자 " : "") + description));
                        }
                    }
                    else if (action.GetType() == typeof(ContextActionRemoveBuff))
                    {
                        var remove = (ContextActionRemoveBuff)action;
                        var blueprint = LoadedBlueprintReader.Read(CombatFields.Read(remove, "m_Buff")) as Kingmaker.UnitLogic.Buffs.Blueprints.BlueprintBuff;
                        foreach (var input in inputs)
                        {
                            var state = remove.ToCaster ? input.CasterState : input.State;
                            state.Remove(blueprint, remove.ToCaster ? caster : target, caster, remove.OnlyFromCaster, remove.RemoveRank);
                            input.Effects.Add((remove.ToCaster ? "시전자 " : "") + (blueprint?.Name ?? "상태 효과")
                                + (remove.RemoveRank ? " 랭크 제거" : " 제거") + (remove.OnlyFromCaster ? " (이 시전자)" : ""));
                        }
                    }
                    else if (action.GetType() == typeof(ContextActionRemoveBuffSingleStack))
                    {
                        var blueprint = LoadedBlueprintReader.Read(CombatFields.Read(action, "m_TargetBuff")) as Kingmaker.UnitLogic.Buffs.Blueprints.BlueprintBuff;
                        foreach (var input in inputs)
                        {
                            input.State.Remove(blueprint, target, caster, false, false);
                            input.Effects.Add((blueprint?.Name ?? "상태 효과") + " 한 항목 제거");
                        }
                    }
                    else if (action.GetType() == typeof(ContextActionRemoveBuffsByDescriptor))
                    {
                        var remove = (ContextActionRemoveBuffsByDescriptor)action;
                        foreach (var input in inputs)
                        {
                            input.State.RemoveDescriptor((Kingmaker.Blueprints.Classes.Spells.SpellDescriptor)remove.SpellDescriptor, target, caster);
                            input.Effects.Add(remove.SpellDescriptor + " 효과 제거");
                        }
                    }
                    else if (action.GetType() == typeof(ContextActionRemoveSelf))
                    {
                        // Direct spell actions have no executing Buff.Data or area
                        // activation scope. The game's RemoveSelf is a no-op here.
                    }
                    else if (action is ContextActionDispelMagic dispel && dispel.OnSuccess?.Actions?.Length != null && dispel.OnSuccess.Actions.Length == 0
                        && dispel.OnFail?.Actions?.Length != null && dispel.OnFail.Actions.Length == 0 || action.GetType().Name == "ContextActionHealStatDamage")
                        foreach (var input in inputs)
                        {
                            input.Effects.Add(action.GetType().Name == "ContextActionDispelMagic" ? "해제 시도" : "능력치 피해 회복 시도");
                            if (action is ContextActionHealStatDamage heal && heal.WriteResultToSharedValue)
                                input.Shared.Write(heal.ResultSharedValue, null);
                            input.State.Invalidate(action.GetType().Name);
                        }
                    else if (action.GetType().Name == "ContextActionKnockdownTarget")
                        foreach (var input in inputs) input.Effects.Add("넘어짐 시도");
                    else if (!action.GetType().Name.StartsWith("ContextActionSpawnFx", StringComparison.Ordinal)
                        && action.GetType().Name != "ContextActionPlaySound")
                    { unsupportedNodes.Add(action.GetType().Name); supported = false; return inputs; }
                }
                return inputs;
            }
        }
    }
}
