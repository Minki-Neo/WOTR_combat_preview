using System.Collections.Generic;
using System.Linq;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;
using Kingmaker.Enums.Damage;
using Kingmaker.Items;
using Kingmaker.UnitLogic.FactLogic;

namespace CombatPreview
{
    internal static class OutgoingPhysicalPropertyReader
    {
        const string Stage = "outgoing-physical-properties";

        internal static void Apply(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon,
            WeaponTraits traits, List<string> notes, ProjectedEffectState projectedTarget, bool weaponContextUnknown = false)
        {
            EffectAudit.Evaluate(Stage);
            if (actor == null) return;
            var blueprint = weapon?.Blueprint;
            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is AddOutgoingPhysicalDamageProperty rule)) continue;
                var fact = runtime.Fact;
                if (rule.GetType() != typeof(AddOutgoingPhysicalDamageProperty))
                {
                    EffectAudit.Skip(fact, rule, Stage, "DerivedPhysicalProperties");
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Unsupported));
                    continue;
                }
                if (weaponContextUnknown && (!rule.AffectAnyPhysicalDamage || rule.NaturalAttacks || rule.CheckRange || rule.CheckWeaponType))
                {
                    EffectAudit.Skip(fact, rule, Stage, "SpellAttackWeaponUnavailable", "partial");
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Unsupported));
                    continue;
                }
                if (!SupportedCombatRules.PhysicalPropertyDelivery(rule.AffectAnyPhysicalDamage, weapon != null, rule.NaturalAttacks,
                    blueprint?.IsNatural == true, rule.NotUnarmed, blueprint?.IsUnarmed == true)
                    || rule.CheckRange && (weapon == null || blueprint.IsRanged != rule.IsRanged)
                    || rule.CheckWeaponType && (weapon == null || !CombatFields.Reference(CombatFields.Read(rule, "m_WeaponType"), blueprint.Type)))
                {
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Ineligible));
                    continue;
                }
                if (rule.AgainstFactOwner)
                {
                    if (projectedTarget?.HasLiveProjectionChanges == true)
                    {
                        EffectAudit.Skip(fact, rule, Stage, "ProjectedTargetFact", "readFailed");
                        EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.ReadFailed));
                        continue;
                    }
                    var required = CombatFields.Read(rule, "m_UnitFact");
                    if (required == null || !target.Facts.List.Any(entry => CombatFields.Reference(required, CombatFields.Blueprint(entry))))
                    {
                        EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Ineligible));
                        continue;
                    }
                }
                if (traits.PrimaryKind != DamageKind.Physical)
                {
                    if (rule.AffectAnyPhysicalDamage || !traits.PrimaryKind.HasValue || traits.PrimaryKind == DamageKind.Unknown)
                    {
                        EffectAudit.Skip(fact, rule, Stage, "AdditionalOrUnknownPhysicalComponent", "partial");
                        EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Unsupported));
                    }
                    else EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Ineligible));
                    continue;
                }

                bool unknownEnhancement = rule.AddMagic && !traits.Known;
                if (unknownEnhancement)
                {
                    EffectAudit.Skip(fact, rule, Stage, "PhysicalEnhancementUnknown", "readFailed");
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.ReadFailed));
                }
                var before = (traits.Materials, traits.Form, traits.Alignment, traits.RealityMask);
                int magic = SupportedCombatRules.ApplyPhysicalDamageProperties(traits, rule.AddMagic && !unknownEnhancement,
                    rule.AddMaterial ? (int)rule.Material : 0, rule.AddForm ? (int)rule.Form : 0,
                    rule.AddAlignment ? (int)ReadAlignment(rule, actor) : 0, rule.AddReality ? (int)rule.Reality : 0);
                if (magic != 0 || !before.Equals((traits.Materials, traits.Form, traits.Alignment, traits.RealityMask)))
                {
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Applied, magic));
                    notes.Add(CombatFields.Label(fact) + " · 공격자 물리 피해 속성");
                }
                else if (!unknownEnhancement)
                    EffectAudit.Decide(fact, rule, Stage, new EffectDecision(EffectDisposition.Ineligible));
            }
        }

        static DamageAlignment ReadAlignment(AddOutgoingPhysicalDamageProperty rule, UnitEntityData actor)
        {
            if (!rule.MyAlignment) return rule.Alignment;
            var alignment = actor.Alignment.ValueRaw;
            DamageAlignment result = 0;
            if (alignment.HasComponent(AlignmentComponent.Good)) result |= DamageAlignment.Good;
            if (alignment.HasComponent(AlignmentComponent.Evil)) result |= DamageAlignment.Evil;
            if (alignment.HasComponent(AlignmentComponent.Lawful)) result |= DamageAlignment.Lawful;
            if (alignment.HasComponent(AlignmentComponent.Chaotic)) result |= DamageAlignment.Chaotic;
            return result;
        }
    }
}
