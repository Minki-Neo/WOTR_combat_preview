using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Enums;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Buffs.Blueprints;
using Kingmaker.UnitLogic.FactLogic;
using Kingmaker.UnitLogic.Mechanics.Actions;
using Kingmaker.UnitLogic.Mechanics.Components;

namespace CombatPreview
{
    internal static class WeaponActionModifiers
    {
        internal static (int Attack, int Damage) Read(AbilityData ability, BlueprintComponent[] components,
            UnitEntityData caster, Dictionary<string, object> metadata, List<string> notes)
        {
            var castActions = components.OfType<AbilityExecuteActionOnCast>().ToArray();
            if (castActions.Length == 0) return (0, 0);
            var context = ProjectedBuffContext.Read(ability, caster, metadata);
            var attack = new List<ProjectedModifier>();
            int damage = 0;
            var visited = new HashSet<BlueprintBuff>();

            void Partial(object source, string reason)
                => EffectAudit.Skip(null, source, "weapon-action-before-attack", reason, "partial");

            foreach (var cast in castActions)
            {
                if (!(CombatFields.Read(cast.Conditions, "Conditions") is Array conditions) || conditions.Length > 0)
                { Partial(cast, "ConditionalOnCastActions"); continue; }
                if (cast.Actions?.Actions == null) continue;
                foreach (var action in cast.Actions.Actions)
                {
                    if (!(action is ContextActionApplyBuff apply) || !apply.ToCaster || apply.IgnoreParentContext ||
                        !apply.Permanent && (!apply.UseDurationSeconds || apply.DurationSeconds <= 0))
                    { Partial(action, "UnsupportedPreAttackAction"); continue; }
                    var reference = CombatFields.Read(apply, "m_Buff");
                    if (!(LoadedBlueprintReader.Read(reference) is BlueprintBuff buff))
                    { Partial(apply, "PreAttackBuffNotLoaded"); continue; }
                    if (!visited.Add(buff) || CombatFields.HasFact(caster, reference))
                    { Partial(buff, "ExistingBuffRefreshNotModeled"); continue; }

                    foreach (var component in buff.ComponentsArray)
                    {
                        StatType stat;
                        ModifierDescriptor descriptor;
                        int? value;
                        if (component is AddStatBonus simple)
                        {
                            stat = simple.Stat; descriptor = simple.Descriptor;
                            value = simple.ScaleByBasicAttackBonus ? (int?)null : simple.Value;
                        }
                        else if (component is AddContextStatBonus contextual)
                        {
                            stat = contextual.Stat; descriptor = contextual.Descriptor;
                            value = context.Bonus(contextual, buff, caster, allowLiveAttribute: true);
                        }
                        else
                        { Partial(component, "OtherPreAttackBuffEffects"); continue; }

                        if (!value.HasValue || (stat != StatType.AdditionalDamage && stat != StatType.AdditionalAttackBonus))
                        { Partial(component, "PreAttackStatOrValueUnavailable"); continue; }
                        if (stat == StatType.AdditionalDamage)
                        {
                            // On-cast effects insert distinct stat modifiers before
                            // the weapon stats rule copies the raw damage values.
                            if (!AttackEffectRules.TryAddDamage(ref damage, value, 1, out _))
                            { Partial(component, "PreAttackDamageOutOfRange"); continue; }
                        }
                        else attack.Add(new ProjectedModifier { Descriptor = (int)descriptor, Value = value.Value,
                            Stacks = descriptor.IsStackable() });
                        notes.Add(buff.Name + " · 공격 전 " + (stat == StatType.AdditionalDamage ? "피해 " : "명중 ")
                            + value.Value.ToString("+0;-0;0"));
                    }
                }
            }

            return (Delta(caster.Stats.AdditionalAttackBonus, attack), damage);
        }

        static int Delta(ModifiableValue stat, List<ProjectedModifier> additions)
        {
            if (additions.Count == 0) return 0;
            var baseline = stat.Modifiers.Select(modifier => new ProjectedModifier {
                Descriptor = (int)modifier.ModDescriptor, Value = modifier.ModValue,
                Stacks = modifier.ModDescriptor.IsStackable()
            });
            return ProjectedStatMath.Project(0, baseline, additions);
        }
    }
}
