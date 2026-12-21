using System.Linq;
using Kingmaker.Blueprints.Classes;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Class.Kineticist;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Mechanics.Components;

namespace CombatPreview
{
    internal static class BlueprintSpellParameterReader
    {
        internal static ContextAbilityParamsCalculator Calculator(AbilityData ability)
            => ability.Blueprint.ComponentsArray.OfType<ContextAbilityParamsCalculator>().FirstOrDefault();

        internal static bool TryRead(ContextAbilityParamsCalculator calculator, UnitEntityData caster,
            out StatType stat, out int? casterLevel, out int? spellLevel, out int? attributeModifier)
        {
            stat = default;
            casterLevel = spellLevel = attributeModifier = null;
            bool kineticist;
            if (calculator is ContextCalculateAbilityParamsBasedOnClass byClass)
            {
                var reference = CombatFields.Read(byClass, "m_CharacterClass");
                if (reference == null || !CombatFields.ReferenceGuid(reference).HasValue &&
                    LoadedBlueprintReader.Read(reference) is not BlueprintCharacterClass) return false;
                int level = caster.Progression.Classes.FirstOrDefault(entry => CombatFields.Reference(reference, entry.CharacterClass))?.Level ?? 0;
                (casterLevel, spellLevel) = SpellParameterRules.ClassAbilityLevels(level);
                stat = byClass.StatType;
                kineticist = byClass.UseKineticistMainStat;
            }
            else if (calculator is ContextCalculateAbilityParams fixedParameters)
            {
                if (fixedParameters.StatTypeFromCustomProperty)
                {
                    attributeModifier = UnitContextValueReader.ReadCustom(CombatFields.Read(fixedParameters, "m_CustomProperty"), caster);
                    if (!attributeModifier.HasValue) return false;
                }
                if (fixedParameters.ReplaceCasterLevel)
                {
                    var value = UnitContextValueReader.Read(fixedParameters.CasterLevel, caster);
                    if (!value.HasValue) return false;
                    if (value >= 0) casterLevel = value;
                }
                if (fixedParameters.ReplaceSpellLevel)
                {
                    var value = UnitContextValueReader.Read(fixedParameters.SpellLevel, caster);
                    if (!value.HasValue) return false;
                    if (value >= 0) spellLevel = value;
                }
                stat = fixedParameters.StatType;
                kineticist = fixedParameters.UseKineticistMainStat;
            }
            else return false;

            if (kineticist && CombatFields.Read(caster.Get<UnitPartKineticist>(), "m_Settings") is AddKineticistPart settings)
                stat = settings.MainStat;
            else if (kineticist && caster.Get<UnitPartKineticist>() != null) return false;
            return true;
        }
    }
}
