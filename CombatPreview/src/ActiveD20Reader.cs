using System;
using System.Linq;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.UnitLogic.Mechanics.Components;
using Kingmaker.Designers.EventConditionActionSystem.Actions;
using Kingmaker.UnitLogic.Buffs.Blueprints;
using Kingmaker.UnitLogic.Mechanics.Actions;
using Kingmaker.UnitLogic.Mechanics.Conditions;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Enums;
using Kingmaker.UnitLogic.Abilities;

namespace CombatPreview
{
    internal static class ActiveD20Reader
    {
        static bool Cosmetic(Kingmaker.ElementsSystem.GameAction action) => action != null
            && (action.GetType().Name.StartsWith("ContextActionSpawnFx", StringComparison.Ordinal)
                || action.GetType().Name == "ContextActionPlaySound");
        static bool PassiveResistanceSibling(object component)
        {
            if (component?.GetType() == typeof(Kingmaker.UnitLogic.Buffs.Components.RemoveWhenCombatEnded)) return true;
            return component?.GetType() == typeof(Kingmaker.UnitLogic.Buffs.Components.AddBuffActions)
                && new[] { "Activated", "Deactivated", "NewRound", "Dispose" }.All(member =>
                    CombatFields.Read(component, member) is Kingmaker.ElementsSystem.ActionList actions && actions.Actions?.Length == 0);
        }

        static bool PassiveMarker(Kingmaker.ElementsSystem.GameAction action)
        {
            if (action?.GetType() != typeof(Kingmaker.UnitLogic.Mechanics.Actions.ContextActionApplyBuff)) return false;
            var reference = CombatFields.Read(action, "m_Buff");
            var loaded = LoadedBlueprintReader.Read(reference);
            // Audited empty vanilla cooldown markers. A loaded definition always
            // takes precedence, so added runtime components are never ignored.
            var blueprint = loaded as Kingmaker.UnitLogic.Buffs.Blueprints.BlueprintBuff;
            return D20ActionPolicy.PassiveMarker(CombatFields.ReferenceGuid(reference), BetaReader.Supported,
                loaded != null, blueprint != null, blueprint?.ComponentsArray?.Length ?? -1);
        }
        static int? RollCharges(ModifyD20 rule, BlueprintBuff source, UnitEntityData owner)
        {
            if (source?.ComponentsArray.Count(component => component is ModifyD20) != 1
                || rule.DispellOn20 || rule.DispellOnRerollFinished
                || rule.ActionsToTriggerBeforeRoll?.Actions is not { Length: 1 } before
                || before[0]?.GetType() != typeof(ContextActionRemoveBuff)
                || before[0] is not ContextActionRemoveBuff remove || !remove.RemoveRank || remove.ToCaster || remove.OnlyFromCaster
                || rule.ActionsToTrigger?.Actions is not { Length: 1 } after || after[0]?.GetType() != typeof(Conditional)
                || after[0] is not Conditional conditional
                || conditional.ConditionsChecker?.Conditions is not { Length: 1 } conditions
                || conditions[0]?.GetType() != typeof(ContextConditionHasFact) || conditions[0].Not
                || conditional.IfTrue?.Actions?.Length != 0 || conditional.IfFalse?.Actions is not { Length: 1 } exhausted
                || exhausted[0]?.GetType() != typeof(ContextActionRemoveSelf)) return null;
            var counter = LoadedBlueprintReader.Read(CombatFields.Read(remove, "m_Buff")) as BlueprintBuff;
            if (counter?.ComponentsArray?.Length != 0 || CombatFields.Read(counter, "Stacking")?.ToString() != "Rank"
                || !CombatFields.Reference(CombatFields.Read(conditions[0], "m_Fact"), counter)) return null;
            var active = owner.Buffs.Enumerable.Where(buff => buff.Active && ReferenceEquals(buff.Blueprint, counter)).Take(2).ToArray();
            return active.Length == 1 && active[0].Rank > 0 && active[0].Rank <= counter.Ranks ? (int?)active[0].Rank : null;
        }

