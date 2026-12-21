using System;
using System.Collections.Generic;
using System.Linq;
using CombatPreview;
static class CombatRegression67Tests
{
    public static void Run()
    {
        int count = 0;
        void Near(double actual, double expected, string reason)
        { count++; if (double.IsNaN(actual) || Math.Abs(actual - expected) > 1e-9) throw new Exception(reason + ": " + actual); }
        var empty = Array.Empty<(int, bool)>();
        Near(WeaponEffectMath.Enhancement(0, new[] { (2, false) }, 0), 2, "record 4826: equipment natural enhancement is +2");
        Near(8 + 2 + WeaponEffectMath.Enhancement(0, new[] { (2, false) }, 0), 12,
            "record 4826: strength + bone fist + natural enhancement produces +12, not +10");
        Near(WeaponEffectMath.Enhancement(3, new[] { (2, false) }, 0), 3, "nonstacking enhancement cannot lower or double the weapon's own +3");
        Near(WeaponEffectMath.Enhancement(3, new[] { (2, true), (2, true) }, 0), 5, "normal stacked enhancement cap is five");
        Near(WeaponEffectMath.Enhancement(7, new[] { (2, true) }, 0), 7, "native nonstacking value above cap is retained without extra normal stacking");
        Near(WeaponEffectMath.Enhancement(3, new[] { (2, false) }, 2), 5, "fake enhancement is a separate extra channel");
        Near(WeaponEffectMath.Enhancement(5, empty, 2), 7, "record 15107: the recorded extra channel can exceed the ordinary enhancement cap");
        Near(WeaponEffectMath.DefensiveAttackModifier(0, 0, 0, false, -1, null, 0),
            -4, "pending fighting defensively produces the observed -4");
        Near(WeaponEffectMath.DefensiveAttackModifier(0, 1, 0, true, -1, null, 0), -1, "halving rounds down after applying trained reductions");
        Near(WeaponEffectMath.DefensiveAttackModifier(0, 1, 2, false, -1, null, 0), -1, "dueling ranks contribute to the reduction");
        Near(WeaponEffectMath.DefensiveAttackModifier(0, 4, 2, false, -1, null, 0),
            0, "training cannot turn the defensive penalty into an attack bonus");
        int favored = 0;
        foreach (var entry in new[] { (true, 2), (false, 8), (true, 6), (true, 4) })
            favored = WeaponEffectMath.FavoredStep(favored, entry.Item1, entry.Item2);
        Near(favored, 6, "overlapping favored targets take maximum matching registered bonus");
        Near(17 + WeaponEffectMath.FavoredStep(0, true, 2), 19, "record 4838: omitted target bonus raises +17 to +19");
        int[] values = { -2, 0, 1, 4 };
        foreach (int first in values)
        foreach (int second in values)
        foreach (int third in values)
        foreach (int a in values)
        foreach (int b in values)
        foreach (int c in values)
        {
            var original = new[] { first, second, third };
            var actual = new List<int>(original);
            foreach (int candidate in new[] { a, b, c })
            {
                while (actual.Count > 0 && actual[0] < candidate) actual.RemoveAt(0);
                if (actual.Count == 0) actual.Add(candidate);
            }
            var predicted = WeaponEffectMath.ReplaceWeaponTraining(original, Math.Max(a, Math.Max(b, c)));
            Near(original.Sum() + predicted.Delta, actual.Sum(), "highest projection matches sequential weapon training replacement");
        }
        Near(RuleBonusMath.Sum(new[] { new ProjectedModifier { Value = -2, Descriptor = 25, Stacks = true },
            new ProjectedModifier { Value = -1, Descriptor = 25, Stacks = true } }), -3, "negative-level CL penalties stack across active sources");
        var persistent = new D20RollModel();
        Near(persistent.SaveFailure(0, 11, true), .75, "persistent save failure probability comes from independent dice math, not HCO");
        persistent.AfterRoll.Add(-1);
        double fail = persistent.SaveFailure(0, 11, true);
        Near(fail, .9375, "persistent plus favorable magic uses both independent reroll stages");
        Near(.8 * fail * fail, .703125, "two-save instant death branches apply SR and BOTH saving-throw probabilities");
        Near(SpellDamageMath.ExpectedLethalSaveHpLoss(.8, fail, fail, 100, 10.5),
            .8 * .9375 * (.9375 * 100 + .0625 * 10.5), "expected HP loss includes death and nonlethal damage branches separately");
        Near(RodMetamagicRules.Applies(128, 128, false, false, true, 4, 6, false) ? 1 : 0, 1, "persistent rod eligible for ordinary level-four spell");
        Near(RodMetamagicRules.Applies(128, 128, false, false, true, 7, 6, false) ? 1 : 0, 0, "rod level cap enforced");
        Near(RodMetamagicRules.Applies(128, 128, false, false, false, null, 0, true) ? 1 : 0, 1, "explicit whitelist bypasses ordinary book requirement");
        Near(RodMetamagicRules.Applies(128, 128, false, true, true, 4, 6, false) ? 1 : 0, 0, "sticky delivery does not apply rod twice");
        Near(RodMetamagicRules.Applies(4, 4, true, false, true, 4, 6, false) ? 1 : 0, 0, "swift cooldown disallows quicken-only rod");
        Near(RodMetamagicRules.Applies(6, 2, true, false, true, 4, 6, false) ? 1 : 0, 1, "engine combined-rod suitability tests non-quicken bits on swift cooldown");
        Near(RodMetamagicRules.Applies(128, 2, false, false, true, 4, 6, false) ? 1 : 0, 0, "unavailable metamagic rejected before whitelist/book match");
        using (ScopedReadMemo<string, string>.Begin())
        {
            ScopedReadMemo<string, string>.Put("state", "outer");
            using (ScopedReadMemo<string, string>.BeginShared())
                Near(ScopedReadMemo<string, string>.TryGet("state", out var value) && value == "outer" ? 1 : 0, 1,
                    "nested read-only capture shares its current batch, avoiding duplicate state copies");
            using (ScopedReadMemo<string, string>.Begin())
                Near(ScopedReadMemo<string, string>.TryGet("state", out _) ? 1 : 0, 0, "explicit fresh scope remains isolated");
        }
        using (ScopedReadMemo<string, string>.BeginShared())
            Near(ScopedReadMemo<string, string>.TryGet("state", out _) ? 1 : 0, 0, "batch memo cannot leak into next frame");
        Console.WriteLine("PASS: " + count + " logged combat / persistent-rod / batch-isolation regressions");
    }
}
