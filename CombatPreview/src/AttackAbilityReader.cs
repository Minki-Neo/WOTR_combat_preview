using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Enums;
using Kingmaker.Items;
using Kingmaker.UnitLogic.FactLogic;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class AttackAbilityReader
    {
        const string Stage = "attack-ability";

        internal static bool Finessable(UnitEntityData actor, ItemEntityWeapon weapon)
            => weapon.Blueprint.Category.HasSubCategory(WeaponSubCategory.Finessable)
                || actor.Get<UnitPartDamageGrace>()?.HasEntry(weapon.Blueprint.Category) == true;

        // GetWeaponRank reads the existing part, weapon and feature ranks.
        static bool Trained(UnitEntityData actor, ItemEntityWeapon weapon)
            => actor.Get<UnitPartWeaponTraining>()?.GetWeaponRank(weapon) > 0;

        internal static bool CanUseTrainingForFinesse(UnitEntityData actor, ItemEntityWeapon weapon, object requirement)
            => requirement != null && Trained(actor, weapon) && actor.Facts.List.Any(fact =>
                    CombatFields.Reference(requirement, CombatFields.Blueprint(fact)));

        internal static bool TryApply(UnitEntityData actor, ItemEntityWeapon weapon, EntityFact fact,
            object component, ref int ability, List<string> notes, bool locked = false)
        {
            StatType stat;
            bool matches;
            if (component is AttackStatReplacement ordinary && component.GetType() == typeof(AttackStatReplacement))
            {
                stat = ordinary.ReplacementStat;
                matches = ordinary.CheckWeaponTypes
                    ? (CombatFields.Read(ordinary, "m_WeaponTypes") as IEnumerable)?.Cast<object>()
                        .Any(reference => CombatFields.Reference(reference, weapon.Blueprint.Type)) == true
                    : weapon.Blueprint.Category.HasSubCategory(ordinary.SubCategory)
                        || ordinary.SubCategory == WeaponSubCategory.Finessable && Finessable(actor, weapon);
            }
            else if (component is WeaponTrainingAttackStatReplacement training && component.GetType() == typeof(WeaponTrainingAttackStatReplacement))
            {
                stat = training.ReplacementStat;
                matches = Trained(actor, weapon);
            }
            else return false;

            EffectAudit.Evaluate(Stage);
            if (!matches)
            {
                EffectAudit.Decide(fact, component, Stage, new EffectDecision(EffectDisposition.Ineligible));
                return true;
            }

            if (locked)
            {
                EffectAudit.Decide(fact, component, Stage, new EffectDecision(EffectDisposition.Suppressed));
                return true;
            }

            int replacement;
            try { replacement = BetaReader.AbilityModifier(actor, stat.ToString()); }
            catch (NotSupportedException)
            {
                EffectAudit.Decide(fact, component, Stage, new EffectDecision(EffectDisposition.ReadFailed));
                EffectAudit.Skip(fact, component, Stage, "AttackAbilityUnavailable", "readFailed");
                return true;
            }

            if (replacement < ability)
                EffectAudit.Decide(fact, component, Stage, new EffectDecision(EffectDisposition.Suppressed));
            else
            {
                int change = replacement - ability;
                ability = replacement;
                EffectAudit.Decide(fact, component, Stage, new EffectDecision(EffectDisposition.Applied, change));
                if (change != 0) notes?.Add(CombatFields.Label(fact) + " · 명중 능력치 " + stat);
            }
            return true;
        }
    }
}
