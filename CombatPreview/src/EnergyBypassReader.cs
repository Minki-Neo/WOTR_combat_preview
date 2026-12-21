using System;
using System.Collections.Generic;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;

namespace CombatPreview
{
    // The game marks only matching EnergyDamage entries. Never clear the
    // whole defense profile, spell immunity, or unrelated energy pools.
    internal sealed class EnergyBypassReader
    {
        const string Stage = "energy-defense";
        readonly Dictionary<DamageKind, EntityFactComponent> sources = new Dictionary<DamageKind, EntityFactComponent>();

        internal bool TryBypass(DefenseProfile profile, DamageKind kind, out string source)
        {
            source = null;
            if (!sources.TryGetValue(kind, out var effect)) return false;
            if (!profile.EnergyBypassSources.TryGetValue(kind, out source))
            {
                source = CombatFields.Label(effect.Fact) ?? kind.ToString();
                profile.EnergyBypassSources.Add(kind, source);
                EffectAudit.Decide(effect.Fact, effect.SourceBlueprintComponent, Stage, new EffectDecision(EffectDisposition.Applied));
            }
            return true;
        }

        internal static EnergyBypassReader Read(UnitEntityData actor)
        {
            if (actor == null) return null;
            EffectAudit.Evaluate(Stage);
            if (ScopedReadMemo<UnitEntityData, EnergyBypassReader>.TryGet(actor, out var found)) return found;
            var result = new EnergyBypassReader();
            foreach (var runtime in ActiveEffectIndex.Read(actor))
            {
                var fact = runtime.Fact;
                var c = runtime.SourceBlueprintComponent;
                if (!runtime.IsSubscribedOnEventBus || c?.GetType().FullName != "Kingmaker.Designers.Mechanics.Facts.AscendantElement") continue;
                if (Enum.TryParse(CombatFields.Read(c, "Element")?.ToString(), out DamageKind kind)
                    && kind != DamageKind.Unknown && kind != DamageKind.Physical && Enum.IsDefined(typeof(DamageKind), kind))
                {
                    if (result.sources.ContainsKey(kind))
                        EffectAudit.Decide(fact, c, Stage, new EffectDecision(EffectDisposition.Suppressed));
                    else
                    {
                        result.sources.Add(kind, runtime);
                        EffectAudit.Decide(fact, c, Stage, new EffectDecision(EffectDisposition.Available));
                    }
                }
                else
                {
                    EffectAudit.Decide(fact, c, Stage, new EffectDecision(EffectDisposition.ReadFailed));
                    EffectAudit.Skip(fact, c, "energyBypass", "UnknownElement", "readFailed");
                }
            }
            ScopedReadMemo<UnitEntityData, EnergyBypassReader>.Put(actor, result);
            return result;
        }
    }
}
