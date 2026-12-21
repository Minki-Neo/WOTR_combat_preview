using System;
using System.Collections.Generic;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.FactLogic;

namespace CombatPreview
{
    internal static class WeaponDamageConversion
    {
        const string Stage = "weapon-damage-conversion";

        internal static DamageKind? Read(UnitEntityData actor, UnitEntityData target, List<string> unresolved)
        {
            EffectAudit.Evaluate(Stage);
            if (actor == null || target == null || ReferenceEquals(actor, target)) return null;
            DamageKind? selected = null;
            bool ambiguous = false;
            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                if (!runtime.IsSubscribedOnEventBus || !(runtime.SourceBlueprintComponent is ChangeOutgoingDamageType rule)) continue;
                var kind = DefenseReader.Classify(rule.Type);
                if (kind == DamageKind.Unknown || kind == DamageKind.Physical || selected.HasValue && selected.Value != kind)
                {
                    ambiguous = true;
                    unresolved.Add(CombatFields.Label(runtime.Fact) + " (피해 유형 변환 순서 또는 유형)");
                    EffectAudit.Skip(runtime.Fact, rule, Stage, "DamageConversionKindOrOrder", "partial");
                    continue;
                }
                selected = kind;
                EffectAudit.Decide(runtime.Fact, rule, Stage, new EffectDecision(EffectDisposition.Applied));
            }
            return ambiguous ? null : selected;
        }
    }
}
