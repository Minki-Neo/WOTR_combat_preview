using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints;
using Kingmaker.ElementsSystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Mechanics.Actions;

namespace CombatPreview
{
    internal static class WeaponActionPreview
    {
        internal static bool IsWeaponAction(GameAction action)
            => action is ContextActionMeleeAttack || action is ContextActionRangedAttack;

        internal static void Append(AbilityData ability, BlueprintComponent[] components,
            UnitEntityData caster, UnitEntityData target, Dictionary<string, object> metadata, List<string> rows)
        {
            if (!(metadata.TryGetValue("spellDamage", out var model) && model is Dictionary<string, object> damage &&
                damage.TryGetValue("weaponActionCount", out var count) && count is int actions && actions > 0)) return;

            void Partial(string reason)
            {
                EffectAudit.Skip(null, null, "weapon-action", reason, "partial");
                rows.Add("행동에 포함된 무기 공격 · 일부 피해 미반영");
            }

            var runs = components.OfType<AbilityEffectRunAction>().Take(2).ToArray();
            var root = runs.Length == 1 ? runs[0].Actions?.Actions : null;
            if (actions != 1 || root == null || root.Length == 0 || !IsWeaponAction(root[0]) ||
                components.OfType<AbilityDeliverProjectile>().Any() ||
                components.OfType<AbilityDeliverTouch>().Any() ||
                runs[0].SavingThrowType != SavingThrowType.Unknown || ability.Blueprint.SpellResistance)
            { Partial("CompositeWeaponAction"); return; }

            var action = root[0];
            if (new[] { "SelectNewTarget", "FullAttack", "IgnoreStatBonus" }
                .Any(flag => !Equals(CombatFields.Read(action, flag), false)))
            { Partial("SpecialWeaponAttackParameters"); return; }
            if (!(CombatFields.Read(action, "AutoHit") is bool autoHit) ||
                !(CombatFields.Read(action, "AutoCritThreat") is bool autoThreat) ||
                !(CombatFields.Read(action, "AutoCritConfirmation") is bool autoConfirm))
            { Partial("UnresolvedWeaponAttackFlags"); return; }
            try
            {
                var hand = action is ContextActionMeleeAttack ? caster.GetThreatHandMelee(false) : caster.GetThreatHandRanged();
                var weapon = hand?.MaybeWeapon;
                if (weapon == null) { Partial("AttackWeaponUnavailable"); return; }

                var input = BetaRuntime.CaptureInput(caster, target, false, weapon)
                    .WithActionAttackFlags(autoHit, autoThreat, autoConfirm);
                var projected = WeaponActionModifiers.Read(ability, components, caster, metadata, rows);
                if (projected.Damage != 0 && !input.Components.Any(part => part.Kind == DamageKind.Physical))
                {
                    EffectAudit.Skip(null, action, "weapon-action", "PreAttackPhysicalDamageUnavailable", "partial");
                    projected.Damage = 0;
                }
                input = input.WithPreAttackModifiers(projected.Attack, projected.Damage);
                var snapshot = BetaModel.ForDisplay(BetaModel.Build(input, "ability-weapon-action"));
                var row = snapshot.Rows.FirstOrDefault();
                double? mean = row?.AfterDefense?.Expected ?? row?.ExpectedRaw;
                if (row == null || !mean.HasValue)
                { Partial("WeaponActionDamageUnavailable"); return; }

                var firstHit = FirstHitProjection.Read(new[] { snapshot });
                if (firstHit?.Known == true) mean += firstHit.ExpectedAfter;
                else if (firstHit != null)
                    EffectAudit.Skip(null, action, "weapon-action", "FirstHitMarkProjectionUnavailable", "partial");

                (double Main, double Temporary)? loss = null;
                if (BetaReader.ReadHealth(target, out long hp, out _, out int temporary))
                    loss = BetaModel.ExactHealthLoss(new[] { snapshot }, hp, Math.Max(0, temporary), out _, out _, firstHit);
                metadata["weaponActionPreview"] = new Dictionary<string, object> {
                    { "source", action.GetType().Name }, { "weapon", input.Weapon },
                    { "hit", row.Hit }, { "critical", row.Crit }, { "expectedDamage", mean.Value }, { "approximate", true },
                    { "automaticHit", autoHit }, { "automaticThreat", autoThreat },
                    { "automaticConfirmation", input.AutomaticConfirmation },
                    { "preAttackBonus", projected.Attack }, { "preAttackDamage", projected.Damage }, { "followUpActions", root.Length - 1 },
                    { "firstHitMark", firstHit?.Mark.Data() },
                    { "firstHitMarkExpectedDamage", firstHit?.Known == true ? (double?)firstHit.ExpectedAfter : null },
                    { "expectedHpLoss", loss?.Main }, { "expectedTemporaryHpLoss", loss?.Temporary },
                    { "scope", "single weapon attack; action-specific and follow-up effects may differ" }
                };
                rows.Add("무기 공격 · 명중 " + row.Hit.ToString("P0") + " · 기대 피해 ≈ " + mean.Value.ToString("0.##"));
                if (root.Length > 1) rows.Add("후속 행동의 성공 확률과 피해 미반영");
                EffectAudit.Skip(null, action, "weapon-action", root.Length > 1
                    ? "FollowUpActionsNotIncluded" : "AbilityContextNotFullyModeled", "partial");
            }
            catch (NotSupportedException) { Partial("WeaponActionInputsUnavailable"); }
            catch (Exception) { Partial("WeaponActionReadFailed"); }
        }
    }
}