        static bool SaveBonusBaseline(UnitEntityData actor, SavingThrowType save, Kingmaker.Enums.ModifierDescriptor descriptor, D20Modifier modifier)
        {
            var stat = save == SavingThrowType.Will ? actor.Stats.SaveWill : save == SavingThrowType.Fortitude
                ? actor.Stats.SaveFortitude : save == SavingThrowType.Reflex ? actor.Stats.SaveReflex : null;
            if (stat == null || stat.MoraleBonusesDisabled || stat.InsightBonusesDisabled
                || (int)descriptor == 4 || (int)descriptor == 41
                || !(CombatFields.Read(stat, "ModifierList") is System.Collections.IDictionary groups)) return false;
            modifier.SaveBonusDescriptor = (int)descriptor;
            foreach (System.Collections.DictionaryEntry group in groups)
            foreach (var existing in (System.Collections.IEnumerable)group.Value)
            {
                if (!(CombatFields.Read(existing, "ModDescriptor") is ModifierDescriptor existingDescriptor)) return false;
                if (existingDescriptor != descriptor) continue;
                int mode = CombatFields.Int(existing, "StackMode");
                if (mode == 1 || mode == 0 && existingDescriptor.IsStackable()) continue;
                if (mode < 0 || mode > 2 || !(CombatFields.Read(existing, "ModValue") is int value)) return false;
                modifier.SaveBonusBaselinePositive = Math.Max(modifier.SaveBonusBaselinePositive, value);
                modifier.SaveBonusBaselineNegative = Math.Min(modifier.SaveBonusBaselineNegative, value);
            }
            return true;
        }
        internal sealed class PartyRollSources { internal string[] Names; }
        static string[] WorldSources(UnitEntityData actor)
        {
            if (ScopedReadMemo<UnitEntityData, PartyRollSources>.TryGet(actor, out var cached)) return cached.Names;
            var names = new System.Collections.Generic.List<string>();
            var party = CombatFields.Read(Kingmaker.Game.Instance?.Player, "m_PartyAndPets") as System.Collections.Generic.List<UnitEntityData>;
            if (party?.Contains(actor) == true)
                foreach (var member in party)
                foreach (var fact in member.Facts.List.Where(fact => fact.Active))
                foreach (var runtime in fact.Components)
                    if (CombatFields.Bool(runtime, "<IsSubscribedOnEventBus>k__BackingField")
                        && CombatFields.Component(runtime)?.GetType() == typeof(TricksterKnowledgeWorldD20))
                        names.Add(CombatFields.Label(fact) + ": 자연 1을 20으로 치환");
            var result = names.ToArray();
            ScopedReadMemo<UnitEntityData, PartyRollSources>.Put(actor, new PartyRollSources { Names = result }); return result;
        }
        internal static D20RollModel Read(UnitEntityData actor, UnitEntityData target, string kind,
            SavingThrowType save = SavingThrowType.Unknown, AbilityData ability = null)
        {
            var key = (actor, target, kind, save, ability);
            if (ScopedReadMemo<(UnitEntityData, UnitEntityData, string, SavingThrowType, AbilityData), D20RollModel>.TryGet(key, out var cached)) return cached;
            var result = ReadCore(actor, target, kind, save, ability);
            ScopedReadMemo<(UnitEntityData, UnitEntityData, string, SavingThrowType, AbilityData), D20RollModel>.Put(key, result);
            return result;
        }
        internal static D20RollModel ReadSkill(UnitEntityData actor, StatType skill) =>
            ReadCore(actor, null, "skill", SavingThrowType.Unknown, null, skill);

        internal static D20RollModel ReadFactSave(UnitEntityData actor, SavingThrowType save,
            Kingmaker.UnitLogic.Mechanics.MechanicsContext context)
            => ReadCore(actor, null, "save", save, null, factSaveDescriptor: context?.SpellDescriptor ?? SpellDescriptor.None,
                factSaveCaster: context?.MaybeCaster);

