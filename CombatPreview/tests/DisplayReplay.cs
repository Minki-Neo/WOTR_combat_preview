using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CombatPreview;

internal static class DisplayReplay
{
    static object Value(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object: return e.EnumerateObject().ToDictionary(p => p.Name, p => Value(p.Value));
            case JsonValueKind.Array:
                var items = e.EnumerateArray().Select(Value).ToArray();
                return items.All(x => x is Dictionary<string, object>) ? (object)items.Cast<Dictionary<string, object>>().ToList() : items;
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.String: return e.GetString();
            case JsonValueKind.Number: if (e.TryGetInt32(out int i)) return i; return e.GetDouble();
            default: return null;
        }
    }
    internal static void Run(string[] args)
    {
        int spells = 0, rows = 0, recovered = 0, simulated = 0;
        var reasons = new SortedDictionary<string, int>();
        var sessions = new HashSet<string>();
        foreach (string file in args.Skip(1))
        foreach (string line in File.ReadLines(file))
        {
            using var doc = JsonDocument.Parse(line);
            var d = doc.RootElement;
            string kind = d.GetProperty("kind").GetString();
            if (kind != "spell-preview" && kind != "beta-preview") continue;
            var key = d.GetProperty("sessionId").GetString() + "/" + d.GetProperty("recordSequence").GetInt64();
            if (!sessions.Add(key)) continue;
            if (kind == "spell-preview")
            {
                var checks = JsonSerializer.Deserialize<List<SpellCheckRecord>>(d.GetProperty("checkDetails").GetRawText(),
                    new JsonSerializerOptions { IncludeFields = true, PropertyNameCaseInsensitive = true });
                var metadata = (Dictionary<string, object>)Value(d.GetProperty("spellMetadata"));
                var result = SpellDisplayEstimate.Read(metadata, checks);
                var attack = checks.FirstOrDefault(c => c.Kind == "attack" && c.Status != "NotIdentified");
                if (attack?.Status == "Estimated" && !attack.AutomaticHit && !result.HitEstimated)
                    throw new Exception("Estimated attack displayed as confirmed " + key);
                Check(result.Hit, result.Damage, key); spells++;
                for (int missing = 1; missing < 8; missing++)
                {
                    var partial = new Dictionary<string, object>(metadata);
                    if ((missing & 1) != 0)
                        foreach (var field in new[] { "pitPreview", "branchPreview", "stagedOutcome" }) partial.Remove(field);
                    if ((missing & 2) != 0) partial.Remove("spellDamage");
                    var estimate = SpellDisplayEstimate.Read(partial, (missing & 4) != 0 ? null : checks);
                    Check(estimate.Hit, estimate.Damage, key);
                    simulated++;
                }
                continue;
            }
            static int? Int(JsonElement obj, string field)
                => obj.TryGetProperty(field, out var item) && item.ValueKind == JsonValueKind.Number ? item.GetInt32() : null;
            static bool Flag(JsonElement obj, string field)
                => obj.TryGetProperty(field, out var item) && item.ValueKind == JsonValueKind.True;
            static double Factor(JsonElement obj, string field)
                => obj.TryGetProperty(field, out var item) && item.ValueKind == JsonValueKind.Number ? item.GetDouble() : 1;
            DefenseProfile defense = null;
            if (d.TryGetProperty("defense", out var profile) && profile.ValueKind == JsonValueKind.Object)
            {
                defense = new DefenseProfile { Complete = Flag(profile, "complete"), CriticalImmune = Flag(profile, "criticalImmune"),
                    CriticalImmunityBypassed = Flag(profile, "criticalImmunityBypassed"),
                    CriticalDamageRule = Flag(profile, "criticalDamageDisabledByDifficulty") ? CriticalDamageMode.Off : CriticalDamageMode.Normal,
                    PhysicalDecline = Factor(profile, "physicalDecline"),
                    UniformPhysicalSources = Flag(profile, "uniformPhysicalSources"),
                    IncorporealEnergyFactor = Factor(profile, "incorporealEnergyFactor"),
                    IncorporealPhysicalFactor = Factor(profile, "incorporealPhysicalFactor"),
                    IncorporealUnenhancedWeaponFactor = Factor(profile, "incorporealUnenhancedWeaponFactor"),
                    PrimaryWeaponRealityMask = Int(profile, "primaryWeaponRealityMask") ?? 0,
                    PrimaryWeaponEnhancementTotal = Int(profile, "primaryWeaponEnhancementTotal"),
                    GhostDamageDefense = Flag(profile, "ghostDamageDefense"),
                    GhostPrimaryWeaponReality = Int(profile, "ghostPrimaryWeaponReality") };
                if (profile.TryGetProperty("weaponCriticalThreats", out var criticalThreats)
                    && Enum.TryParse<CriticalThreatState>(criticalThreats.GetString(), out var threatState))
                    defense.WeaponCriticalThreats = threatState;
                if (profile.TryGetProperty("criticalDamageRule", out var criticalRule)
                    && Enum.TryParse<CriticalDamageMode>(criticalRule.GetString(), out var damageRule))
                    defense.CriticalDamageRule = damageRule;
                if (profile.TryGetProperty("reductionByKind", out var reduction))
                    foreach (var entry in reduction.EnumerateObject())
                        defense.Reduction[Enum.Parse<DamageKind>(entry.Name)] = entry.Value.GetInt32();
                if (profile.TryGetProperty("immunities", out var immunities))
                    foreach (var entry in immunities.EnumerateArray())
                        defense.Immunities.Add(Enum.Parse<DamageKind>(entry.GetString()));
                // Legacy diagnostics use an empty array for an empty map.
                if (profile.TryGetProperty("energyBypassSources", out var bypasses)
                    && !(bypasses.ValueKind == JsonValueKind.Array && bypasses.GetArrayLength() == 0))
                    foreach (var entry in bypasses.EnumerateObject())
                        defense.EnergyBypassSources[Enum.Parse<DamageKind>(entry.Name)] = entry.Value.GetString();
            }
            var components = d.GetProperty("damageComponents").EnumerateArray().Select(c => new DamageComponentSnapshot(
                new DamageTerm(c.GetProperty("rolls").GetInt32(), c.GetProperty("sides").GetInt32(), c.GetProperty("bonus").GetInt32(),
                    c.GetProperty("multiplies").GetBoolean()) { Kind = Enum.Parse<DamageKind>(c.GetProperty("kind").GetString()),
                        IgnoreReduction = Flag(c, "ignoreReduction"), IgnoreImmunities = Flag(c, "ignoreImmunities"),
                        PrimaryWeaponDamage = Flag(c, "primaryWeaponDamage"), Reality = Int(c, "reality") ?? 0,
                        EnhancementTotal = Int(c, "enhancementTotal"), Precision = Flag(c, "precision") }, false, null, null, null,
                    c.TryGetProperty("weaponBranch", out var branch) ? Enum.Parse<WeaponDamageBranch>(branch.GetString()) : WeaponDamageBranch.AnyHit,
                    Flag(c, "openingAttackOnly"))).ToArray();
            foreach (var v in d.GetProperty("rows").EnumerateArray())
            {
                double? N(string name) => v.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number ? n.GetDouble() : null;
                var rowComponents = Flag(d, "openingAttackKnown") && (N("fullAttackPosition") ?? N("index")) == 0
                    ? components : components.Where(part => !part.OpeningAttackOnly).ToArray();
                var input = new BetaInput("actor", "target", "weapon", "turn", key, 0, (int)N("ab"), (int)N("ac"), 0, 1, 0, 20, 2,
                    false, true, false, rowComponents.Length == 0 ? null : rowComponents, defense: defense);
                var original = new BetaRow { AB = input.AttackBonus, AC = input.AC, Hit = N("hit") ?? 0, Crit = N("crit") ?? 0,
                    RollProbabilityAvailable = N("hit").HasValue, ExpectedRaw = N("expectedRaw"),
                    AfterDefense = new MitigatedResult { Available = N("expectedAfterDefense").HasValue, Expected = N("expectedAfterDefense") ?? 0 } };
                var row = BetaModel.ForDisplay(new BetaSnapshot(key, input, new[] { original })).Rows[0];
                Check(row.Hit, row.ExpectedRaw ?? double.NaN, key);
                Check(row.Hit, row.AfterDefense.Available ? row.AfterDefense.Expected : double.NaN, key);
                if (!original.RollProbabilityAvailable || !original.ExpectedRaw.HasValue || !original.AfterDefense.Available)
                {
                    recovered++;
                    string reason = v.TryGetProperty("afterDefenseReason", out var why) ? why.ToString() : "unspecified";
                    reasons.TryGetValue(reason, out int previous);
                    reasons[reason] = previous + 1;
                }
                else if (Math.Abs(row.Hit - original.Hit) > 1e-10 || row.ExpectedRaw != original.ExpectedRaw || row.AfterDefense.Expected != original.AfterDefense.Expected)
                    throw new Exception("Changed a known result " + key);
                rows++;
                for (int missing = 1; missing < 8; missing++)
                {
                    var partial = original.CopyForDisplay();
                    if ((missing & 1) != 0) partial.RollProbabilityAvailable = false;
                    if ((missing & 2) != 0) partial.ExpectedRaw = null;
                    if ((missing & 4) != 0) partial.AfterDefense = null;
                    var batch = BetaModel.ForDisplay(new BetaSnapshot(key, input, new[] { partial, row }));
                    var restored = batch.Rows[0];
                    Check(restored.Hit, restored.ExpectedRaw ?? double.NaN, key);
                    Check(restored.Hit, restored.AfterDefense?.Expected ?? double.NaN, key);
                    if (!ReferenceEquals(batch.Rows[1], row) || PanelPresentation.CompactWeaponRow(batch, restored).Contains("—"))
                        throw new Exception("Display recovery lost a row or caption " + key);
                    simulated++;
                }
            }
        }
        Console.WriteLine($"Display replay passed: {spells} spell previews, {rows} weapon rows, {recovered} previously incomplete weapon rows.");
        Console.WriteLine($"Missing-input combinations passed: {simulated}.");
        foreach (var reason in reasons) Console.WriteLine($"  {reason.Value} × {reason.Key}");
    }
    static void Check(double hit, double damage, string key)
    {
        if (!double.IsFinite(hit) || hit < 0 || hit > 1.000000001 || !double.IsFinite(damage) || damage < 0)
            throw new Exception("Invalid display estimate " + key);
    }
}
