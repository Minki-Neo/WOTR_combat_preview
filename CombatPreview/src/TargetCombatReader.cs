using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.Blueprints;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.UnitLogic.FactLogic;
using Kingmaker.Blueprints.Items.Weapons;
using Kingmaker.Blueprints.Items.Ecnchantments;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;
using Kingmaker.Items;
using Kingmaker.Designers.EventConditionActionSystem.Actions;
using Kingmaker.UnitLogic.Mechanics.Actions;
using Kingmaker.UnitLogic.Buffs.Blueprints;
using Kingmaker.RuleSystem;
using Kingmaker.UnitLogic.Mechanics.Components;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    // Mirrors the supported game's target-specific rule arithmetic. The predicted
    // engager set is local: never add engagements or dispatch preview rule events.
    internal static class TargetCombatReader
    {
        static void EnchantedDamage(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon, bool fullAttack,
            bool openingKnown, List<DamageComponentSnapshot> prepared, List<string> unresolved)
        {
            foreach (var fact in ActiveCombatReader.Enchantments(weapon))
            foreach (var runtime in fact.Components)
            {
                if (!runtime.IsSubscribedOnEventBus) continue;
                if (runtime.SourceBlueprintComponent is AdditionalDiceOnAttack extraDice)
                {
                    AppendAttackDice(extraDice, runtime, actor, target, weapon, fullAttack, openingKnown, prepared, unresolved);
                    continue;
                }
                if (!(runtime.SourceBlueprintComponent is WeaponConditionalDamageDice rule)) continue;
                if (rule.IsBane && SuppressesBane(weapon)) continue;
                bool? applies = SpellPreviewRuntime.ReadSaveCondition(rule.Conditions, rule.CheckWielder ? actor : target, ActiveCombatReader.EnchantmentCaster(fact));
                if (applies == false) continue;
                var damage = rule.Damage;
                var kind = DefenseReader.Classify(damage?.TypeDescription);
                if (applies != true || damage?.EvaluatedBonus != null || kind == DamageKind.Unknown)
                { unresolved.Add(CombatFields.Label(fact) + (applies == null ? " (대상 조건)" : " (피해식)")); continue; }
                var dice = damage.ModifiedDiceFormula;
                var term = new DamageTerm(dice.Rolls, Math.Max(1, dice.Dice.Sides()), damage.Bonus, false) {
                    Kind = kind, IgnoreReduction = damage.IgnoreReduction, IgnoreImmunities = damage.IgnoreImmunities };
                if (ReferenceEquals(damage.SourceFact, fact)) WeaponEnchantmentDefense.Apply(fact, term);
                prepared.Add(new DamageComponentSnapshot(term, false, null, null, EffectAudit.TracedSource(fact)));
            }
        }

        internal static int ProjectEnhancement(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon,
            WeaponTraits traits, bool includeWielder)
        {
            int before = traits.ExtraEnhancement;
            foreach (var fact in ActiveCombatReader.Enchantments(weapon))
            foreach (var runtime in fact.Components)
            {
                if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is WeaponConditionalEnhancementBonus rule)
                    || rule.CheckWielder && !includeWielder || rule.IsBane && SuppressesBane(weapon)) continue;
                bool? applies = SpellPreviewRuntime.ReadSaveCondition(rule.Conditions, rule.CheckWielder ? actor : target, ActiveCombatReader.EnchantmentCaster(fact));
                if (applies != true)
                {
                    if (!applies.HasValue) traits.Notes.Add("조건부 강화 판정 미확인 · " + CombatFields.Label(fact));
                    continue;
                }
                traits.ExtraEnhancement = Math.Max(traits.ExtraEnhancement, rule.EnhancementBonus);
                traits.EnhancementTotal += rule.EnhancementBonus;
                traits.Notes.Add(CombatFields.Label(fact) + " · 조건부 강화 +" + rule.EnhancementBonus);
            }
            int delta = traits.ExtraEnhancement - before;
            traits.Enhancement += delta;
            return delta;
        }

        internal static bool SuppressesBane(ItemEntityWeapon weapon) => ActiveCombatReader.Enchantments(weapon)
            .Any(fact => fact.GetComponent<Kingmaker.Designers.Mechanics.WeaponEnchants.SuppressBane>() != null);

        // RulePrepareDamage appends these components after the weapon-stat packet is created.
        // A null reason means either a known exclusion or an appended component.
        static string ReadAttackDice(AdditionalDiceOnAttack rule, Kingmaker.EntitySystem.EntityFact fact,
            UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon, bool? fullAttack, bool openingKnown,
            EntityFactComponent runtime, out DamageComponentSnapshot component)
        {
            component = null;
            if (rule.AttackType == AdditionalDiceOnAttack.WeaponOptions.OnlyNonWeaponAttacks
                || rule.OnlyOnFullAttack && fullAttack == false
                || actor.Get<UnitPartDisableBonusForDamage>()?.DisableAdditionalDice == true)
                return null;
            var reference = CombatFields.Read(rule, "m_WeaponType");
            bool filtersType = CombatFields.ReferenceGuid(reference).HasValue;
            bool filtersWeapon = filtersType || rule.CheckWeaponCategory || rule.CheckWeaponGroup
                || rule.CheckWeaponRangeType || rule.AllNaturalAndUnarmed;
            if (weapon != null && filtersWeapon)
            {
                if (!BetaReader.WeaponTypeReady(weapon)) return "AttackDiceWeaponTypeUnavailable";
                var blueprint = weapon.Blueprint;
                if (rule.CheckWeaponCategory && rule.Category != blueprint.Category
                    || rule.CheckWeaponGroup && !blueprint.FighterGroup.Contains(rule.Group)
                    || rule.CheckWeaponRangeType && !rule.RangeType.IsSuitableWeapon(weapon)
                    || rule.AllNaturalAndUnarmed && !(blueprint.Type.IsNatural || blueprint.Type.IsUnarmed))
                    return null;
                if (filtersType && !CombatFields.Reference(reference, blueprint.Type)) return null;
            }
            else if (filtersWeapon) return "WeaponFilterOnSharedMark";

            if (rule.CriticalHit && rule.NotCriticalHit) return null;
            if ((!rule.OnHit && !rule.CriticalHit && !rule.OnlyOnFirstHit) || rule.OnlyOnFullAttack && !fullAttack.HasValue
                || rule.OnAttackOfOpportunity || rule.OnlySneakAttack || rule.NotSneakAttack
                || rule.ReduceHPToZero || rule.CheckDistance || rule.DuelistWeapon || rule.NotExtraAttack || rule.OnCharge)
                return "AttackDiceTriggerCondition";
            int cycleThreshold = 0, cycleRank = 0;
            if (rule.InitiatorConditions?.Conditions?.Length > 0 || rule.TargetConditions?.Conditions?.Length > 0)
            {
                // The projected ordinary weapon packet targets the unit selected in
                // the preview. Shared marks do not supply a separate delivery context.
                if (weapon == null) return "AttackDiceSharedMarkConditions";
                // The enchantment context getter can throw outside a game event.
                var caster = fact is ItemEnchantment ? ActiveCombatReader.EnchantmentCaster(fact) : fact.MaybeContext?.MaybeCaster;
                var initiatorMatches = WeaponDamageConditions.Evaluate(rule.InitiatorConditions, actor, caster);
                if (initiatorMatches == false) return null;
                bool cyclic = fullAttack == true && openingKnown && TryReadHitCycle(rule, fact, target, out cycleThreshold, out cycleRank);
                var targetMatches = cyclic ? true
                    : WeaponDamageConditions.Evaluate(rule.TargetConditions, target, caster, allowRankSnapshot: fullAttack == false);
                if (targetMatches == false) return null;
                if (initiatorMatches == null || targetMatches == null) return "AttackDiceContextCondition";
            }
            if (CombatFields.Bool(rule, "m_RandomizeDamage") || CombatFields.Bool(rule, "m_UseWeaponDice") || rule.MainDamageTypeUse)
                return "AttackDiceFormulaMode";
            var kind = DefenseReader.Classify(rule.DamageType);
            if (kind == DamageKind.Unknown || !CombatFields.Scalar(rule.Value?.DiceCountValue, fact, out var count)
                || !CombatFields.Scalar(rule.Value?.BonusValue, fact, out var bonus) || count < 0 || count > 100)
                return "AttackDiceFormula";
            var term = new DamageTerm(count, Math.Max(1, rule.Value.DiceType.Sides()), bonus, rule.ApplyCriticalModifier) { Kind = kind,
                Reality = (int?)rule.DamageType?.Common?.Reality ?? 0, EnhancementTotal = rule.DamageType?.Physical?.EnhancementTotal,
                Precision = rule.DamageType?.Common?.Precision == true };
            var branch = rule.CriticalHit ? WeaponDamageBranch.CriticalHit
                : rule.NotCriticalHit ? WeaponDamageBranch.NormalHit : WeaponDamageBranch.AnyHit;
            if (rule.OnlyOnFirstAttack && (!openingKnown || kind == DamageKind.Physical))
                return "AttackDiceOpeningAttackOrderOrType";
            if (branch != WeaponDamageBranch.AnyHit && (weapon == null || kind == DamageKind.Physical))
                return "AttackDiceCriticalPhysicalOrSharedMark";
            string firstHitKey = null;
            bool spent = false;
            if (rule.OnlyOnFirstHit)
            {
                if (!openingKnown || weapon == null || kind == DamageKind.Physical || rule.OnlyOnFirstAttack
                    || branch != WeaponDamageBranch.AnyHit)
                    return "AttackDiceFirstHitOrderOrCondition";
                var dataField = CombatFields.Field(runtime?.GetType(), "m_Data");
                if (dataField == null) return "AttackDiceFirstHitStateUnavailable";
                // The runtime getter would initialize missing data. Its default
                // HadHit is false, so read the field without running that getter.
                var data = dataField.GetValue(runtime);
                if (data != null)
                {
                    if (!(CombatFields.Read(data, "HadHit") is bool hadHit)) return "AttackDiceFirstHitStateUnavailable";
                    spent = hadHit;
                }
                firstHitKey = BetaIdentity.Id(fact) + "/" + BetaIdentity.Id(rule);
            }
            if (cycleThreshold > 0)
            {
                if (kind == DamageKind.Physical || rule.OnlyOnFirstAttack || firstHitKey != null || branch != WeaponDamageBranch.AnyHit)
                    return "AttackDiceHitCycleCombination";
                firstHitKey = BetaIdentity.Id(fact) + "/" + BetaIdentity.Id(rule);
            }
            if (fact is ItemEnchantment) WeaponEnchantmentDefense.Apply(fact, term);
            component = new DamageComponentSnapshot(term, false, null, null, EffectAudit.TracedSource(fact),
                branch, rule.OnlyOnFirstAttack, firstHitKey, spent);
            if (cycleThreshold > 0) component = component.WithHitCycle(cycleThreshold, cycleRank);
            return null;
        }

        static bool TryReadHitCycle(AdditionalDiceOnAttack dice, EntityFact fact, UnitEntityData target,
            out int threshold, out int initialRank)
        {
            threshold = initialRank = 0;
            if (dice.TargetConditions?.Conditions?.Length != 1
                || !(dice.TargetConditions.Conditions[0] is Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionBuffRank rank)
                || rank.Not || rank.UseFactInsteadBuff || rank.RankValue?.ValueType != Kingmaker.UnitLogic.Mechanics.ContextValueType.Simple
                || rank.RankValue.Value < 1 || rank.RankValue.Value > 6 || dice.InitiatorConditions?.Conditions?.Length > 0
                || !dice.ActualTargetUnitInCondition || !dice.CheckWeaponRangeType || !dice.OnHit) return false;
            var buff = LoadedBlueprintReader.Read(rank.Buff) as BlueprintBuff;
            if (buff == null || CombatFields.Read(buff, "Stacking")?.ToString() != "Rank"
                || !(CombatFields.Read(buff, "Ranks") is int maximum) || maximum < rank.RankValue.Value) return false;
            var candidates = fact.Components.Where(runtime => runtime.IsSubscribedOnEventBus)
                .Select(runtime => runtime.SourceBlueprintComponent).OfType<RuleCalculateDamageWithWeaponTrigger>().ToArray();
            if (candidates.Length != 1) return false;
            var trigger = candidates[0];
            if (trigger.TriggerBeforeAttack || !trigger.OnlyHit || trigger.OnMiss || trigger.OnlyOnFullAttack
                || trigger.OnlyOnFirstAttack || trigger.OnlyOnFirstHit || trigger.CriticalHit || trigger.NotCriticalHit
                || trigger.OnlyNatural20 || trigger.OnAttackOfOpportunity || trigger.OnlySneakAttack || trigger.NotSneakAttack
                || trigger.CheckWeaponBlueprint || CombatFields.ReferenceGuid(CombatFields.Read(trigger, "m_WeaponType")).HasValue
                || trigger.CheckWeaponCategory || trigger.CheckWeaponGroup || !trigger.CheckWeaponRangeType || trigger.RangeType != dice.RangeType
                || trigger.CheckPhysicalDamageForm || trigger.ReduceHPToZero || trigger.DamageMoreTargetMaxHP || trigger.CheckDistance
                || trigger.AllNaturalAndUnarmed || trigger.DuelistWeapon || trigger.NotExtraAttack || trigger.OnCharge
                || trigger.IgnoreAutoHit || trigger.ActionsOnInitiator || !trigger.ActualTargetUnit
                || trigger.Action?.Actions?.Length != 1 || !(trigger.Action.Actions[0] is Conditional branch)
                || branch.ConditionsChecker?.Conditions?.Length != 1
                || !(branch.ConditionsChecker.Conditions[0] is Kingmaker.UnitLogic.Mechanics.Conditions.ContextConditionBuffRank test)
                || test.Not || test.UseFactInsteadBuff || test.RankValue?.ValueType != Kingmaker.UnitLogic.Mechanics.ContextValueType.Simple
                || test.RankValue.Value != rank.RankValue.Value || !CombatFields.Reference(test.Buff, buff)
                || branch.IfFalse?.Actions?.Length != 1 || !(branch.IfFalse.Actions[0] is ContextActionApplyBuff apply)
                || !apply.Permanent || apply.ToCaster || !CombatFields.Reference(CombatFields.Read(apply, "m_Buff"), buff)
                || branch.IfTrue?.Actions == null || branch.IfTrue.Actions.Length == 0 || branch.IfTrue.Actions.Length > 2
                || branch.IfTrue.Actions.Any(action => !(action is ContextActionRemoveBuff remove) || remove.RemoveRank
                    || remove.ToCaster || remove.OnlyFromCaster || !CombatFields.Reference(CombatFields.Read(remove, "m_Buff"), buff)))
                return false;
            threshold = rank.RankValue.Value;
            foreach (var mark in target.Facts.List)
                if (CombatFields.Reference(rank.Buff, CombatFields.Blueprint(mark)))
                { initialRank = Math.Min(threshold, Math.Max(0, mark.GetRank())); break; }
            return true;
        }

        internal static Dictionary<string, object>[] ReadHitCycleEvidence(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon)
        {
            if (actor == null || target == null || weapon == null) return null;
            List<Dictionary<string, object>> evidence = null;
            foreach (var fact in actor.Facts.List)
            {
                if (!fact.Active) continue;
                foreach (var runtime in fact.Components)
                {
                    if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is AdditionalDiceOnAttack dice)
                        || !dice.CheckWeaponRangeType || !dice.RangeType.IsSuitableWeapon(weapon)
                        || !TryReadHitCycle(dice, fact, target, out int threshold, out int rank)) continue;
                    (evidence ??= new List<Dictionary<string, object>>()).Add(new Dictionary<string, object> {
                        { "source", CompletedAttackEvidence.Fact(fact) }, { "threshold", threshold }, { "rank", rank }
                    });
                    if (evidence.Count >= 4) return evidence.ToArray();
                }
            }
            return evidence?.ToArray();
        }

        static void AppendAttackDice(AdditionalDiceOnAttack rule, EntityFactComponent runtime,
            UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon, bool fullAttack, bool openingKnown,
            List<DamageComponentSnapshot> prepared, List<string> unresolved)
        {
            var fact = runtime.Fact;
            string reason;
            DamageComponentSnapshot component = null;
            try { reason = ReadAttackDice(rule, fact, actor, target, weapon, fullAttack, openingKnown, runtime, out component); }
            catch (Exception e)
            { reason = "AttackDiceReadFailed:" + e.GetType().Name; component = null; }
            if (component != null) prepared.Add(component);
            EffectAudit.Decide(fact, rule, "weapon-damage", new EffectDecision(reason != null ? EffectDisposition.Unsupported
                : component != null ? EffectDisposition.Applied : EffectDisposition.Ineligible));
            if (reason == null) return;
            var label = CombatFields.Label(fact);
            string condition = rule.OnlyOnFirstHit ? "첫 명중" : rule.OnlyOnFirstAttack ? "첫 공격"
                : rule.CriticalHit ? "치명타" : rule.OnlySneakAttack ? "암습" : "발동 조건 또는 피해식";
            unresolved.Add((string.IsNullOrWhiteSpace(label) ? fact.Blueprint.name : label) + " (" + condition + ")");
            EffectAudit.Skip(fact, rule, "weapon-damage", reason, "partial");
        }

        // Some target marks remove both themselves and an attacker's temporary damage
        // buff on a hit. Do not project that buff onto every arrow in the sequence.
        static bool SimpleHitTrigger(AddTargetAttackWithWeaponTrigger trigger) =>
            trigger.WaitForAttackResolve && trigger.OnlyHit && !trigger.CriticalHit && !trigger.OnlyOnFirstAttack
            && !trigger.OnAttackOfOpportunity && !trigger.OnlyMelee && !trigger.OnlyRanged && !trigger.NotReach
            && !trigger.OnlySneakAttack && !trigger.NotSneakAttack && !trigger.CheckCategory && !trigger.Not;

        static FirstHitMark ReadMark(Kingmaker.EntitySystem.EntityFact mark, BlueprintBuff buff,
            UnitEntityData actor, AddTargetAttackWithWeaponTrigger removal, Conditional after)
        {
            if (!SimpleHitTrigger(removal) || buff?.ComponentsArray?.Length != 1
                || !(buff.ComponentsArray[0] is AdditionalDiceOnAttack rule)
                || rule.Value?.DiceCountValue?.ValueType != Kingmaker.UnitLogic.Mechanics.ContextValueType.Shared
                || rule.Value.BonusValue?.ValueType != Kingmaker.UnitLogic.Mechanics.ContextValueType.Simple
                || rule.MainDamageTypeUse || rule.ApplyCriticalModifier || after.IfFalse?.Actions?.Length > 0
                || after.IfTrue?.Actions?.Length != 2
                || SpellPreviewRuntime.ReadSaveCondition(after.ConditionsChecker, actor, mark.MaybeContext?.MaybeCaster) != true)
                return null;
            foreach (var runtime in mark.Components)
            {
                if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is AddTargetAttackWithWeaponTrigger before)
                    || !before.TriggerBeforeAttack || !SimpleHitTrigger(before) || before.ActionsOnAttacker?.Actions?.Length != 1
                    || !(before.ActionsOnAttacker.Actions[0] is Conditional branch) || branch.IfTrue?.Actions?.Length != 1
                    || !(branch.IfTrue.Actions[0] is ContextActionApplyBuff apply) || apply.ToCaster || apply.IgnoreParentContext
                    || !CombatFields.Reference(CombatFields.Read(apply, "m_Buff"), buff)
                    || SpellPreviewRuntime.ReadSaveCondition(branch.ConditionsChecker, actor, mark.MaybeContext?.MaybeCaster) != true) continue;
                var reason = ReadAttackDice(rule, mark, actor, null, null, null, false, null, out var dice);
                if (reason != null || dice == null) return null;
                if (dice.Kind == DamageKind.Divine && dice.Sides > 0 && dice.Bonus == 0 && dice.Rolls > 0
                    && !dice.Precision && dice.Reality == 0)
                    return new FirstHitMark { Id = BetaIdentity.Id(mark), Label = CombatFields.Label(mark),
                        Damage = dice, DamageSourceBlueprintId = buff.AssetGuid.ToString() };
            }
            return null;
        }

        static HashSet<Guid> ConsumedAttackBuffs(UnitEntityData actor, UnitEntityData target, List<string> notes, out FirstHitMark projection)
        {
            projection = null;
            int candidates = 0;
            HashSet<Guid> consumed = null;
            foreach (var mark in target.Facts.List)
            {
                if (!mark.Active || !(mark.Blueprint is BlueprintBuff)) continue;
                foreach (var runtime in mark.Components)
                {
                    if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is AddTargetAttackWithWeaponTrigger trigger)
                        || trigger.TriggerBeforeAttack || !trigger.OnlyHit || trigger.ActionsOnAttacker?.Actions == null) continue;
                    foreach (var conditional in trigger.ActionsOnAttacker.Actions.OfType<Conditional>())
                    {
                        var actions = conditional.IfTrue?.Actions;
                        if (actions == null || !actions.Any(action => action is ContextActionRemoveSelf)
                            || SpellPreviewRuntime.ReadSaveCondition(conditional.ConditionsChecker, actor, mark.MaybeContext?.MaybeCaster) == false) continue;
                        foreach (var remove in actions.OfType<ContextActionRemoveBuff>())
                        {
                            if (remove.ToCaster || remove.RemoveRank) continue;
                            var reference = CombatFields.Read(remove, "m_Buff");
                            var buff = LoadedBlueprintReader.Read(reference) as BlueprintBuff;
                            if (buff != null && !buff.ComponentsArray.Any(component => component is AdditionalDiceOnAttack)) continue;
                            var guid = CombatFields.ReferenceGuid(reference);
                            if (!guid.HasValue) continue;
                            if (consumed == null) consumed = new HashSet<Guid>();
                            consumed.Add(guid.Value);
                            candidates++;
                            if (candidates == 1)
                            {
                                projection = ReadMark(mark, buff, actor, trigger, conditional);
                                if (projection != null) continue;
                            }
                            else if (projection != null)
                            {
                                notes.Add(projection.Label + " (여러 소모 효과)");
                                projection = null;
                            }
                            notes.Add(CombatFields.Label(mark) + (buff == null ? " (명중 시 소모 · 효과 미로드)" : " (명중 시 소모)"));
                            EffectAudit.Skip(mark, trigger, "weapon-damage",
                                buff == null ? "FirstHitDamageBlueprintUnavailable" : "FirstHitDamageConditionOrMultiplicity", "partial");
                        }
                    }
                }
            }
            return consumed;
        }

        internal static FirstHitMark AdditionalWeaponDamage(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon,
            bool fullAttack, bool openingKnown, List<string> unresolved, List<DamageComponentSnapshot> prepared)
        {
            EffectAudit.Evaluate("weapon-damage");
            EnchantedDamage(actor, target, weapon, fullAttack, openingKnown, prepared, unresolved);
            foreach (var runtime in EquippedEffectIndex.Read(actor).Components)
                if (runtime.SourceBlueprintComponent is AdditionalDiceOnAttack dice
                    && runtime.Fact is ItemEnchantment enchantment && !ReferenceEquals(enchantment.Owner, weapon))
                    EffectAudit.Decide(enchantment, dice, "weapon-damage", new EffectDecision(EffectDisposition.Ineligible));
            var consumed = ConsumedAttackBuffs(actor, target, unresolved, out var mark);
            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is AdditionalDiceOnAttack dice)) continue;
                var fact = runtime.Fact;
                if (consumed != null && Guid.TryParse(fact.Blueprint.AssetGuid.ToString(), out var guid) && consumed.Contains(guid))
                {
                    EffectAudit.Decide(fact, dice, "weapon-damage", new EffectDecision(EffectDisposition.Suppressed));
                    continue;
                }
                AppendAttackDice(dice, runtime, actor, target, weapon, fullAttack, openingKnown, prepared, unresolved);
            }
            return mark;
        }
        const string OutgoingBonusStage = "weapon-outgoing-damage-bonus";

        static bool TryReadOutgoingDamage(UnitEntityData actor, UnitEntityData target,
            out AddOutgoingDamageBonus selected, out EntityFact source, List<string> unresolved)
        {
            const string stage = OutgoingBonusStage;
            EffectAudit.Evaluate(stage);
            selected = null;
            source = null;
            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is AddOutgoingDamageBonus rule)) continue;
                bool? applies = rule.Condition == DamageIncreaseCondition.None ? true
                    : rule.Condition == DamageIncreaseCondition.SpellDescriptor ? TargetMatchesDescriptor(target, rule.CheckedDescriptor)
                    : rule.Condition == DamageIncreaseCondition.Fact ? WeaponDamageConditions.OwnsFact(target, CombatFields.Read(rule, "m_CheckedFact"))
                    : (bool?)null;
                if (applies == false) continue;
                if (applies == null || selected != null)
                {
                    unresolved.Add(CombatFields.Label(runtime.Fact) + " (비례 피해 발동 조건 또는 중첩)");
                    EffectAudit.Skip(runtime.Fact, rule, stage, "OutgoingDamageBonusConditionsOrOverlap", "partial");
                    return false;
                }
                selected = rule;
                source = runtime.Fact;
            }
            return selected != null;
        }

        internal static BetaInput AddOutgoingWeaponDamage(UnitEntityData actor, UnitEntityData target,
            BetaInput input, List<string> unresolved)
        {
            const string stage = OutgoingBonusStage;
            if (!TryReadOutgoingDamage(actor, target, out var selected, out var source, unresolved)) return input;
            var bonus = input.WithOutgoingDamageBonus(DefenseReader.Classify(selected.DamageType), selected.OriginalDamageFactor);
            if (ReferenceEquals(bonus, input))
            {
                unresolved.Add(CombatFields.Label(source) + " (비례 피해와 방어 순서)");
                EffectAudit.Skip(source, selected, stage, "OutgoingDamageBonusPacketOrDefense", "partial");
                return input;
            }
            EffectAudit.Decide(source, selected, stage, new EffectDecision(EffectDisposition.Applied));
            return bonus;
        }

        internal static bool AddOutgoingSpellDamage(UnitEntityData actor, UnitEntityData target,
            List<SpellRollPart> parts, List<string> notes, bool independentPacket)
        {
            const string stage = OutgoingBonusStage;
            var unresolved = new List<string>();
            if (!TryReadOutgoingDamage(actor, target, out var rule, out var source, unresolved))
            {
                notes.AddRange(unresolved);
                return false;
            }
            if (!independentPacket || parts.Count != 1 ||
                !parts[0].TryApplyOutgoingDamage(DefenseReader.Classify(rule.DamageType), rule.OriginalDamageFactor))
            {
                notes.Add(CombatFields.Label(source) + " (비례 피해와 방어 순서 미확인)");
                EffectAudit.Skip(source, rule, stage, "OutgoingDamageBonusSpellPacketOrDefense", "partial");
                return false;
            }
            notes.Add(CombatFields.Label(source) + ": 비례 피해 " + rule.OriginalDamageFactor.ToString("P0"));
            EffectAudit.Decide(source, rule, stage, new EffectDecision(EffectDisposition.Applied));
            return true;
        }

        static bool TargetMatchesDescriptor(UnitEntityData target, SpellDescriptorWrapper descriptors)
        {
            foreach (var fact in target.Facts.List)
            {
                // CheckDescriptor uses the effect context only for a self-owned
                // source. Blueprint descriptors are the fallback without a context.
                var context = fact.MaybeContext;
                if (context != null)
                {
                    if (ReferenceEquals(context.MaybeCaster, fact.Owner) && context.SpellDescriptor.HasAnyFlag(descriptors))
                        return true;
                }
                else if (fact.Blueprint.GetComponent<SpellDescriptorComponent>() is SpellDescriptorComponent component
                    && component.Descriptor.HasAnyFlag(descriptors)) return true;
            }
            return false;
        }

        internal static int Attack(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon,
            bool ranged, List<string> notes, bool deliveryHasWeapon = false)
        {
            int bonus = 0;
            if (UnitPartConcealment.Calculate(target, actor, false) == Concealment.Total
                || actor.State.Features.Blinking && !target.Descriptor.IsSeeInvisibility)
            { bonus += 2; notes.Add("보이지 않는 공격자: AB +2"); }
            var engagers = new HashSet<UnitEntityData>(target.CombatState.EngagedBy);
            bool flanked = target.CombatState.IsFlanked;
            if (!ranged && weapon != null && target.IsInCombat && !target.State.Features.CannotBeFlanked)
            {
                engagers.Add(actor);
                var partner = BetaReader.Mount(actor) ?? BetaReader.Rider(actor);
                var partnerWeapon = partner == null ? null : BetaReader.Primary(partner);
                if (partner != null && partnerWeapon?.Blueprint.IsMelee == true && !partner.State.IsDead
                    && partner.State.CanAct && partner.IsEnemy(target))
                {
                    float approach = Math.Min(actor.DistanceTo(target), actor.Corpulence + target.Corpulence
                        + (weapon?.AttackRange.Meters ?? 0)) - .1f;
                    if (approach < partner.Corpulence + target.Corpulence + partnerWeapon.AttackRange.Meters)
                        engagers.Add(partner);
                }
                flanked |= engagers.Count > 1;
            }
            if (!ranged && flanked) { bonus += 2; notes.Add("협공 (접근 후 포함): AB +2"); }
            bool precise = false;
            var sizeBonuses = new List<ProjectedModifier>();

            foreach (var fact in actor.Facts.List)
            {
                if (!fact.Active) continue;
                foreach (var runtime in fact.Components)
                {
                    if (!CombatFields.Bool(runtime, "<IsSubscribedOnEventBus>k__BackingField")) continue;
                    var component = CombatFields.Component(runtime);
                    precise |= component?.GetType() == typeof(PreciseShot);
                    if (component?.GetType() == typeof(AttackBonusConditional))
                    {
                        const string stage = "conditional-attack";
                        EffectAudit.Evaluate(stage);
                        var rule = (AttackBonusConditional)component;
                        bool? applies = WeaponDamageConditions.Evaluate(rule.Conditions,
                            rule.CheckWielder ? actor : target, fact.MaybeContext?.MaybeCaster);
                        if (applies == false)
                        {
                            EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Ineligible));
                            continue;
                        }
                        if (!applies.HasValue || !CombatFields.Scalar(rule.Bonus, fact, out int contextAmount)
                            || !AttackEffectRules.TryWeaponGroupValue(contextAmount, CombatFields.Rank(fact), 0, out int value))
                        {
                            EffectAudit.Skip(fact, rule, stage, "ConditionalAttackBonusUnavailable", "partial");
                            notes.Add(CombatFields.Label(fact) + ": 조건부 명중 보정 미확인");
                            continue;
                        }
                        sizeBonuses.Add(new ProjectedModifier { Value = value, Descriptor = (int)rule.Descriptor, Stacks = rule.Descriptor.IsStackable() });
                        EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Applied, value));
                        notes.Add(CombatFields.Label(fact) + ": 조건부 AB " + value.ToString("+0;-0;0") + " (" + rule.Descriptor + ")");
                        continue;
                    }
                    if (component?.GetType() == typeof(AttackBonusAgainstFactOwner))
                    {
                        const string stage = "target-fact-attack";
                        EffectAudit.Evaluate(stage);
                        var rule = (AttackBonusAgainstFactOwner)component;
                        var reference = CombatFields.Read(rule, "m_CheckedFact");
                        bool? owns = WeaponDamageConditions.OwnsFact(target, reference);
                        if (!owns.HasValue || !CombatFields.Scalar(rule.Bonus, fact, out int dynamicBonus))
                        { EffectAudit.Skip(fact, rule, stage, "TargetFactOrContextBonusUnavailable", "partial"); continue; }
                        bool matches = AttackEffectRules.TargetFactAttackApplies(owns.Value, rule.Not, weapon != null || deliveryHasWeapon);
                        if (!matches) { EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Ineligible)); continue; }
                        if (!AttackEffectRules.TryWeaponGroupValue(rule.AttackBonus, CombatFields.Rank(fact), dynamicBonus, out int value))
                        { EffectAudit.Skip(fact, rule, stage, "TargetFactBonusOutOfRange", "partial"); continue; }
                        sizeBonuses.Add(new ProjectedModifier { Value = value, Descriptor = (int)rule.Descriptor, Stacks = rule.Descriptor.IsStackable() });
                        EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Applied, value));
                        notes.Add(CombatFields.Label(fact) + ": 대상 AB " + value.ToString("+0;-0;0") + " (" + rule.Descriptor + ")");
                        continue;
                    }
                    if (component?.GetType() == typeof(AttackBonusAgainstSize))
                    {
                        var rule = (AttackBonusAgainstSize)component;
                        if (weapon == null || (rule.OnlyForMelee && !weapon.Blueprint.IsMelee)
                            || (rule.OnlyForRanged && !weapon.Blueprint.IsRanged)
                            || (rule.CheckTargetFact && !CombatFields.HasFact(target, CombatFields.Read(rule, "m_TargetFact")))) continue;
                        int sizeSource = (int)rule.CheckedSizeType;
                        int mode = CombatFields.Int(rule, "m_Type", -1);
                        if (sizeSource < 0 || sizeSource > 1 || mode < 0 || mode > 1)
                        {
                            notes.Add("미확인 대상 크기 조건: " + CombatFields.Label(fact));
                            continue;
                        }
                        int size = (int)(sizeSource == 0 ? target.Blueprint.Size : target.State.Size);
                        bool matches = WeaponModelRules.MatchesTargetSize(size, (int)rule.Size, rule.SizeMoreThan,
                            mode == 1, (int)actor.State.Size, rule.SizeDelta);
                        if (!matches) continue;
                        if (!CombatFields.Scalar(rule.Value, fact, out int value))
                        {
                            notes.Add("미확인 대상 크기 명중 보정: " + CombatFields.Label(fact));
                            continue;
                        }
                        sizeBonuses.Add(new ProjectedModifier { Value = value, Descriptor = (int)rule.Descriptor, Stacks = rule.Descriptor.IsStackable() });
                        string label = CombatFields.Label(fact);
                        notes.Add((string.IsNullOrEmpty(label) ? "대상 크기 조건" : label)
                            + ": 대상 AB " + value.ToString("+0;-0;0") + " (" + rule.Descriptor + ")");
                        continue;
                    }
                    if (ranged || !flanked || component?.GetType() != typeof(OutflankAttackBonus)) continue;
                    var outflank = (OutflankAttackBonus)component;
                    if (outflank.Descriptor != ModifierDescriptor.UntypedStackable) continue;
                    if (!actor.State.Features.SoloTactics && !engagers.Any(other => other != actor
                        && CombatFields.HasFact(other, CombatFields.Read(component, "m_OutflankFact")))) continue;
                    int amount = checked(outflank.AttackBonus * CombatFields.Rank(fact));
                    bonus += amount; notes.Add(CombatFields.Label(fact) + ": 대상 AB " + amount.ToString("+0;-0;0"));
                }
            }
            if (ranged && !precise && target.CombatState.EngagedBy.Any(other => other != actor && !other.IsEnemy(actor)))
            { bonus -= 4; notes.Add("근접전 중인 대상 원거리 페널티: AB -4"); }
            foreach (var fact in target.Facts.List.Where(fact => fact.Active))
            foreach (var runtime in fact.Components)
            {
                if (!(CombatFields.Component(runtime) is Kingmaker.Designers.Mechanics.Buffs.AttackBonusAgainstTarget rule)
                    || rule.GetType() != typeof(Kingmaker.Designers.Mechanics.Buffs.AttackBonusAgainstTarget)
                    || !runtime.IsSubscribedOnEventBus) continue;
                var owner = fact.MaybeContext?.MaybeCaster;
                if (!(rule.CheckCaster && actor == owner || rule.CheckCasterFriend && owner != null && actor != owner && actor.GroupId == owner.GroupId)) continue;
                if (rule.CheckRangeType && (weapon == null || !rule.RangeType.IsSuitableWeapon(weapon.Blueprint))) continue;
                if (!CombatFields.Scalar(rule.Value, fact, out int value)) { notes.Add(CombatFields.Label(fact) + ": 대상 AB 값 미확인"); continue; }
                sizeBonuses.Add(new ProjectedModifier { Value = value, Descriptor = (int)rule.Descriptor, Stacks = rule.Descriptor.IsStackable() });
                notes.Add(CombatFields.Label(fact) + ": 대상 AB " + value.ToString("+0;-0;0"));
            }
            return bonus + RuleBonusMath.Sum(sizeBonuses);
        }

        internal static int TargetFactDamage(UnitEntityData actor, UnitEntityData target, List<string> notes,
            bool completed = false)
        {
            const string stage = "target-fact-damage";
            EffectAudit.Evaluate(stage);
            if (completed) { EffectAudit.UseCompletedValue(stage); return 0; }
            int total = 0;
            var stat = WeaponGroupDamageReader.DamageStat(actor);
            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                if (!runtime.IsSubscribedOnEventBus || runtime.SourceBlueprintComponent is not DamageBonusAgainstFactOwner rule) continue;
                var fact = runtime.Fact;
                bool? owns = WeaponDamageConditions.OwnsFact(target, CombatFields.Read(rule, "m_CheckedFact"));
                if (owns == false) { EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Ineligible)); continue; }
                if (!owns.HasValue || !CombatFields.Scalar(rule.Bonus, fact, out int dynamicBonus))
                { EffectAudit.Skip(fact, rule, stage, "TargetFactOrContextBonusUnavailable", "partial"); continue; }
                if (!AttackEffectRules.TryWeaponGroupValue(rule.DamageBonus, CombatFields.Rank(fact), dynamicBonus, out int value))
                { EffectAudit.Skip(fact, rule, stage, "TargetFactBonusOutOfRange", "partial"); continue; }
                if (stat.Modifiers.Any(modifier => ReferenceEquals(modifier.Source, fact)
                    && modifier.SourceComponent == runtime.SourceBlueprintComponentName && modifier.ModDescriptor == rule.Descriptor && modifier.ModValue == value))
                { EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Included)); continue; }
                // WeaponStats.Describe copies raw AdditionalDamage modifiers.
                total = checked(total + value);
                EffectAudit.Decide(fact, rule, stage, new EffectDecision(EffectDisposition.Applied, value));
                notes.Add(CombatFields.Label(fact) + ": 대상별 무기 피해 " + value.ToString("+0;-0;0"));
            }
            return total;
        }

        internal static int Armor(UnitEntityData actor, UnitEntityData target, bool ranged, bool touch,
            List<string> notes, ItemEntityWeapon weapon = null)
        {
            bool ignoreVisibility = false, ignoreConcealment = false;
            // None stacks in both modifier pools and survives both AC filters.
            int conditionalBonus = 0, conditionalDodge = 0;
            foreach (var fact in target.Facts.List.Where(fact => fact.Active))
                foreach (var runtime in fact.Components)
                {
                    if (!CombatFields.Bool(runtime, "<IsSubscribedOnEventBus>k__BackingField")) continue;
                    var component = CombatFields.Component(runtime);
                    if (component is FlatFootedIgnore ignore)
                    {
                        switch (ignore.Type)
                        {
                            case FlatFootedIgnoreType.UncannyDodge: ignoreVisibility = ignoreConcealment = true; break;
                            case FlatFootedIgnoreType.BlindFight: ignoreConcealment |= !ranged; break;
                            case FlatFootedIgnoreType.ImprovedBlindFight: ignoreConcealment |= actor.DistanceTo(target) <= 9.144f; break;
                            case FlatFootedIgnoreType.GreaterBlindFight: ignoreConcealment = true; break;
                        }
                    }
                    else if (weapon != null && component is ACContextBonusAgainstWeaponSubcategory category
                        && weapon.Blueprint.Category.HasSubCategory(category.SubCategory))
                    {
                        if ((category.Descriptor != ModifierDescriptor.None && category.Descriptor != ModifierDescriptor.UntypedStackable)
                            || !CombatFields.Scalar(category.Value, fact, out int value))
                        { notes.Add("미확인: 무기 분류 AC 보정 · " + CombatFields.Label(fact)); continue; }
                        int bonus = checked(value * CombatFields.Rank(fact));
                        conditionalBonus = checked(conditionalBonus + bonus);
                        notes.Add(CombatFields.Label(fact) + ": 무기 분류 AC " + bonus.ToString("+0;-0;0"));
                    }
                    else if (weapon != null && component is ACBonusAgainstAttacks attack)
                    {
                        if (attack.AgainstMeleeOnly && !weapon.Blueprint.IsMelee
                            || attack.AgainstRangedOnly && !ranged
                            || attack.NotTouch && touch || attack.IsTouch && !touch) continue;
                        if (attack.NoShield && target.Body.SecondaryHand.HasShield) continue;
                        if (attack.OneHanded && (!weapon.CanTakeOneHand(actor) || BetaReader.TwoHandedGrip(actor, weapon))) continue;
                        if (attack.OnlySneakAttack || attack.OnlyAttacksOfOpportunity || attack.CheckArmorCategory
                            || (attack.Descriptor != ModifierDescriptor.None && attack.Descriptor != ModifierDescriptor.UntypedStackable && attack.Descriptor != ModifierDescriptor.Dodge)
                            || !CombatFields.Scalar(attack.Value, fact, out int value))
                        { notes.Add("미확인: 조건부 공격 AC 보정 · " + CombatFields.Label(fact)); continue; }
                        int bonus = checked(attack.ArmorClassBonus + value);
                        if (attack.Descriptor == ModifierDescriptor.Dodge)
                        {
                            conditionalDodge = checked(conditionalDodge + bonus);
                            notes.Add(CombatFields.Label(fact) + ": 공격 조건 충족 · 회피 AC " + bonus.ToString("+0;-0;0"));
                            continue;
                        }
                        conditionalBonus = checked(conditionalBonus + bonus);
                        notes.Add(CombatFields.Label(fact) + ": 공격 유형 AC " + bonus.ToString("+0;-0;0"));
                    }
                }
            bool flat = !ignoreVisibility && (!target.CombatState.CanActInCombat || !target.Memory.Contains(actor))
                || target.State.IsHelpless || target.State.HasCondition(UnitCondition.Stunned)
                || !ignoreConcealment && UnitPartConcealment.Calculate(target, actor, false) == Concealment.Total
                || target.State.HasCondition(UnitCondition.LoseDexterityToAC)
                || actor.State.Features.ShatterDefenses && (target.State.HasCondition(UnitCondition.Shaken)
                    || target.State.HasCondition(UnitCondition.Frightened));
            string field = flat ? touch ? "<FlatFootedTouch>k__BackingField" : "<FlatFooted>k__BackingField"
                : touch ? "<Touch>k__BackingField" : "<ModifiedValue>k__BackingField";
            int ac = CombatFields.Read(target.Stats.AC, field) is int cached ? cached
                : throw new NotSupportedException("대상 AC 캐시 미확인");
            ac = checked(ac + conditionalBonus + (flat ? 0 : conditionalDodge));
            if (flat) notes.Add("무방비 AC 반영");
            if (target.State.Prone.Active || target.View != null && target.View.IsGetUp)
            { ac += ranged ? 4 : -4; notes.Add("넘어짐: AC " + (ranged ? "+4" : "-4")); }
            if (!ranged && target.State.IsHelpless) { ac -= 4; notes.Add("무력화 근접: AC -4"); }
            if (target.State.HasCondition(UnitCondition.Blindness)) { ac -= 2; notes.Add("실명: AC -2"); }
            return ac;
        }
    }
}
