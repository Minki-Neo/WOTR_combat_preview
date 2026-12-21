using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums.Damage;
using Kingmaker.RuleSystem.Rules.Damage;
using Kingmaker.UnitLogic.FactLogic;

namespace CombatPreview
{
    internal sealed class SpellEnergyScalingReader
    {
        sealed class Bonus
        {
            internal DamageEnergyTypeFlag Energy;
            internal float Multiplier;
            internal bool WeaponOnly;
            internal string Source, Name;
        }
        sealed class Vulnerability
        { internal DamageEnergyType Energy; internal string Source, Name; internal object Fact, Component; }
        readonly List<Bonus> bonuses = new List<Bonus>();
        readonly List<Vulnerability> vulnerabilities = new List<Vulnerability>();

        internal static bool TracksVulnerability(object component) => component?.GetType() == typeof(AddEnergyVulnerability);

        internal static double VulnerabilityAt(DamageTypeDescription damage, UnitEntityData target, ProjectedEffectState state)
        {
            if (damage?.Type != DamageType.Energy || target == null) return 1;
            IEnumerable<object> components = state?.EnergyVulnerabilityChanged == true
                ? state.EventComponents(target)
                : ActiveEffectIndex.Read(target).Where(entry => entry.IsSubscribedOnEventBus).Select(entry => (object)entry.SourceBlueprintComponent);
            return SpellEnergyScaling.Vulnerability(components.Any(component => TracksVulnerability(component)
                && ((AddEnergyVulnerability)component).Type == damage.Energy));
        }

        internal SpellEnergyScalingReader(UnitEntityData caster, UnitEntityData target)
        {
            if (caster != null)
                foreach (var fact in caster.Facts.List.Where(fact => fact.Active))
                foreach (var runtime in fact.Components)
                    if (CombatFields.Bool(runtime, "<IsSubscribedOnEventBus>k__BackingField")
                        && CombatFields.Component(runtime)?.GetType() == typeof(EnergyDamageBonus))
                    {
                        var component = (EnergyDamageBonus)CombatFields.Component(runtime);
                        bonuses.Add(new Bonus { Energy = component.EnergyType, Multiplier = component.Multiplier,
                            WeaponOnly = component.WeaponDamageOnly, Source = BetaIdentity.Id(fact), Name = CombatFields.Label(fact) });
                    }
            if (target != null)
                foreach (var fact in target.Facts.List.Where(fact => fact.Active))
                foreach (var runtime in fact.Components)
                    if (CombatFields.Bool(runtime, "<IsSubscribedOnEventBus>k__BackingField")
                        && TracksVulnerability(CombatFields.Component(runtime)))
                    {
                        var component = (AddEnergyVulnerability)CombatFields.Component(runtime);
                        vulnerabilities.Add(new Vulnerability { Energy = component.Type,
                            Source = BetaIdentity.Id(fact), Name = CombatFields.Label(fact), Fact = fact, Component = component });
                    }
        }
        internal double? Read(DamageTypeDescription damage, bool noWeaponContext, double swarm, double durability,
            out int? percent, out double energyVulnerability, out string reason, out Dictionary<string, object>[] sources,
            bool? weaponDamageComponent = null)
        {
            var entries = new List<Dictionary<string, object>>();
            var contributions = new List<int>();
            energyVulnerability = 1; reason = null;
            bool energy = damage?.Type == DamageType.Energy;
            if (energy)
            {
                foreach (var bonus in bonuses.Where(bonus => bonus.Energy.Contains(damage.Energy.ToFlag())))
                {
                    if (bonus.WeaponOnly && (noWeaponContext || weaponDamageComponent == false)) continue;
                    int? value = SpellEnergyScaling.Percent(bonus.Multiplier);
                    if (bonus.WeaponOnly && weaponDamageComponent != true) reason = "WeaponOnlyEnergyBonusContextUnavailable";
                    else if (!value.HasValue) reason = "EnergyBonusPercentInvalid";
                    else contributions.Add(value.Value);
                    entries.Add(new Dictionary<string, object> { { "source", bonus.Source }, { "name", bonus.Name },
                        { "component", "EnergyDamageBonus" }, { "percent", value }, { "weaponOnly", bonus.WeaponOnly } });
                }
            }
            EffectAudit.Evaluate("energy-vulnerability");
            foreach (var vulnerability in vulnerabilities)
            {
                bool matches = energy && vulnerability.Energy == damage.Energy;
                EffectAudit.Decide(vulnerability.Fact, vulnerability.Component, "energy-vulnerability",
                    new EffectDecision(matches ? EffectDisposition.Applied : EffectDisposition.Ineligible));
                if (!matches) continue;
                energyVulnerability = SpellEnergyScaling.Vulnerability(true);
                entries.Add(new Dictionary<string, object> { { "source", vulnerability.Source }, { "name", vulnerability.Name },
                    { "component", "AddEnergyVulnerability" }, { "factor", energyVulnerability } });
            }
            percent = SpellEnergyScaling.SumPercent(contributions);
            if (!percent.HasValue) reason = "EnergyBonusPercentOverflow";
            if (swarm > 1 && energyVulnerability > 1) reason = "VulnerabilityHandlerOrderUnavailable";
            sources = entries.ToArray();
            var scale = SpellEnergyScaling.Combined(swarm, energyVulnerability, durability);
            if (!scale.HasValue && reason == null) reason = "EnergyScalingInvalid";
            return reason == null ? scale : null;
        }
    }
}
