using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Armies.TacticalCombat;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums.Damage;
using Kingmaker.Items;
using Kingmaker.RuleSystem.Rules.Damage;

namespace CombatPreview
{
    internal sealed class ProjectileWeaponDamageReader
    {
        const string Stage = "projectile-weapon-damage";

        static readonly ProjectileWeaponDamageReader Empty = new ProjectileWeaponDamageReader(null, new List<SpellRollPart>(), false);
        readonly ItemEntityWeapon weapon;
        readonly List<SpellRollPart> components;
        readonly bool poolsIncomplete;
        readonly bool componentsIncomplete;

        ProjectileWeaponDamageReader(ItemEntityWeapon weapon, List<SpellRollPart> components, bool poolsIncomplete,
            bool componentsIncomplete = false)
        {
            this.weapon = weapon;
            this.components = components;
            this.poolsIncomplete = poolsIncomplete;
            this.componentsIncomplete = componentsIncomplete;
        }

        internal bool CoverageIncomplete(int included) => componentsIncomplete || included < components.Count;
        internal bool HasDamage => components.Count > 0;
        internal bool MayDepleteProtection => SpellBranchMath.MayDepleteProtection(components);
        internal (double Spell, double WeaponOnly) Delivery(double hit, double penetration)
            => SpellBranchMath.Delivery(hit, penetration, HasDamage);
        internal Dictionary<string, object> Fallback(double hit, long hp, int temporaryHp)
        {
            if (!HasDamage) return null;
            var (result, damage) = DamageOnHit(hp, temporaryHp);
            return result == null || !damage.HasValue ? null
                : SpellBranchMath.Projection(result.HpLoss * hit, result.TemporaryHpLoss * hit, damage.Value * hit);
        }

        internal static void AppendKnownFallback(Dictionary<string, object> metadata, UnitEntityData caster,
            UnitEntityData target, ItemEntityWeapon weapon, bool singleDelivery, double? hit, long? hp, int temporaryHp)
        {
            if (weapon == null || !singleDelivery || !hit.HasValue || !hp.HasValue ||
                metadata.ContainsKey("preSpellWeaponFallback") || IncludesWeaponDamage(metadata, "branchPreview")) return;
            if (metadata.TryGetValue("spellDamage", out var raw) && raw is Dictionary<string, object> model &&
                IncludesWeaponDamage(model, "sequenceProjection")) return;

            var damage = Read(caster, target, weapon);
            var fallback = damage.Fallback(hit.Value, hp.Value, temporaryHp);
            if (fallback == null) return;
            fallback["preSpellWeaponDamageIncomplete"] = hit != 0 && damage.CoverageIncomplete(damage.components.Count);
            metadata["preSpellWeaponFallback"] = fallback;
            if (hit > 0) Skip(weapon, "PreSpellWeaponDamageOnly");
        }

        static bool IncludesWeaponDamage(Dictionary<string, object> metadata, string key)
            => metadata.TryGetValue(key, out var raw) && raw is Dictionary<string, object> projection &&
                projection.TryGetValue("preSpellWeaponIncluded", out var included) && Equals(included, true) &&
                projection.TryGetValue("expectedDamage", out var damage) && damage is double;

        (SpellSequenceResult, double?) DamageOnHit(long hp, int temporaryHp)
        {
            var parts = new List<SpellRollPart>();
            SpellBranchMath.PrependWeaponDamage(parts, components);
            return SpellBranchMath.Damage(parts.ToArray(), hp, temporaryHp, 0, true, poolsIncomplete, true);
        }

        internal void AppendBlockedSpell(Dictionary<string, object> metadata, string blocked, double? hit, long? hp,
            int temporaryHp, bool singleDelivery = true)
        {
            if (!HasDamage && !componentsIncomplete) return;
            if (!singleDelivery) hit = null;
            var (result, damage) = HasDamage && hp.HasValue && hit != 0 ? DamageOnHit(hp.Value, temporaryHp) : (null, (double?)null);
            double? Weight(double? value) => hit == 0 ? 0 : value * hit;
            if (!hit.HasValue || hit != 0 && (result == null || !damage.HasValue))
                Skip(weapon, !singleDelivery ? "BlockedSpellWeaponDeliveryCountUnconfirmed"
                    : hit.HasValue ? "BlockedSpellWeaponProjectionUnavailable" : "BlockedSpellWeaponHitUnavailable");

            var projection = SpellBranchMath.Projection(Weight(result?.HpLoss), Weight(result?.TemporaryHpLoss), Weight(damage));
            string path = "명중 · " + blocked;
            var formulas = components.Select(Formula).ToArray();
            var outcome = new Dictionary<string, object> {
                { "path", path }, { "chancePerCast", hit }, { "hpLossIfReached", result?.HpLoss },
                { "temporaryHpLossIfReached", result?.TemporaryHpLoss }, { "damageIfReached", damage },
                { "damageFormula", formulas }, { "effectAttempts", new[] {
                    damage.HasValue ? "활 추가 피해만 적용" : "활 추가 피해량 미확인" } }
            };
            if (EffectAudit.TraceSources) outcome["preSpellWeaponSources"] = components.Select(part => part.SourceEvidence).ToArray();
            projection["weaponOnlyAfterSpellBlock"] = true;
            projection["spellBlockLabel"] = blocked;
            projection["weaponDeliveryCountUnconfirmed"] = !singleDelivery;
            projection["preSpellWeaponIncluded"] = Weight(damage).HasValue;
            projection["preSpellWeaponDamageIncomplete"] = hit != 0 && CoverageIncomplete(components.Count);
            projection["approximate"] = result?.Approximate == true;
            projection["summary"] = new[] { path + " " + SpellOutcomePresentation.Chance(hit) }
                .Concat(formulas).ToArray();
            projection["outcomes"] = hit == 0 ? Array.Empty<Dictionary<string, object>>() : new[] { outcome };
            metadata["branchPreview"] = projection;
        }

