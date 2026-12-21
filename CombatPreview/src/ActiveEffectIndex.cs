using System.Collections.Generic;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;

namespace CombatPreview
{
    // One read per unit within a preview. Do not retain mutable fact references
    // across previews, equipment swaps, respecs or completed combat events.
    internal sealed class ActiveEffectIndex : List<EntityFactComponent>
    {
        internal static ActiveEffectIndex Read(UnitEntityData unit)
        {
            if (ScopedReadMemo<UnitEntityData, ActiveEffectIndex>.TryGet(unit, out var cached))
            {
                EffectAudit.Discover(unit, cached);
                return cached;
            }
            var entries = new ActiveEffectIndex();
            foreach (var fact in unit.Facts.List)
            {
                if (!fact.Active) continue;
                foreach (var runtime in fact.Components)
                    entries.Add(runtime);
            }
            ScopedReadMemo<UnitEntityData, ActiveEffectIndex>.Put(unit, entries);
            EffectAudit.Discover(unit, entries);
            return entries;
        }
    }
}
