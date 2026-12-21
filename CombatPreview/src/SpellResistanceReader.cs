using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Abilities.Blueprints;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class SpellResistanceReader
    {
        internal static bool Applies(object source, AbilityData ability, UnitEntityData caster)
        {
            if (CombatFields.Read(source, "Alignment") is AlignmentComponent alignment
                && !SpellDescriptorOperations.HasAnyFlag(ability.SpellDescriptor, SpellDescriptorOperations.GetAlignmentDescriptor(alignment))
                && !caster.Alignment.ValueRaw.HasComponent(alignment)) return false;
            if (CombatFields.Read(source, "SpellDescriptor") is SpellDescriptor descriptor
                && !SpellDescriptorOperations.HasAnyFlag(ability.SpellDescriptor, descriptor)) return false;
            return !(CombatFields.Read(source, "SpellSchool") is SpellSchool school) || ability.SpellSchool == school;
        }

        internal static int? Threshold(AbilityData ability, UnitEntityData caster, UnitEntityData target,
            bool piercing, Dictionary<string, object> metadata)
        {
            var part = target.Get<UnitPartSpellResistance>();
            if (part == null) return 0;
            if (!(CombatFields.Read(part, "m_SRs") is IList entries)
                || !(CombatFields.Read(part, "Bonuses") is IDictionary bonuses)) return null;
            int registered = entries.Cast<object>().Where(entry => Applies(entry, ability, caster))
                .Select(entry => (int)CombatFields.Read(entry, "Value")).DefaultIfEmpty(0).Max();
            int additional = bonuses.Values.Cast<int>().Sum();
            bool ignoreRegistered = ability.Blueprint.IgnoreSpellResistanceForAlly && !target.Group.IsEnemy(caster.Group);
            TraceThreshold(metadata, target, piercing, ignoreRegistered, ability.SpellDescriptor, ability.SpellSchool);
            return SpellPreviewMath.ResistanceThreshold(registered, ignoreRegistered, additional, part.AllSRPenalty, piercing);
        }

        internal static bool HasTargetResistanceTrigger(UnitEntityData target)
            => ActiveEffectIndex.Read(target).Any(entry => entry.IsSubscribedOnEventBus
                && entry.SourceBlueprintComponent is Kingmaker.UnitLogic.Mechanics.Components.AddTargetSpellResistanceCheckTrigger);

        internal static SpellCheckRecord Roll(AbilityData ability, UnitEntityData caster, UnitEntityData target,
            int casterLevel, int threshold, Dictionary<string, object> metadata, int checkPenalty = 0, bool trackRepeated = false,
            string sharedAttackFact = null, bool allowSharedAttackLifecycle = false,
            Dictionary<string, D20RollLifecycle.FactSlot> sharedSlots = null, ProjectileRerollSequence attackSequence = null,
            SpellCastD20State castD20 = null, bool allowSingleRollCastAverage = false)
        {
            bool? useSkill = SpellPenetrationPreview.UsesSkillCheck(caster, casterLevel, metadata, out var skill);
            int bonus = SpellPenetrationPreview.Bonus(caster, ability.Blueprint, out bool unsupported, out var sources);
            metadata["penetrationSources"] = sources;
            metadata["knownPenetrationBonus"] = bonus;
            if (unsupported) metadata["partialPenetrationBonus"] = true;
            int effectiveBonus = checked(bonus + checkPenalty);
            bool averageCast = allowSingleRollCastAverage && castD20?.MixedDelivery == true && !HasTargetResistanceTrigger(target);
            if (useSkill == true)
                return SpellResistanceSkillReader.Read(caster, skill, threshold, effectiveBonus, unsupported, metadata,
                    sharedAttackFact, allowSharedAttackLifecycle && (sharedAttackFact != null || sharedSlots != null)
                        && !HasTargetResistanceTrigger(target), sharedSlots, attackSequence, castD20, averageCast,
                    trackRepeated && !HasTargetResistanceTrigger(target));
            if (!useSkill.HasValue)
                return new SpellCheckRecord { Kind = "sr", Type = "SpellResistance", Status = "Unavailable",
                    Source = "cached-basic-partial-model", Reason = "UnknownSkillReplacementProgression", Threshold = threshold };
            int penetration = checked(casterLevel + effectiveBonus);
            var rollModel = ActiveD20Reader.Read(caster, target, "sr", ability: ability);
            double? average = averageCast && rollModel.Complete
                ? castD20.AverageSingleRoll(rollModel, model => model.Resistance(penetration, threshold)) : null;
            if (castD20 != null && attackSequence?.InitialRemoved == null) rollModel = castD20.Apply(rollModel);
            double? pass = rollModel.Complete ? average ?? rollModel.Resistance(penetration, threshold) : null;
            if (average.HasValue) metadata["preDeliveryD20Averaged"] = true;
            bool sharesGroup = sharedSlots != null && rollModel.Modifiers.Any(modifier =>
                modifier.FactKey != null && sharedSlots.ContainsKey(modifier.FactKey));
            bool sharesAttack = sharesGroup || sharedAttackFact != null
                && rollModel.Modifiers.Any(modifier => modifier.FactKey == sharedAttackFact);
            var repeated = (sharesAttack ? allowSharedAttackLifecycle : trackRepeated)
                && pass.HasValue && (rollModel.ConsumesEffect || sharesAttack)
                && (!sharesGroup || attackSequence?.ByRemoved != null) && !HasTargetResistanceTrigger(target)
                ? D20RollLifecycle.ReadResistance(rollModel, penetration, threshold, !ReferenceEquals(caster, target),
                    sharedAttackFact, sharesGroup ? attackSequence : null) : null;
            bool unresolvedShared = sharesAttack && repeated == null;
            if (unresolvedShared)
            {
                EffectAudit.Skip(ability, null, "sequence", "SharedProjectileResistanceLifecycleUnavailable", "partial");
                pass = null;
            }
            return new SpellCheckRecord {
                Kind = "sr", Type = "SpellResistance", Status = pass.HasValue ? "Estimated" : "Unavailable",
                Reason = unsupported ? "SomePenetrationModifiersUnavailable"
                    : unresolvedShared ? "SharedProjectileResistanceLifecycleUnavailable" : "BasicPenetrationWithSupportedBonuses",
                Source = "cached-basic-partial-model", Probability = pass, Bonus = penetration, Threshold = threshold,
                D20Model = rollModel.Data(), RepeatedResistance = repeated, UnresolvedSharedAttackResistance = unresolvedShared
            };
        }

        internal static void TraceThreshold(Dictionary<string, object> values,
            UnitEntityData target, bool piercing, bool ignoreRegistered, object descriptor, object school)
        {
            if (Main.Settings?.LocalDiagnostics != true || !Main.Settings.TraceCombatSources) return;
            var part = target?.Get<UnitPartSpellResistance>();
            var entries = CombatFields.Read(part, "m_SRs") as IList;
            if (entries == null) return;
            var rows = entries.Cast<object>().Select(entry => new Dictionary<string, object> {
                { "id", CombatFields.Read(entry, "Id") }, { "factId", CombatFields.Read(entry, "FactId") },
                { "value", CombatFields.Read(entry, "Value") }, { "alignment", CombatFields.Read(entry, "Alignment") },
                { "descriptor", CombatFields.Read(entry, "SpellDescriptor") }, { "school", CombatFields.Read(entry, "SpellSchool") }
            }).ToArray();
            values["srThresholdInputs"] = new Dictionary<string, object> {
                { "descriptor", descriptor }, { "school", school }, { "registered", rows }, { "bonuses", (CombatFields.Read(part, "Bonuses") as IDictionary)?.Values.Cast<int>().ToArray() },
                { "penalty", part.AllSRPenalty }, { "piercing", piercing }, { "ignoreRegistered", ignoreRegistered }
            };
        }

        internal static bool? Immune(BlueprintAbility delivery, SpellDescriptor contextDescriptors, UnitEntityData caster, UnitEntityData target, bool exempt)
        {
            if (exempt) return false;
            var part = target.Get<UnitPartSpellResistance>();
            if (part == null) return false;
            if (!(CombatFields.Read(part, "m_SpellImmunities") is IList entries)) return null;
            bool unknown = false;
            foreach (var entry in entries)
            {
                if (CombatFields.Read(entry, "Alignment") is AlignmentComponent alignment && alignment != 0
                    && !caster.Alignment.ValueRaw.HasComponent(alignment)) continue;
                var ignore = CombatFields.Read(entry, "CasterIgnoreImmunityFact");
                if (ignore != null && caster.Facts.List.Any(fact => ReferenceEquals(CombatFields.Blueprint(fact), ignore))) continue;
                bool exception = (CombatFields.Read(entry, "Exceptions") as BlueprintAbility[])?.Contains(delivery) == true;
                switch (CombatFields.Read(entry, "Type")?.ToString())
                {
                    case "Simple": if (!exception && delivery.SpellResistance) return true; break;
                    case "Specific": if (exception) return true; break;
                    case "AllSpells": if (!exception && delivery.IsSpell) return true; break;
                    case "SpellDescriptor":
                        if (!(CombatFields.Read(entry, "SpellDescriptor") is SpellDescriptor descriptor))
                        {
                            unknown = true;
                            break;
                        }
                        var ignored = CombatFields.Read(part, "<IgnoreSpellDescriptorImmunities>k__BackingField") is SpellDescriptor mask ? mask : 0;
                        if (!exception && SpellDescriptorOperations.HasAnyFlag(contextDescriptors, descriptor & ~ignored)) return true;
                        break;
                    case "SingleTarget":
                        var components = delivery.ComponentsArray;
                        var projectile = components.OfType<AbilityDeliverProjectile>().FirstOrDefault();
                        bool multi = components.Any(component => component is AbilityTargetsAround || component is AbilityDeliverChain
                            || component is AbilityDeliverTouch || component is AbilityDeliverAttackWithWeapon)
                            || projectile != null && (projectile.Type != AbilityProjectileType.Simple || projectile.NeedAttackRoll);
                        if (!multi && delivery.AoERadius.Meters == 0) return true;
                        break;
                    default: unknown = true; break;
                }
            }
            return unknown ? (bool?)null : false;
        }
    }
}
