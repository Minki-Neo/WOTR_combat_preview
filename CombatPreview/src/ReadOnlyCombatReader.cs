using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using Kingmaker.Blueprints;
using Kingmaker.Blueprints.Facts;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Enums;
using Kingmaker.Enums.Damage;
using Kingmaker.Items;
using Kingmaker.RuleSystem;
using Kingmaker.RuleSystem.Rules;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.FactLogic;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Mechanics.Properties;
using Kingmaker.UnitLogic.Mechanics.Components;
using Kingmaker.UnitLogic.Class.Kineticist.Properties;
using Kingmaker.UnitLogic.Parts;
using Kingmaker.Utility;

namespace CombatPreview
{
    // Build-specific adapter: only copied fields and audited pure predicates.
    // Never invoke component handlers, ContextValue.Calculate, reference.Get or Ensure.
    internal static class CombatFields
    {
        static readonly Dictionary<Type, Dictionary<string, System.Reflection.FieldInfo>> fields = new Dictionary<Type, Dictionary<string, System.Reflection.FieldInfo>>();
        internal static System.Reflection.FieldInfo Field(Type type, string name)
        {
            if (type == null) return null;
            lock (fields)
            {
                Dictionary<string, System.Reflection.FieldInfo> names;
                if (!fields.TryGetValue(type, out names)) fields[type] = names = new Dictionary<string, System.Reflection.FieldInfo>();
                System.Reflection.FieldInfo field;
                if (!names.TryGetValue(name, out field)) names[name] = field = AccessTools.Field(type, name);
                return field;
            }
        }
        // Cache metadata only. Every value is still read from the current object.
        internal static object Read(object o, string name) { return o == null ? null : Field(o.GetType(), name)?.GetValue(o); }
        internal static int Int(object o, string name, int fallback = 0) { var v = Read(o, name); return v == null ? fallback : Convert.ToInt32(v, CultureInfo.InvariantCulture); }
        internal static bool Bool(object o, string name)
        {
            if (o is EntityFactComponent component && name == "<IsSubscribedOnEventBus>k__BackingField")
                return component.IsSubscribedOnEventBus;
            return Read(o, name) as bool? == true;
        }
        internal static int? CachedStat(ModifiableValue stat)
        {
            if (stat == null) return null;
            string field = stat.InsightBonusesDisabled ? "<NoMoraleNoInsight>k__BackingField"
                : stat.MoraleBonusesDisabled ? "<NoMorale>k__BackingField" : "<ModifiedValue>k__BackingField";
            return Read(stat, field) as int?;
        }
        internal static object Blueprint(object fact) { return Read(fact, "<Blueprint>k__BackingField"); }
        internal static object Component(object runtime) => runtime is EntityFactComponent component
            ? component.SourceBlueprintComponent : Read(runtime, "<SourceBlueprintComponent>k__BackingField");
        internal static int Rank(object fact) { return Int(fact, "<Rank>k__BackingField", 1); }
        internal static string Label(object fact) { return (Blueprint(fact) as BlueprintUnitFact)?.Name ?? "활성 효과"; }
        internal static Guid? ReferenceGuid(object reference) => BlueprintReferenceIdentity.Read(reference, Read);
        internal static bool Reference(object reference, object blueprint)
        {
            if (reference == null || blueprint == null) return false;
            var bp = blueprint as SimpleBlueprint;
            if (bp == null) return false;
            var cached = Read(reference, "<Cached>k__BackingField");
            if (cached != null) return cached == blueprint;
            var guid = ReferenceGuid(reference);
            return guid.HasValue && guid.Value.ToString("N") == bp.AssetGuid.ToString().Replace("-", "");
        }
        internal static bool HasFact(UnitEntityData unit, object reference, object parameter = null)
        { return reference != null && unit.Facts.List.Any(f => f.Active && Reference(reference, Blueprint(f)) && (parameter == null || Equals(Read(f, "<Param>k__BackingField"), parameter))); }
        internal static bool Scalar(ContextValue value, object fact, out int amount)
        {
            amount = 0;
            if (value == null) return false;
            if (value.ValueType == ContextValueType.Simple) { amount = value.Value; return true; }
            var context = Read(fact, "m_Context");
            int[] data; int index;
            if (value.ValueType == ContextValueType.Rank) { data = Read(context, "m_Ranks") as int[]; index = (int)value.ValueRank; }
            else if (value.ValueType == ContextValueType.Shared) { data = Read(context, "m_SharedValues") as int[]; index = (int)value.ValueShared; }
            else return false;
            if (data == null || index < 0 || index >= data.Length) return false;
            amount = data[index]; return true;
        }
        internal static string FactStamp(object fact)
        {
            var c = Read(fact, "m_Context");
            return BetaIdentity.Id(fact) + ":" + Read(fact, "<IsActive>k__BackingField") + ":" + Rank(fact)
                + ":" + Read(fact, "m_IsOn") + ":" + Read(fact, "<IsStarted>k__BackingField") + ":" + Read(fact, "<IsSuppressed>k__BackingField") + ":" + ArrayStamp(c, "m_Ranks") + ":" + ArrayStamp(c, "m_SharedValues");
        }
        static string ArrayStamp(object context, string name)
        { var array = Read(context, name) as int[]; return array == null ? "?" : string.Join(",", array); }
    }
    internal sealed class CombatModifiers
    {
        internal int Attack, Damage, Ability, PendingAttack, PendingDamage;
        internal readonly List<string> Notes = new List<string>();
    }
    internal static class ActiveCombatReader
    {
        internal static IEnumerable<EntityFact> Enchantments(ItemEntity weapon)
        {
            // Read the existing manager list. RawFacts/GetAll and ItemEntity.Enchantments
            // can populate caches, so none of these getters are invoked.
            var collection = CombatFields.Read(weapon, "m_Enchantments");
            var manager = CombatFields.Read(collection, "<Manager>k__BackingField");
            var list = CombatFields.Read(manager, "m_Facts") as IEnumerable;
            if (list == null) yield break;
            int count = 0;
            foreach (var item in list) { if (++count > 128) throw new NotSupportedException("무기 마법부여 판독 한도"); var f = item as EntityFact; if (f != null && f.Active) yield return f; }
        }
        internal static UnitEntityData EnchantmentCaster(EntityFact fact)
            => (CombatFields.Read(fact, "m_CurrentContext") as MechanicsContext)?.MaybeCaster;

