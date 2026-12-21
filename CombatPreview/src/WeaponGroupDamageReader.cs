using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints.Items.Weapons;
using Kingmaker.Designers.Mechanics.EquipmentEnchants;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Enums;
using Kingmaker.UnitLogic.FactLogic;

namespace CombatPreview
{
    internal static class WeaponGroupDamageReader
    {
        const string Stage = "weapon-group-damage";
        internal static bool Handles(object component) => component is WeaponGroupDamageBonus;
        internal static void UseCompletedValue() => EffectAudit.UseCompletedValue(Stage);

        internal sealed class StatSnapshot
        {
            internal readonly (EntityFact Source, string SourceComponent, ModifierDescriptor ModDescriptor, int ModValue)[] Modifiers;
            internal readonly long RawTotal;
            internal readonly int BaseValue;
            string stamp;

            internal StatSnapshot(ModifiableValue stat)
            {
                BaseValue = stat.BaseValue;
                Modifiers = stat.Modifiers.Select(modifier =>
                    (modifier.Source, modifier.SourceComponent, modifier.ModDescriptor, modifier.ModValue)).ToArray();
                RawTotal = BaseValue;
                foreach (var modifier in Modifiers) RawTotal += modifier.ModValue;
            }

            internal string Stamp => stamp ??= BaseValue + ":" + string.Join(";", Modifiers.Select(modifier =>
                ((int)modifier.ModDescriptor) + ":" + modifier.ModValue + ":" +
                BetaIdentity.Id(modifier.Source) + ":" + modifier.SourceComponent));
        }

        internal static StatSnapshot DamageStat(UnitEntityData actor)
        {
            if (!ScopedReadMemo<UnitEntityData, StatSnapshot>.TryGet(actor, out var snapshot))
            {
                snapshot = new StatSnapshot(actor.Stats.AdditionalDamage);
                ScopedReadMemo<UnitEntityData, StatSnapshot>.Put(actor, snapshot);
            }
            return snapshot;
        }

