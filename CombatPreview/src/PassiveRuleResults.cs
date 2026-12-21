using System;
using System.Collections.Generic;
using HarmonyLib;
using Kingmaker.RuleSystem.Rules;

namespace CombatPreview
{
    // Explicit POSTFIX observers for the shared engine calculation pipeline. No PatchAll, prefixes, skipped originals,
    // changed args/results, rule constructors, handlers, or RNG calls.
    internal static class PassiveRuleResults
    {
        const string Owner = "CombatPreview.PassiveRuleResults";
        static Harmony harmony;
        static readonly HashSet<string> failedObservers = new HashSet<string>();
        internal static bool Installed { get { return harmony != null && failedObservers.Count == 0; } }
        internal static void Install()
        {
            if (harmony != null || !Compatibility.CanPreview) return;
            var instance = new Harmony(Owner);
            try
            {
                instance.Patch(AccessTools.Method(typeof(RuleCalculateAttackBonus), "OnTrigger"),
                    postfix: new HarmonyMethod(typeof(PassiveRuleResults), nameof(AfterAB)) { priority = Priority.Last });
                instance.Patch(AccessTools.Method(typeof(RuleCalculateAC), "OnTrigger"),
                    postfix: new HarmonyMethod(typeof(PassiveRuleResults), nameof(AfterAC)) { priority = Priority.Last });
                instance.Patch(AccessTools.Method(typeof(RuleCalculateAttacksCount), "OnTrigger"),
                    postfix: new HarmonyMethod(typeof(PassiveRuleResults), nameof(AfterCount)) { priority = Priority.Last });
                instance.Patch(AccessTools.Method(typeof(RuleCalculateAttacksCountLimbs), "OnTrigger"),
                    postfix: new HarmonyMethod(typeof(PassiveRuleResults), nameof(AfterLimbCount)) { priority = Priority.Last });
                instance.Patch(AccessTools.Method(typeof(RuleCalculateAttackBonusWithoutTarget), "OnTrigger"),
                    postfix: new HarmonyMethod(typeof(PassiveRuleResults), nameof(AfterBaseAB)) { priority = Priority.Last });
                instance.Patch(AccessTools.Method(typeof(RuleCalculateWeaponStats), "OnTrigger"),
                    postfix: new HarmonyMethod(typeof(PassiveRuleResults), nameof(AfterWeapon)) { priority = Priority.Last });
                instance.Patch(AccessTools.Method(typeof(Kingmaker.UnitLogic.Abilities.AbilityData), "CalculateParams", Type.EmptyTypes),
                    postfix: new HarmonyMethod(typeof(SpellPreviewRuntime), nameof(SpellPreviewRuntime.ObserveParameters)) { priority = Priority.Last });
                instance.Patch(AccessTools.Method(typeof(Kingmaker.UnitLogic.Abilities.AbilityData), "WouldCurrentlyTarget"),
                    postfix: new HarmonyMethod(typeof(SpellPreviewRuntime), nameof(SpellPreviewRuntime.ObserveTarget)) { priority = Priority.Last });
                var recalculate = AccessTools.Method(typeof(Kingmaker.UnitLogic.Mechanics.MechanicsContext), "Recalculate", Type.EmptyTypes);
                if (recalculate != null)
                    instance.Patch(recalculate, postfix: new HarmonyMethod(typeof(SpellPreviewRuntime),
                        nameof(SpellPreviewRuntime.ObserveRanks)) { priority = Priority.Last });
                foreach (var type in HoverChance.PortraitTypes)
                {
                    var bind = AccessTools.DeclaredMethod(type, "BindViewImplementation");
                    if (bind != null)
                        try { instance.Patch(bind, postfix: new HarmonyMethod(typeof(HoverChance), nameof(HoverChance.RegisterPortrait))); }
                        catch (Exception e) { Main.Error("Portrait binding observer unavailable; using layout search", e); }
                }
                harmony = instance; failedObservers.Clear();
            }
            catch { instance.UnpatchAll(Owner); throw; }
        }
        internal static void Remove()
        { if (harmony != null) harmony.UnpatchAll(Owner); harmony = null; SpellPreviewRuntime.Clear(); OverlayReference.Remove(); }
        static void AfterAB(RuleCalculateAttackBonus __instance)
        { Read(() => BetaRuntime.ObserveABResult(__instance), __instance?.Initiator); }
        static void AfterAC(RuleCalculateAC __instance)
        { Read(() => BetaRuntime.ObserveACResult(__instance), __instance?.Initiator); }
        static void AfterCount(RuleCalculateAttacksCount __instance)
        { Read(() => BetaRuntime.ObserveCountResult(__instance), __instance?.Initiator); }
        static void AfterLimbCount(RuleCalculateAttacksCountLimbs __instance)
        { Read(() => BetaRuntime.ObserveLimbCountResult(__instance), __instance?.Initiator); }
        static void AfterBaseAB(RuleCalculateAttackBonusWithoutTarget __instance)
        { Read(() => BetaRuntime.ObserveBaseABResult(__instance), __instance?.Initiator); }
        static void AfterWeapon(RuleCalculateWeaponStats __instance)
        { Read(() => BetaRuntime.ObserveWeaponResult(__instance), __instance?.Initiator); }
        static void Read(Action read, Kingmaker.EntitySystem.Entities.UnitEntityData actor,
            [System.Runtime.CompilerServices.CallerMemberName] string name = "")
        {
            if (!BetaRuntime.IsMainThread || OverlayReference.Active || failedObservers.Contains(name)
                || !BetaRuntime.Enabled || !Main.Settings.UseObservedPreview) return;
            try
            {
                if (actor == null || !BetaRuntime.IsPanelActor(actor)) return;
                using (ScopedReadMemo<Kingmaker.EntitySystem.Entities.UnitEntityData, string>.Begin())
                using (PreviewPerformance.Measure(name)) read();
            }
            catch (NotSupportedException) { }
            catch (Exception e) { failedObservers.Add(name); Main.Error("Completed rule observer unavailable: " + name, e); }
        }
    }
}
