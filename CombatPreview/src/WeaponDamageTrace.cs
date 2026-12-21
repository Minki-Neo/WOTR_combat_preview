using System;
using System.Collections.Generic;

namespace CombatPreview
{
    // Belongs to one damage component. Source objects are copied
    // to scalars when recorded, never retained from the game in a preview cache.
    internal sealed class WeaponDamageTrace
    {
        readonly int basis;
        readonly string basisSource;
        internal readonly int ComponentIndex;
        List<Dictionary<string, object>> sources = new List<Dictionary<string, object>>();
        long modeledDelta;
        bool truncated;
        string stamp;
        WeaponDamageTrace firstComponentTrace;
        internal WeaponDamageTrace FirstComponent => firstComponentTrace ?? this;

        internal WeaponDamageTrace(int basis, string basisSource, int componentIndex = 0)
        { this.basis = basis; this.basisSource = basisSource; ComponentIndex = componentIndex; }

        internal static WeaponDamageTrace FromCompleted(IReadOnlyList<DamageComponentSnapshot> parts)
        {
            int index = SupportedCombatRules.PendingDamageComponentIndex(parts);
            var first = new WeaponDamageTrace(parts[0].Bonus, "completed-weapon-stats");
            if (index <= 0) return first;
            return new WeaponDamageTrace(parts[index].Bonus, "completed-weapon-stats", index) { firstComponentTrace = first };
        }

        internal void Add(string stage, int delta, object fact = null, string component = null, string status = "applied")
        {
            modeledDelta += delta;
            stamp = null;
            if (sources.Count >= 48) { truncated = true; return; }
            object source = null;
            if (fact != null)
                try { source = CompletedAttackEvidence.Fact(fact); }
                catch (Exception) { source = BetaIdentity.Id(fact); }
            sources.Add(new Dictionary<string, object> {
                { "stage", stage }, { "delta", delta }, { "status", status }, { "source", source }, { "component", component }
            });
        }

        internal string Stamp => (stamp ??= DamageTrace.Json(Data(0))) + firstComponentTrace?.Stamp;

        internal WeaponDamageTrace WithAdjustment(string stage, int delta)
        {
            var copy = (WeaponDamageTrace)MemberwiseClone();
            copy.sources = new List<Dictionary<string, object>>(sources);
            copy.Add(stage, delta);
            return copy;
        }

        internal Dictionary<string, object> Data(IReadOnlyList<DamageComponentSnapshot> parts)
        {
            var data = Data(parts[ComponentIndex].Bonus);
            if (firstComponentTrace != null) data["firstDamageComponent"] = firstComponentTrace.Data(parts);
            return data;
        }

        Dictionary<string, object> Data(int finalBonus) => new Dictionary<string, object> {
            { "componentIndex", ComponentIndex }, { "basis", basis }, { "basisSource", basisSource }, { "modeledDelta", modeledDelta },
            { "finalBonus", finalBonus }, { "unattributedDelta", finalBonus - (basis + modeledDelta) },
            { "truncated", truncated }, { "contributions", sources.ToArray() }
        };
    }
}
