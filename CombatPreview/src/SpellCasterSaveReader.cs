using System;
using System.Collections.Generic;
using Kingmaker.UnitLogic.Mechanics.Components;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class SpellCasterSaveReader
    {
        internal static bool Append(AbilityData ability, UnitEntityData caster, Dictionary<string, object> metadata,
            SpellCastD20State castD20)
        {
            var effect = caster.Get<UnitPartSaveThrowForAttackOrSpell>();
            if (effect == null || !effect.UseForSpells ||
                !SpellSourceTypeHelper.CheckSourceItemType(ability, effect.IgnoredSourceTypes, false)) return true;

            const string stage = "cast-self-save";
            EffectAudit.Evaluate(stage);
            var gate = new Dictionary<string, object> {
                { "saveType", effect.SavingThrowType.ToString() }, { "sourceMask", (int)effect.IgnoredSourceTypes },
                { "status", "Unavailable" }
            };
            metadata["castSelfSaveCheck"] = gate;
            if (EffectAudit.TraceSources && effect.Fact != null)
            {
                gate["source"] = CombatFields.Label(effect.Fact);
                gate["sourceId"] = BetaIdentity.Id(effect.Fact);
            }

            if (effect.SavingThrowType == SavingThrowType.Unknown)
            {
                Finish(0, "BlockedWithoutRoll");
                return true;
            }
            int? sourceDc = UnitContextValueReader.Read(effect.ContextDC, effect.Caster);
            if (!sourceDc.HasValue) { Partial("CasterSaveDynamicDcUnsupported"); return false; }

            var type = effect.SavingThrowType;
            var stat = type == SavingThrowType.Fortitude ? caster.Stats.SaveFortitude
                : type == SavingThrowType.Reflex ? caster.Stats.SaveReflex
                : type == SavingThrowType.Will ? caster.Stats.SaveWill : null;
            int? bonus = CombatFields.CachedStat(stat);
            if (!bonus.HasValue) { Partial("CasterSaveStatUnavailable"); return false; }

            var replacement = caster.Get<UnitPartSavingThrowsReplace>();
            bool replacesSave = replacement != null && replacement.SavingThrowStat == stat.Type;
            if (replacesSave)
            {
                int? other = CombatFields.CachedStat(caster.Stats.GetStat(replacement.ReplaceToStat));
                if (!other.HasValue) { Partial("CasterSaveReplacementStatUnavailable"); return false; }
                bonus = Math.Max(bonus.Value, other.Value);
            }
            if (caster.State.Features.TricksterAthleticsSavingThrows)
            { Partial("CasterSaveAlternativeSkillUnsupported"); return false; }

            int dcModifier = SpellSaveDcReader.Modifier(effect.Fact?.MaybeContext?.MaybeCaster, type);
            int dc = SpellSaveDcReader.Effective(sourceDc.Value, dcModifier);
            gate["dc"] = dc;
            gate["baseDc"] = sourceDc.Value;
            gate["dcSource"] = effect.ContextDC.ValueType.ToString();
            gate["bonus"] = bonus.Value;
            // The selected spell is not the source of this save. The engine supplies the fact
            // as the reason and never sets a persistent-spell reroll on this event.
            var roll = ActiveD20Reader.ReadFactSave(caster, type, effect.Fact?.MaybeContext);
            gate["d20Model"] = roll.Data();
            if (!roll.Complete || replacesSave && roll.Modifiers.Count > 0)
            { Partial("CasterSaveRollUnavailable"); return false; }

            foreach (var entry in ActiveEffectIndex.Read(caster))
            {
                if (entry.IsSubscribedOnEventBus && entry.SourceBlueprintComponent is AddInitiatorSavingThrowTrigger)
                { Partial("CasterSaveAdditionalEffectNotProjected", entry.Fact, entry.SourceBlueprintComponent); return false; }
            }

            if (roll.SaveSuccessFact != null) gate["successBonus"] = roll.SaveSuccessBonus;
            if (EffectAudit.TraceSources && roll.SaveSuccessFact != null) gate["successBonusFact"] = roll.SaveSuccessFact;
            double pass;
            if (roll.ConsumesEffect || castD20?.Affects(roll) == true || castD20 != null && roll.SaveSuccessFact != null)
            {
                if (castD20 == null || !castD20.AdvanceSave(roll, bonus.Value, dc, out var trackedPass, roll.SaveSuccessFact, roll.SaveSuccessBonus))
                { Partial("CasterSaveChangesLaterRolls"); return false; }
                pass = trackedPass.Value;
                gate["trackedCasterSaveD20"] = true;
            }
            else pass = 1 - roll.SaveFailure(bonus.Value, dc, persistent: false, successBonus: roll.SaveSuccessBonus);
            Finish(pass, "Estimated");
            if (pass > 0 && effect.BuffsOnSuccess?.Length > 0)
            {
                gate["status"] = "EstimatedBeforeSuccessEffects";
                Partial("CasterSaveSuccessEffectsNotProjected");
                return false;
            }
            return true;

            void Finish(double pass, string status)
            {
                gate["pass"] = pass;
                gate["status"] = status;
            }
            void Partial(string reason, object fact = null, object component = null)
            {
                gate["reason"] = reason;
                EffectAudit.Skip(fact ?? effect.Fact, component, stage, reason, "partial");
            }
        }
    }
}
