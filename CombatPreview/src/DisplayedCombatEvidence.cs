using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    internal static class DisplayedCombatEvidence
    {
        internal static FrozenDiagnosticJson Freeze(BetaComparison comparison)
        {
            if (comparison?.Preview == null) return null;
            return comparison.RetainedDisplayEvidence ??= FrozenDiagnosticJson.Capture(Capture(comparison));
        }

        internal static Dictionary<string, object> Capture(BetaComparison comparison)
        {
            var preview = comparison?.Preview;
            if (preview == null) return null;
            var input = preview.Input; var defense = input.Defense;
            var row = comparison.Row ?? comparison.PreviousRow;
            return new Dictionary<string, object> {
                { "attackLink", comparison.AttackLink?.Data() }, { "inputAtAttackBegin", comparison.InputAtBegin },
                { "healthProjection", comparison.HealthCapturedAtBegin ? comparison.HealthAtBegin : preview.DisplayedHealth },
                { "previewId", preview.Id }, { "comparisonStatus", comparison.Status.ToString() },
                { "rowIndex", row == null ? null : (object)row.Index },
                { "rowAssociation", comparison.Row != null ? "ComparableRow" : row != null ? "PreviousDisplayedRowOnly" : "NoRetainedRow" },
                { "actorId", input.Actor }, { "targetId", input.Target }, { "weaponId", input.Weapon },
                { "inputSignature", input.Signature }, { "source", input.Source },
                { "ab", row == null ? null : (object)row.AB }, { "ac", row == null ? null : (object)row.AC },
                { "hitChance", row == null ? null : (object)row.Hit }, { "criticalChance", row == null ? null : (object)row.Crit },
                { "weaponStatsComponentCount", input.WeaponStatsComponentCount }, { "conditionalDamageSources", input.ConditionalDamageSources }, { "confirmationBonus", input.ConfirmationBonus }, { "confirmationArmorDelta", input.ConfirmationArmorDelta }, { "automaticConfirmation", input.AutomaticConfirmation }, { "fortificationChance", input.FortificationChance }, { "criticalEdge", input.CriticalEdge }, { "criticalMultiplier", input.Multiplier },
                { "firstHitMark", input.Mark?.Data() },
                { "manyshotFirstAttack", input.Manyshot }, { "damageKnown", input.DamageKnown }, { "damageObserved", input.DamageObserved }, { "fullAttack", input.FullAttack },
                { "attackPenalties", input.AttackPenalties.ToArray() }, { "attackCountSource", input.AttackCountSource },
                { "rows", preview.Rows.Select(value => new Dictionary<string, object> {
                    { "basicHitEstimate", value.BasicHitEstimate }, { "index", value.Index }, { "ab", value.AB }, { "ac", value.AC }, { "hitChance", value.Hit },
                    { "critChance", value.Crit }, { "expectedRaw", value.ExpectedRaw },
                    { "defenseAvailable", value.AfterDefense?.Available },
                    { "meanNormal", value.AfterDefense?.Available == true ? (object)value.AfterDefense.Normal.Mean : null },
                    { "meanCritical", value.AfterDefense?.Available == true ? (object)value.AfterDefense.Critical.Mean : null },
                    { "expectedAfterDefense", value.AfterDefense?.Available == true ? (object)value.AfterDefense.Expected : null }
                }).ToArray() },
                { "pendingAttack", input.PendingAttack }, { "pendingDamage", input.PendingDamage },
                { "outgoingDamageFactor", input.OutgoingDamageFactor },
                { "weaponDamageFormulaTrace", input.DamageTrace?.Data(input.Components) },
                { "damageComponents", Components(input) },
                { "modifierNotes", input.ModifierNotes.ToArray() }, { "defenseNotes", input.DefenseNotes.ToArray() },
                { "d20Model", input.AttackRollModel?.Data() }, { "concealmentMiss", input.ConcealmentMiss }, { "mirrorImages", input.MirrorImages },
                { "defense", DefenseData(defense) },
                { "scope", "Original displayed model retained even when conditions changed. Unequal inputs are evidence, not automatically proof of a calculation bug." }
            };
        }

        internal static object Components(BetaInput input) => input.Components.Select(part => new Dictionary<string, object> {
                    { "kind", part.Kind.ToString() }, { "rolls", part.Rolls }, { "sides", part.Sides },
                    { "bonus", part.Bonus }, { "multiplies", part.Multiplies },
                    { "ignoreReduction", part.IgnoreReduction }, { "ignoreImmunities", part.IgnoreImmunities },
                    { "primaryWeaponDamage", part.PrimaryWeaponDamage }, { "reality", part.Reality }, { "enhancementTotal", part.EnhancementTotal },
                    { "precision", part.Precision }, { "sourceFact", part.SourceEvidence }, { "weaponBranch", part.WeaponBranch.ToString() }, { "openingAttackOnly", part.OpeningAttackOnly }, { "firstHitOnly", part.FirstHitKey != null && part.HitCycleThreshold == 0 },
                    { "hitCycleThreshold", part.HitCycleThreshold }, { "hitCycleRank", part.HitCycleRank },
                    { "firstHitSpentAtPreview", part.FirstHitKey == null ? (bool?)null : part.FirstHitSpent }
                }).ToArray();

        internal static Dictionary<string, object> DefenseData(DefenseProfile defense)
            => defense == null ? null : new Dictionary<string, object> {
                    { "complete", defense.Complete }, { "unavailableReason", defense.UnavailableReason }, { "source", defense.Source },
                    { "reductionByKind", defense.Reduction.ToDictionary(pair => pair.Key.ToString(), pair => (object)pair.Value) },
                    { "immunities", defense.Immunities.Select(kind => kind.ToString()).ToArray() },
                    { "energyBypassSources", defense.EnergyBypassSources.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value) },
                    { "physicalDecline", defense.PhysicalDecline }, { "generalPhysicalDeclineFactor", defense.GeneralPhysicalDeclineFactor }, { "criticalImmune", defense.CriticalImmune },
                { "hardness", defense.Hardness.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value) },
                { "objectDurability", defense.ObjectDurability.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value) },
                    { "criticalImmunityBypassed", defense.CriticalImmunityBypassed },
                    { "criticalDamageDisabledByDifficulty", defense.CriticalDamageDisabledByDifficulty },
                    { "criticalDamageRule", defense.CriticalDamageRule.ToString() },
                    { "weaponCriticalThreats", defense.WeaponCriticalThreats.ToString() },
                    { "ghostDamageDefense", defense.GhostDamageDefense }, { "ghostPrimaryWeaponReality", defense.GhostPrimaryWeaponReality },
                    { "clusteredPhysicalDR", defense.ClusteredPhysicalDR }, { "clusteredState", defense.ClusteredStamp },
                    { "hasConsumablePool", defense.HasConsumablePool }, { "orderedPhysicalSourcesKnown", defense.OrderedPhysicalSourcesKnown },
                    { "orderedEnergySourcesKnown", defense.OrderedEnergySourcesKnown }, { "uniformPhysicalSources", defense.UniformPhysicalSources },
                    { "energyPoolsComplete", defense.EnergyPoolsComplete },
                    { "orderedEnergyPoolKinds", defense.OrderedEnergyPoolKinds.OrderBy(kind => kind).Select(kind => kind.ToString()).ToArray() },
                    { "incorporealEnergyDivisor", defense.IncorporealEnergyDivisor },
                    { "incorporealEnergyFactor", defense.IncorporealEnergyFactor }, { "incorporealPhysicalFactor", defense.IncorporealPhysicalFactor },
                    { "incorporealUnenhancedWeaponFactor", defense.IncorporealUnenhancedWeaponFactor },
                    { "primaryWeaponRealityMask", defense.PrimaryWeaponRealityMask }, { "primaryWeaponEnhancementTotal", defense.PrimaryWeaponEnhancementTotal }, { "poolApproximationAllowed", defense.PoolApproximationAllowed },
                    { "constantEnergyResistance", defense.ConstantEnergyResistance.ToDictionary(pair => pair.Key.ToString(), pair => (object)pair.Value) },
                    { "energyPools", defense.EnergyPools.ToDictionary(pair => pair.Key.ToString(), pair => (object)new Dictionary<string, object> {
                        { "remaining", pair.Value.Remaining }, { "perHit", pair.Value.PerHit } }) },
                    { "physicalPool", defense.PhysicalPool.HasValue ? new Dictionary<string, object> {
                        { "remaining", defense.PhysicalPool.Value.Remaining }, { "perHit", defense.PhysicalPool.Value.PerHit } } : null },
                    { "physicalSources", defense.PhysicalSequenceSources.Select(source => new Dictionary<string, object> {
                        { "order", source.Order }, { "remaining", source.Remaining }, { "perHit", source.PerHit } }).ToArray() },
                    { "energySources", defense.EnergySequenceSources.ToDictionary(pair => pair.Key.ToString(), pair => (object)pair.Value.Select(source => new Dictionary<string, object> {
                        { "order", source.Order }, { "remaining", source.Remaining }, { "perHit", source.PerHit } }).ToArray()) }
            };
    }
}
