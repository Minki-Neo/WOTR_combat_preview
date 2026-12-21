using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints.Facts;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem;
using Kingmaker.Enums.Damage;
using Kingmaker.Items;
using Kingmaker.Settings;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.FactLogic;
using Kingmaker.UnitLogic.Mechanics.Components;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class AutomaticDefenseReader
    {
        const string ClusterStage = "clustered-dr";
        internal static DefenseProfile ReadSpell(UnitEntityData caster, UnitEntityData target, WeaponTraits traits,
            DamageKind kind, out List<string> notes, bool singleApplication = false, ProjectedEffectState projected = null,
            bool weaponContextUnknown = false)
            => Read(caster, target, null, traits, out notes, energyOnly: kind != DamageKind.Physical,
                readEnergyPools: true, singleApplication: singleApplication, incomingKind: kind, projected: projected, weaponContextUnknown: weaponContextUnknown);

        internal static DefenseProfile ReadWeapon(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon,
            WeaponTraits traits, out List<string> notes)
        {
            var profile = Read(actor, target, weapon, traits, out notes);
            if (actor == null || target == null) return profile;
            var allowed = CriticalConfirmationReader.ThreatsAllowed(actor, target, out bool bypassed);
            profile.WeaponCriticalThreats = allowed == false ? CriticalThreatState.Suppressed
                : allowed == true ? CriticalThreatState.Allowed : CriticalThreatState.Unknown;
            if (bypassed)
            {
                profile.CriticalImmunityBypassed = true;
                notes.Add("치명타 면역 우회");
            }
            return profile;
        }

        static DefenseProfile Read(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon, WeaponTraits traits,
            out List<string> notes, bool energyOnly = false, bool readEnergyPools = false,
            bool singleApplication = false, DamageKind? incomingKind = null, ProjectedEffectState projected = null, bool weaponContextUnknown = false)
        {
            var details = new List<string>(); notes = details;
            EffectAudit.Evaluate("defense");
            var energyBypass = incomingKind == DamageKind.Physical ? null : EnergyBypassReader.Read(actor);
            var missing = new List<string>();
            var poolIssues = new HashSet<string>();
            void PoolIssue(string reason) { missing.Add(reason); poolIssues.Add(reason); }
            var profile = new DefenseProfile { Complete = true, Source = "readonly-active-vanilla-DR/constant-resistance", UnavailableReason = "" };
            profile.CriticalDamageRule = GameRules.CriticalDamageFor(target);
            int? enchantmentCost = null;
            if (weapon != null)
            {
                enchantmentCost = EnchantmentCost(weapon);
                traits = traits.ForDamageDefense(enchantmentCost);
                OutgoingPhysicalPropertyReader.Apply(actor, target, weapon, traits, details, projected);
                IncomingWeaponPropertyReader.Apply(target, weapon, traits, details);
            }
            else if (incomingKind == DamageKind.Physical)
            {
                traits = traits.ForDamageDefense(0);
                OutgoingPhysicalPropertyReader.Apply(actor, target, null, traits, details, projected, weaponContextUnknown);
                profile.SpellPhysicalReality = traits.Reality;
                if (traits.EnhancementTotalKnown) profile.SpellPhysicalEnhancementTotal = traits.EnhancementTotal;
            }
            if (actor != null && weapon != null)
            {
                EffectAudit.Evaluate(ClusterStage);
                if (weapon.Blueprint.IsRanged) profile.ClusteredWeapon |= ClusteredAttackKind.Ranged;
                if (weapon.Blueprint.IsUnarmed) profile.ClusteredWeapon |= ClusteredAttackKind.Unarmed;
                foreach (var runtime in ActiveEffectIndex.Read(actor))
                    if (runtime.IsSubscribedOnEventBus && runtime.SourceBlueprintComponent is AddClusteredAttack rule)
                    {
                        var kind = profile.ClusteredWeapon & ClusteredKind(rule.AttackType);
                        profile.ClusteredStart |= kind;
                        EffectAudit.Decide(runtime.Fact, rule, ClusterStage, new EffectDecision(kind != 0
                            ? EffectDisposition.Available : EffectDisposition.Ineligible));
                        if (kind != 0) details.Add(CombatFields.Label(runtime.Fact) + ": 응집 공격 발동 가능");
                    }
                var existing = actor.Get<UnitPartClusteredAttack>();
                if (existing != null && existing.Target == target)
                {
                    profile.ClusteredCarry = ClusteredKind(existing.Type);
                    profile.ClusteredSpent = Math.Max(0, existing.Reduction);
                }
                if (profile.ClusteredPhysicalDR)
                    details.Add("응집 공격: 무기 유형 " + profile.ClusteredWeapon + " · 같은 대상에서 앞서 막힌 물리 피해 " + profile.ClusteredSpent);
            }
            var part = target.Get<UnitPartDamageReduction>();
            var registeredOrder = new Dictionary<object, int>();
            if ((readEnergyPools || weapon != null) && CombatFields.Read(part, "m_Chunks") is IList chunks && chunks.Count <= SupportedCombatRules.LiveDefenseOrderLimit)
            {
                for (int index = 0; index < chunks.Count; index++)
                {
                    var source = CombatFields.Read(chunks[index], "<DR>k__BackingField");
                    if (source != null && !registeredOrder.ContainsKey(source)) registeredOrder[source] = index;
                }
            }
            var penalties = CombatFields.Read(part, "PenaltyEntries") as IList;
            if (penalties != null && penalties.Count > 0) missing.Add("DR 감소/취약 효과");
            var facts = new HashSet<EntityFact>(target.Facts.List);
            var registered = CombatFields.Read(part, "m_SourceFacts") as IEnumerable;
            if (registered != null) foreach (var value in registered)
            { var f = value as EntityFact; if (f != null) facts.Add(f); else missing.Add("알 수 없는 등록 방어 소스"); }
            var immunities = CombatFields.Read(part, "m_Immunities") as IEnumerable;
            if (immunities != null) foreach (var value in immunities)
            { var f = CombatFields.Read(value, "SourceFact") as EntityFact; if (f != null) facts.Add(f); else missing.Add("면역 등록 소스 미확인"); }
            int physicalImmunityForms = 0;
            bool completeImmunity = false;
            int budget = 0;
            bool independentPhysicalPools = true, uniformPhysicalSources = true;
            bool energySourcesRestrictedToType = true, unclassifiedConsumable = false;
            var dependentEnergyKinds = new HashSet<DamageKind>();
            foreach (var fact in facts)
            {
                if (!fact.Active || projected?.DefenseSourceRemoved(fact) == true) continue;
                foreach (var runtime in fact.Components)
                {
                    if (++budget > 4096) { missing.Add("방어 판독 한도 초과"); break; }
                    var component = CombatFields.Component(runtime);
                    if (CriticalConfirmationReader.IsCriticalImmunity(component)
                        && CombatFields.Bool(runtime, "<IsSubscribedOnEventBus>k__BackingField"))
                    { profile.CriticalImmune = true; details.Add("치명타 면역"); continue; }
                    if (component?.GetType() == typeof(GhostCriticalAndPrecisionImmunity) && runtime.IsSubscribedOnEventBus)
                    {
                        const string stage = "ghost-damage-defense";
                        EffectAudit.Evaluate(stage);
                        profile.GhostDamageDefense = true;
                        details.Add("비실체 피해 단계 방어");
                        if (weapon != null)
                        {
                            profile.GhostPrimaryWeaponReality = traits.Known ? traits.Reality : null;
                            if (traits.EnhancementTotalKnown) profile.PrimaryWeaponEnhancementTotal = traits.EnhancementTotal;
                            if (!profile.GhostPrimaryWeaponReality.HasValue || !traits.EnhancementTotalKnown)
                                EffectAudit.Skip(fact, component, stage, "GhostWeaponDamageBundleUnconfirmed", "partial");
                        }
                        else if (!incomingKind.HasValue)
                            EffectAudit.Skip(fact, component, stage, "GhostWeaponDamageBundleUnconfirmed", "partial");
                        EffectAudit.Decide(fact, component, stage, new EffectDecision(EffectDisposition.Available));
                        continue;
                    }
                    if (component?.GetType() == typeof(SwarmDamageResistance))
                    {
                        if (!energyOnly && CombatFields.Bool(runtime, "<IsSubscribedOnEventBus>k__BackingField"))
                            SwarmDefenseReader.Weapon((SwarmDamageResistance)component, actor, weapon, traits, profile, details, missing);
                        continue;
                    }
                    if (component?.GetType() == typeof(AddDamageDecline) && runtime.IsSubscribedOnEventBus)
                    {
                        const string stage = "incoming-damage-decline";
                        EffectAudit.Evaluate(stage);
                        if (weapon == null || weapon.Blueprint.Category == Kingmaker.Enums.WeaponCategory.KineticBlast)
                        {
                            if (weapon == null && weaponContextUnknown)
                                EffectAudit.Skip(fact, component, stage, "UnresolvedDamageBundleWeapon", "partial");
                            else EffectAudit.Decide(fact, component, stage, new EffectDecision(EffectDisposition.Ineligible));
                            continue;
                        }
                        int decline = CombatFields.Int(component, "m_DamageDeclineType", -1);
                        if (decline < 0 || decline > 4)
                        { EffectAudit.Skip(fact, component, stage, "UnknownDamageDecline", "partial"); continue; }
                        double factor = decline == 0 ? 1 : decline == 1 ? .75 : decline == 2 ? .5 : 0;
                        profile.PhysicalDecline = Math.Min(profile.PhysicalDecline, factor);
                        profile.GeneralPhysicalDeclineFactor = Math.Min(profile.GeneralPhysicalDeclineFactor, factor);
                        EffectAudit.Decide(fact, component, stage, new EffectDecision(EffectDisposition.Applied));
                        details.Add(CombatFields.Label(fact) + ": 물리 무기 피해 ×" + factor.ToString("0.##"));
                        continue;
                    }
                    if ((incomingKind.HasValue || weapon != null) && component is AddIncorporealDamageDivisor)
                    {
                        if (!runtime.IsSubscribedOnEventBus) continue;
                        if (component.GetType() != typeof(AddIncorporealDamageDivisor))
                        {
                            EffectAudit.Skip(fact, component, "defense", "DerivedIncorporealDivisor");
                            missing.Add("미지원 비실체 파생 효과");
                            continue;
                        }
                        var adjustment = (StatsAdjustmentsType)SettingsRoot.Difficulty.StatsAdjustments;
                        bool remove = adjustment == StatsAdjustmentsType.ExtraDecline;
                        bool reduce = adjustment == StatsAdjustmentsType.Decline || adjustment == StatsAdjustmentsType.StrongDecline;
                        if (weapon != null)
                        {
                            profile.IncorporealPhysicalFactor = SupportedCombatRules.IncorporealDifficultyFactor(target.IsPlayersEnemy, remove, reduce);
                            profile.IncorporealUnenhancedWeaponFactor = SupportedCombatRules.IncorporealDifficultyFactor(
                                target.IsPlayersEnemy, remove, reduce, unenhancedPhysical: true);
                            profile.IncorporealEnergyFactor = profile.IncorporealPhysicalFactor;
                            if (traits.EnhancementTotalKnown)
                                profile.PrimaryWeaponEnhancementTotal = traits.EnhancementTotal;
                            if (!traits.EnhancementTotalKnown || !traits.Reality.HasValue)
                                EffectAudit.Skip(fact, component, "defense", "WeaponEnhancementOrRealityIncomplete", "partial");
                            profile.PrimaryWeaponRealityMask = traits.RealityMask;
                            details.Add("비실체 피해 성분별 방어");
                        }
                        else if (incomingKind == DamageKind.Physical)
                        {
                            if (!traits.Known)
                            {
                                EffectAudit.Skip(fact, component, "defense", "PhysicalDamageTraits", "readFailed");
                                missing.Add("비실체 판정에 필요한 물리 피해 정보 미확인");
                                continue;
                            }
                            profile.IncorporealPhysicalFactor = SupportedCombatRules.IncorporealDifficultyFactor(target.IsPlayersEnemy,
                                remove, reduce, unenhancedPhysical: traits.EnhancementTotal <= 0);
                        }
                        else
                            profile.IncorporealEnergyFactor = SupportedCombatRules.IncorporealDifficultyFactor(target.IsPlayersEnemy, remove, reduce);
                        EffectAudit.Decide(fact, component, "defense", new EffectDecision(EffectDisposition.Available));
                        continue;
                    }
                    if (weapon == null && component is AddIncorporealDamageDivisor && runtime.IsSubscribedOnEventBus)
                    { EffectAudit.Skip(fact, component, "defense", "UnspecifiedPhysicalDamageTraits", "unsupported"); missing.Add("비실체 대상 물리 피해 속성 미확인"); continue; }
                    if (component is CompleteDamageImmunity)
                    {
                        if (component.GetType() != typeof(CompleteDamageImmunity)) { EffectAudit.Skip(fact, component, "defense", "DerivedImmunity", "unsupported"); missing.Add("미지원 전체 면역 파생 효과"); continue; }
                        completeImmunity = true;
                        SupportedCombatRules.AddCompleteImmunity(profile);
                        details.Add(CombatFields.Label(fact) + ": 전체 피해 면역");
                        continue;
                    }
                    if (component is AddPhysicalImmunity)
                    {
                        if (energyOnly) continue;
                        if (component.GetType() != typeof(AddPhysicalImmunity)) { EffectAudit.Skip(fact, component, "defense", "DerivedPhysicalImmunity", "unsupported"); missing.Add("미지원 물리 면역 파생 효과"); continue; }
                        var forms = CombatFields.Read(component, "m_PhysicalDamageForms");
                        if (!(forms is PhysicalDamageForm)) { EffectAudit.Skip(fact, component, "defense", "PhysicalForm", "readFailed"); missing.Add("물리 면역 형태 미확인"); continue; }
                        physicalImmunityForms |= (int)(PhysicalDamageForm)forms;
                        details.Add(CombatFields.Label(fact) + ": 물리 면역 형태 " + forms);
                        continue;
                    }
                    var resistance = component as AddDamageResistanceBase;
                    var immunity = component as AddEnergyDamageImmunity;
                    // A fire-only protection must not make Holy damage unavailable.
                    // Filter before reading its pool, priority or dynamic magnitude.
                    if (incomingKind.HasValue && component is AddDamageResistanceEnergy typedResistance
                        && Enum.TryParse(typedResistance.Type.ToString(), out DamageKind resistanceKind)
                        && resistanceKind != incomingKind.Value) continue;
                    if (incomingKind.HasValue && immunity != null
                        && Enum.TryParse(immunity.EnergyType.ToString(), out DamageKind immunityKind)
                        && immunityKind != incomingKind.Value) continue;
                    if (immunity != null)
                    {
                        if (component.GetType() != typeof(AddEnergyDamageImmunity)) { EffectAudit.Skip(fact, component, "defense", "DerivedEnergyImmunity", "unsupported"); missing.Add("알 수 없는 면역 파생 효과"); continue; }
                        bool? suppressed = projected == null ? target.State.HasCondition(UnitCondition.SuppressedEnergyImmunity)
                            : projected.HasCondition(target, UnitCondition.SuppressedEnergyImmunity);
                        if (!suppressed.HasValue) { missing.Add("투영 에너지 면역 억제 미확인"); continue; }
                        if (suppressed.Value) { details.Add("에너지 면역 억제 중"); continue; }
                        DamageKind kind;
                        if (!Enum.TryParse(immunity.EnergyType.ToString(), out kind) || kind == DamageKind.Unknown) { EffectAudit.Skip(fact, component, "defense", "UnknownImmunityEnergy", "unsupported"); missing.Add("미지원 면역 유형 " + immunity.EnergyType); continue; }
                        if (energyBypass != null && energyBypass.TryBypass(profile, kind, out string immunitySource))
                        { details.Add(immunitySource + " · " + kind + " 원소 면역 무시"); continue; }
                        SupportedCombatRules.AddEnergyImmunity(profile, kind); details.Add(CombatFields.Label(fact) + ": " + kind + " 면역");
                        continue;
                    }
                    if (resistance == null || energyOnly && component.GetType() == typeof(AddDamageResistancePhysical)) continue;
                    // The vanilla ResistEnergy component inherits the energy
                    // resistance calculation and bypass checks without overrides.
                    var componentType = component.GetType();
                    bool supportedPhysical = componentType == typeof(AddDamageResistancePhysical);
                    bool protection = componentType == typeof(ProtectionFromEnergy);
                    bool supportedEnergy = componentType == typeof(AddDamageResistanceEnergy) || componentType == typeof(ResistEnergy) || componentType == typeof(ResistEnergyContext) || protection;
                    if (supportedEnergy)
                    {
                        if (resistance.IsHardness || CombatFields.Bool(resistance, "m_IsStackable"))
                        {
                            energySourcesRestrictedToType = false;
                            if (weapon != null)
                            {
                                EffectAudit.Skip(fact, component, "defense", "StackableOrHardnessEnergyReduction", "unsupported");
                                missing.Add("중첩형 원소 감소 또는 경도");
                            }
                        }
                        bool? suppressed = projected == null ? target.State.HasCondition(UnitCondition.SuppressedEnergyResistance)
                            : projected.HasCondition(target, UnitCondition.SuppressedEnergyResistance);
                        if (!suppressed.HasValue) { missing.Add("투영 에너지 저항 억제 미확인"); continue; }
                        if (suppressed.Value) { details.Add("에너지 저항 억제 중"); continue; }
                    }
                    if (supportedEnergy && resistance is AddDamageResistanceEnergy elemental
                        && Enum.TryParse(elemental.Type.ToString(), out DamageKind energyKind)
                        && energyBypass != null && energyBypass.TryBypass(profile, energyKind, out string resistanceSource))
                    { details.Add(resistanceSource + " · " + energyKind + " 저항 무시"); continue; }
                    if (componentType == typeof(AddDamageResistanceHardness))
                    {
                        const string stage = "hardness";
                        EffectAudit.Evaluate(stage);
                        if (resistance.UsePool || !CombatFields.Scalar(resistance.Value, fact, out int hardness) || hardness < 0 || hardness > 1000000)
                        { EffectAudit.Skip(fact, component, stage, "HardnessPoolOrValueUnavailable", "partial"); continue; }
                        if (!(CombatFields.Read(component, "m_ExcludedTypes") is DamageEnergyTypeFlag excluded))
                        { EffectAudit.Skip(fact, component, stage, "HardnessEnergyFilterUnavailable", "readFailed"); continue; }
                        bool objectDefense = CombatFields.Bool(component, "m_Object") && runtime.IsSubscribedOnEventBus;
                        foreach (DamageKind kind in Enum.GetValues(typeof(DamageKind)))
                        {
                            if (kind == DamageKind.Unknown || incomingKind.HasValue && incomingKind != kind) continue;
                            bool hardnessEnergy = Enum.TryParse(kind.ToString(), out DamageEnergyType nativeEnergy);
                            bool excludedEnergy = hardnessEnergy && DamageEnergyTypeFlagExtensions.Contains(excluded, nativeEnergy);
                            if (objectDefense && (weapon?.Blueprint.IsRanged == true || hardnessEnergy && !excludedEnergy))
                                profile.ObjectDurability[kind] = profile.DurabilityFor(kind) * .5;
                            if (excludedEnergy || kind == DamageKind.Direct) continue;
                            profile.Hardness[kind] = Math.Max(profile.HardnessFor(kind), hardness);
                        }
                        EffectAudit.Decide(fact, component, stage, new EffectDecision(EffectDisposition.Applied, hardness));
                        details.Add(CombatFields.Label(fact) + ": 경도 " + hardness + (objectDefense ? " · 물체 피해 반감" : ""));
                        continue;
                    }
                    int? remainingPool = null;
                    if (resistance.UsePool)
                    {
                        if ((supportedEnergy || supportedPhysical)
                            && CombatFields.Read(runtime, "m_RemainPool") is int remaining && remaining >= 0)
                        {
                            remainingPool = remaining;
                            if (!supportedPhysical) profile.HasConsumablePool = true;
                        }
                        else
                        {
                            profile.HasConsumablePool = true;
                            unclassifiedConsumable = true;
                            PoolIssue("소모형 보호막/DR 풀: " + CombatFields.Label(fact));
                            continue;
                        }
                    }
                    int amount;
                    if (protection && remainingPool.HasValue) amount = remainingPool.Value;
                    else if (!CombatFields.Scalar(resistance.Value, fact, out amount)) { EffectAudit.Skip(fact, component, "defense", "DynamicReduction", "readFailed"); missing.Add("동적 DR 값: " + CombatFields.Label(fact)); continue; }
                    var physical = resistance as AddDamageResistancePhysical;
                    var energy = resistance as AddDamageResistanceEnergy;
                    if (supportedPhysical)
                    {
                        if (CombatFields.Bool(physical, "m_IsStackable")) { EffectAudit.Skip(fact, component, "defense", "StackableReduction", "unsupported"); missing.Add("중첩형 DR: " + CombatFields.Label(fact)); continue; }
                        if ((int)physical.ValidWeaponFact == 1 && weapon == null
                            || (int)physical.ValidWeaponFact == 2 && weapon != null
                            || weapon != null && (((int)physical.ValidWeaponAttackTypes & (1 << (int)weapon.Blueprint.AttackType)) == 0)) continue;
                        // These clauses inspect the individual physical damage component.
                        uniformPhysicalSources &= !(physical.BypassedByForm || physical.BypassedByMagic ||
                            physical.BypassedByMaterial || physical.BypassedByReality || physical.BypassedByAlignment);
                        bool? bypass = PhysicalBypass(physical, weapon, traits, enchantmentCost);
                        if (!bypass.HasValue) { EffectAudit.Skip(fact, component, "defense", "BypassCondition", "readFailed"); missing.Add("미확인 DR 관통 조건: " + CombatFields.Label(fact)); continue; }
                        details.Add(CombatFields.Label(fact) + ": 물리 DR " + amount + (bypass.Value ? " 관통" : " 적용 후보") + " (" + (physical.Or ? "OR" : "AND") + ")");
                        if (bypass.Value) continue;
                        profile.PhysicalSequenceSources.Add((registeredOrder.TryGetValue(runtime, out int physicalOrder) ? physicalOrder : -1,
                            remainingPool ?? -1, amount));
                        if (remainingPool.HasValue && !IndependentPool(fact, component))
                        {
                            independentPhysicalPools = false;
                            details.Add(CombatFields.Label(fact) + ": 보호막 소진 시 다른 효과의 종료 여부 미확인");
                        }
                        if (!remainingPool.HasValue) Add(profile, DamageKind.Physical, amount, missing);
                        else if (remainingPool.Value > 0 && amount > 0)
                        {
                            if (singleApplication) Add(profile, DamageKind.Physical, Math.Min(remainingPool.Value, amount), missing);
                            else if (profile.PhysicalPool.HasValue && readEnergyPools)
                            {
                                profile.HasConsumablePool = true;
                                unclassifiedConsumable = true;
                            }
                            else if (profile.PhysicalPool.HasValue || amount > 1000000)
                                PoolIssue("중첩 또는 범위 밖 물리 보호막");
                            else
                            {
                                profile.PhysicalPool = (remainingPool.Value, amount);
                                details.Add(CombatFields.Label(fact) + ": 물리 보호막 잔량 " + remainingPool.Value);
                            }
                        }
                    }
                    else if (supportedEnergy)
                    {
                        int factor = 1;
                        if (!protection && energy.UseValueMultiplier && !CombatFields.Scalar(energy.ValueMultiplier, fact, out factor)) { EffectAudit.Skip(fact, component, "defense", "DynamicMultiplier", "readFailed"); missing.Add("동적 저항 배율"); continue; }
                        DamageKind kind;
                        if (!Enum.TryParse(energy.Type.ToString(), out kind) || kind == DamageKind.Unknown) { EffectAudit.Skip(fact, component, "defense", "UnknownResistanceEnergy", "unsupported"); missing.Add("미지원 저항 유형 " + energy.Type); continue; }
                        if (remainingPool > 0 && !IndependentPool(fact, component))
                        {
                            dependentEnergyKinds.Add(kind);
                            details.Add(CombatFields.Label(fact) + ": 원소 보호막 소진 시 다른 효과의 종료 여부 미확인");
                        }
                        if (!protection) amount = SupportedCombatRules.EnergyResistanceAmount(amount, factor, projected?.DefenseRank(fact) ?? fact.GetRank());
                        if (amount < 0) { missing.Add("범위 밖 원소 저항"); continue; }
                        // ProtectionFromEnergy uses the remaining pool as its per-hit amount.
                        int appliedAmount = remainingPool.HasValue ? Math.Min(amount, remainingPool.Value) : amount;
                        if (appliedAmount < 0 || appliedAmount > 1000000) { missing.Add("음수/범위 밖 방어 값"); continue; }
                        SupportedCombatRules.AddEnergyResistance(profile, kind, amount,
                            registeredOrder.TryGetValue(runtime, out int order) ? order : -1, remainingPool);
                        details.Add(CombatFields.Label(fact) + ": " + kind + " 저항 " + appliedAmount);
                    }
                    else { EffectAudit.Skip(fact, component, "defense", "DefenseHandler", "unsupported"); missing.Add("미지원 방어 효과 " + component.GetType().Name); }
                }
            }
            if (projected != null)
                foreach (var defense in projected.AddedDefenses())
                {
                    if (incomingKind != defense.Kind) continue;
                    var suppression = defense.Immunity ? UnitCondition.SuppressedEnergyImmunity : UnitCondition.SuppressedEnergyResistance;
                    bool? suppressed = projected.HasCondition(target, suppression);
                    if (!suppressed.HasValue) { missing.Add("투영 원소 방어 억제 미확인"); continue; }
                    if (suppressed.Value) continue;
                    if (energyBypass != null && energyBypass.TryBypass(profile, defense.Kind, out string bypassSource))
                    { details.Add(bypassSource + " · " + defense.Kind + " 투영 방어 무시"); continue; }
                    if (defense.Immunity)
                    {
                        SupportedCombatRules.AddEnergyImmunity(profile, defense.Kind);
                        details.Add(defense.Source + ": " + defense.Kind + " 투영 면역");
                        continue;
                    }
                    int amount = defense.RemainingPool ?? SupportedCombatRules.EnergyResistanceAmount(defense.PerRank, 1, defense.Rank);
                    if (amount < 0) { missing.Add("범위 밖 투영 원소 저항"); continue; }
                    SupportedCombatRules.AddEnergyResistance(profile, defense.Kind, amount, defense.Order, defense.RemainingPool);
                    var sources = profile.EnergySequenceSources[defense.Kind];
                    if (sources.Any(source => source.Remaining > 0))
                    {
                        if (sources.Count > 1 && sources.Any(source => source.Order < 0))
                            PoolIssue("투영 원소 저항과 보호막 순서 미확인");
                        if (unclassifiedConsumable || !energySourcesRestrictedToType || dependentEnergyKinds.Contains(defense.Kind))
                            missing.Add("보호막 소진과 함께 종료되는 방어 효과 미확인");
                    }
                    details.Add(defense.Source + ": " + defense.Kind
                        + (defense.RemainingPool.HasValue ? " 투영 보호막 잔량 " : " 투영 저항 ") + amount);
                }
            if (!completeImmunity && !energyOnly)
            {
                bool? physicalImmune = SupportedCombatRules.PhysicalImmunity(physicalImmunityForms, traits.Form, traits.Known);
                if (!physicalImmune.HasValue) missing.Add("물리 면역 판정에 필요한 무기 피해 형태 미확인");
                else if (physicalImmune.Value) { profile.Immunities.Add(DamageKind.Physical); details.Add("현재 무기 피해 형태에 물리 면역 적용"); }
            }
            if (profile.PhysicalPool.HasValue && profile.Reduction.TryGetValue(DamageKind.Physical, out int constantDr) && constantDr > 0
                && !(readEnergyPools && profile.PhysicalSequenceSources.All(source => source.Order >= 0)))
                PoolIssue("물리 보호막과 상시 DR의 처리 순서 미확인");
            if (profile.Hardness.Values.Distinct().Count() > 1 || profile.Hardness.Count > 0 && profile.HasConsumablePool)
                EffectAudit.Skip(null, null, "hardness", "MixedHardnessOrProtectionOrder", "partial");
            profile.Complete = missing.Count == 0;
            profile.EnergyPoolsComplete = profile.Complete && energySourcesRestrictedToType &&
                !unclassifiedConsumable && profile.EnergyPools.Count > 0;
            profile.UniformPhysicalSources = weapon != null && uniformPhysicalSources && physicalImmunityForms == 0 &&
                missing.All(poolIssues.Contains);
            profile.OrderedPhysicalSourcesKnown = weapon != null && independentPhysicalPools && missing.All(poolIssues.Contains) &&
                profile.PhysicalSequenceSources.All(source => source.Order >= 0);
            SupportedCombatRules.SetEnergyPoolOrder(profile, weapon != null && energySourcesRestrictedToType &&
                !unclassifiedConsumable && missing.All(poolIssues.Contains), dependentEnergyKinds);
            profile.PoolApproximationAllowed = missing.All(poolIssues.Contains)
                && (profile.PhysicalSequenceSources.Any(source => source.Remaining >= 0)
                    || profile.EnergySequenceSources.Values.Any(sources => sources.Any(source => source.Remaining >= 0)));
            profile.UnavailableReason = string.Join("; ", missing.Distinct());
            details.AddRange(missing.Select(s => "미확인: " + s));
            if (profile.Immunities.Count > 0)
                details.Add("적용 면역: " + string.Join(", ", profile.Immunities.OrderBy(k => k)));
            if (profile.Complete)
                details.Add("적용 최대값: " + (profile.Reduction.Count == 0 ? (profile.Immunities.Count == 0 ? "DR/저항 없음" : "DR/저항 없음 (면역은 별도 적용)") : string.Join(", ", profile.Reduction.Select(p => p.Key + " " + p.Value))));
            return profile;
        }
        static bool IndependentPool(EntityFact fact, object component)
            => CombatFields.Blueprint(fact) is BlueprintUnitFact blueprint &&
                blueprint.ComponentsArray.All(sibling => ReferenceEquals(sibling, component) || sibling is ContextRankConfig);
        static ClusteredAttackKind ClusteredKind(AddClusteredAttack.Type type)
            => type == AddClusteredAttack.Type.RangedWeapon ? ClusteredAttackKind.Ranged
                : type == AddClusteredAttack.Type.Unarmed ? ClusteredAttackKind.Unarmed : ClusteredAttackKind.None;

        static void Add(DefenseProfile profile, DamageKind kind, int amount, List<string> missing)
        { if (amount < 0 || amount > 1000000) missing.Add("음수/범위 밖 방어 값"); else SupportedCombatRules.AddReduction(profile, kind, amount); }
        // ItemEntity.IsEpic uses the sum of enchantment costs. Read the existing
        // manager list without populating RawFacts/GetAll during a hover.
        static int? EnchantmentCost(ItemEntityWeapon weapon)
        {
            var collection = CombatFields.Read(weapon, "m_Enchantments");
            if (collection == null) return 0;
            var manager = CombatFields.Read(collection, "<Manager>k__BackingField");
            if (!(CombatFields.Read(manager, "m_Facts") is IEnumerable facts)) return null;
            int sum = 0;
            foreach (var fact in facts)
                if (fact is Kingmaker.Blueprints.Items.Ecnchantments.ItemEnchantment enchantment)
                    sum = checked(sum + enchantment.Blueprint.EnchantmentCost);
            return sum;
        }
        static bool? PhysicalBypass(AddDamageResistancePhysical dr, ItemEntityWeapon weapon, WeaponTraits t, int? enchantmentCost)
        {
            var clauses = new List<bool?>();
            if (dr.BypassedByForm) clauses.Add(SupportedCombatRules.MaskBypass((int)dr.Form, t.Form, t.Known));
            if (dr.BypassedByMagic) clauses.Add(SupportedCombatRules.MagicBypass(t, dr.MinEnhancementBonus));
            if (dr.BypassedByMaterial)
            {
                clauses.Add(SupportedCombatRules.MaterialBypass((int)dr.Material, t.Materials, t.Enhancement,
                    (int)(PhysicalDamageMaterial.ColdIron | PhysicalDamageMaterial.Silver), (int)PhysicalDamageMaterial.Adamantite, t.Known));
            }
            if (dr.BypassedByAlignment) clauses.Add(SupportedCombatRules.AlignmentBypass((int)dr.Alignment, t.Alignment, t.EnhancementTotal, t.EnhancementTotalKnown));
            if (dr.BypassedByWeaponType) clauses.Add(weapon != null && CombatFields.Reference(CombatFields.Read(dr, "m_WeaponType"), weapon.Blueprint.Type));
            if (dr.BypassedByMeleeWeapon) clauses.Add(weapon?.Blueprint.IsMelee == true);
            if (dr.BypassedByEpic)
            {
                var fact = CombatFields.Read(dr, "m_CheckedFactMythic");
                bool ownerMatches = weapon?.Owner?.Unit != null && CombatFields.HasFact(weapon.Owner.Unit, fact);
                clauses.Add(SupportedCombatRules.EpicClause(dr.Or, weapon != null, enchantmentCost, ownerMatches));
            }
            if (dr.BypassedByReality)
                clauses.Add(t.Reality.HasValue ? SupportedCombatRules.MaskBypass((int)dr.Reality, t.Reality.Value, t.Known) : null);
            return SupportedCombatRules.Bypass(dr.Or, clauses);
        }
    }
}
