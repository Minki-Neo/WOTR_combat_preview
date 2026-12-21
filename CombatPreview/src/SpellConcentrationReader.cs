using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.Blueprints.Items.Armors;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.ActivatableAbilities.Restrictions;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class SpellConcentrationReader
    {
        static int? ShieldedBonus(UnitEntityData ally)
        {
            var hand = ally.Body?.SecondaryHand;
            if (hand?.HasShield != true) return 4;
            var armor = LoadedBlueprintReader.Read(CombatFields.Read(hand.Shield?.Blueprint, "m_ArmorComponent"));
            var type = LoadedBlueprintReader.Read(CombatFields.Read(armor, "m_Type")) as BlueprintShieldType;
            return type == null ? (int?)null : SpellConcentrationMath.ShieldedAllyBonus((int)type.ProficiencyGroup);
        }

        internal static bool IsBonusHandler(Type type) => type == typeof(ConcentrationBonus)
            || type == typeof(ConcentrationBonusOnArmorType) || type == typeof(ShieldedCaster)
            || SpellPenetrationPreview.IsTeamworkHandler(type);

        internal enum Phase { Combined, Impeded, Ordinary }

        internal static void Append(AbilityData ability, UnitEntityData caster, Metamagic? meta,
            Dictionary<string, object> metadata, SpellCastD20State castD20, Phase phase = Phase.Combined)
        {
            if (!SpellCastResistanceReader.UsesCastingCommandChecks(ability)) return;
            bool veryDifficult = caster.State.HasCondition(UnitCondition.SpellCastingIsVeryDifficult);
            bool difficult = veryDifficult || caster.State.HasCondition(UnitCondition.Entangled)
                || caster.State.HasCondition(UnitCondition.SpellCastingIsDifficult);
            var impediment = caster.Get<UnitPartImpededMagic>();
            bool impeded = impediment != null
                && (impediment.UseSpellDescriptor && ability.SpellDescriptor.HasAnyFlag((SpellDescriptor)impediment.SpellDescriptor)
                    || Array.Exists(impediment.Spells ?? Array.Empty<Kingmaker.Blueprints.BlueprintAbilityReference>(),
                        reference => CombatFields.Reference(reference, ability.Blueprint)))
                && (impediment.IgnoredSourceTypes == 0
                    || SpellSourceTypeHelper.CheckSourceItemType(ability, impediment.IgnoredSourceTypes, false));
            if (phase == Phase.Impeded) difficult = false;
            if (phase == Phase.Ordinary) impeded = false;
            if (!difficult && !impeded) return;

            const string stage = "cast-concentration";
            EffectAudit.Evaluate(stage);
            var gate = new Dictionary<string, object> {
                { "status", "Unavailable" }, { "impededMagic", impeded }, { "veryDifficult", veryDifficult }
            };
            metadata[phase == Phase.Impeded ? "castImpededMagicCheck" : "castConcentrationCheck"] = gate;
            var parameters = meta.HasValue ? SpellParameterReader.Read(ability, caster, meta.Value) : null;
            if (parameters?.ConcentrationBase is not int bonus || parameters.ConcentrationSpellLevel is not int spellLevel)
            { Unknown(parameters?.Reason ?? "ConcentrationParametersUnavailable"); return; }

            var total = ReadBonus(caster, bonus, Unknown);
            if (!total.HasValue) return;
            bonus = total.Value;

            var roll = ActiveD20Reader.Read(caster, null, "concentration");
            gate["d20Model"] = roll.Data();
            if (!roll.Complete) { Unknown("ConcentrationRollUnavailable"); return; }
            if (roll.ConsumesEffect)
            {
                if (metadata.TryGetValue("castInterruptionCheck", out var interruption)
                    && interruption is Dictionary<string, object> earlier
                    && earlier.TryGetValue("possibleReactions", out var reactionCount)
                    && reactionCount is int reactions && reactions > 0
                    && (!earlier.TryGetValue("reactivePass", out var avoided) || avoided == null))
                { Unknown("ConcentrationMayFollowReactiveDamage"); return; }
            }
            int? ordinaryDc = difficult ? (int?)SpellConcentrationMath.Difficulty(spellLevel, veryDifficult) : null;
            int? impededDc = null;
            if (impeded)
            {
                var customDc = UnitContextValueReader.Read(impediment.ContextDC, caster);
                if (!customDc.HasValue)
                { Unknown("ImpededMagicDynamicDcUnsupported", impediment.Fact); return; }
                impededDc = checked(customDc.Value + (impediment.AddSpellLevelToDC ? spellLevel : 0));
                gate["impededDcSource"] = impediment.ContextDC.ValueType.ToString();
            }

            double? pass;
            bool track = roll.ConsumesEffect || castD20?.Affects(roll) == true;
            if (track && castD20 != null)
            {
                if (!castD20.Advance(roll, bonus, new[] { impededDc, ordinaryDc }.Where(dc => dc.HasValue).ToArray(), out pass))
                { Unknown("ConcentrationChangesLaterRolls"); return; }
            }
            else
            {
                bool earlierConcentration = phase == Phase.Ordinary && metadata.ContainsKey("castImpededMagicCheck");
                if (roll.ConsumesEffect && (earlierConcentration || !SpellConcentrationMath.ConsumesOnlyConcentrationEffects(roll)))
                { Unknown("ConcentrationChangesLaterRolls"); return; }
                pass = SpellConcentrationMath.OrderedPass(roll, bonus, impededDc, ordinaryDc);
            }
            if (!pass.HasValue) { Unknown("ConcentrationChargeStateUnavailable"); return; }
            gate["status"] = "Estimated";
            gate["pass"] = pass.Value;
            gate["effectiveSpellLevel"] = spellLevel;
            gate["concentration"] = bonus;
            gate["conditionDc"] = ordinaryDc;
            gate["impededMagicDc"] = impededDc;

            void Unknown(string reason, object fact = null, object component = null)
            {
                gate["reason"] = reason;
                EffectAudit.Skip(fact, component, stage, reason, "partial");
            }
        }

        internal static int? ReadBonus(UnitEntityData caster, int bonus, Action<string, object, object> unknown)
        {
            const string stage = "cast-concentration";
            EffectAudit.Evaluate(stage);
            bool complete = true;
            foreach (var runtime in ActiveEffectIndex.Read(caster))
            {
                if (!runtime.IsSubscribedOnEventBus) continue;
                var component = runtime.SourceBlueprintComponent;
                ContextValue value;
                if (component is ConcentrationBonus fixedBonus)
                {
                    if (fixedBonus.CheckFact && !CombatFields.HasFact(caster, CombatFields.Read(fixedBonus, "m_RequiredFact")))
                    { EffectAudit.Decide(runtime.Fact, component, stage, new EffectDecision(EffectDisposition.Ineligible)); continue; }
                    value = fixedBonus.Value;
                }
                else if (component is ConcentrationBonusOnArmorType armorBonus)
                {
                    if (!RestrictionsHelper.CheckArmor(caster, armorBonus.ArmorCategory))
                    { EffectAudit.Decide(runtime.Fact, component, stage, new EffectDecision(EffectDisposition.Ineligible)); continue; }
                    value = armorBonus.Value;
                }
                else if (component != null && SpellPenetrationPreview.IsTeamworkHandler(component.GetType()))
                {
                    var teamwork = SpellPenetrationPreview.ConcentrationTeamwork(caster, component);
                    AddTeamwork(teamwork, runtime.Fact, component);
                    continue;
                }
                else if (component is ShieldedCaster shielded)
                {
                    AddTeamwork(NearbyTeamworkReader.Read(caster, shielded.Radius,
                        CombatFields.Read(component, "m_ShieldedCasterFact"), out _, ShieldedBonus), runtime.Fact, component);
                    continue;
                }
                else continue;

                int? delta = CombatFields.Scalar(value, runtime.Fact, out int scalar)
                    ? scalar : UnitContextValueReader.Read(value, runtime.Fact.MaybeContext?.MaybeCaster);
                if (!delta.HasValue)
                { unknown("ConcentrationBonusValueUnavailable", runtime.Fact, component); complete = false; }
                else
                {
                    bonus = checked(bonus + delta.Value);
                    EffectAudit.Decide(runtime.Fact, component, stage, new EffectDecision(EffectDisposition.Applied, delta.Value));
                }
            }
            return complete ? (int?)bonus : null;

            void AddTeamwork(EffectDecision decision, object fact, object component)
            {
                if (decision.Status == EffectDisposition.ReadFailed)
                { unknown("TeamworkConcentrationUnavailable", fact, component); complete = false; }
                else
                {
                    bonus = checked(bonus + decision.Delta);
                    EffectAudit.Decide(fact, component, stage, decision);
                }
            }
        }
    }
}
