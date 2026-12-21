using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.Blueprints.Items.Armors;
using Kingmaker.Blueprints.Items.Ecnchantments;
using Kingmaker.Blueprints.Items.Equipment;
using Kingmaker.Designers.Mechanics.EquipmentEnchants;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;
using Kingmaker.PubSubSystem;
using Kingmaker.RuleSystem.Rules.Abilities;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Blueprints;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.FactLogic;

namespace CombatPreview
{
    internal static class SpellFailureReader
    {
        internal static void Append(AbilityData ability, UnitEntityData caster, UnitEntityData target, Dictionary<string, object> metadata)
        {
            if (caster.Blueprint.IsCheater) return;
            var book = SpellCasterLevelReader.Book(ability, caster) ?? ability.Fact?.Spellbook;
            bool unreadBook = book == null && ability.SpellbookBlueprint != null;
            var usable = ItemSpellParameterReader.Item(ability)?.Blueprint as BlueprintItemEquipmentUsable;
            bool ordinary = ability.Blueprint.IsSpell && ability.StickyTouch == null;
            bool? arcane = ArcaneApplies(ability, book, unreadBook, usable);
            if (!ordinary && arcane == false) return;

            const string castStage = "cast-failure", arcaneStage = "arcane-failure";
            EffectAudit.Evaluate(castStage);
            if (arcane == true) EffectAudit.Evaluate(arcaneStage);
            var equipped = EquippedEffectIndex.Read(caster);
            var active = ActiveEffectIndex.Read(caster).Concat(equipped.Components).Distinct();
            bool complete = true;
            if (!arcane.HasValue) Unknown(null, null, arcaneStage, "UnreadableSpellbook");
            if (!equipped.Complete) Unknown(null, null, castStage, "EquippedEffectsIncomplete");

            int ordinaryChance = 0;
            var counts = new Dictionary<string, object>();
            if (ordinary)
            {
                foreach (var runtime in active)
                {
                    if (!runtime.IsSubscribedOnEventBus) continue;
                    var part = runtime.SourceBlueprintComponent;
                    int? chance = null;
                    if (part?.GetType() == typeof(AddSpellFailureChance))
                    {
                        if (usable?.Type != UsableItemType.Potion) chance = ((AddSpellFailureChance)part).Chance;
                    }
                    else if (part?.GetType() == typeof(AddSpellTypeFailureChance))
                    {
                        var source = (AddSpellTypeFailureChance)part;
                        if (unreadBook) { Unknown(runtime.Fact, part, castStage, "UnreadableFailureSourceSpellbook"); continue; }
                        var definition = book?.Blueprint;
                        if (definition != null && (source.Arcane && definition.IsArcane || source.Alchemist && definition.IsAlchemist ||
                            source.Divine && !definition.IsArcane && !definition.IsAlchemist)) chance = source.Chance;
                    }
                    else if (part is AddCasterSpellFailureChance)
                    {
                        Unknown(runtime.Fact, part, castStage, "CasterFailureConditionUnmodeled");
                        continue;
                    }
                    else continue;

                    int delta = chance.HasValue ? Math.Max(0, chance.Value - ordinaryChance) : 0;
                    if (chance.HasValue) ordinaryChance = Math.Max(ordinaryChance, chance.Value);
                    EffectAudit.Decide(runtime.Fact, part, castStage, new EffectDecision(
                        !chance.HasValue ? EffectDisposition.Ineligible : delta > 0 ? EffectDisposition.Applied : EffectDisposition.Suppressed, delta));
                }
                foreach (var runtime in ActiveEffectIndex.Read(target))
                    if (runtime.IsSubscribedOnEventBus && runtime.SourceBlueprintComponent is AddAttackerSpellFailureChance)
                        Unknown(runtime.Fact, runtime.SourceBlueprintComponent, castStage, "TargetFailureConditionUnmodeled");
            }

            long arcaneChance = 0;
            if (arcane == true) arcaneChance = ReadArcane(caster, active, counts);
            double? pass = ordinaryChance >= 100 || complete && arcaneChance >= 100 ? 0
                : complete ? (double?)SpellFailureMath.Pass(ordinaryChance, arcaneChance) : null;
            if (pass == 1 && !EffectAudit.TraceSources) return;
            counts["ordinaryChance"] = ordinaryChance;
            counts["arcaneChance"] = arcane == true ? (long?)arcaneChance : null;
            counts["pass"] = pass;
            counts["status"] = complete ? "Estimated" : "PartialInputs";
            metadata["castFailureCheck"] = counts;

            void Unknown(object fact, object part, string stage, string reason)
            {
                complete = false;
                EffectAudit.Skip(fact, part, stage, reason, "partial");
            }

            long ReadArcane(UnitEntityData unit, IEnumerable<EntityFactComponent> sources, Dictionary<string, object> details)
            {
                var body = unit.Body;
                ItemEntityArmor armor = null, shield = null;
                if (body == null) Unknown(null, null, arcaneStage, "BodyUnavailable");
                else if (!body.IsPolymorphed || body.IsPolymorphKeepSlots)
                {
                    armor = BetaReader.SlotItemForWeaponRule(body.Armor, out bool armorRead) as ItemEntityArmor;
                    if (!armorRead && body.Armor != null) Unknown(null, null, arcaneStage, "ArmorSlotUnavailable");
                    if (body.HandsAreEnabled)
                    {
                        var item = BetaReader.SlotItemForWeaponRule(body.SecondaryHand, out bool offhandRead) as ItemEntityShield;
                        if (item != null) shield = item.ArmorComponent;
                        if (!offhandRead || item != null && shield == null)
                            Unknown(null, null, arcaneStage, "ShieldSlotUnavailable");
                    }
                }

                var armorType = ReadType(armor);
                var shieldType = ReadType(shield);
                if (armorType != null && !armorType.IsArmor) { armor = null; armorType = null; }
                ArmorProficiencyGroup? armorGroup = armorType?.ProficiencyGroup;
                var extra = new List<EntityFactComponent>();
                AddEnchantments(armor);
                AddEnchantments(shield);
                bool ignoreArmor = false, ignoreShield = false;
                var traced = EffectAudit.TraceSources ? new List<Dictionary<string, object>>() : null;
                long armorShift = 0, shieldShift = 0, universal = 0;
                foreach (var runtime in sources.Concat(extra).Distinct())
                {
                    if (!runtime.IsSubscribedOnEventBus) continue;
                    var part = runtime.SourceBlueprintComponent;
                    var type = part?.GetType();
                    long armorDelta = 0, shieldDelta = 0, universalDelta = 0;
                    bool applied;
                    if (type == typeof(ArcaneArmorProficiency))
                    {
                        var proficiency = ((ArcaneArmorProficiency)part).Armor;
                        if (proficiency == null)
                        { Unknown(runtime.Fact, part, arcaneStage, "ArmorProficiencyListUnavailable"); continue; }
                        bool a = armorGroup.HasValue && proficiency.Contains(armorGroup.Value);
                        bool s = shieldType != null && proficiency.Contains(shieldType.ProficiencyGroup);
                        ignoreArmor |= a;
                        ignoreShield |= s;
                        applied = a || s;
                    }
                    else if (type == typeof(AdvanceArmorStats))
                    {
                        var owner = (runtime.Fact as ItemEnchantment)?.Owner;
                        var shift = ((AdvanceArmorStats)part).ArcaneSpellFailureShift;
                        if (owner != null && ReferenceEquals(owner, armor)) armorDelta = shift;
                        if (owner != null && ReferenceEquals(owner, shield)) shieldDelta = shift;
                        applied = armorDelta != 0 || shieldDelta != 0;
                    }
                    else if (type == typeof(ArcaneSpellFailureIncrease))
                    {
                        var increase = (ArcaneSpellFailureIncrease)part;
                        long amount = (long)increase.Bonus * runtime.Fact.GetRank();
                        if (increase.ToShield) shieldDelta = amount;
                        else if (increase.Universal) universalDelta = amount;
                        else armorDelta = amount;
                        applied = universalDelta != 0 || armorType != null && armorDelta != 0 || shieldType != null && shieldDelta != 0;
                    }
                    else if (type == typeof(ArcaneSpellFailureModify))
                    {
                        var modify = (ArcaneSpellFailureModify)part;
                        int rank = runtime.Fact.GetRank();
                        try
                        {
                            if (armorType != null) armorDelta = SpellFailureMath.EquipmentShift(armorType.ArcaneSpellFailureChance, modify.ArmorMultiplier, modify.ArmorAddition, rank);
                            if (shieldType != null) shieldDelta = SpellFailureMath.EquipmentShift(shieldType.ArcaneSpellFailureChance, modify.ShieldMultiplier, modify.ShieldAddition, rank);
                        }
                        catch (OverflowException)
                        { Unknown(runtime.Fact, part, arcaneStage, "ArcaneFailureShiftOutOfRange"); continue; }
                        applied = armorDelta != 0 || shieldDelta != 0;
                    }
                    else
                    {
                        if (part is IInitiatorRulebookHandler<RuleCalculateArcaneSpellFailureChance> ||
                            runtime is IInitiatorRulebookHandler<RuleCalculateArcaneSpellFailureChance>)
                            Unknown(runtime.Fact, part ?? (object)runtime, arcaneStage, "UnhandledArcaneFailureModifier");
                        continue;
                    }

                    armorShift += armorDelta; shieldShift += shieldDelta; universal += universalDelta;
                    if (applied && traced != null)
                    {
                        if (traced.Count < 48)
                            traced.Add(new Dictionary<string, object> {
                                { "source", EffectAudit.TracedSource(runtime.Fact) }, { "component", type.Name },
                                { "armor", armorDelta }, { "shield", shieldDelta }, { "universal", universalDelta }
                            });
                        else details["arcaneAdjustmentsTruncated"] = true;
                    }
                    EffectAudit.Decide(runtime.Fact, part, arcaneStage,
                        new EffectDecision(applied ? EffectDisposition.Applied : EffectDisposition.Ineligible));
                }
                details["armor"] = BetaIdentity.Id(armor);
                details["shieldArmorComponent"] = BetaIdentity.Id(shield);
                details["armorBase"] = armorType?.ArcaneSpellFailureChance;
                details["shieldBase"] = shieldType?.ArcaneSpellFailureChance;
                details["armorShift"] = armorShift;
                details["shieldShift"] = shieldShift;
                details["universalShift"] = universal;
                details["ignoreArmor"] = ignoreArmor;
                details["ignoreShield"] = ignoreShield;
                if (traced?.Count > 0) details["arcaneAdjustments"] = traced.ToArray();
                return SpellFailureMath.ArcaneChance(armorType?.ArcaneSpellFailureChance, shieldType?.ArcaneSpellFailureChance,
                    armorShift, shieldShift, universal, ignoreArmor, ignoreShield);

                BlueprintArmorType ReadType(ItemEntityArmor item)
                {
                    if (item == null) return null;
                    var loaded = LoadedBlueprintReader.Read(CombatFields.Read(item.Blueprint, "m_Type")) as BlueprintArmorType;
                    if (loaded == null) Unknown(null, item, arcaneStage, "ArmorTypeUnavailable");
                    return loaded;
                }

                void AddEnchantments(ItemEntityArmor item)
                {
                    if (item == null) return;
                    var collection = CombatFields.Read(item, "m_Enchantments");
                    if (collection != null && !(CombatFields.Read(CombatFields.Read(collection, "<Manager>k__BackingField"), "m_Facts") is IEnumerable))
                    {
                        Unknown(null, item, arcaneStage, "ArmorEnchantmentsUnavailable");
                        return;
                    }
                    try
                    {
                        foreach (var fact in ActiveCombatReader.Enchantments(item))
                        foreach (var runtime in fact.Components)
                        {
                            extra.Add(runtime);
                            if (ReferenceEquals(item, armor) && armorType != null && runtime.SourceBlueprintComponent is MithralEnchantment)
                                armorGroup = armorType.ProficiencyGroup == ArmorProficiencyGroup.Heavy ? ArmorProficiencyGroup.Medium
                                    : armorType.ProficiencyGroup == ArmorProficiencyGroup.Medium ? ArmorProficiencyGroup.Light : armorGroup;
                        }
                    }
                    catch (NotSupportedException) { Unknown(null, item, arcaneStage, "ArmorEnchantmentsUnavailable"); }
                }
            }
        }

        static bool? ArcaneApplies(AbilityData ability, Kingmaker.UnitLogic.Spellbook book, bool unreadBook,
            BlueprintItemEquipmentUsable usable)
        {
            if (ability.Blueprint.ComponentsArray.Any(part => part is AbilityDeliverTouch)) return false;
            if (book == null) return unreadBook ? (bool?)null : false;
            if (book.IsStandaloneMythic) return false;
            if (CombatFields.Bool(ability, "m_SourceTypeSet") && CombatFields.Read(ability, "m_SpellSource") is SpellSource cached)
                return cached == SpellSource.Arcane;
            var forced = ability.Blueprint.ComponentsArray.OfType<SpellTypeOverride>().FirstOrDefault();
            if (forced != null) return forced.Type == SpellSource.Arcane;
            if (usable != null && usable.Type != UsableItemType.Scroll) return false;
            return (ability.Blueprint.Type == AbilityType.Spell || ability.Blueprint.Type == AbilityType.SpellLike)
                && book.Blueprint.IsArcane;
        }
    }
}
