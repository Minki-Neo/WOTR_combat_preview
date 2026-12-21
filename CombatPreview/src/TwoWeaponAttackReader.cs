using System.Linq;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class TwoWeaponAttackReader
    {
        const string Stage = "two-weapon-attack-penalty";

        internal static bool TryRead(UnitEntityData actor, ItemEntityWeapon weapon, bool full, EntityFact fact, object component, out int penalty)
        {
            penalty = 0;
            if (component is not TwoWeaponFightingAttackPenalty) return false;
            EffectAudit.Evaluate(Stage);
            if (!full) { Record(EffectDisposition.Ineligible); return true; }
            var hands = EquippedEffectIndex.Read(actor).Hands(actor);
            bool? usesTwoWeapons = hands.UsesTwoWeapons();
            if (!usesTwoWeapons.HasValue)
            {
                Record(EffectDisposition.ReadFailed);
                EffectAudit.Skip(fact, component, Stage, "TwoWeaponAttackHandsUnavailable", "readFailed");
                return true;
            }
            var primary = hands.PrimaryWeapon;
            var secondary = hands.SecondaryWeapon;
            if (!usesTwoWeapons.Value || weapon != primary && weapon != secondary ||
                actor.State.AdditionalFeatures.ShieldMaster && (primary.IsShield || secondary.IsShield))
            { Record(EffectDisposition.Ineligible); return true; }
            if (!hands.WeaponTypesReady)
            {
                Record(EffectDisposition.ReadFailed);
                EffectAudit.Skip(fact, component, Stage, "TwoWeaponAttackTypesUnavailable", "readFailed");
                return true;
            }
            var mythic = CombatFields.Read(component, "m_MythicBlueprint");
            bool trainedAsLight = actor.State.Features.EffortlessDualWielding &&
                actor.Get<UnitPartWeaponTraining>()?.GetWeaponRank(secondary) > 0;
            penalty = WeaponModelRules.TwoWeaponAttackPenalty(fact.GetRank(), weapon == primary,
                secondary.Blueprint.IsLight || primary.Blueprint.Double || trainedAsLight,
                mythic != null && actor.Facts.List.Any(source => CombatFields.Reference(mythic, CombatFields.Blueprint(source))));
            Record(EffectDisposition.Applied, penalty);
            return true;

            void Record(EffectDisposition status, int value = 0) => EffectAudit.Decide(fact, component, Stage, new EffectDecision(status, value));
        }
    }
}