        internal static WeaponTraits Traits(ItemEntityWeapon weapon, UnitEntityData actor = null)
        {
            var description = weapon.Blueprint.DamageType;
            var t = new WeaponTraits { PrimaryKind = DefenseReader.Classify(description), Reality = (int?)description?.Common?.Reality,
                Alignment = (int?)description?.Common?.Alignment ?? 0 };
            var physical = description?.Physical;
            EffectAudit.Evaluate("weapon-reality");
            if (physical == null) t.Known = false;
            else
            {
                t.Form = CombatFields.Int(physical, "Form"); t.Materials = CombatFields.Int(physical, "Material");
                t.Enhancement = CombatFields.Int(physical, "Enhancement"); t.EnhancementTotal = CombatFields.Int(physical, "EnhancementTotal");
            }
            var enchantments = CombatFields.Read(weapon, "m_Enchantments");
            if (enchantments != null && CombatFields.Read(CombatFields.Read(enchantments, "<Manager>k__BackingField"), "m_Facts") == null)
            { t.Known = false; t.Notes.Add("무기 마법부여 목록 미확인"); }
            int enhancement = 0, stack = 0, total = 0, weaponExtra = 0;
            var features = weapon.Wielder?.State?.Features;
            int extraPerEnchantment = features?.AdvancedFakeEnhancement == true ? 2 : features?.FakeEnhancement == true ? 1 : 0;
            foreach (var fact in Enchantments(weapon))
                foreach (var runtime in fact.Components)
                {
                    var c = CombatFields.Component(runtime);
                    if (c == null) continue;
                    if (c is WeaponReality reality && runtime.IsSubscribedOnEventBus)
                    {
                        t.RealityMask |= (int)reality.Reality;
                        EffectAudit.Decide(fact, reality, "weapon-reality", new EffectDecision(EffectDisposition.Applied, (int)reality.Reality));
                    }
                    else if (c.GetType() == typeof(WeaponEnergyDamageDice) && runtime.IsSubscribedOnEventBus)
                    {
                        var energy = (WeaponEnergyDamageDice)c;
                        var dice = energy.EnergyDamageDice;
                        var term = WeaponEffectMath.EnergyDice(energy.Element.ToString(), dice.Rolls, Math.Max(1, dice.Dice.Sides()));
                        WeaponEnchantmentDefense.Apply(fact, term);
                        t.EnergyDice.Add(new DamageComponentSnapshot(term, false, null, CombatFields.Label(fact), EffectAudit.TracedSource(fact)));
                        t.Notes.Add(CombatFields.Label(fact) + ": " + term.Kind + " " + dice);
                    }
                    else if (c.GetType() == typeof(WeaponAngelDamageDice) && runtime.IsSubscribedOnEventBus)
                    {
                        var angel = (WeaponAngelDamageDice)c;
                        var dice = angel.EnergyDamageDice;
                        var caster = EnchantmentCaster(fact);
                        bool maximize = caster != null && CombatFields.HasFact(caster, CombatFields.Read(angel, "m_MaximizeFeature"));
                        var term = WeaponEffectMath.EnergyDice(angel.Element.ToString(),
                            maximize ? dice.MaxValue(0, false) : dice.Rolls, maximize ? 1 : Math.Max(1, dice.Dice.Sides()));
                        WeaponEnchantmentDefense.Apply(fact, term);
                        t.EnergyDice.Add(new DamageComponentSnapshot(term, false, null, CombatFields.Label(fact), EffectAudit.TracedSource(fact)));
                        t.Notes.Add(CombatFields.Label(fact) + ": " + term.Kind + " " + (maximize ? dice.MaxValue(0, false).ToString() : dice.ToString()));
                    }
                    else if (c.GetType() == typeof(WeaponEnhancementBonus))
                    {
                        var e = (WeaponEnhancementBonus)c;
                        if (e.Stack) stack += e.EnhancementBonus; else enhancement = Math.Max(enhancement, e.EnhancementBonus);
                        total += e.EnhancementBonus + extraPerEnchantment;
                        weaponExtra = Math.Max(weaponExtra, extraPerEnchantment);
                    }
                    else if (c.GetType() == typeof(WeaponMaterial)) t.Materials |= (int)((WeaponMaterial)c).Material;
                    else if (c.GetType() == typeof(WeaponAlignment)) t.Alignment |= (int)((WeaponAlignment)c).Alignment;
                }
            t.Enhancement = Math.Max(t.Enhancement, enhancement + stack); t.EnhancementTotal = Math.Max(t.EnhancementTotal, total);
            ActorWeaponEffects.Enhance(actor, weapon, t, weaponExtra);
            if (weaponExtra != 0) t.Notes.Add("장착자 효과: 무기 마법부여 추가 강화 +" + weaponExtra);
            t.Notes.Add("무기 강화 +" + t.Enhancement + " · 관통 강화 합계 " + t.EnhancementTotal + " · 재질 " + (PhysicalDamageMaterial)t.Materials + " · 성향 " + (DamageAlignment)t.Alignment);
            return t;
        }
        internal static WeaponTraits CompletedTraits(RuleCalculateWeaponStats stats)
        {
            var t = Traits(stats.Weapon);
            var extra = CombatFields.Read(stats.Enhancement, "m_ExtraBonus") as ModifiableBonus;
            t.ExtraEnhancement = extra?.Modifiers.Where(m => m.Descriptor == ModifierDescriptor.Enhancement)
                .Select(m => m.Value).DefaultIfEmpty().Max() ?? 0;
            t.Enhancement = stats.Enhancement; t.EnhancementTotal = stats.EnhancementTotal; t.Alignment |= (int)stats.Alignment;
            var head = stats.DamageDescription.FirstOrDefault()?.TypeDescription;
            if (head != null)
            {
                t.PrimaryKind = DefenseReader.Classify(head);
                t.Reality = (int?)head.Common?.Reality;
                if (t.PrimaryKind == DamageKind.Physical && head.Physical != null)
                {
                    t.Form = (int)head.Physical.Form;
                    t.Materials = (int)head.Physical.Material;
                    if (head.Common != null) t.Alignment = (int)head.Common.Alignment;
                }
            }
            return t;
        }
        static int CachedEnhancement(ModifiableValue value)
        {
            var dict = CombatFields.Read(value, "ModifierList") as IDictionary;
            if (dict == null || !dict.Contains(ModifierDescriptor.Enhancement)) return 0;
            var mods = dict[ModifierDescriptor.Enhancement] as IEnumerable;
            int best = 0;
            if (mods != null) foreach (var m in mods) if (CombatFields.Int(m, "StackMode") != 1) best = Math.Max(best, CombatFields.Int(m, "ModValue"));
            return best;
        }
        static int? PendingDefensiveAttack(UnitEntityData unit, ModifierEntry entry, AddStatBonusAbilityValue bonus)
        {
            if (bonus.Stat != StatType.AdditionalAttackBonus || bonus.Descriptor != ModifierDescriptor.None
                || bonus.Value?.ValueType != ContextValueType.Rank) return null;
            var rank = entry.PendingBuff.ComponentsArray.Where(c => c is ContextRankConfig
                && Equals(CombatFields.Read(c, "m_Type"), bonus.Value.ValueRank)).ToArray();
            if (rank.Length != 1 || CombatFields.Read(rank[0], "m_BaseValueType")?.ToString() != "CustomProperty") return null;
            var property = LoadedBlueprintReader.Read(CombatFields.Read(rank[0], "m_CustomProperty")) as BlueprintUnitProperty;
            if (property == null || (int)property.OperationOnComponents != 0) return null;
            var getters = property.ComponentsArray.OfType<PropertyValueGetter>().ToArray();
            if (getters.Length != 1 || getters[0].GetType() != typeof(FightingDefensivelyAttackPenaltyProperty)) return null;
            var getter = getters[0];
            var settings = CombatFields.Read(getter, "Settings");
            if (settings != null && (CombatFields.Int(settings, "m_Progression", -1) != 0
                || CombatFields.Int(settings, "m_LimitType", -1) != 0 || CombatFields.Bool(settings, "m_Negate"))) return null;
            if (!(CombatFields.Read(getter, "m_Features") is BlueprintUnitFactReference[] general)
                || !(CombatFields.Read(getter, "m_DuelingFeatures") is BlueprintUnitFactReference[] dueling)) return null;

            // The property subtracts ranks per reference, including repeated references.
            int Ranks(BlueprintUnitFactReference[] features) => features.Sum(feature =>
                unit.Facts.List.FirstOrDefault(fact => fact.Active && CombatFields.Reference(feature, CombatFields.Blueprint(fact)))?.GetRank() ?? 0);
            bool usesDuelingSword = PrimaryOrSecondaryDuelingSword(unit);
            bool half = CombatFields.HasFact(unit, CombatFields.Read(getter, "m_HalfBuff"));
            if (CombatFields.Read(rank[0], "m_Progression")?.ToString() != "MultiplyByModifier") return null;
            return WeaponEffectMath.DefensiveAttackModifier(property.BaseValue, Ranks(general),
                usesDuelingSword ? Ranks(dueling) : 0, half, CombatFields.Int(rank[0], "m_StepLevel"),
                CombatFields.Bool(rank[0], "m_UseMin") ? (int?)CombatFields.Int(rank[0], "m_Min") : null,
                CombatFields.Bool(rank[0], "m_UseMax") ? (int?)CombatFields.Int(rank[0], "m_Max") : null);
        }
        static bool PrimaryOrSecondaryDuelingSword(UnitEntityData unit)
            => unit.Body?.PrimaryHand?.MaybeWeapon?.Blueprint.Category == WeaponCategory.DuelingSword
                || BetaReader.Secondary(unit)?.Blueprint.Category == WeaponCategory.DuelingSword;
        internal static CombatModifiers Read(UnitEntityData unit, UnitEntityData target, ItemEntityWeapon weapon, int bab, bool full, bool twoHands, int initialAbility, WeaponTraits traits, bool lockedAbility = false)
        {
            var result = new CombatModifiers { Ability = initialAbility };
            var typedAttack = new List<ProjectedModifier>();
            var activeTypedAttack = new List<ProjectedModifier>();
            // The attack rule compares enhancement with its displayed stat modifier.
            // Weapon damage copies the stat entries and then adds the weapon enhancement.
            result.Attack = Math.Max(0, traits.Enhancement - CachedEnhancement(unit.Stats.AdditionalAttackBonus));
            result.Damage = traits.Enhancement;
            if (traits.Enhancement != 0) result.Notes.Add("무기 강화: AB +" + result.Attack + ", 피해 +" + result.Damage);
            EffectAudit.Evaluate("attack");
            foreach (var entry in PendingAttackEffects.Entries(unit, weapon, full, result.Notes))
            {
                var fact = entry.Fact; var c = entry.Component;
                int attack = 0, damage = 0; bool supported = true;
                ModifierDescriptor? typedDescriptor = null;
                try
                {
                    if (entry.Pending && c.GetType() == typeof(AddStatBonus))
                    {
                        var a = (AddStatBonus)c;
                        if (a.Descriptor != ModifierDescriptor.UntypedStackable && a.Descriptor != ModifierDescriptor.Penalty) throw new NotSupportedException("예약 능력치 보정 중첩");
                        int amount = SupportedCombatRules.AttackModifier(a.Value, bab, 1, a.ScaleByBasicAttackBonus);
                        if (a.Stat == StatType.AdditionalAttackBonus) attack = amount;
                        else if (a.Stat == StatType.AdditionalDamage) damage = amount;
                    }
                    else if (entry.Pending && c.GetType() == typeof(AddStatBonusAbilityValue)
                        && ((AddStatBonusAbilityValue)c).Stat == StatType.AdditionalAttackBonus)
                    {
                        attack = PendingDefensiveAttack(unit, entry, (AddStatBonusAbilityValue)c)
                            ?? throw new NotSupportedException("예약 동적 명중 보정");
                    }
                    else if (c.GetType() == typeof(WeaponParametersAttackBonus))
                    {
                        var a = (WeaponParametersAttackBonus)c;
                        if ((a.OnlyForFullAttack && !full) || !WeaponParameterDamageReader.MatchesWeapon(c, unit, weapon, twoHands, false)) continue;
                        if (a.Descriptor != ModifierDescriptor.UntypedStackable && a.Descriptor != ModifierDescriptor.Penalty)
                            typedDescriptor = a.Descriptor;
                        int value = a.AttackBonus;
                        if (a.UseContextIstead && ((entry.Pending && a.ContextAttackBonus?.ValueType != ContextValueType.Simple) || !CombatFields.Scalar(a.ContextAttackBonus, fact, out value))) throw new NotSupportedException("동적 명중 수치");
                        attack = SupportedCombatRules.AttackModifier(value, bab, entry.Pending ? 1 : CombatFields.Rank(fact), a.ScaleByBasicAttackBonus,
                            CombatFields.HasFact(unit, CombatFields.Read(c, "m_MultiplierFact")) ? a.Multiplier : 1);
                    }
                    else if (WeaponParameterDamageReader.Handles(c))
                    {
                        if (entry.Pending)
                            damage = WeaponParameterDamageReader.ProjectPending(unit, weapon, bab, twoHands, fact, c, result.Notes);
                        else continue;
                    }
                    else if (!entry.Pending && TwoWeaponAttackReader.TryRead(unit, weapon, full, fact, c, out int twoWeaponAttack))
                        attack = twoWeaponAttack;
                    else if (AttackAbilityReader.TryApply(unit, weapon, fact, c, ref result.Ability, result.Notes, lockedAbility)) continue;
                    else if (c.GetType() == typeof(AttackTypeAttackBonus))
                    {
                        var a = (AttackTypeAttackBonus)c;
                        if ((a.CheckFact && !CombatFields.HasFact(unit, CombatFields.Read(c, "m_RequiredFact"))) || a.Type.IsSuitableWeapon(weapon.Blueprint) == a.AllTypesExcept) continue;
                        if ((entry.Pending && a.Value?.ValueType != ContextValueType.Simple) || !CombatFields.Scalar(a.Value, fact, out int value))
                            throw new NotSupportedException("동적 공격 유형 수치");
                        typedDescriptor = a.Descriptor;
                        attack = checked(value * a.AttackBonus * (entry.Pending ? 1 : CombatFields.Rank(fact)));
                    }
                    else if (AttackEffectReader.TryAttack(unit, target, fact, c, weapon.Blueprint.Category.ToString(),
                        weapon.Blueprint.IsRanged, result.Notes, out int sharedAttack)) attack = sharedAttack;
                    else if (AttackEffectReader.IsDistanceDamage(c) && !entry.Pending) continue;
                    else if (WeaponGroupAttackReader.Handles(c) || WeaponGroupDamageReader.Handles(c))
                    {
                        if (entry.Pending) EffectAudit.Skip(fact, c, "weapon-group", "ProjectedGroupEffect");
                        continue;
                    }
                    else { supported = false; EffectAudit.Candidate(fact, c, "weapon"); }
                }
                catch (NotSupportedException e) { EffectAudit.Skip(fact, c, "weapon", e.Message); result.Notes.Add("미확인 " + CombatFields.Label(fact) + ": " + e.Message); continue; }
                if (supported && (attack != 0 || damage != 0))
                {
                    if (typedDescriptor is ModifierDescriptor descriptor)
                    {
                        var modifier = new ProjectedModifier { Value = attack, Descriptor = (int)descriptor, Stacks = descriptor.IsStackable() };
                        typedAttack.Add(modifier);
                        if (!entry.Pending) activeTypedAttack.Add(modifier);
                    }
                    else result.Attack += attack;
                    result.Damage += damage;
                    if (entry.Pending) { if (!typedDescriptor.HasValue) result.PendingAttack += attack; result.PendingDamage += damage; }
                    result.Notes.Add(entry.Label + ": AB " + attack.ToString("+0;-0;0") + ", 피해 " + damage.ToString("+0;-0;0"));
                }
            }
            WeaponGroupAttackReader.Append(unit, weapon.Blueprint.FighterGroup, typedAttack, activeTypedAttack, result.Notes);
            int typedTotal = RuleBonusMath.Sum(typedAttack);
            result.Attack += typedTotal;
            result.PendingAttack += typedTotal - RuleBonusMath.Sum(activeTypedAttack);
            return result;
        }
    }
}
