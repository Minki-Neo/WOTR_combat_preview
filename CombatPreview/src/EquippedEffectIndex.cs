using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;

namespace CombatPreview
{
    internal sealed class EquippedEffectIndex
    {
        internal readonly List<EntityFact> Facts = new List<EntityFact>();
        internal readonly List<EntityFactComponent> Components = new List<EntityFactComponent>();
        readonly List<string> itemIds = new List<string>();
        internal bool Complete = true;
        string stamp;
        WeaponHandState hands;

        internal WeaponHandState Hands(UnitEntityData actor) => hands ??= WeaponHandState.Read(actor);

        internal static EquippedEffectIndex Read(UnitEntityData actor)
        {
            if (!ScopedReadMemo<UnitEntityData, EquippedEffectIndex>.TryGet(actor, out var index))
            {
                index = new EquippedEffectIndex();
                index.Collect(actor);
                ScopedReadMemo<UnitEntityData, EquippedEffectIndex>.Put(actor, index);
            }
            EffectAudit.DiscoverEquipment(actor, index);
            return index;
        }

        void Collect(UnitEntityData actor)
        {
            if (!(CombatFields.Read(actor.Body, "EquipmentSlots") is IEnumerable slots))
            {
                Complete = actor.Body == null;
                return;
            }
            var items = new HashSet<ItemEntity>();
            var facts = new HashSet<EntityFact>();
            int count = 0;
            foreach (var slot in slots)
            {
                if (++count > 64) { Complete = false; break; }
                if (!CombatFields.Bool(slot, "m_Active")) continue;
                var item = BetaReader.SlotItem(slot);
                if (item == null || !items.Add(item)) continue;
                itemIds.Add(BetaIdentity.Id(item));
                try
                {
                    foreach (var fact in ActiveCombatReader.Enchantments(item))
                    {
                        if (!facts.Add(fact)) continue;
                        Facts.Add(fact);
                        foreach (var runtime in fact.Components)
                            if (runtime.IsSubscribedOnEventBus) Components.Add(runtime);
                    }
                }
                catch (NotSupportedException) { Complete = false; }
            }
        }

        internal string Stamp => stamp ??= (Complete ? "" : "partial:") + string.Join(";", itemIds) + "/"
            + string.Join(";", Facts.Select(CombatFields.FactStamp)) + "/"
            + string.Join(";", Components.Select(c => BetaIdentity.Id(c.Fact) + ":" + c.SourceBlueprintComponentName));
    }
}
