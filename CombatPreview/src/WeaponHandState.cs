using Kingmaker.Blueprints.Items.Armors;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;

namespace CombatPreview
{
    // Project HandSlot from loaded state without resolving an entity or blueprint reference.
    internal sealed class WeaponHandState
    {
        readonly ItemEntity primaryItem, secondaryItem;
        readonly ItemEntityWeapon empty, primary, secondary;
        readonly bool secondaryComplete, checkOffhandShield, shieldBash, doubleSlice, improvedUnarmed;
        string stamp;

        internal readonly bool Complete;
        internal readonly bool NaturalWeaponsComplete;
        internal ItemEntityWeapon PrimaryWeapon => primary;
        internal ItemEntityWeapon SecondaryWeapon => secondary;
        internal bool HasDistinctSecondary => secondary != null && secondary != empty && secondary != primary;
        internal bool WeaponTypesReady => (primary == null || BetaReader.WeaponTypeReady(primary))
            && (secondary == null || BetaReader.WeaponTypeReady(secondary));
        internal bool NaturalWeaponTypesReady => (primary == null || primary == empty || BetaReader.WeaponTypeReady(primary))
            && (secondary == null || secondary == empty || BetaReader.WeaponTypeReady(secondary));
        internal bool PrimaryNaturalEmpty => primary == null || (primary == empty || primary.Blueprint.IsUnarmed) && !improvedUnarmed;
        internal bool SecondaryNaturalEmpty => secondary == null || secondary == empty || secondary.Blueprint.IsUnarmed;
        internal bool PrimaryManufactured => primary != null && primary != empty && !primary.Blueprint.IsNatural;
        internal bool SecondaryManufactured => secondary != null && secondary != empty && !secondary.Blueprint.IsNatural;

        WeaponHandState(UnitEntityData actor)
        {
            var body = actor.Body;
            var primarySlot = body?.PrimaryHand;
            var secondarySlot = body?.SecondaryHand;
            primaryItem = BetaReader.SlotItemForWeaponRule(primarySlot, out bool readPrimary);
            secondaryItem = BetaReader.SlotItemForWeaponRule(secondarySlot, out secondaryComplete);
            Complete = readPrimary && secondaryComplete;
            empty = CombatFields.Read(body, "m_EmptyHandWeapon") as ItemEntityWeapon;
            shieldBash = actor.State.Features.ShieldBash;
            doubleSlice = actor.State.Features.DoubleSlice;
            improvedUnarmed = actor.State.Features.ImprovedUnarmedStrike;
            checkOffhandShield = body != null && body.HandsAreEnabled && (!body.IsPolymorphed || body.IsPolymorphKeepSlots);
            primary = Weapon(primaryItem, CombatFields.Bool(primarySlot, "m_Active"));
            secondary = primary?.Blueprint.Double == true ? primary.Second : Weapon(secondaryItem, CombatFields.Bool(secondarySlot, "m_Active"));
            NaturalWeaponsComplete = (readPrimary || primarySlot != null && !CombatFields.Bool(primarySlot, "m_Active") && !shieldBash)
                && (secondaryComplete || secondarySlot != null && !CombatFields.Bool(secondarySlot, "m_Active") && !shieldBash);
        }

        internal static WeaponHandState Read(UnitEntityData actor) => new WeaponHandState(actor);
        internal bool? HasSecondaryItem => secondaryComplete ? secondaryItem != null : (bool?)null;

        internal static UnitEntityData Wielder(ItemEntity item)
            => CombatFields.Read(CombatFields.Read(CombatFields.Read(item, "m_WielderRef"), "m_Proxy"), "<Entity>k__BackingField") as UnitEntityData;

        internal static bool? MatchesDamageParameters(UnitEntityData actor, ItemEntityWeapon selected, bool usesTwoWeapons, bool onlyOffhand)
        {
            if (usesTwoWeapons)
            {
                var hands = EquippedEffectIndex.Read(actor).Hands(actor);
                if (!hands.Complete) return null;
                if (!hands.HasBothWeapons) return false;
            }
            if (!onlyOffhand) return true;
            var wielder = Wielder(selected);
            if (wielder == null) return false;
            var equipped = EquippedEffectIndex.Read(wielder).Hands(wielder);
            return equipped.Complete ? equipped.secondary == selected : (bool?)null;
        }

        bool HasBothWeapons => primaryItem != null && secondaryItem != null && primary != null && secondary != null;

        ItemEntityWeapon Weapon(ItemEntity item, bool active)
        {
            if (shieldBash && item is ItemEntityShield shield && shield.WeaponComponent != null) return shield.WeaponComponent;
            return item == null || !active ? empty : item as ItemEntityWeapon;
        }

        internal bool? AllowsGrace()
        {
            if (!Complete) return null;
            if (primaryItem != null && primary != null && primary != empty)
            {
                if (secondaryItem != null && secondary != null && secondary != empty) return false;
                return !checkOffhandShield || secondaryItem is not ItemEntityShield shield ? true : IsBuckler(shield);
            }
            return primaryItem is not ItemEntityShield primaryShield ? true : IsBuckler(primaryShield);
        }

        internal bool? OffhandPenalty(ItemEntityWeapon selected)
        {
            if (doubleSlice) return false;
            if (!Complete) return null;
            return selected == secondary ? UsesTwoWeapons() : false;
        }

        internal bool? UsesTwoWeapons()
        {
            if (!Complete) return null;
            if (!HasBothWeapons) return false;
            if (primary == empty) return secondaryItem is ItemEntityShield && improvedUnarmed && shieldBash;
            if (secondary == empty) return false;
            return WeaponTypesReady ? !primary.Blueprint.IsNatural && !secondary.Blueprint.IsNatural : (bool?)null;
        }

        static bool? IsBuckler(ItemEntityShield shield)
        {
            var armor = CombatFields.Read(CombatFields.Read(shield.Blueprint, "m_ArmorComponent"), "<Cached>k__BackingField");
            var type = CombatFields.Read(CombatFields.Read(armor, "m_Type"), "<Cached>k__BackingField");
            return type is BlueprintShieldType shieldType ? shieldType.ProficiencyGroup == ArmorProficiencyGroup.Buckler : (bool?)null;
        }

        internal string Stamp => stamp ??= BetaIdentity.Id(primaryItem) + ":" + BetaIdentity.Id(secondaryItem) + ":"
            + BetaIdentity.Id(primary) + ":" + BetaIdentity.Id(secondary) + ":" + BetaIdentity.Id(empty) + ":"
            + Complete + ":" + NaturalWeaponsComplete + ":" + secondaryComplete + ":" + checkOffhandShield + ":" + shieldBash + ":" + doubleSlice + ":" + improvedUnarmed;
    }
}
