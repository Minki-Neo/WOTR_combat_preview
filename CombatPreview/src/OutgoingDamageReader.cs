using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Blueprints;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.UnitLogic.Mechanics.Components;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Blueprints;
using Kingmaker.UnitLogic.Mechanics.Actions;
using Kingmaker.UnitLogic.Mechanics;

namespace CombatPreview
{
    internal static class OutgoingDamageReader
    {
        internal static bool Handles(object component) => component?.GetType().FullName == "Kingmaker.UnitLogic.Mechanics.Components.AddOutgoingDamageTrigger";

        static object Read(object o, string field) => CombatFields.Read(o, field);

        internal static int Append(List<SpellRollPart> parts, UnitEntityData caster, UnitEntityData target, List<string> notes, AbilityData ability, SpellCriticalReader projectileCritical,
            Metamagic? reasonMetamagic, out int omittedEvents, Func<SpellRollPart, ProjectedEffectState> defenseAtPacket = null)
        {
            omittedEvents = 0;
            if (ability?.Blueprint == null || parts.Count == 0) return 0;
            EffectAudit.Evaluate("outgoingDamage");
            int initial = parts.Count;
            // One direct ContextActionDealDamage produces one original packet.
            // Only those packets can seed the supported, non-recursive trigger.
            var packets = parts.ToArray();
            var emitted = new List<(object Runtime, DamageKind Energy)>();
            var triggerInputs = new List<(object Runtime, object Fact, object Component, DamageKind? Energy)>();
            bool? targetRedirects = null;
            var defenses = new Dictionary<(DamageKind Kind, ProjectedEffectState Snapshot), DefenseProfile>();
            foreach (var runtime in ActiveEffectIndex.Read(caster))
            {
                object c = runtime.SourceBlueprintComponent;
                if (!runtime.IsSubscribedOnEventBus || !Handles(c)) continue;
                var fact = runtime.Fact;
                void Decide(EffectDisposition status) =>
                    EffectAudit.Decide(fact, c, "outgoingDamage", new EffectDecision(status));
                void Skip(string reason, bool failed = false)
                {
                    Decide(failed ? EffectDisposition.ReadFailed : EffectDisposition.Unsupported);
                    EffectAudit.Skip(fact, c, "outgoingDamage", reason, failed ? "readFailed" : "unsupported");
                }
                var typeCheck = Read(c, "CheckAbilityType") as bool?;
                var descriptorCheck = Read(c, "CheckSpellDescriptor") as bool?;
                var energyCheck = Read(c, "CheckEnergyDamageType") as bool?;
                if (!typeCheck.HasValue || !descriptorCheck.HasValue || !energyCheck.HasValue)
                { Skip("MissingTriggerFilter", true); continue; }
                if (typeCheck.Value)
                {
                    if (!(Read(c, "m_AbilityType") is AbilityType requiredType))
                    { Skip("UnknownAbilityType", true); continue; }
                    if (ability.Blueprint.Type != requiredType)
                    { Decide(EffectDisposition.Ineligible); continue; }
                }
                if (descriptorCheck.Value)
                {
                    if (!(Read(c, "SpellDescriptorsList") is SpellDescriptorWrapper descriptors))
                    { Skip("UnknownSpellDescriptor", true); continue; }
                    if (!AttackEffectRules.MatchesDescriptorMask((ulong)ability.SpellDescriptor, (ulong)(SpellDescriptor)descriptors))
                    { Decide(EffectDisposition.Ineligible); continue; }
                }
                DamageKind? requiredKind = null;
                if (energyCheck.Value)
                {
                    if (!Enum.TryParse(Read(c, "EnergyType")?.ToString(), out DamageKind parsed) || parsed == DamageKind.Unknown)
                    { Skip("UnknownTriggerEnergy", true); continue; }
                    requiredKind = parsed;
                }
                var positiveRequired = Read(c, "NotZeroDamage") as bool?;
                var compareDamage = Read(c, "CheckDamageDealt") as bool?;
                if (!positiveRequired.HasValue || !compareDamage.HasValue)
                { Skip("MissingResultFilter", true); continue; }
                if (new[] { "CheckWeaponType", "TargetKilledByThisDamage" }.Any(field => !Equals(Read(c, field), false)))
                { Skip("UnsupportedTriggerConditions"); continue; }
                if (!(Read(c, "CheckSpellParent") is bool checkAbilityFamily))
                { Skip("MissingAbilityFamilyFilter", true); continue; }
                if (checkAbilityFamily)
                {
                    var field = CombatFields.Field(c.GetType(), "m_AbilityList");
                    if (field == null) { Skip("UnreadableAbilityFamilyList", true); continue; }
                    var references = field.GetValue(c) as BlueprintAbilityReference[];
                    var selected = ability.Blueprint;
                    var parentField = CombatFields.Field(selected.GetType(), "m_Parent");
                    var parent = CombatFields.ReferenceGuid(parentField?.GetValue(selected));
                    Guid? abilityId = Guid.TryParse(selected.AssetGuid.ToString(), out var id) && id != Guid.Empty ? (Guid?)id : null;
                    // For the direct non-area actions modeled here, the damage source
                    // and the reason context both originate in the selected ability.
                    var applies = AttackEffectRules.MatchesDamageAbility(references?.Select(CombatFields.ReferenceGuid).ToArray()
                        ?? Array.Empty<Guid?>(), abilityId.HasValue && parentField != null, abilityId, parent);
                    if (!applies.HasValue) { Skip("UnreadableDamageAbilityIdentity", true); continue; }
                    if (!applies.Value) { Decide(EffectDisposition.Ineligible); continue; }
                }
                PrimaryDamageComparison? comparison = null;
                int threshold = 0;
                if (compareDamage.Value)
                {
                    if (!caster.IsPlayerFaction)
                    { Skip("UnmodeledDifficultyScaling"); continue; }
                    if (!(Read(c, "CompareType") is CompareOperation.Type operation) ||
                        !Enum.TryParse(operation.ToString(), out PrimaryDamageComparison parsed) ||
                        !Enum.IsDefined(typeof(PrimaryDamageComparison), parsed) ||
                        !CombatFields.Scalar(Read(c, "TargetValue") as ContextValue, fact, out threshold))
                    { Skip("UnknownDamageComparison", true); continue; }
                    comparison = parsed;
                }
                if (positiveRequired.Value || comparison.HasValue)
                {
                    targetRedirects ??= ActiveEffectIndex.Read(target).Any(entry => entry.IsSubscribedOnEventBus &&
                        entry.SourceBlueprintComponent is Kingmaker.UnitLogic.FactLogic.RedirectDamageToPet);
                    if (targetRedirects.Value)
                    { Skip("RedirectedPrimaryDamage"); continue; }
                }
                triggerInputs.Add((runtime, fact, c, requiredKind));
                int matches = packets.Count(p => !requiredKind.HasValue || p.Kind == requiredKind.Value);
                if (matches == 0) { Decide(EffectDisposition.Ineligible); continue; }
                if (!(Read(c, "Actions") is Kingmaker.ElementsSystem.ActionList actions)
                    || actions.Actions == null || actions.Actions.Length == 0 || !(actions.Actions[0] is ContextActionDealDamage damage)
                    || Read(damage, "m_Type")?.ToString() != "Damage" || damage.ReadPreRolledFromSharedValue
                    || damage.Half || damage.HalfIfSaved || damage.AlreadyHalved || damage.UseMinHPAfterDamage
                    || damage.AddAdditionalDamage || damage.AddFavoredEnemyDamage
                    || damage.Value?.DiceCountValue?.ValueType.ToString() != "Simple"
                    || damage.Value.BonusValue?.ValueType.ToString() != "Simple")
                { Skip("UnsupportedActionOrDynamicFormula"); continue; }
                if (!(Read(c, "RunInReasonContext") is bool useReasonContext))
                { Skip("UnknownTriggerContext", true); continue; }
                AbilityData actionAbility;
                bool empower, maximize, bolstered;
                if (useReasonContext)
                {
                    if (!reasonMetamagic.HasValue)
                    { Skip("UnknownReasonMetamagic", true); continue; }
                    actionAbility = ability;
                    empower = (reasonMetamagic.Value & Metamagic.Empower) != 0;
                    maximize = (reasonMetamagic.Value & Metamagic.Maximize) != 0;
                    bolstered = (reasonMetamagic.Value & Metamagic.Bolstered) != 0;
                }
                else
                {
                    if (!(fact is IFactContextOwner)) { Decide(EffectDisposition.Ineligible); continue; }
                    var sourceContext = fact.MaybeContext;
                    if (sourceContext?.MaybeCaster != caster)
                    { Skip("UnknownOrOtherActionCaster", true); continue; }
                    actionAbility = sourceContext.SourceAbilityContext?.Ability;
                    empower = sourceContext.HasMetamagic(Metamagic.Empower);
                    maximize = sourceContext.HasMetamagic(Metamagic.Maximize);
                    bolstered = sourceContext.HasMetamagic(Metamagic.Bolstered);
                }
                if (actionAbility?.MagicHackData != null)
                { Skip("UnmodeledArcanistDamageDiceLimit"); continue; }
                var kind = DefenseReader.Classify(damage.DamageType);
                bool ghostDamage = DefenseReader.IsGhostDamage(damage.DamageType);
                int dice = damage.Value.DiceCountValue.Value, bonus = damage.Value.BonusValue.Value;
                int sides = Kingmaker.RuleSystem.DiceTypeExtension.Sides(damage.Value.DiceType);
                int multiplier = SpellCriticalMultiplierReader.Read(caster, actionAbility, projectileCritical, !damage.IgnoreCritical);
                if (bolstered && !AttackEffectRules.TryAddDamage(ref bonus, 2, dice, out _))
                { Skip("BolsteredDamageOutOfRange", true); continue; }
                if (kind == DamageKind.Unknown || kind == DamageKind.Physical || dice < 0 || dice > 0 && sides < 1) { Skip("DamageTypeOrDice"); continue; }
                if (matches > 12 - parts.Count)
                { omittedEvents += matches; Skip("PacketBudget"); continue; }
                var part = new SpellRollPart { Kind = kind, Dice = dice, Sides = Math.Max(1, sides), Bonus = bonus,
                    Origin = BetaIdentity.Id(fact), SourceEvidence = EffectAudit.TracedSource(fact),
                    RequiresPositivePrimary = positiveRequired.Value,
                    PrimaryComparison = comparison, PrimaryThreshold = threshold,
                    Multiplier = multiplier, Empower = empower, Maximize = maximize,
                    ActionContext = useReasonContext ? "damage-reason" : "source-fact",
                    PassedFactor = 1 };
                double swarm = SwarmDefenseReader.SpellMultiplier(actionAbility, target);
                bool area = SpellTargetScalingReader.IsArea(damage, actionAbility);
                double durability = SpellTargetScaling.Durability(area, area ? SpellTargetScalingReader.AreaHalfSources(target).Length : 0);
                int added = SpellRollPart.InsertRiders(parts, requiredKind, part, (primary, rider) =>
                {
                    if (rider.AcceptsPrimaryDamage(0) && (primary.FailedFactor == 0 || primary.PassedFactor == 0))
                    { Skip("ConditionalPacketSuppression/" + rider.PrimaryPacket); return false; }
                    var snapshot = defenseAtPacket?.Invoke(primary);
                    if (!defenses.TryGetValue((kind, snapshot), out var defense))
                        defenses[(kind, snapshot)] = defense = AutomaticDefenseReader.ReadSpell(caster, target,
                            new WeaponTraits { Known = true }, kind, out _, projected: snapshot);
                    if (!defense.Complete)
                    { Skip("IncompleteDefense/" + rider.PrimaryPacket, true); return false; }
                    var scale = SpellEnergyScaling.Combined(swarm,
                        SpellEnergyScalingReader.VulnerabilityAt(damage.DamageType, target, snapshot), durability);
                    if (!scale.HasValue)
                    { Skip("RiderVulnerabilityOrderUnavailable/" + rider.PrimaryPacket, true); return false; }
                    rider.Vulnerability = scale.Value;
                    rider.WithDefense(defense, ghostDamage,
                        DefenseReader.GhostPacket(damage.DamageType, defense, kind, useReasonContext && projectileCritical != null ? true : (bool?)null, damage));
                    return true;
                });
                omittedEvents += matches - added;
                if (added == 0) continue;
                Decide(EffectDisposition.Applied);
                if (actions.Actions.Length > 1)
                {
                    EffectAudit.Skip(fact, c, "outgoingDamage", "UnmodeledActionsAfterDirectDamage", "partial");
                    notes.Add($"{CombatFields.Label(fact)} · 후속 효과 미반영");
                }
                notes.Add($"{CombatFields.Label(fact)} · {kind} {dice}d{sides}{bonus:+0;-0;} × {added}회 추정" +
                    (positiveRequired.Value ? " · 실제 피해가 양수일 때" : "") +
                    (comparison.HasValue ? " · 원본 피해 비교 " + comparison.Value + " " + threshold : "") +
                    (projectileCritical != null ? " · 별도 치명타 ×" + part.Multiplier : ""));
                emitted.Add((runtime, kind));
            }
            // RunAction blocks the same runtime component while its triggering event
            // remains on the event stack. Other components may still react.
            foreach (var input in triggerInputs)
                if (emitted.Any(output => !ReferenceEquals(output.Runtime, input.Runtime) &&
                    (!input.Energy.HasValue || output.Energy == input.Energy.Value)))
                    EffectAudit.Skip(input.Fact, input.Component, "outgoingDamage", "PossibleChainedTriggerNotExpanded", "partial");
            return parts.Count - initial;
        }
    }
}
