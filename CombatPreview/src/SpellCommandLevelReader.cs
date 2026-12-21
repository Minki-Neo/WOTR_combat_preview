using System;
using System.Linq;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Abilities;

namespace CombatPreview
{
    internal static class SpellCommandLevelReader
    {
        // AbilityData.SpellLevel uses the source ability's command level for a conversion.
        // Resolve its spellbook without the cache-writing AbilityData.Spellbook getter.
        internal static int? Read(AbilityData ability, UnitEntityData caster)
        {
            for (int i = 0; i < 12 && ability != null; i++)
            {
                if (ability.OverrideSpellLevel is int overridden) return overridden;
                var original = ability.StickyTouch ?? ability.ConvertedFrom;
                if (original != null)
                {
                    ability = original;
                    continue;
                }
                var book = SpellCasterLevelReader.Book(ability, caster, includeOverride: false);
                if (book != null) return book.GetSpellLevel(ability);
                if (ItemSpellParameterReader.Item(ability) != null || CombatFields.Read(ability, "m_SpellbookBlueprint") != null)
                    return null;
                var components = ability.Blueprint.ComponentsArray;
                return components.OfType<SpellListComponent>().FirstOrDefault()?.SpellLevel
                    ?? components.OfType<PretendSpellLevel>().FirstOrDefault()?.SpellLevel
                    ?? Math.Min(9, caster.Progression.CharacterLevel / 2);
            }
            return null;
        }
    }
}
