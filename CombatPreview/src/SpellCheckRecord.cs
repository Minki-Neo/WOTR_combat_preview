using System;
using System.Collections.Generic;

namespace CombatPreview
{
    internal enum SpellEffectBlock { None, Immunity, TargetExcluded, Resistance, Reflected }

    internal static class SpellEffectBlocks
    {
        internal static SpellEffectBlock FromCheck(SpellCheckRecord resistance)
        {
            if (resistance?.Kind != "sr") return SpellEffectBlock.None;
            return resistance.Status switch {
                "Immune" => SpellEffectBlock.Immunity,
                "TargetExcluded" => SpellEffectBlock.TargetExcluded,
                "Estimated" when resistance.Probability == 0 && resistance.RepeatedResistance == null => SpellEffectBlock.Resistance,
                _ => SpellEffectBlock.None
            };
        }

        internal static SpellEffectBlock Read(Dictionary<string, object> metadata, SpellCheckRecord resistance = null)
        {
            if (metadata != null)
            {
                if (metadata.TryGetValue("spellEffectBlock", out var value) && value is string code
                    && Enum.TryParse(code, out SpellEffectBlock block)
                    && block is SpellEffectBlock.Immunity or SpellEffectBlock.TargetExcluded or SpellEffectBlock.Resistance or SpellEffectBlock.Reflected) return block;
                if (metadata.TryGetValue("impactAreaEffectEligible", out var eligible) && Equals(eligible, false))
                    return SpellEffectBlock.TargetExcluded;
                if (metadata.TryGetValue("registeredSpellImmunity", out var immune) && Equals(immune, true))
                    return SpellEffectBlock.Immunity;
            }
            // Older preview rows record immunity independently of the outcome.
            return resistance?.Status == "Immune" ? SpellEffectBlock.Immunity : SpellEffectBlock.None;
        }

        internal static string Label(SpellEffectBlock block) => block switch {
            SpellEffectBlock.Immunity => "주문 면역",
            SpellEffectBlock.TargetExcluded => "폭발 적용 대상 제외",
            SpellEffectBlock.Resistance => "주문 저항 차단",
            SpellEffectBlock.Reflected => "주문 반사",
            _ => null
        };

        internal static string Source(SpellEffectBlock block) => block switch {
            SpellEffectBlock.Immunity => "registeredSpellImmunity",
            SpellEffectBlock.TargetExcluded => "impactAreaTargetExcluded",
            SpellEffectBlock.Resistance => "spellResistanceBlocked",
            SpellEffectBlock.Reflected => "spellReflected",
            _ => null
        };
    }

    public sealed class SpellCheckRecord
    {
        public string Kind, Type, Status, Source, Reason;
        public double? Probability;
        public double? AcOnlyProbability, VisibilityMiss;
        public double? RerollSpentPerAttack, HitWithoutReroll;
        public double? HitBeforeImages, MirrorNearMiss;
        internal double? NearMissBeforeImages;
        internal bool UnresolvedSharedAttackResistance;
        public int? MirrorImages;
        public bool AutomaticHit;
        public bool? PersistentSave;
        public string VisibilitySource;
        public Dictionary<string, object> D20Model;
        internal D20RollModel SaveRolls;
        internal bool ConsumesRollEffect => D20Model?.TryGetValue("consumesEffect", out var consumes) == true && Equals(consumes, true);
        internal D20RollLifecycle.RepeatedCheck RepeatedSave { get; set; }
        internal D20RollLifecycle.RepeatedCheck RepeatedResistance { get; set; }
        public int? Bonus, Threshold;
        internal int? SaveBaseDc;
        internal bool IsEntrySave, SaveTypeMayRepeat;
        public Dictionary<string, object> Data()
        {
            var data = new Dictionary<string, object> {
                { "kind", Kind }, { "type", Type }, { "status", Status }, { "source", Source }, { "reason", Reason },
                { "probability", Probability }, { "bonus", Bonus }, { "threshold", Threshold },
                { "acOnlyProbability", AcOnlyProbability }, { "visibilityMiss", VisibilityMiss }, { "visibilitySource", VisibilitySource },
                { "rerollSpentPerAttack", RerollSpentPerAttack }, { "hitWithoutReroll", HitWithoutReroll },
                { "mirrorImages", MirrorImages }, { "hitBeforeImages", HitBeforeImages }, { "mirrorNearMiss", MirrorNearMiss },
                { "automaticHit", AutomaticHit }, { "persistentSave", PersistentSave },
                { "d20Model", D20Model },
                { "meaning", Kind == "save" ? "target-fails-save" : Kind == "attack" ? "attack-hits-after-modeled-miss-chance" : "SR-penetration-only" }
            };
            if (SaveBaseDc.HasValue) data["saveBaseDc"] = SaveBaseDc;
            if (IsEntrySave) data["saveStage"] = "entry";
            if (SaveTypeMayRepeat) data["saveTypeMayRepeat"] = true;
            return data;
        }
    }
}
