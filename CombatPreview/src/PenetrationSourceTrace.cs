using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Kingmaker.Blueprints;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem;
using Kingmaker.Enums;
using Kingmaker.RuleSystem.Rules;

namespace CombatPreview
{
    // Instrument only the four vanilla component call sites. Keep the original
    // addition and its arguments intact; observe only after it returns.
    internal static class PenetrationSourceTrace
    {
        const string Owner = "CombatPreview.PenetrationSourceTrace";
        static Harmony installed;
        static bool requested;
        internal static bool Installed => installed != null;
        static readonly MethodInfo addition = AccessTools.Method(typeof(RuleSpellResistanceCheck), "AddSpellPenetration", new[] { typeof(int), typeof(ModifierDescriptor) });
        static readonly Dictionary<Type, MethodInfo> factReaders = new Dictionary<Type, MethodInfo>();
        sealed class Trace
        {
            internal readonly List<object> Entries = new List<object>();
            internal bool Truncated;
        }
        static ConditionalWeakTable<RuleSpellResistanceCheck, Trace> traces = new ConditionalWeakTable<RuleSpellResistanceCheck, Trace>();
        internal static void SetEnabled(bool enabled)
        {
            enabled &= Compatibility.CanPreview;
            if (enabled == requested) return;
            requested = enabled;
            if (!enabled)
            {
                installed?.UnpatchAll(Owner); installed = null;
                traces = new ConditionalWeakTable<RuleSpellResistanceCheck, Trace>();
                return;
            }
            var harmony = new Harmony(Owner);
            try
            {
                foreach (var type in SpellPenetrationPreview.SourceTraceHandlers())
                {
                    MethodInfo reader = null;
                    for (var baseType = type; baseType != null && reader == null; baseType = baseType.BaseType)
                        reader = AccessTools.DeclaredPropertyGetter(baseType, "Fact");
                    factReaders[type] = reader ?? throw new MissingMemberException(type.Name, "Fact");
                    var handler = AccessTools.DeclaredMethod(type, "OnEventAboutToTrigger", new[] { typeof(RuleSpellResistanceCheck) });
                    harmony.Patch(handler, transpiler: new HarmonyMethod(typeof(PenetrationSourceTrace), nameof(ObserveAdditions)));
                }
                installed = harmony;
            }
            catch (Exception ex) { harmony.UnpatchAll(Owner); Main.Error("주문 관통 출처 추적 설치 실패", ex); }
        }
        static IEnumerable<CodeInstruction> ObserveAdditions(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var amount = generator.DeclareLocal(typeof(int));
            var kind = generator.DeclareLocal(typeof(ModifierDescriptor));
            int found = 0;
            foreach (var instruction in instructions)
            {
                if (!instruction.Calls(addition)) { yield return instruction; continue; }
                found++;
                var save = new CodeInstruction(OpCodes.Stloc, kind);
                save.labels.AddRange(instruction.labels); instruction.labels.Clear();
                yield return save;
                yield return new CodeInstruction(OpCodes.Stloc, amount);
                yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Ldloc, amount);
                yield return new CodeInstruction(OpCodes.Ldloc, kind);
                yield return instruction;
                yield return new CodeInstruction(OpCodes.Ldloc, amount);
                yield return new CodeInstruction(OpCodes.Ldloc, kind);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(PenetrationSourceTrace), nameof(Capture)));
            }
            if (found == 0) throw new MissingMethodException("SR contribution call site");
        }
        static void Capture(RuleSpellResistanceCheck rule, int amount, ModifierDescriptor descriptor, BlueprintComponent component)
        {
            try
            {
                if (installed == null || DryRun.Active || OverlayReference.Active || !Main.Settings.Enabled) return;
                var trace = traces.GetValue(rule, _ => new Trace());
                if (trace.Entries.Count >= 32) { trace.Truncated = true; return; }
                var type = component.GetType();
                while (type != null && !factReaders.ContainsKey(type)) type = type.BaseType;
                var fact = type == null ? null : factReaders[type].Invoke(component, null) as EntityFact;
                var item = fact?.SourceItem ?? fact?.SourceFact?.SourceItem;
                trace.Entries.Add(new Dictionary<string, object> {
                    { "handler", component.GetType().Name }, { "submittedValue", amount }, { "descriptor", descriptor.ToString() },
                    { "fact", CompletedAttackEvidence.Fact(fact) }, { "sourceFact", CompletedAttackEvidence.Fact(fact?.SourceFact) },
                    { "itemBlueprintId", item?.Blueprint?.AssetGuid.ToString() }, { "itemBlueprintName", item?.Blueprint?.name }
                });
            }
            catch (Exception ex) { Main.Error("주문 관통 출처 판독 실패", ex); }
        }
        internal static void Attach(RuleSpellResistanceCheck rule, Dictionary<string, object> values)
        {
            if (installed == null) return;
            traces.TryGetValue(rule, out var trace);
            values["vanillaPenetrationContributions"] = trace?.Entries ?? new List<object>();
            values["penetrationContributionsTruncated"] = trace?.Truncated == true;
            traces.Remove(rule);
        }
    }
}
