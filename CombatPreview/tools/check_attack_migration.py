"""Fail on reintroduced parallel readers or missing migration evidence."""
from pathlib import Path
import json
import re
from generate_rule_index import verify
from rule_coverage import evidence_paths

ROOT = Path(__file__).resolve().parents[1]


def check(root=ROOT):
    registry = json.loads((root / "rules/coverage.json").read_text(encoding="utf-8"))
    verify(root)
    sources = {p.name: p.read_text(encoding="utf-8") for p in (root / "src").rglob("*.cs")}
    if ("SupportedCombatRules.SetEnergyPoolOrder(profile," not in sources["AutomaticDefenseReader.cs"]
            or "defense.OrderedEnergyPoolKinds.Contains(entry.Key)" not in sources["BetaModel.cs"]
            or "input.DefenseForDamage" not in sources["WeaponHealthProjection.cs"]):
        raise ValueError("live energy order evidence must reach the selected weapon damage projection")
    if ("mark = TargetCombatReader.AdditionalWeaponDamage(actor, target, selected, full, input.OpeningAttackKnown, conditionalDamage, prepared)" not in sources["BetaRuntime.cs"]
            or ".WithMark(mark)" not in sources["BetaRuntime.cs"]
            or ".WithPreparedDamage(prepared)" not in sources["BetaRuntime.cs"]
            or "prepared.Add(component)" not in sources["TargetCombatReader.cs"]
            or "Damage = dice, DamageSourceBlueprintId" not in sources["TargetCombatReader.cs"]):
        raise ValueError("additional weapon damage and consumed mark must reach the real preview input")
    required = {"WeaponFocusParametrized", "DistanceAttackBonus", "DistanceDamageBonus"}
    entries = [r for r in registry["rules"] if r["component"] in required]
    if {r["component"] for r in entries} != required:
        raise ValueError("shared rule registration missing")
    for rule in registry["rules"]:
        if rule in entries and not {"weapon", "ray"}.issubset(rule["deliveries"]):
            raise ValueError("delivery evidence lost")
        for path in evidence_paths(rule):
            if not (root / path).is_file():
                raise ValueError("missing " + path)
        owner = Path(rule["reader"]).name
        if rule["status"] in ("partial", "supported"):
            reader = sources[owner]
            hooks = ("EffectAudit.Evaluate(", "EffectAudit.Decide(", '"' + rule["stage"] + '"')
            if any(hook not in reader for hook in hooks):
                raise ValueError(f"{owner}: missing audit stage or decision for {rule['stage']}")
        for name, source in sources.items():
            if name == "RegisteredStages.cs":
                continue
            # The old non-WotR branch of AttackChance is outside this build.
            if name == "AttackChance.cs":
                source = re.sub(r"#if WOTR\s+return AttackEffectReader.Active[^#]+#else[^#]+#endif", "", source)
            code = re.sub(r"//[^\n]*|/\*.*?\*/", "", source, flags=re.S)
            if name == "CompletedDamageTrace.cs":
                # Diagnostic field label only. Any other reference still fails.
                code = code.replace('Auto(decline, "AscendantElement")', '')
            if name == "PassiveSpellDiagnostics.cs":
                # Observe the completed skill rule's flag rather than recognizing the Blueprint handler.
                code = code.replace("skill.Take10ForSuccess", "")
            if name == "CompletedAttackEvidence.cs":
                code = code.replace("evt.CriticalConfirmationBonus", "")
            if name == "DryRun.cs":
                # Method inventory for the disabled dry-run patches.
                code = code.replace("typeof(ShareFavoredEnemies),", "").replace("typeof(AttackBonusAgainstFactOwner),", "").replace("typeof(AttackBonusConditional),", "")
            if name == "AttackChance.cs":
                # The completed game's roll exposes a scalar with the same name as the handler.
                code = code.replace("roll.CriticalConfirmationBonus", "")
                # Dormant DryRun buff helper. Keep the exception local to its existing references.
                code = code.replace("component as WeaponParametersDamageBonus", "")
                code = code.replace("static int DamageBonus(WeaponParametersDamageBonus c,", "")
                code = re.sub(r'AccessTools\.Field\(typeof\(WeaponParametersDamageBonus\), "m_(?:checkGripStyle|gripStyle)"\)', "", code)
            if name == "Compatibility.cs":
                code = re.sub(r'Field\(typeof\(WeaponParametersDamageBonus\)\.FullName, "m_(?:checkGripStyle|gripStyle)"\)', "", code)
            found = re.search(r"\b" + re.escape(rule["component"]) + r"\b", code)
            if bool(found) != (name == owner):
                raise ValueError(f"{name}: check ownership of {rule['component']}")
    for name, symbol in {"ReadOnlyCombatReader.cs": "AttackEffectReader.TryAttack(",
                         "SpellPreviewRuntime.cs": "AttackEffectReader.Active(",
                         "BetaRuntime.cs": "AttackEffectReader.Active("}.items():
        if symbol not in sources[name]:
            raise ValueError("missing shared path " + name)
    if "AttackEffectTests.Run();" not in (root / "tests/Program.cs").read_text():
        raise ValueError("shared tests disconnected")
    damage_bridges = {
        "BetaRuntime.cs": (
            r"\bvar projected\s*=\s*WeaponDamageProjection\.Completed\(actor,[^;]+;\s*"
            r"damageTrace = projected\.Trace;\s*estimatedDamage = [^;]+;\s*return SupportedCombatRules\.ProjectWeaponDamage\(parts, [^;]+, projected\.FirstComponent\);",
            r"\bvar projected\s*=\s*WeaponDamageProjection\.Completed\(actor,[^;]+;\s*"
            r"var completed = native\.ApplyProjected\([^;]+, projected\.WeaponStats, projected\.FirstComponent\)\s*\.WithDamageTrace\(projected\.Trace\);",
        ),
        "WeaponDamageProjection.cs": (r"\bbonus\s*=\s*WithDistance\(actor,", r"\bint firstComponent\s*=\s*WithDistance\(actor,", r"=> AttackEffectReader\.WeaponDamageBonus\(actor,"),
        "SpellDamagePreview.cs": (
            r"\bint extra\s*=\s*AttackEffectReader\.ApplyRayBonus\(caster, target, ref bonus, bonusSources\);",
            r"\bbonus\s*=\s*WeaponParameterDamageReader\.AddSpellDamage\(caster, DefenseReader\.Classify\(damage\.DamageType\),",
        ),
    }
    for name, bridges in damage_bridges.items():
        code = re.sub(r"//[^\n]*|/\*.*?\*/", "", sources[name], flags=re.S)
        if any(not re.search(bridge, code) for bridge in bridges):
            raise ValueError(f"{name}: missing distance damage formula bridge")
    weapon_code = sources["BetaRuntime.cs"]
    ability_bridges = (
        r"\bint bonus\s*=\s*WeaponDamageProjection\.Read\(unit, target, weapon, bab, modifiers\.Damage,",
        r"\bbonus\s*=\s*WeaponDamageProjection\.Read\(actor, target, weapon, bab, 0,",
    )
    if (any(not re.search(bridge, weapon_code) for bridge in ability_bridges)
            or re.search(r"StrengthDamage\(|WeaponDamageAbilityReader\.Add\(|WeaponGroupDamageReader\.Add\(", weapon_code)
            or not re.search(r"\bbonus\s*=\s*WeaponDamageAbilityReader\.Add\(actor,", sources["WeaponDamageProjection.cs"])
            or "bonus = WeaponParameterDamageReader.Add(actor, weapon, bab, twoHands, bonus, notes, trace);" not in sources["WeaponDamageProjection.cs"]
            or "WeaponParameterDamageReader.UseCompletedValue();" not in sources["WeaponDamageProjection.cs"]
            or "damage = WeaponParameterDamageReader.ProjectPending(" not in sources["ReadOnlyCombatReader.cs"]):
        raise ValueError("BetaRuntime.cs: missing damage ability formula bridge")
    group_bridges = {
        "ReadOnlyCombatReader.cs":
            r"WeaponGroupAttackReader\.Append\(unit, weapon\.Blueprint\.FighterGroup, typedAttack, activeTypedAttack,",
        "WeaponDamageProjection.cs":
            r"\bbonus\s*=\s*WeaponGroupDamageReader\.Add\(actor, weapon\.Blueprint\.FighterGroup, bonus,",
    }
    for name, bridge in group_bridges.items():
        code = re.sub(r"//[^\n]*|/\*.*?\*/", "", sources[name], flags=re.S)
        if not re.search(bridge, code):
            raise ValueError(f"{name}: missing weapon group formula bridge")
    if ('+ "|equipped:" + equipped.Stamp + "|hands:" + equipped.Hands(actor).Stamp' not in sources["BetaRuntime.cs"]
            or 'var equipped = EquippedEffectIndex.Read(actor);' not in sources["BetaRuntime.cs"]):
        raise ValueError("equipped effects or hand state missing from the observed attack cache stamp")
    for unit in ("actor", "unit"):
        if f'+ "|damage:" + WeaponGroupDamageReader.DamageStat({unit}).Stamp' not in sources["BetaRuntime.cs"]:
            raise ValueError("raw damage stat missing from the observed weapon cache stamp")
    if ("versusTarget.GetValueOrDefault() + favored.Damage" not in sources["BetaRuntime.cs"]
            or "stats.AttackWithWeapon == null ? FavoredEnemyReader.Read(actor, target).Damage : 0" not in sources["BetaRuntime.cs"]
            or "targetAttack += favored.Attack + enhancement" not in sources["BetaRuntime.cs"]
            or "null, ranged, targetNotes, projectileWeapon != null) + favored.Attack" not in sources["SpellPreviewRuntime.cs"]):
        raise ValueError("favored enemy attack or damage formula bridge missing")
    if ("AttackAbilityReader.TryApply(unit, weapon, fact, c, ref result.Ability," not in sources["ReadOnlyCombatReader.cs"]
            or "AttackAbilityReader.TryApply(actor, weapon, entry.Fact, entry.SourceBlueprintComponent, ref ability," not in sources["BetaRuntime.cs"]
            or "ab += ability;" not in sources["BetaRuntime.cs"]):
        raise ValueError("weapon attack ability not connected to the normal or fallback formula")
    for name in ("SpellDamagePreview.cs", "SpellSequenceProjection.cs", "SpellBranchPreview.cs", "OutgoingDamageReader.cs"):
        code = re.sub(r"//[^\n]*|/\*.*?\*/", "", sources[name], flags=re.S)
        if (not re.search(r"AutomaticDefenseReader\.ReadSpell\(caster,\s*target,", code)
                or (name == "SpellDamagePreview.cs" and "profile.EnergyBypassSources.TryGetValue(kind," not in code)
                or (name != "SpellDamagePreview.cs" and ".WithDefense(defense," not in code)):
            raise ValueError(f"{name}: spell defense path disconnected from caster or damage result")
    if ('DefenseReader.WriteSpellTraits(data, spellTraits);' not in sources["SpellDamagePreview.cs"]
            or 'DefenseReader.ReadSpellTraits(term);' not in sources["SpellSequenceProjection.cs"]
            or 'DefenseReader.SpellTraits(action.DamageType);' not in sources["SpellBranchPreview.cs"]
            or 'DefenseReader.SpellTraits(fall.DamageType);' not in sources["PitSpellPreview.cs"]
            or 'unenhancedPhysical: traits.EnhancementTotal <= 0' not in sources["AutomaticDefenseReader.cs"]
            or 'current, Math.Max(0, temporary), reduction, decline));' not in sources["PitSpellPreview.cs"]):
        raise ValueError("physical spell traits or decline missing before damage and HP display")
    if ("profile.PrimaryWeaponRealityMask = traits.RealityMask;" not in sources["AutomaticDefenseReader.cs"]
            or "IncomingWeaponPropertyReader.Apply(target, weapon, traits, details);" not in sources["AutomaticDefenseReader.cs"]
            or "OutgoingPhysicalPropertyReader.Apply(actor, target, weapon, traits, details, projected);" not in sources["AutomaticDefenseReader.cs"]
            or "OutgoingPhysicalPropertyReader.Apply(actor, target, null, traits, details, projected, weaponContextUnknown);" not in sources["AutomaticDefenseReader.cs"]
            or "profile.SpellPhysicalReality = traits.Reality;" not in sources["AutomaticDefenseReader.cs"]
            or "SupportedCombatRules.PhysicalPropertyDelivery(rule.AffectAnyPhysicalDamage," not in sources["OutgoingPhysicalPropertyReader.cs"]
            or "rule.AddAlignment ? (int)ReadAlignment(rule, actor) : 0, rule.AddReality ? (int)rule.Reality : 0" not in sources["OutgoingPhysicalPropertyReader.cs"]
            or "PhysicalBypass(physical, weapon, traits, enchantmentCost);" not in sources["AutomaticDefenseReader.cs"]
            or "SupportedCombatRules.MagicBypass(t, dr.MinEnhancementBonus)" not in sources["AutomaticDefenseReader.cs"]
            or 'SupportedCombatRules.ApplyPhysicalDamageProperties(traits, rule.AddMagic && !unknownEnhancement,' not in sources["IncomingWeaponPropertyReader.cs"]
            or "t.RealityMask |= (int)reality.Reality;" not in sources["ReadOnlyCombatReader.cs"]
            or "PrimaryWeaponDamage = i == 0" not in weapon_code
            or "term.PrimaryWeaponDamage ? defense.PrimaryWeaponRealityMask : 0" not in sources["MitigationMath.cs"]
            or "MitigationMath.DamageFactor(defense, term)" not in sources["WeaponHealthProjection.cs"]
            or "MitigationMath.DamageFactor(profile, term)" not in sources["MeanShieldApproximation.cs"]):
        raise ValueError("weapon damage component reality or decline missing from damage and HP calculation")
    penetration = sources["SpellPenetrationPreview.cs"]
    runtime = sources["SpellPreviewRuntime.cs"]
    sr_reader = sources["SpellResistanceReader.cs"]
    if (not re.search(r"NearbyTeamworkReader\.Read\(caster, teamwork\.Radius,[\s\S]*?value = decision\.Delta;", penetration)
            or "Value = value, Descriptor = (int)descriptor, Stacks = stacks" not in penetration
            or "return RuleBonusMath.Sum(modifiers);" not in penetration
            or "var srCheck = SpellResistanceReader.Roll(ability, caster, target, p.Level, threshold.Value, metadata," not in runtime
            or "int bonus = SpellPenetrationPreview.Bonus(caster, ability.Blueprint," not in sr_reader
            or "checked(casterLevel + effectiveBonus)" not in sr_reader
            or "rollModel.Resistance(penetration, threshold)" not in sr_reader):
        raise ValueError("teamwork penetration must reach the displayed resistance chance")
    panel = sources["SpellPreviewPanel.cs"]
    if ("SpellFailureReader.Append(ability, caster, target, metadata);" not in runtime
            or "SpellConcentrationReader.Append(ability, caster, selectedMeta, metadata, castD20);" not in runtime
            or "SpellConcentrationReader.Phase.Impeded" not in runtime
            or "SpellConcentrationReader.Phase.Ordinary" not in runtime
            or "commandMeta, metadata, castD20)" not in runtime
            or "ignoreFailure: cannotBlock" not in sources["SpellCastResistanceReader.cs"]
            or "CastingInterruptionReader.Append(ability, caster, selectedMeta, metadata, castD20);" not in runtime
            or "castD20?.PrepareDelivery();" not in runtime
            or "allowSingleRollCastAverage: singleDirectResistance" not in runtime
            or 'metadata["preDeliveryD20SeededProjectiles"] = true;' not in runtime
            or "ReadLaunchSlots(initialRolls" not in sources["SpellCriticalReader.cs"]
            or "InitialRemoved.OrderBy" not in sources["ProtectedSpellSequenceMath.cs"]
            or "AverageSingleRoll(rollModel" not in sr_reader
            or "AverageSingleRoll(model" not in sources["SpellResistanceSkillReader.cs"]
            or "SpellFoolCheckReader.Append(ability, caster, metadata, castD20);" not in runtime
            or "castD20.AdvanceSkill(model" not in sources["SpellResistanceSkillReader.cs"]
            or "attackSequence : null, successFact)" not in sources["SpellResistanceSkillReader.cs"]
            or "SpellCasterSaveReader.Append(ability, caster, metadata, castD20)" not in runtime
            or "DescribeSpellHealth(entry, Math.Max(0, temporaryHp), metadata, estimate);" not in panel
            or "SpellOutcomePresentation.Build(metadata, checkDetails, estimate.KnownCastPass, estimate.CastPass.HasValue);" not in panel
            or not re.search(r"HealthProjectionSelection\.SpellDisplay\(metadata,[^;]+estimate,", panel)):
        raise ValueError("cast checks must reach damage, health and outcome presentation")
    delivery_bridges = ("SpellProjectileDamageDelivery.LaunchesAtGridPoint(projectile)",
                        "projectileGate == ProjectileAttackGate.UnitRoll",
                        "projectileGate != ProjectileAttackGate.NoRoll",
                        "TargetCombatReader.Armor(caster, attackTarget, ranged, delivery.Touch, targetNotes)",
                        "delivery.Estimate(rollModel, ab, ac.Value, GameRules.AlwaysChance(caster), miss,",
                        "touch || projectileRoll, damageSaves,",
                        "true, damageSaves, false, out _);",
                        "linked: component is not AbilityEffectRunAction",
                        "if (save != null && linked)")
    if any(bridge not in runtime for bridge in delivery_bridges):
        raise ValueError("projectile delivery must reach armor selection and displayed probability")
    archer_bridges = ("SpellProjectileDamageDelivery.ArcherMainWeapon(caster)",
                      "SpellAttackDelivery.ArcherBlast(rollWeapon.AttackType, attackType.Value)",
                      "BetaReader.ReadWeaponAttack(caster, attackTarget, equippedProjectile, false, delivery, forcedAttribute)",
                      "ab = checked(weaponAttack.Bab + weaponAttack.Modifiers.Ability + weaponAttack.Extra);",
                      "ac = weaponAttack.Armor;")
    if any(bridge not in runtime for bridge in archer_bridges):
        raise ValueError("Archer Blast must use the selected weapon and delivery armor")
    if ("hit.HasValue && canReadProjectile && !touch" not in runtime
            or "projectileCritical = SpellCriticalReader.Read(caster, attackTarget," not in runtime):
        raise ValueError("supported projectile attacks must compute their own critical model")
    if ("var deliveryPlan = SpellDamagePreview.ReadDelivery(components, casterLevel, previewMeta, caster, damageRankBonus, rankSnapshot?.Values);" not in runtime
            or "bool matchingSimpleDelivery = deliveryPlan.MatchesSimple(projectile);" not in runtime
            or "bool singleDelivery = matchingSimpleDelivery && deliveryPlan.Count == 1;" not in runtime
            or not re.search(r"SpellAttackDelivery\.RetainSingleProjectileHit\(check, rollModel,\s*"
                             r"canReadProjectile && !touch && !Kingmaker\.Armies\.TacticalCombat\.TacticalCombatHelper\.IsActive && singleDelivery,\s*"
                             r"separateRollOwners: directAttackResistanceDelivery\);", runtime)
            or "simpleFact && D20RollLifecycle.Consumes(modifier)" not in sources["ActiveD20Reader.cs"]
            or "&& matchingSimpleDelivery && deliveryPlan.Count > 1" not in runtime
            or "orderedDamageActions = vulnerabilityRule != null" not in runtime
            or "vulnerabilityRule != null && !otherCheckConsumes && stableAttack" not in runtime
            or "saveCheck.RepeatedSave = D20SaveSequence.ReadRepeated(" not in runtime
            or "model.PredictedSaveFailure(bonus, dc, persistent)" not in sources["ActiveD20Reader.cs"]
            or "firstRolls.TracksSaveConsumption || secondRolls.TracksSaveConsumption" not in sources["SpellLethalPreview.cs"]
            or "D20SaveSequence.Split(model, bonus, dc, persistent, input.SaveHistory" not in sources["SpellBranchPreview.cs"]
            or "source.Rule == RuleType.SavingThrow" not in sources["ActiveD20Reader.cs"]
            or "repeatedSave.ByRemoved[state.Key.RemovedSaves]" not in sources["ProtectedSpellSequenceMath.cs"]
            or "repeatedResistance.ByRemoved[removed]" not in sources["ProtectedSpellSequenceMath.cs"]
            or "trackRepeated: orderedDamageDelivery" not in runtime
            or "conditions.Project(packets, count, vulnerabilityTransition.Failure, hp, temporaryHp," not in sources["SpellSequenceProjection.cs"]
            or "|| components.OfType<AbilityEffectRunAction>().All(run => run.Actions?.Actions?.All(action =>" not in runtime
            or "rayAttack: category == \"Ray\", deliveryPlan: deliveryPlan);" not in runtime
            or "var deliveryModel = deliveryPlan ?? ReadDelivery(" not in sources["SpellDamagePreview.cs"]
            or "int? count = deliveryModel.Count;" not in sources["SpellDamagePreview.cs"]
            or "trackSingleConsumption: trackedSingle" not in runtime
            or "rollModel.ConsumesEffect && projectile != null && !trackedSingle" not in runtime
            or "Rerolls = rule.Replace ? 0 : rule.RollsAmount" not in sources["ActiveD20Reader.cs"]
            or "rolls.SingleProjectileCriticalGivenHit(" not in sources["SpellCriticalReader.cs"]
            or "o.ConsumedMask != 0" not in sources["ProjectileRerollSequence.cs"]):
        raise ValueError("single projectile rerolls must reach both hit and confirmation without duplicate consumption")
    if ('saveCheck.SaveBaseDc = p.DC;' not in runtime
            or "saveCheck.RepeatedSave = D20SaveSequence.ReadRepeated(rollModel, bonus, dc," not in runtime
            or 'branch.SaveDc = root?.Threshold;' not in sources["SpellBranchPreview.cs"]
            or 'projectedDc = SpellSaveDcReader.Effective(projectedDc, eventDcModifier.Value);' not in sources["SpellBranchPreview.cs"]
            or 'SpellSaveDcReader.Modifier(effect.Fact?.MaybeContext?.MaybeCaster, type)' not in sources["SpellCasterSaveReader.cs"]):
        raise ValueError("event save DC must reach repeated, inherited, and fact-source saving throws")
    if ("var result = new EffectScan { Stages = SpellSaveStages.Read(components) };" not in runtime
            or "check.IsEntrySave = entry;" not in runtime
            or "checks.FirstOrDefault(check => check.IsEntrySave)" not in sources["SpellBranchPreview.cs"]
            or "saves.Count > 1" not in sources["SpellDamageConditions.cs"]
            or "!matching[0].SaveTypeMayRepeat" not in sources["PassiveSpellDiagnostics.cs"]):
        raise ValueError("the entry save and same-type follow-ups must keep distinct gates and diagnostic associations")
    if ("conditions.Rerolls = orderedRerolls;" not in runtime
            or "var orderedRerolls = otherCheckConsumes ? null : projectileCritical?.Rerolls;" not in runtime
            or 'metadata["projectileMeanHit"] = meanHit;' not in sources["SpellSequenceProjection.cs"]
            or "Advance(branch.Spent, 1)" not in sources["ProtectedSpellSequenceMath.cs"]
            or "rerolls.ByRemoved[state.Key.RemovedAttacks]" not in sources["ProtectedSpellSequenceMath.cs"]
            or "trackIndependentFacts: trackIndependentFacts" not in runtime
            or "projectile.DelayBetweenProjectiles == 0" not in runtime
            or "attackSequence.CanIgnoreLaunchImpactInterleaving(srCheck.RepeatedResistance)" not in runtime
            or "if (!Advance(shot, state.Key.RemovedAttacks)) return null;" not in sources["ProtectedSpellSequenceMath.cs"]
            or "outcome.AgainstImages(key.Images, out double reserved)" not in sources["ProtectedSpellSequenceMath.cs"]
            or "shot.AgainstImages(launchBeforeResistance ? 0 : state.Key.Images, out double consumed)" not in sources["ProtectedSpellSequenceMath.cs"]
            or "trackedRerolls || trackedResistance ? gateEvidence.MeanTrackedHit" not in sources["SpellSequenceProjection.cs"]
            or "conditions.ProjectApproximation(packets, count, hp, temporaryHp" not in sources["SpellSequenceProjection.cs"]):
        raise ValueError("the next projectile must use the consumed reroll state from the prior attack")
    critical_reader = sources["SpellCriticalReader.cs"]
    if ("new AttackRollProjection(row.AB, row.AC, input.AlwaysChance)" not in sources["BetaModel.cs"]
            or "attack.Evaluate(outcomes, threatEdge)" not in sources["BetaModel.cs"]
            or "attack.Evaluate(outcomes, 21)" not in sources["SpellAttackDelivery.cs"]
            or "attackOutcomes: attackOutcomes" not in runtime
            or "attackCheck.MirrorNearMiss = attackCheck.NearMissBeforeImages;" not in runtime
            or "critical.FortificationChance, attackOutcomes);" not in critical_reader):
        raise ValueError("weapon and projectile hit, threat and near miss must use the common attack distribution")
    if ("critical.ThreatsAllowed = CriticalConfirmationReader.ThreatsAllowed(caster, target, out critical.ImmunityBypassed);" not in critical_reader
            or "critical.ThreatsAllowed.Value ? critical.Edge : 21" not in critical_reader
            or "!effectiveImmunity || projectileCritical?.ThreatsAllowed == false ? conditions.Rerolls : null" not in sources["SpellSequenceProjection.cs"]
            or "criticalImmune && projectileCritical?.BypassesImmunity(target) != true" not in sources["SpellBranchPreview.cs"]):
        raise ValueError("critical threat immunity and bypass must reach projectile confirmation and damage")
    if ("var allowed = CriticalConfirmationReader.ThreatsAllowed(actor, target, out bool bypassed);" not in sources["AutomaticDefenseReader.cs"]
            or "profile.CriticalImmunityBypassed = true;" not in sources["AutomaticDefenseReader.cs"]
            or "bool suppressThreats = defense?.SuppressesWeaponCriticalThreats == true;" not in sources["BetaModel.cs"]
            or "int edge = suppressThreats ? 21 : threatEdge;" not in sources["BetaModel.cs"]
            or "trackedAttack = transition.Marginal(ref remaining);" not in sources["BetaModel.cs"]
            or "defense?.BlocksCriticalDamage == true" not in sources["MitigationMath.cs"]):
        raise ValueError("weapon immunity bypass must reach confirmation, reroll consumption and damage")
    if ("var unconditioned = row.BeforeImages.Value;" not in sources["WeaponHealthProjection.cs"]
            or "unconditioned.AgainstImages(images, out double imageRemoved)" not in sources["WeaponHealthProjection.cs"]
            or "attack.AgainstImages(left, out double consume)" not in sources["SpellSequenceMath.cs"]
            or "independentAttack.AgainstImages(state.Key.Images" not in sources["ProtectedSpellSequenceMath.cs"]):
        raise ValueError("ordinary weapon and spell damage must use the same mirror image transition")
    if ("state.AdvanceAllMiss(row.RerollTransition," not in sources["WeaponHealthProjection.cs"]
            or "out weaponHealthDistributionBasis, firstHit" not in sources["PreviewPanel.cs"]
            or "out _, out _, firstHit" not in sources["WeaponActionPreview.cs"]):
        raise ValueError("the first-body-hit projection must reach displayed damage and exact HP")
    if ("row.RerollTransition = transition;" not in sources["BetaModel.cs"]
            or "trackedReroll ? RerollWeaponHealthDistribution(" not in sources["BetaModel.cs"]
            or "orderedDefense ? OrderedPhysicalHealthDistribution(" not in sources["BetaModel.cs"]
            or "afterRoll.RemovedAttacks = removedAttacks;" not in sources["WeaponHealthProjection.cs"]
            or "active.Spent, onHit, onCrit, cap, ref work" not in sources["WeaponHealthProjection.cs"]
            or "InterleavedRows(attacks) ?? attacks.SelectMany" not in sources["WeaponHealthProjection.cs"]
            or "BetaModel.WeaponAllMissProbability(attacks)" not in sources["BetaModel.cs"]
            or "state.AdvanceAllMiss(row.RerollTransition," not in sources["WeaponHealthProjection.cs"]
            or "images.Apply(transition)" not in sources["BetaModel.cs"]
            or "outcome.AgainstImages(" not in sources["WeaponHealthProjection.cs"]):
        raise ValueError("weapon reroll transitions must reach ordered health projection")
    if ("profile.CriticalDamageRule = GameRules.CriticalDamageFor(target);" not in sources["AutomaticDefenseReader.cs"]
            or "factor, defense.CriticalDamageRule);" not in sources["MitigationMath.cs"]
            or "critical = SpellDamageMath.PhysicalAbsorption(physical, multiplier, perHit, physicalFactor, mode);" not in sources["MitigationMath.cs"]
            or "CriticalDamageRule = defense.CriticalDamageRule;" not in sources["SpellSequenceMath.cs"]
            or "CriticalBonusMultiplier(Multiplier, Bonus, CriticalDamageRule)" not in sources["SpellSequenceMath.cs"]
            or "Add(part.CriticalDamageRule);" not in sources["ProtectedSpellSequenceMath.cs"]):
        raise ValueError("difficulty critical dice and flat bonus rule must reach weapon, spell and protection projections")
    for path in ("SpellSequenceProjection.cs", "SpellBranchPreview.cs"):
        if ('Multiplier = Equals(term["canCritical"], true) ? directMultiplier : 1,' not in sources[path]
                or "directMultiplier = SpellCriticalMultiplierReader.Read(caster, ability, projectileCritical);" not in sources[path]
                or "projectileCritical?.Critical ?? 0;" not in sources[path]):
            raise ValueError("projectile critical damage must reach " + path)
    if ("damageBeforeResistance: weaponDamageOnTarget != null" not in runtime
            or "damageRows, ability, preSpellWeapon," not in runtime
            or "vulnerabilityTransition: vulnerabilityTransition);" not in runtime
            or "critical, rerolls, projectedVulnerability, vulnerabilityTransition.RepeatedSave);" not in sources["SpellSequenceProjection.cs"]
            or not re.search(r"var weaponDamage = ProjectileWeaponDamageReader\.Read\(caster, target, preSpellWeapon\);\s*int beforeResistance = weaponDamage\.Prepend\(parts, notes, ref poolOnlyIncomplete\)", sources["SpellSequenceProjection.cs"])
            or "projectileCritical, weaponDamageOnTarget, deliveryContext);" not in runtime
            or "var weaponDamage = ProjectileWeaponDamageReader.Read(caster, target, preSpellWeapon);" not in sources["SpellBranchPreview.cs"]
            or "var (gate, resistedWithWeapon) = weaponDamage.Delivery(hit, pass.Value);" not in sources["SpellBranchPreview.cs"]
            or "int weaponCount = weaponDamage.Prepend(parts, formulas, ref poolOnlyIncomplete);" not in sources["SpellBranchPreview.cs"]
            or "BeforeSpellResistance = true" not in sources["ProjectileWeaponDamageReader.cs"]
            or "preSpellWeaponIncluded" not in sources["SpellDisplayEstimate.cs"]
            or "preSpellWeaponIncluded" not in sources["HealthProjectionSelection.cs"]):
        raise ValueError("equipped projectile damage must reach damage and health before spell resistance")
    for path, count in (("SpellSequenceProjection.cs", "beforeResistance"), ("SpellBranchPreview.cs", "weaponCount")):
        if (f"weaponDamage.CoverageIncomplete({count})" not in sources[path]
                or '"preSpellWeaponDamageIncomplete"' not in sources[path]):
            raise ValueError("omitted projectile weapon damage must reach projection coverage in " + path)
    if ("SpellDeliveryContext.DirectProjectile(components, projectile," not in runtime
            or "var attackTarget = deliveryContext.AttackTarget(target, aimedAreaUnit);" not in runtime
            or "var weaponDamageOnTarget = deliveryContext.AppliesWeaponDamageTo(target, aimedAreaUnit) ? equippedProjectile : null;" not in runtime
            or "ObservedAttack(ability, caster, attackTarget, delivery," not in runtime
            or "AttackConcealment.MirrorImages(caster, attackTarget)" not in runtime
            or "SpellResistanceReader.Roll(ability, caster, target," not in runtime
            or "ReferenceEquals(target, cursorTarget), aimedAreaUnit, impactTargets?.Contains(target));" not in panel
            or "bool? value = delivery.Read(condition);" not in runtime
            or "delivery, branch == null ? (Func<AbilitySharedValue, int?>)null : slot => ReadShared(branch, slot));" not in sources["SpellBranchPreview.cs"]):
        raise ValueError("the selected projectile delivery must reach the action-tree condition reader")
    if ("SpellImpactArea.ReadTargets(impactArea, aimedAreaUnit)" not in panel
            or "GameHelper.GetTargetsAround(aimed.EyePosition, selector.AoERadius, checkLOS: true, includeDead: includeDead)" not in sources["SpellImpactArea.cs"]
            or "previewMeta.Value & Metamagic.Selective" not in runtime
            or 'Check("sr", "SpellResistance", "TargetExcluded", "ImpactAreaTargetExcluded", 0)' not in runtime):
        raise ValueError("an impact spell's live area and targeting rules must reach its effect gate")
    blocked = runtime.split("var spellBlock = SpellEffectBlocks.FromCheck(", 1)[-1].split("var scan = ScanEffects(components);", 1)[0]
    if (".AppendBlockedSpell(metadata, blocked, weaponHit, hp, temporaryHp, singleDelivery);" not in blocked
            or not runtime.index("attackCheck.Probability *= AttackOutcome.BodyShare(images);")
            < runtime.index("double? weaponHit = weaponDamageOnTarget != null && singleDelivery")
            < runtime.index(".AppendBlockedSpell(metadata, blocked, weaponHit, hp, temporaryHp, singleDelivery);")
            < runtime.index("var nestedSaves = new List<Dictionary<string, object>>();")):
        raise ValueError("resolved weapon hit must reach the blocked-effect projection before spell-only early returns")
    if not re.search(r"SpellBranchPreview\.Append\(ability, caster, target, components, checks, metadata, stages,[\s\S]*?"
                     r"projectileCritical, weaponDamageOnTarget, deliveryContext\);\s*"
                     r"if \(weaponHit.HasValue &&\s*"
                     r"BetaReader\.ReadHealth\(target, out long fallbackHp, out _, out int fallbackTemporaryHp\)\)\s*"
                     r"ProjectileWeaponDamageReader\.AppendKnownFallback\(metadata, caster, target, weaponDamageOnTarget,\s*"
                     r"singleDelivery, weaponHit, fallbackHp, fallbackTemporaryHp\);", runtime):
        raise ValueError("known weapon damage must reach the fallback after both spell projections")
    describe = runtime.split("internal static List<string> Describe(", 1)[1]
    before_composite = describe.split("if (ability.MagicHackData != null)", 1)[0]
    cast_readers = ("SpellCastResistanceReader", "CastingInterruptionReader", "SpellCasterSaveReader",
                    "SpellConcentrationReader", "SpellFailureReader", "SpellFoolCheckReader")
    if any(reader + ".Append(" not in before_composite for reader in cast_readers):
        raise ValueError("common cast checks must reach composite spells before their early return")
    parameters = sources["SpellParameterReader.cs"]
    if ("BlueprintSpellParameterReader.TryRead(calculator, caster, out var stat, out calculatorLevel, out calculatorSpellLevel, out calculatorAttribute)" not in parameters
            or "calculatorLevel ?? nativeBaseLevel" not in parameters
            or "ability.OverrideSpellLevel : calculatorSpellLevel" not in parameters):
        raise ValueError("blueprint parameters must reach independent spell calculations")
    if ("UnitContextValueReader.Read(effect.ContextDC, effect.Caster)" not in sources["SpellCasterSaveReader.cs"]
            or "UnitContextValueReader.Read(impediment.ContextDC, caster)" not in sources["SpellConcentrationReader.cs"]):
        raise ValueError("dynamic casting DCs must read the unit selected by the game")
    damage = sources["SpellDamagePreview.cs"]
    if ("UnitContextValueReader.Read(value, liveCasterKnown ? caster : null, target)" not in damage
            or "var valueTarget = term.SameTarget ? target : null;" not in damage
            or "sameTarget && PreservesTarget(action)" not in damage
            or "sameTarget && SpellDamagePreview.PreservesTarget(action)" not in runtime
            or "Walk(actions.GetValue(component) as ActionList, true, false," not in damage
            or "FormulaStale = staleFormula" not in sources["SpellBranchPreview.cs"]
            or "if (effect.FormulaStale)" not in sources["SpellBranchPreview.cs"]
            or "UnitContextValueReader.ReadProjected(save.CustomDC, projectedDc," not in sources["SpellBranchPreview.cs"]
            or "effect.ProjectedDice ?? term[" not in sources["SpellBranchPreview.cs"]
            or "effect.ProjectedBonus ?? term[" not in sources["SpellBranchPreview.cs"]
            or "termRanks, target: valueTarget, liveCasterKnown: term.SameTarget);" not in damage
            or "sameTarget ? target : null, sameTarget, stages);" not in runtime
            or "target: target, liveCasterKnown: sameTarget);" not in damage):
        raise ValueError("damage and save values must use the action's known target scope")
    if ("=> SpellDamagePreview.SaveDcValue(" not in runtime
            or "stages?.PreservesInitialSharedValue(value.ValueShared) != true" not in damage
            or "SpellSharedValueReader.Read(slot," not in damage
            or "ReadShared(input, save.CustomDC.ValueShared)" not in sources["SpellBranchPreview.cs"]
            or "input.Shared.Apply(change," not in sources["SpellBranchPreview.cs"]
            or "SpellDeliveryContext.DirectArea(new Kingmaker.Utility.TargetWrapper(aimedAreaUnit)" not in runtime):
        raise ValueError("nested save DCs must use the verified context initializer without replacing later writes")
    if ("state.FactRank(factReference, liveRank)" not in sources["UnitContextValueReader.cs"]
            or "ledger.TotalRankAfter(definition.Key, liveRank)" not in sources["ProjectedEffectState.cs"]):
        raise ValueError("projected fact rank must reach action damage and saving throws")
    reader = sources["AutomaticDefenseReader.cs"]
    if ("=> Read(caster, target, null, traits, out notes," not in reader
            or "EnergyBypassReader.Read(actor)" not in reader
            or any(bridge not in reader for bridge in ("energyBypass.TryBypass(profile, kind,",
                "energyBypass.TryBypass(profile, energyKind,", "energyBypass.TryBypass(profile, defense.Kind,"))):
        raise ValueError("AutomaticDefenseReader.cs: typed energy bypass bridge missing")
    branch = sources["SpellBranchPreview.cs"]
    if ("input.Shared.Read(damage.PreRolledSharedValue)" not in branch
            or branch.index("input.Shared.Read(damage.PreRolledSharedValue)") > branch.index("input.Shared.Write(damage.ResultSharedValue, null)")
            or "SpellBranchMath.UsePreRolled(part, effect.PreRolledBase.Value);" not in branch
            or "part.SharedDamage = effect.SharedDamage;" not in branch
            or "!first.ReadRolls(out var rolls)" not in sources["SpellSequenceMath.cs"]
            or "!first.ReadRolls(out var rolls)" not in sources["ProtectedSpellSequenceMath.cs"]):
        raise ValueError("branch damage must snapshot its shared roll before writes and pass it to the damage packet")
    if ("int? pool = ReadValue(energy.Pool);" not in sources["ProjectedEnergyDefense.cs"]
            or "definition.Source, definition.Order, entry.Rank, definition.RemainingPool" not in sources["ProjectedEffectState.cs"]
            or not re.search(r"DefenseState = input.State.EnergyDefensesChanged \|\| input.State.EnergyVulnerabilityChanged"
                             r"\s*\? input.State.Copy\(\) : null", branch)
            or "Vulnerability = vulnerability," not in branch
            or "SpellEnergyScalingReader.VulnerabilityAt(action.DamageType, target, effect.DefenseState)" not in branch
            or "rider.Vulnerability = scale.Value;" not in sources["OutgoingDamageReader.cs"]
            or "SpellEnergyScalingReader.VulnerabilityAt(damage.DamageType, target, snapshot)" not in sources["OutgoingDamageReader.cs"]
            or "input.State.RecordDamageAgainstProtection(mayHaveDamageRiders.Value" not in branch
            or ".Add(part, effect.DefenseState);" not in branch
            or "packetDefenses.TryGetValue(primary, out var snapshot)" not in branch
            or "defenseAtPacket?.Invoke(primary)" not in sources["OutgoingDamageReader.cs"]
            or "rider.WithDefense(defense, ghostDamage," not in sources["OutgoingDamageReader.cs"]
            or "AttackEffectRules.MatchesDamageAbility(" not in sources["OutgoingDamageReader.cs"]
            or "UnmodeledActionsAfterDirectDamage" not in sources["OutgoingDamageReader.cs"]
            or "projected: effect.DefenseState" not in branch
            or "projected?.DefenseSourceRemoved(fact)" not in reader
            or not re.search(r"foreach \(var defense in projected\.AddedDefenses\(\)\).*?"
                             r"SupportedCombatRules\.AddEnergyImmunity\(profile, defense.Kind\);.*?"
                             r"SupportedCombatRules\.AddEnergyResistance\(profile, defense.Kind, amount, defense.Order, defense.RemainingPool\);", reader, re.S)
            or "part.WithDefense(defense, DefenseReader.IsGhostDamage(action.DamageType)," not in branch
            or "DefenseReader.GhostPacket(action.DamageType, defense, kind," not in branch
            or 'WithDefense(defense, Equals(term["ghostDamage"], true),' not in sources["SpellSequenceProjection.cs"]
            or 'DefenseReader.GhostPacket(term, defense, kind,' not in sources["SpellSequenceProjection.cs"]
            or 'SupportedCombatRules.SpellDamageDecline(profile, kind, ghostDamage, ghostPacket)' not in sources["SpellDamagePreview.cs"]
            or 'IncorporealDifficultyFactor(target.IsPlayersEnemy,' not in reader
            or 'defenseFactor = SupportedCombatRules.SpellDamageDecline(defense, Kind, ghostDamage, ghostPacket);' not in sources["SpellSequenceMath.cs"]
            or "SpellBranchMath.Damage(parts.ToArray(), hp, temp, critical," not in branch
            or "var projection = SpellBranchMath.Projection(expected," not in branch
            or 'metadata["branchPreview"] = projection;' not in branch):
        raise ValueError("projected energy defenses must reach each branch damage event")


if __name__ == "__main__":
    check()
    print("PASS: shared rule ownership and registration")
