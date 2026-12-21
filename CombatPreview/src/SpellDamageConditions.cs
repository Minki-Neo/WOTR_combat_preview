using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal sealed class SpellDamageConditions
    {
        static readonly SpellRollPart[] GateOnlyPackets = {
            new SpellRollPart { Kind = DamageKind.Direct, Sides = 1, Immune = true }
        };
        internal double Hit = 1, Penetration = 1, SaveFailure = 1, SavedMultiplier = .5;
        internal bool HasSave, Evasion, ImprovedEvasion;
        internal int MirrorImages;
        internal double HitBeforeImages, MirrorNearMiss;
        internal ProjectileRerollSequence Rerolls;
        internal D20RollLifecycle.RepeatedCheck RepeatedResistance;
        internal bool LaunchBeforeResistance;

        internal double MeanProjectileHit(int count)
        {
            if (Rerolls != null) return Rerolls.MeanHit(count, MirrorImages);
            if (MirrorImages <= 0 || count <= 1 || Penetration != 1) return Hit;
            var images = new MirrorImageSequence(MirrorImages);
            var attack = AttackOutcome.FromRoll(HitBeforeImages, nearMiss: MirrorNearMiss);
            double total = 0;
            for (int i = 0; i < count; i++)
                total += HitBeforeImages * images.Apply(attack);
            return total / count;
        }

        internal SpellSequenceResult Project(SpellRollPart[] packets, int count, double failure, long hp, int temporaryHp,
            double critical, ProjectileRerollSequence rerolls, double[] vulnerability = null,
            D20RollLifecycle.RepeatedCheck repeatedSave = null)
            => SpellSequenceMath.Compute(packets, count, MirrorImages > 0 ? HitBeforeImages : Hit, Penetration,
                failure, hp, Math.Max(0, temporaryHp), MirrorImages, MirrorImages > 0 ? MirrorNearMiss : 0,
                critical, rerolls, vulnerability, repeatedSave, RepeatedResistance, LaunchBeforeResistance);

        internal SpellSequenceResult ProjectApproximation(SpellRollPart[] packets, int count, long hp, int temporaryHp,
            double critical, ProjectileRerollSequence rerolls, bool allowFixed, out SpellSequenceResult trackedGates,
            out double conditionalCritical)
        {
            // No damage, pool, or save distribution is needed to read the attack and SR branches.
            bool impactOrderUnknown = LaunchBeforeResistance && packets.Any(part => part.FirstOnly != 0 || part.BeforeSpellResistance);
            trackedGates = !impactOrderUnknown && (rerolls != null || RepeatedResistance != null && Rerolls == null)
                ? Project(GateOnlyPackets, count, 1, 1, 0, critical, rerolls) : null;
            if (RepeatedResistance?.DependsOnAttack == true && trackedGates == null)
            {
                conditionalCritical = critical;
                return null;
            }
            int images = Rerolls != null ? 0 : MirrorImages;
            if (rerolls != null && trackedGates == null)
            {
                var mean = rerolls.MeanAttack(count, MirrorImages);
                critical = mean.Hit > 0 ? DamageMath.NormalizeProbability(mean.Critical / mean.Hit) : 0;
            }
            conditionalCritical = trackedGates?.MeanTrackedHit > 0
                ? DamageMath.NormalizeProbability(trackedGates.MeanTrackedCritical / trackedGates.MeanTrackedHit) : critical;
            return MeanSpellShieldApproximation.Compute(packets, count, images > 0 ? HitBeforeImages : Hit,
                Penetration, SaveFailure, hp, Math.Max(0, temporaryHp), images, images > 0 ? MirrorNearMiss : 0,
                critical, allowFixed, trackedGates?.DeliveryChances);
        }

        internal Dictionary<string, object> Data(double failed, double passed)
        {
            return new Dictionary<string, object> {
                { "hitAfterVisibility", Hit }, { "mirrorImages", MirrorImages }, { "srPenetration", Penetration }, { "targetFailsSave", SaveFailure },
                { "damageOnFailedSave", failed }, { "damageOnPassedSave", passed },
                { "evasion", Evasion }, { "improvedEvasion", ImprovedEvasion },
                { "savedMultiplier", SavedMultiplier },
                { "scope", "partial model; independent rolls; special modifiers, crit and cover separate" }
            };
        }

        internal static SpellDamageConditions Create(UnitEntityData caster, UnitEntityData target,
            List<SpellCheckRecord> checks, BlueprintComponent[] components, bool attackRequired,
            List<SavingThrowType> saves, bool uncertainBranches, out string status, bool damageBeforeResistance = false)
        {
            status = "UnsupportedDeliveryOrSaveBranches";
            var runs = components.OfType<AbilityEffectRunAction>().ToArray();
            if (uncertainBranches || runs.Length != 1 || saves.Count > 1
                || components.Any(c => c != null && c.GetType().Name.StartsWith("AbilityDeliver", StringComparison.Ordinal)
                    && !(c is AbilityDeliverProjectile) && !(c is AbilityDeliverTouch) && !(c is AbilityDeliverDelay))) return null;
            var result = new SpellDamageConditions();
            var sr = checks.FirstOrDefault(c => c.Kind == "sr");
            bool immune = sr?.Status == "Immune";
            if (immune && !damageBeforeResistance) { result.Penetration = 0; status = "RegisteredSpellImmunity"; return result; }
            if (attackRequired)
            {
                status = "AttackRollUnavailable";
                var attack = checks.Where(c => c.Kind == "attack" && c.Probability.HasValue).ToArray();
                if (attack.Length != 1) return null;
                result.Hit = attack[0].Probability.Value;
                result.MirrorImages = attack[0].MirrorImages.GetValueOrDefault();
                result.HitBeforeImages = attack[0].HitBeforeImages ?? result.Hit;
                result.MirrorNearMiss = attack[0].MirrorNearMiss.GetValueOrDefault();
            }
            if (immune) { result.Penetration = 0; status = "RegisteredSpellImmunity"; return result; }
            if (sr?.Status != "NoRegisteredSR" && sr?.Status != "NotRequired")
            {
                status = sr?.Reason == "UnresolvedSpellImmunity" ? sr.Reason : "ConditionalResistanceOrImmunity";
                if (sr?.Probability == null) return null;
                result.Penetration = sr.Probability.Value;
                result.RepeatedResistance = sr.RepeatedResistance;
            }
            if (saves.Count != 0)
            {
                status = "SaveRollUnavailable";
                var type = runs[0].SavingThrowType;
                if (type == SavingThrowType.Unknown) return null;
                var save = checks.FirstOrDefault(c => c.IsEntrySave && c.Probability.HasValue);
                if (save == null) return null;
                result.HasSave = true;
                result.SaveFailure = save.Probability.Value;
                result.SavedMultiplier = caster.State.Features.AzataFavorableMagic ? .75 : .5;
                int budget = 4096;
                foreach (var fact in target.Facts.List)
                {
                    if (!fact.Active) continue;
                    foreach (var runtime in fact.Components)
                    {
                        if (--budget <= 0) { status = "EvasionScanBudget"; return null; }
                        var component = CombatFields.Component(runtime);
                        string name = component?.GetType().Name;
                        if (name == "EvasionAgainstDescriptor" || name == "EvasionWithTowerShield")
                        {
                            status = "ConditionalEvasion";
                            return null;
                        }
                        if (name != "Evasion" && name != "ImprovedEvasion") continue;
                        if (!Equals(CombatFields.Read(component, "SavingThrow"), type)) continue;
                        result.Evasion |= name == "Evasion";
                        result.ImprovedEvasion |= name == "ImprovedEvasion";
                    }
                }
            }
            status = "BasicRollsAvailable";
            return result;
        }

    }
}