        internal static int Add(UnitEntityData actor, WeaponFighterGroupFlags groups, int baseBonus, List<string> notes,
            WeaponDamageTrace trace = null)
        {
            EffectAudit.Evaluate(Stage);
            var stat = DamageStat(actor);
            var liveModifiers = stat.Modifiers;
            // RuleCalculateWeaponStats copies the raw stat entries into
            // DamageDescription. Its Bonus includes every copied value.
            long weaponBonus = baseBonus + stat.RawTotal;
            if (weaponBonus < int.MinValue || weaponBonus > int.MaxValue)
            {
                EffectAudit.Skip(null, null, Stage, "WeaponDamageStatOutOfRange", "readFailed");
                return baseBonus;
            }
            baseBonus = (int)weaponBonus;
            if (trace != null)
            {
                if (stat.BaseValue != 0) trace.Add("additional-damage-stat", stat.BaseValue);
                foreach (var modifier in liveModifiers)
                    trace.Add("additional-damage-stat", modifier.ModValue, modifier.Source, modifier.SourceComponent);
            }
            EntityFactComponent bestTraining = null;
            int bestTrainingValue = 0;
            foreach (var entry in ActiveEffectIndex.Read(actor))
            {
                if (!entry.IsSubscribedOnEventBus || !(entry.SourceBlueprintComponent is WeaponGroupDamageBonus rule))
                    continue;
                if (!groups.Contains(rule.WeaponGroup))
                {
                    Decide(entry, EffectDisposition.Ineligible);
                    continue;
                }
                bool training = entry.Fact.GetComponent<WeaponTraining>() != null;
                if (!CombatFields.Scalar(rule.AdditionalValue, entry.Fact, out int additional) ||
                    !AttackEffectRules.TryWeaponGroupValue(rule.DamageBonus, entry.Fact.GetRank(), additional, out int value))
                {
                    Skip(entry, "UnavailableGroupDamageValue", EffectDisposition.ReadFailed);
                    continue;
                }
                if (!training)
                {
                    // The stat's duplicate check matches source, component, type
                    // and value. A different value from the same source can coexist.
                    if (liveModifiers.Any(modifier => ReferenceEquals(modifier.Source, entry.Fact) &&
                        modifier.SourceComponent == entry.SourceBlueprintComponentName &&
                        modifier.ModDescriptor == rule.Descriptor && modifier.ModValue == value))
                    {
                        Decide(entry, EffectDisposition.Included);
                        trace?.Add(Stage, 0, entry.Fact, entry.SourceBlueprintComponentName, "included-in-stat");
                    }
                    else Apply(entry, value, ref baseBonus, notes, trace);
                    continue;
                }
                if (bestTraining != null && bestTrainingValue >= value)
                {
                    Decide(entry, EffectDisposition.Suppressed);
                    continue;
                }
                if (bestTraining != null) Decide(bestTraining, EffectDisposition.Suppressed);
                bestTraining = entry;
                bestTrainingValue = value;
            }
            if (bestTraining != null)
            {
                // Each candidate removes the prefix below its value. Running the
                // highest candidate once yields the same remaining damage total.
                var existing = liveModifiers.Where(modifier => modifier.Source?.GetComponent<WeaponTraining>() != null).ToArray();
                var replacement = WeaponEffectMath.ReplaceWeaponTraining(existing.Select(modifier => modifier.ModValue), bestTrainingValue);
                var disposition = EffectDisposition.Applied;
                if (replacement.BlockingIndex >= 0)
                {
                    var blocking = existing[replacement.BlockingIndex];
                    disposition = blocking.ModValue == bestTrainingValue && ReferenceEquals(blocking.Source, bestTraining.Fact)
                        && blocking.SourceComponent == bestTraining.SourceBlueprintComponentName
                        ? EffectDisposition.Included : EffectDisposition.Suppressed;
                }
                if (replacement.Delta < int.MinValue || replacement.Delta > int.MaxValue)
                    Skip(bestTraining, "UnavailableTrainingDelta", EffectDisposition.ReadFailed);
                else Apply(bestTraining, (int)replacement.Delta, ref baseBonus, notes, trace, disposition);
            }
            foreach (var entry in EquippedEffectIndex.Read(actor).Components)
            {
                if (!(entry.SourceBlueprintComponent is WeaponGroupDamageBonusEquipment rule)) continue;
                // In the installed game this field is named AttackBonus,
                // but the handler adds it to weapon damage as UntypedStackable.
                if (groups.Contains(rule.WeaponGroup)) Apply(entry, rule.AttackBonus, ref baseBonus, notes, trace);
                else Decide(entry, EffectDisposition.Ineligible);
            }
            return baseBonus;
        }

        static void Apply(EntityFactComponent entry, int delta, ref int baseBonus, List<string> notes, WeaponDamageTrace trace,
            EffectDisposition disposition = EffectDisposition.Applied)
        {
            if (!AttackEffectRules.TryAddDamage(ref baseBonus, delta, 1, out _))
            {
                Skip(entry, "WeaponGroupDamageTotalOutOfRange", EffectDisposition.ReadFailed);
                return;
            }
            Decide(entry, disposition, delta);
            if (delta != 0 || disposition == EffectDisposition.Included)
                trace?.Add(Stage, delta, entry.Fact, entry.SourceBlueprintComponentName,
                    disposition == EffectDisposition.Included ? "included-in-stat" : delta < 0 ? "net-adjustment" : "applied");
            if (delta != 0) notes?.Add(CombatFields.Label(entry.Fact) + " · 무기군 피해 " + delta.ToString("+0;-0;0"));
        }

        static void Decide(EntityFactComponent entry, EffectDisposition status, int value = 0)
            => EffectAudit.Decide(entry.Fact, entry.SourceBlueprintComponent, Stage, new EffectDecision(status, value));

        static void Skip(EntityFactComponent entry, string reason, EffectDisposition status)
        {
            Decide(entry, status);
            EffectAudit.Skip(entry.Fact, entry.SourceBlueprintComponent, Stage, reason,
                status == EffectDisposition.ReadFailed ? "readFailed" : "unsupported");
        }
    }
}
