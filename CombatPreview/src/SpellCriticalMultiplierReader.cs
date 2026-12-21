using System.Linq;
using Kingmaker.Blueprints.Classes.Spells;
using Kingmaker.Blueprints.Items.Equipment;
using Kingmaker.Blueprints.Items.Weapons;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.RuleSystem;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Blueprints;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class SpellCriticalMultiplierReader
    {
        internal static int Read(UnitEntityData caster, AbilityData ability, SpellCriticalReader critical, bool canCritical = true)
        {
            if (critical == null || !canCritical) return 1;
            var spellstrike = Spellstrike(caster, ability);
            if (!spellstrike.HasValue)
                EffectAudit.Skip(null, ability?.Blueprint, "projectile-critical-stats", "SpellstrikeMembershipUnavailable", "partial");
            return critical.DirectMultiplier(ability != null, spellstrike == true, canCritical);
        }

        static bool? Spellstrike(UnitEntityData caster, AbilityData ability)
        {
            if (ability == null) return false;
            var magus = caster?.Get<UnitPartMagus>();
            if (magus?.Spellstrike.Active != true) return false;
            if (ability.Range != AbilityRange.Touch)
            {
                if (!magus.EldritchArcher) return false;
                var delivery = SpellProjectileDamageDelivery.Projectile(ability);
                var reference = CombatFields.Read(delivery, "m_Weapon");
                var type = SpellProjectileDamageDelivery.WeaponType(LoadedBlueprintReader.Read(reference) as BlueprintItemWeapon);
                if (type == null) return CombatFields.ReferenceGuid(reference).HasValue ? (bool?)null : false;
                if (type.AttackType != AttackType.RangedTouch)
                {
                    if (type.AttackType != AttackType.Touch) return false;
                    var data = CombatFields.Read(ability, "<MetamagicData>k__BackingField");
                    if (((Metamagic)CombatFields.Int(data, "<MetamagicMask>k__BackingField") & Metamagic.Reach) == 0) return false;
                }
            }

            // The game may initialize the magus spellbook when accessed through its property.
            var book = CombatFields.Read(magus, "m_Spellbook") as Spellbook;
            if (book == null) return null;
            if (magus.WandWielder && ItemSpellParameterReader.Item(ability)?.Blueprint is BlueprintItemEquipmentUsable usable
                && (int)usable.Type == 1) return true;
            if (book.IsKnown(ability.Blueprint)) return true;
            var list = LoadedBlueprintReader.Read(CombatFields.Read(book.Blueprint, "m_SpellList")) as BlueprintSpellList;
            if (list?.SpellsByLevel == null) return null;
            if (list.SpellsByLevel.Any(level => level?.SpellsRefs?.Any(entry => CombatFields.Reference(entry, ability.Blueprint)) == true))
                return true;
            // Converted or held spells can resolve membership through the original ability.
            return null;
        }
    }
}
