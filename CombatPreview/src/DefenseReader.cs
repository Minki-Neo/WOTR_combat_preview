using System;
using System.Collections.Generic;
using Kingmaker.Enums.Damage;
using Kingmaker.RuleSystem;
using Kingmaker.RuleSystem.Rules.Damage;

namespace CombatPreview
{
    internal static class DefenseReader
    {
        internal static DamageKind Classify(DamageTypeDescription description)
        {
            // Parse exact enum names; unrecognised/new damage types never become physical.
            if (description == null) return DamageKind.Unknown;
            string type = description.Type.ToString();
            if (type == "Force") return DamageKind.Force;
            if (type == "Physical") return DamageKind.Physical;
            if (type == "Direct") return DamageKind.Direct;
            if (type == "Untyped") return DamageKind.Untyped;
            DamageKind kind;
            if (type == "Energy" && Enum.TryParse(description.Energy.ToString(), out kind)
                && Enum.IsDefined(typeof(DamageKind), kind) && kind != DamageKind.Physical && kind != DamageKind.Direct) return kind;
            return DamageKind.Unknown;
        }
        internal static bool IsGhostDamage(DamageTypeDescription description)
            => description?.Common?.Reality == DamageRealityType.Ghost;

        internal static void WriteGhostPacket(Dictionary<string, object> term, DamageTypeDescription description)
        {
            term["damageReality"] = (int?)description?.Common?.Reality;
            term["precisionDamage"] = description?.Common?.Precision == true;
        }

        internal static bool? SpellWeaponPresent(Dictionary<string, object> metadata, bool confirmedAttackWeapon = false)
            => confirmedAttackWeapon ? true
                : metadata.TryGetValue("directDamageNoAttackRoll", out var noAttack) && Equals(noAttack, true)
                    ? false : (bool?)null;

        internal static GhostDamagePacket? GhostPacket(Dictionary<string, object> term, DefenseProfile defense, DamageKind kind,
            bool? weapon, object action = null)
            => CheckGhostPacket(defense, kind, term.TryGetValue("damageReality", out var reality) ? reality as int? : null,
                term.TryGetValue("precisionDamage", out var precision) && Equals(precision, true), weapon, action);

        internal static GhostDamagePacket? GhostPacket(DamageTypeDescription description, DefenseProfile defense, DamageKind kind,
            bool? weapon, object action = null)
            => CheckGhostPacket(defense, kind, (int?)description?.Common?.Reality, description?.Common?.Precision == true, weapon, action);

        static GhostDamagePacket? CheckGhostPacket(DefenseProfile defense, DamageKind kind, int? reality, bool precision,
            bool? weapon, object action)
        {
            if (!SupportedCombatRules.GhostDamageApplies(defense, kind, new GhostDamagePacket(0, precision, false))) return null;
            int? actualReality = kind == DamageKind.Physical ? defense.SpellPhysicalReality ?? reality : reality;
            if (weapon == false || actualReality.HasValue && (weapon.HasValue || (actualReality.Value & SupportedCombatRules.GhostDamageReality) == 0))
            {
                var packet = new GhostDamagePacket(actualReality.GetValueOrDefault(), precision, weapon);
                if (kind != DamageKind.Physical || defense.SpellPhysicalEnhancementTotal.HasValue || precision
                    || !SupportedCombatRules.GhostDamageApplies(defense, kind, packet)) return packet;
            }
            EffectAudit.Skip(null, action, "ghost-damage-defense", "GhostDamagePacketTraitsUnconfirmed", "partial");
            return null;
        }

        internal static bool SpellWeaponContextUnknown(Dictionary<string, object> metadata, bool attackRoll)
            => attackRoll || metadata.TryGetValue("projectileNeedsAttackRoll", out var result) && Equals(result, true);

        internal static WeaponTraits SpellTraits(DamageTypeDescription description)
        {
            var physical = description?.Physical;
            if (description?.Type != DamageType.Physical) return null;
            if (physical == null || description.Common == null)
                return new WeaponTraits { Known = false, EnhancementTotalKnown = false, PrimaryKind = DamageKind.Physical };
            return new WeaponTraits { PrimaryKind = DamageKind.Physical, Form = (int)physical.Form, Materials = (int)physical.Material,
                Enhancement = physical.Enhancement, EnhancementTotal = physical.EnhancementTotal,
                Alignment = (int)description.Common.Alignment, Reality = (int)description.Common.Reality };
        }

        internal static void WriteSpellTraits(Dictionary<string, object> term, WeaponTraits traits)
        {
            term["physicalForm"] = traits?.Form ?? 0;
            if (traits == null) return;
            term["physicalMaterial"] = traits.Materials;
            term["physicalEnhancement"] = traits.Enhancement;
            term["physicalEnhancementTotal"] = traits.EnhancementTotal;
            term["physicalAlignment"] = traits.Alignment;
            term["physicalReality"] = traits.Reality;
            term["physicalTraitsKnown"] = traits.Known;
        }

        internal static WeaponTraits ReadSpellTraits(Dictionary<string, object> term)
        {
            if (!Equals(term["damageType"], "Physical")) return null;
            bool known = Equals(term["physicalTraitsKnown"], true);
            return new WeaponTraits { PrimaryKind = DamageKind.Physical, Known = known, EnhancementTotalKnown = known,
                Form = (int)term["physicalForm"], Materials = (int)term["physicalMaterial"],
                Enhancement = (int)term["physicalEnhancement"], EnhancementTotal = (int)term["physicalEnhancementTotal"],
                Alignment = (int)term["physicalAlignment"], Reality = term["physicalReality"] as int? };
        }

        internal static DefenseSnapshot Read(Kingmaker.EntitySystem.Entities.UnitEntityData target = null, string targetId = null)
        {
            var observation = VanillaDefenseCapture.Capture(target, targetId);
            return Compatibility.HasTabletopTweaks
                ? new TabletopTweaksDefenseSnapshotProvider().Read(observation, null)
                : new VanillaDefenseSnapshotProvider().Read(observation, null);
        }
        internal static DefenseProfile Scenario(Settings s)
        {
            var p = new DefenseProfile { Complete = true, Source = "MANUAL SCENARIO (not target defenses)" };
            p.Reduction[DamageKind.Physical] = s.ScenarioBypassDR ? 0 : s.ScenarioDR;
            p.Reduction[DamageKind.Fire] = s.ScenarioFire;
            p.Reduction[DamageKind.Cold] = s.ScenarioCold;
            p.Reduction[DamageKind.Electricity] = s.ScenarioElectricity;
            p.Reduction[DamageKind.Acid] = s.ScenarioAcid;
            p.Reduction[DamageKind.Sonic] = s.ScenarioSonic;
            if (s.ScenarioPhysicalImmune) p.Immunities.Add(DamageKind.Physical);
            if (s.ScenarioFireImmune) p.Immunities.Add(DamageKind.Fire);
            return p;
        }
    }
}
