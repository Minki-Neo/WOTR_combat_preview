using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Kingmaker.Blueprints;
using Kingmaker.ElementsSystem;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Mechanics.Actions;

namespace CombatPreview
{
    internal sealed class SpellSaveStages
    {
        internal readonly List<SavingThrowType> Direct = new List<SavingThrowType>();
        readonly HashSet<SavingThrowType> actionSpecific = new HashSet<SavingThrowType>();
        readonly HashSet<AbilitySharedValue> writtenSlots = new HashSet<AbilitySharedValue>();
        internal SavingThrowType EntryType { get; private set; } = SavingThrowType.Unknown;
        internal int Budget { get; private set; } = 512;

        internal bool IsEntry(SavingThrowType type) => type != SavingThrowType.Unknown && type == EntryType;
        internal bool HasRepeat(SavingThrowType type) => Direct.Count(candidate => candidate == type) > 1;
        internal bool CanUseAbilityDc(SavingThrowType type)
            => IsEntry(type) || Budget > 0 && !actionSpecific.Contains(type);
        internal bool PreservesInitialSharedValue(AbilitySharedValue slot)
            => Budget > 0 && !writtenSlots.Contains(slot);

        internal static SpellSaveStages Read(BlueprintComponent[] components)
        {
            var stages = new SpellSaveStages();
            var runs = components.OfType<AbilityEffectRunAction>().ToArray();
            if (runs.Length == 1) stages.EntryType = runs[0].SavingThrowType;
            foreach (var run in runs)
            {
                if (run.SavingThrowType != SavingThrowType.Unknown) stages.Direct.Add(run.SavingThrowType);
                if (run.Actions?.Actions == null) continue;
                bool complete = ActionGraphScan.Visit(run.Actions.Actions, Children, stages.Add, out int visited,
                    maximumNodes: Math.Max(0, stages.Budget));
                stages.Budget = complete ? stages.Budget - visited : 0;
            }
            return stages;
        }

        void Add(GameAction action)
        {
            if (action is ContextActionChangeSharedValue write) writtenSlots.Add(write.SharedValue);
            if (action is ContextActionDealDamage damage)
            {
                if (damage.WriteResultToSharedValue) writtenSlots.Add(damage.ResultSharedValue);
                if (damage.WriteCriticalToSharedValue) writtenSlots.Add(damage.CriticalSharedValue);
            }
            if (action is ContextActionHealStatDamage heal && heal.WriteResultToSharedValue)
                writtenSlots.Add(heal.ResultSharedValue);

            if (!(action is ContextActionSavingThrow save) || save.Type == SavingThrowType.Unknown) return;
            Direct.Add(save.Type);
            if (save.HasCustomDC || save.UseDCFromContextSavingThrow || save.FromBuff
                || (CombatFields.Read(save, "m_ConditionalDCIncrease") as Array)?.Length > 0)
                actionSpecific.Add(save.Type);
        }

        static IEnumerable<GameAction> Children(GameAction action)
        {
            foreach (var field in action.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public))
                if (field.FieldType == typeof(ActionList) && field.GetValue(action) is ActionList list && list.Actions != null)
                    foreach (var child in list.Actions)
                        if (child != null) yield return child;
        }
    }
}