        internal int Prepend(List<SpellRollPart> parts, List<string> notes, ref bool poolOnlyIncomplete)
        {
            int count = SpellBranchMath.PrependWeaponDamage(parts, components);
            if (count < components.Count) Skip(weapon, "PacketBudget");
            if (count > 0)
            {
                poolOnlyIncomplete |= poolsIncomplete;
                notes.InsertRange(0, parts.Take(count).Select(Formula));
            }
            return count;
        }

        internal static ProjectileWeaponDamageReader Read(UnitEntityData caster, UnitEntityData target, ItemEntityWeapon weapon)
        {
            if (weapon == null) return Empty;
            if (TacticalCombatHelper.IsActive)
            {
                Skip(weapon, "TacticalWeaponDamage");
                return new ProjectileWeaponDamageReader(weapon, new List<SpellRollPart>(), false, true);
            }
            var traits = ActiveCombatReader.Traits(weapon, caster);
            if (!traits.Known) Skip(weapon, "WeaponEnchantmentsIncomplete");
            if (traits.Known && traits.EnergyDice.Count == 0) return Empty;

            var components = new List<SpellRollPart>();
            int? primaryReality = traits.Known && traits.EnergyDice.Count > 0
                ? traits.EnergyDice[0].Reality | traits.RealityMask : (int?)null;

            var scaling = traits.EnergyDice.Count == 0 ? null : new SpellEnergyScalingReader(caster, target);
            bool poolsIncomplete = false, componentsIncomplete = !traits.Known;
            for (int i = 0; i < traits.EnergyDice.Count; i++)
            {
                var contribution = traits.EnergyDice[i];
                if (!Enum.TryParse(contribution.Kind.ToString(), out DamageEnergyType element) || !Enum.IsDefined(typeof(DamageEnergyType), element))
                { Skip(weapon, "UnreadWeaponDamageKind/" + contribution.Kind); componentsIncomplete = true; continue; }
                if (components.Count >= 12) { Skip(weapon, "PacketBudget"); componentsIncomplete = true; break; }

                var defense = AutomaticDefenseReader.ReadSpell(caster, target,
                    new WeaponTraits { Known = true }, contribution.Kind, out _);
                GhostDamagePacket? ghostPacket = null;
                if (defense.GhostDamageDefense)
                {
                    if (primaryReality.HasValue) ghostPacket = new GhostDamagePacket(primaryReality.Value, contribution.Precision, true);
                    else { Skip(weapon, "GhostWeaponDamageBundleUnconfirmed"); componentsIncomplete = true; }
                }
                if (!defense.Complete && !defense.PoolApproximationAllowed)
                { Skip(weapon, "IncompleteWeaponDefense/" + contribution.Kind); componentsIncomplete = true; continue; }

                var description = new DamageTypeDescription { Type = DamageType.Energy, Energy = element };
                // WeaponDamage in the retained bundle is the first retained component.
                var factor = scaling.Read(description, false, 1, 1, out var percent, out _, out string reason, out _,
                    weaponDamageComponent: i == 0);
                if (!factor.HasValue || !percent.HasValue)
                { Skip(weapon, reason ?? "UnreadWeaponDamageScaling"); componentsIncomplete = true; continue; }

                var term = new SpellRollPart {
                    Kind = contribution.Kind, Dice = contribution.Rolls, Sides = contribution.Sides,
                    Bonus = contribution.Bonus, BeforeSpellResistance = true,
                    PassedFactor = 1, Vulnerability = factor.Value, BonusPercent = percent.Value,
                    Origin = contribution.SourceLabel ?? BetaIdentity.Id(weapon),
                    SourceEvidence = contribution.SourceEvidence, ActionContext = "equipped-weapon-before-spell"
                }.WithDefense(defense, (i == 0 ? primaryReality ?? contribution.Reality : contribution.Reality)
                    == SupportedCombatRules.GhostDamageReality, ghostPacket);
                if (contribution.IgnoreImmunities) term.IgnoreImmunity();
                if (contribution.IgnoreReduction) { term.Reduction = 0; term.Protections = null; }
                components.Add(term);
                poolsIncomplete |= !defense.Complete;
            }
            return new ProjectileWeaponDamageReader(weapon, components, poolsIncomplete, componentsIncomplete);
        }

        static string Formula(SpellRollPart term)
            => term.Origin + " · 명중 시 활 추가 피해 " + term.Kind + " " + term.Dice + "d" + term.Sides;

        static void Skip(ItemEntityWeapon weapon, string reason) => EffectAudit.Skip(weapon, weapon, Stage, reason, "partial");
    }
}