        static D20RollModel ReadCore(UnitEntityData actor, UnitEntityData target, string kind, SavingThrowType save, AbilityData ability,
            StatType skill = default, SpellDescriptor? factSaveDescriptor = null, UnitEntityData factSaveCaster = null)
        {
            var model = new D20RollModel();
            var saveDescriptor = factSaveDescriptor ?? ability?.SpellDescriptor;
            var world = WorldSources(actor);
            model.ReplaceOneWithMax = world.Length > 0; model.Notes.AddRange(world);
            var check = kind == "attack" ? D20CheckScope.Attack : kind == "save" ? D20CheckScope.Save
                : kind == "skill" ? D20CheckScope.Skill : kind == "concentration" ? D20CheckScope.Concentration
                : kind == "casting-defensively" ? D20CheckScope.None : D20CheckScope.Resistance;
            bool sawSaveSuccessBonus = false;
            foreach (var fact in actor.Facts.List.Where(fact => fact.Active))
            foreach (var runtime in fact.Components)
            {
                if (!CombatFields.Bool(runtime, "<IsSubscribedOnEventBus>k__BackingField")) continue;
                var component = CombatFields.Component(runtime);
                if (kind == "save" && component is SaveSuccessIfBonus success && fact.MaybeContext != null)
                {
                    int amount = 0;
                    bool known = !sawSaveSuccessBonus && CombatFields.Scalar(success.Value, fact, out amount);
                    sawSaveSuccessBonus = true;
                    if (!known)
                    {
                        model.Complete = false;
                        EffectAudit.Skip(fact, component, "save-d20", "MultipleOrUnreadableSaveSuccessBonuses", "partial");
                        continue;
                    }
                    if (amount <= 0) continue;
                    if (CombatFields.Blueprint(fact) is not BlueprintBuff source
                        || source.ComponentsArray.Count(c => c is SaveSuccessIfBonus) != 1
                        || !source.ComponentsArray.All(c => c is SaveSuccessIfBonus || c is ContextRankConfig || c is SpellDescriptorComponent))
                    {
                        model.Complete = false;
                        EffectAudit.Skip(fact, component, "save-d20", "SaveSuccessBonusRemovalSideEffects", "partial");
                        continue;
                    }
                    model.SaveSuccessFact = BetaIdentity.Id(fact);
                    model.SaveSuccessBonus = amount;
                    model.Notes.Add(CombatFields.Label(fact) + ": 내성 실패 시 성공 보정 +" + amount);
                    continue;
                }
                if (kind == "save" && component is SavingThrowBonusAgainstDescriptor descriptor
                    && component.GetType() == typeof(SavingThrowBonusAgainstDescriptor))
                {
                    if (!saveDescriptor.HasValue)
                    { model.Complete = false; model.Notes.Add("조건부 내성의 주문 속성 미확인"); continue; }
                    if (!saveDescriptor.Value.HasAnyFlag((SpellDescriptor)descriptor.SpellDescriptor)
                        || CombatFields.HasFact(actor, CombatFields.Read(descriptor, "m_DisablingFeature"))) continue;
                    string source = CombatFields.Label(fact);
                    if (!CombatFields.Scalar(descriptor.Bonus, fact, out int context))
                    { model.Complete = false; model.Notes.Add(source + ": 내성 보정의 동적 값 미확인"); continue; }
                    int amount = ConditionalSaveBonusMath.AgainstDescriptor(descriptor.Value, fact.GetRank(), context,
                        descriptor.OnlyPositiveValue, (factSaveDescriptor.HasValue ? factSaveCaster : target)?.State.Features.MythicReduceResistances == true);
                    if (amount == 0) continue;
                    var addition = new D20Modifier { Source = source, FactKey = BetaIdentity.Id(fact), SaveBonus = amount };
                    if (model.Modifiers.Count >= 8 || !descriptor.ModifierDescriptor.IsStackable()
                        && !SaveBonusBaseline(actor, save, descriptor.ModifierDescriptor, addition))
                    { model.Complete = false; model.Notes.Add(source + ": 내성 중첩 기준 또는 계산 한도 미확인"); continue; }
                    model.Modifiers.Add(addition);
                    model.Notes.Add(source + ": 주문 속성 내성 보정 " + amount.ToString("+0;-0;0") + " (" + descriptor.ModifierDescriptor + ")");
                    continue;
                }
                if (component?.GetType() != typeof(ModifyD20)) continue;
                var rule = (ModifyD20)component;
                var scope = (D20CheckScope)rule.Rule;
                if (!D20CheckApplicability.Includes(scope, check)) continue;
                if (kind == "skill" && scope != D20CheckScope.All && rule.SpecificSkill && rule.Skill?.Contains(skill) != true) continue;
                if (kind == "save" && scope != D20CheckScope.All)
                {
                    int types = CombatFields.Int(rule, "m_SavingThrowType");
                    if (save == SavingThrowType.Unknown || (types & (1 << ((int)save - 1))) == 0) continue;
                    if (rule.SpecificDescriptor && !(saveDescriptor ?? SpellDescriptor.None).HasAnyFlag((SpellDescriptor)rule.SpellDescriptor)) continue;
                }
                if (rule.AgainstAlignment && !actor.Alignment.ValueRaw.HasComponent(rule.Alignment)
                    && (!rule.TargetAlignment || target == null || !target.Alignment.ValueRaw.HasComponent(rule.Alignment))) continue;
                string label = CombatFields.Label(fact);
                bool Scalar(Kingmaker.UnitLogic.Mechanics.ContextValue value, out int amount) => CombatFields.Scalar(value, fact, out amount);
                if (rule.WithChance && Scalar(rule.Chance, out int activationChance) && activationChance <= 0) continue;
                bool tracksSuccess = kind != "sr" && kind != "concentration" && kind != "casting-defensively";
                // ModifyD20 returns from its Override branch before reading RollsAmount.
                var modifier = new D20Modifier { Source = label, FactKey = BetaIdentity.Id(fact), Replace = rule.Replace, Rerolls = rule.Replace ? 0 : rule.RollsAmount,
                    TakeBest = rule.TakeBest, OnlyIfFailed = tracksSuccess && rule.RerollOnlyIfFailed,
                    OnlyIfSuccess = tracksSuccess && !rule.RerollOnlyIfFailed && rule.RerollOnlyIfSuccess };
                bool supported = true;
                if (rule.Replace) { supported &= Scalar(rule.RollResult, out int result); modifier.Roll = result; }
                if (!modifier.OnlyIfFailed && !modifier.OnlyIfSuccess && (int)rule.RollCondition != 0)
                { modifier.Compare = (int)rule.RollCondition; supported &= Scalar(rule.ValueToCompareRoll, out int compared); modifier.CompareValue = compared; }
                if (rule.WithChance) { supported &= Scalar(rule.Chance, out int chance); modifier.Chance = Math.Max(0, Math.Min(100, chance)); }
                if (kind == "save" && rule.AddSavingThrowBonus)
                {
                    bool known = Scalar(rule.Value, out int bonus);
                    modifier.SaveBonus = bonus;
                    if (!rule.ModifierDescriptor.IsStackable()) known &= SaveBonusBaseline(actor, save, rule.ModifierDescriptor, modifier);
                    supported &= known;
                    model.Notes.Add(label + (known ? ": 조건부 내성 보너스 중첩 기준 " : ": 조건부 내성 보너스 기준 미확인 ")
                        + rule.ModifierDescriptor + " · 기존 +" + modifier.SaveBonusBaselinePositive + "/" + modifier.SaveBonusBaselineNegative);
                }
                if (rule.AddBonus) supported = false;
                var definition = CombatFields.Blueprint(fact) as Kingmaker.Blueprints.BlueprintScriptableObject;
                var factComponents = definition?.ComponentsArray;
                bool simpleFact = factComponents?.All(part => part?.GetType() == typeof(ModifyD20)
                    || part?.GetType() == typeof(SpellDescriptorComponent)) == true;
                bool hasBeforeActions = rule.ActionsToTriggerBeforeRoll?.Actions?.Any(action => !Cosmetic(action)) == true;
                int? charges = hasBeforeActions && simpleFact ? RollCharges(rule, definition as BlueprintBuff, actor) : null;
                if (hasBeforeActions && !charges.HasValue) supported = false;
                if (charges.HasValue)
                {
                    modifier.Charges = charges.Value;
                    modifier.ConsumeWhenApplied = model.ConsumesEffect = true;
                    model.Notes.Add(label + ": 남은 굴림 " + charges.Value + "회");
                }
                foreach (var action in charges.HasValue ? Array.Empty<Kingmaker.ElementsSystem.GameAction>()
                    : rule.ActionsToTrigger?.Actions ?? Array.Empty<Kingmaker.ElementsSystem.GameAction>())
                {
                    if (Cosmetic(action)) continue;
                    if (simpleFact && action?.GetType() == typeof(Kingmaker.UnitLogic.Mechanics.Actions.ContextActionRemoveSelf))
                    { model.ConsumesEffect = true; modifier.ConsumeWhenApplied = true; }
                    else if (simpleFact && PassiveMarker(action)) model.Notes.Add(label + ": 후속 비수치 재사용 대기 표식");
                    else
                    {
                        supported = false;
                        var buffReference = CombatFields.Read(action, "m_Buff");
                        model.Notes.Add(label + ": 후속 효과 미지원 · " + (action?.GetType().Name ?? "null")
                            + (buffReference == null ? "" : " · buff=" + (CombatFields.ReferenceGuid(buffReference)?.ToString("N") ?? "unresolved"))
                            + " · simpleFact=" + simpleFact);
                    }
                }
                if (modifier.Rerolls < 0 || modifier.Rerolls > 16 || model.Modifiers.Count >= 8) supported = false;
                if (rule.DispellOn20 || rule.DispellOnRerollFinished)
                {
                    // The current snapshot can predict one roll. Later attacks /
                    // nested saves require tracking the consumed fact separately.
                    model.ConsumesEffect = true;
                    modifier.ConsumeWhenApplied |= rule.DispellOnRerollFinished;
                    modifier.ConsumeOn20 |= rule.DispellOn20;
                }
                if (modifier.SaveBonusDescriptor.HasValue && (modifier.ConsumeWhenApplied || modifier.ConsumeOn20) && !simpleFact)
                {
                    supported = false;
                    model.Notes.Add(label + ": 소모 시 함께 제거되는 다른 방어/특기 효과의 후속 내성 변화 미지원");
                }
                modifier.SingleRollComponentSource = simpleFact && factComponents.OfType<ModifyD20>().Count() == 1;
                if (simpleFact)
                    foreach (var source in factComponents.OfType<ModifyD20>())
                        modifier.RollOnlySourceChecks |= (D20CheckScope)source.Rule;
                modifier.SimpleAttackConsumption = kind == "attack" && simpleFact && D20RollLifecycle.Consumes(modifier);
                modifier.AttackOnlySource = modifier.SimpleAttackConsumption
                    && factComponents.All(part => !(part is ModifyD20 source) || (int)source.Rule == 1);
                modifier.SaveOnlySource = kind == "save" && simpleFact
                    && factComponents.All(part => !(part is ModifyD20 source) || source.Rule == RuleType.SavingThrow);
                modifier.ResistanceOnlySource = kind == "sr" && factComponents?.All(part =>
                    part?.GetType() == typeof(ModifyD20) && ((ModifyD20)part).Rule == RuleType.SpellResistance
                    || part?.GetType() == typeof(SpellDescriptorComponent) || PassiveResistanceSibling(part)) == true;
                model.Complete &= supported;
                model.Notes.Add(label + (supported ? ": " + (modifier.Replace ? "고정 굴림" : modifier.TakeBest ? "유리 재굴림" : "불리 재굴림") : ": 동적/추가 효과 판독 필요"));
                if (model.Modifiers.Count < 8 && modifier.Rerolls >= 0 && modifier.Rerolls <= 16) model.Modifiers.Add(modifier);
            }
            if (kind == "sr" && actor.State.Features.AzataFavorableMagic)
            { model.AfterRoll.Add(1); model.Notes.Add("유리한 마법: 관통 추가 굴림"); }
            if (kind == "save" && target != null && ability != null && target.State.Features.AzataFavorableMagic)
            { model.AfterRoll.Add(-1); model.Notes.Add("시전자 유리한 마법: 대상 내성 추가 굴림"); }
            if (kind == "save" && target != null && ability != null)
                foreach (var fact in target.Facts.List.Where(fact => fact.Active))
                foreach (var runtime in fact.Components)
                {
                    if (!CombatFields.Bool(runtime, "<IsSubscribedOnEventBus>k__BackingField")
                        || CombatFields.Component(runtime)?.GetType() != typeof(Kingmaker.UnitLogic.DemonSocothbenothAspect)) continue;
                    var rule = (Kingmaker.UnitLogic.DemonSocothbenothAspect)CombatFields.Component(runtime);
                    if (rule.UseSpellDescriptor && !ability.Blueprint.ComponentsArray.OfType<SpellDescriptorComponent>()
                        .Take(1).Any(component => component.Descriptor.HasAnyFlag((SpellDescriptor)rule.SpellDescriptor))) continue;
                    model.AfterRoll.Add(-1); model.Notes.Add(CombatFields.Label(fact) + ": 대상 내성 추가 굴림");
                }
            // Override and ReplaceOneWithMax use separate internal raw/override
            // fields. Do not guess their precedence without the full raw state.
            if (model.ReplaceOneWithMax && model.Modifiers.Any(modifier => modifier.Replace))
            { model.Complete = false; model.Notes.Add("고정 굴림과 자연 1 치환의 결합 미지원"); }
            if (model.AfterRoll.Count > 16) model.Complete = false;
            return model;
        }
        internal static double? SaveFailure(UnitEntityData target, UnitEntityData caster, AbilityData ability,
            SavingThrowType type, int bonus, int dc, bool persistent, out D20RollModel model)
        {
            model = Read(target, caster, "save", type, ability);
            var known = model.PredictedSaveFailure(bonus, dc, persistent);
            if (known.HasValue || model.Complete || model.TracksSaveConsumption || model.AfterRoll.Count > 16) return known;
            // A missing independent modifier need not erase the base save and
            // the supported rerolls. Do not certify remaining consumption state.
            try { return model.SaveFailure(bonus, dc, persistent); }
            catch (InvalidOperationException) { return null; }
            catch (ArgumentException) { return null; }
        }
    }
}
