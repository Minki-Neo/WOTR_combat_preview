using System;
using System.Linq;
using Kingmaker.Designers;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Utility;

namespace CombatPreview
{
    internal static class NearbyTeamworkReader
    {
        internal static IDisposable Begin() =>
            ScopedReadMemo<(UnitEntityData, int, object, Func<UnitEntityData, int?>), (EffectDecision, UnitEntityData)>.Begin();

        internal static EffectDecision Read(UnitEntityData caster, int radiusFeet, object reference, out UnitEntityData ally,
            Func<UnitEntityData, int?> allyBonus = null)
        {
            var key = (caster, radiusFeet, reference, allyBonus);
            if (!ScopedReadMemo<(UnitEntityData, int, object, Func<UnitEntityData, int?>), (EffectDecision, UnitEntityData)>.TryGet(key, out var match))
            {
                match = Find(caster, radiusFeet, reference, allyBonus);
                ScopedReadMemo<(UnitEntityData, int, object, Func<UnitEntityData, int?>), (EffectDecision, UnitEntityData)>.Put(key, match);
            }
            ally = match.Item2;
            return match.Item1;
        }

        static (EffectDecision, UnitEntityData) Find(UnitEntityData caster, int radiusFeet, object reference, Func<UnitEntityData, int?> allyBonus)
        {
            try
            {
                bool solo = caster.State.Features.SoloTactics;
                int best = 0;
                UnitEntityData witness = null;
                // Match the engine's living, targetable, range and geometry filters.
                foreach (var unit in GameHelper.GetTargetsAround(caster.Position, radiusFeet.Feet(), checkLOS: true, includeDead: false))
                {
                    if (unit == caster || unit.IsEnemy(caster)) continue;
                    if (!solo && reference == null) continue;
                    if (!solo && CombatFields.Read(reference, "<Cached>k__BackingField") == null &&
                        !BlueprintReferenceIdentity.Read(reference, CombatFields.Read).HasValue)
                        return (new EffectDecision(EffectDisposition.ReadFailed), null);
                    // HasFact in this handler checks blueprint presence in the fact manager.
                    if (!solo && !unit.Facts.List.Any(fact => CombatFields.Reference(reference, CombatFields.Blueprint(fact))))
                        continue;
                    if (allyBonus == null) return (new EffectDecision(EffectDisposition.Applied, 2), unit);
                    var bonus = allyBonus(unit);
                    if (!bonus.HasValue) return (new EffectDecision(EffectDisposition.ReadFailed), null);
                    if (bonus.Value <= best) continue;
                    best = bonus.Value;
                    witness = unit;
                }
                return witness == null ? (new EffectDecision(EffectDisposition.Ineligible), null)
                    : (new EffectDecision(EffectDisposition.Applied, best), witness);
            }
            catch (Exception e) when (e is NullReferenceException || e is InvalidOperationException)
            {
                return (new EffectDecision(EffectDisposition.ReadFailed), null);
            }
        }
    }
}
