using System.Collections.Generic;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Parts;
using System.Linq;

namespace CombatPreview
{
    internal static class SpellFoolCheckReader
    {
        internal static bool CapstoneApplies(AbilityData ability, UnitEntityData caster)
        {
            var part = caster.Get<UnitPartSpellFool>();
            return part?.For20LevelFact != null && ReferenceEquals(ability.OverrideRequiredResource, part.Resource)
                && caster.Facts.List.Any(fact => ReferenceEquals(CombatFields.Blueprint(fact), part.For20LevelFact));
        }

        internal static void Append(AbilityData ability, UnitEntityData caster, Dictionary<string, object> metadata, SpellCastD20State castD20)
        {
            if (ability.CheckStatForSpellFool is not StatType stat ||
                !SpellCastResistanceReader.UsesCastingCommandChecks(ability)) return;

            const string stage = "cast-spell-fool";
            EffectAudit.Evaluate(stage);
            var gate = new Dictionary<string, object> { { "status", "Unavailable" }, { "stat", stat.ToString() } };
            metadata["castSpellFoolCheck"] = gate;
            if (Game.Instance?.Player?.CapitalPartyMode != false)
            { Partial("SpellFoolPartyCheckUnsupported"); return; }
            if (stat.ToSavingThrowType() != SavingThrowType.Unknown)
            { Partial("SpellFoolSavingThrowUnsupported"); return; }

            var level = SpellCommandLevelReader.Read(ability, caster);
            if (!level.HasValue) { Partial("SpellFoolCommandSpellLevelUnavailable"); return; }

            int dc = SpellConcentrationMath.SpellFoolDifficulty(level.Value);
            gate["commandSpellLevel"] = level.Value;
            gate["baseDc"] = dc;
            var check = SpellResistanceSkillReader.ReadCheck(caster, stat, dc, 0, false, gate, stage, out bool changesLaterRolls,
                castD20: castD20, beforeDelivery: true);
            gate["d20Model"] = check.D20Model;
            if (!check.Probability.HasValue || changesLaterRolls)
            {
                Partial(changesLaterRolls ? "SpellFoolChangesLaterRolls" : "SpellFoolRollUnavailable");
                return;
            }
            gate["status"] = "Estimated";
            gate["pass"] = check.Probability.Value;

            void Partial(string reason)
            {
                gate["reason"] = reason;
                EffectAudit.Skip(null, null, stage, reason, "partial");
            }
        }
    }
}
