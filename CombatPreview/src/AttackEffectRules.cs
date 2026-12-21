namespace CombatPreview
{
    internal sealed class RuleDecisions
    {
        internal readonly System.Collections.Generic.Dictionary<(object Fact, object Component, string Stage, EffectDisposition Status, int Delta), EffectDecision> Values =
            new System.Collections.Generic.Dictionary<(object, object, string, EffectDisposition, int), EffectDecision>();
        readonly System.Collections.Generic.HashSet<(object, object, string)> resolved = new System.Collections.Generic.HashSet<(object, object, string)>();
        readonly System.Collections.Generic.HashSet<(object Fact, object Component, string Stage)> pending =
            new System.Collections.Generic.HashSet<(object, object, string)>();

        internal void Discover(object fact, object component, string stage)
        {
            var key = (fact, component, stage);
            if (!resolved.Contains(key)) pending.Add(key);
        }

        internal void Record(object fact, object component, string stage, EffectDecision decision)
        {
            var key = (fact, component, stage);
            pending.Remove(key);
            resolved.Add(key);
            // Preserve different branch outcomes while collapsing identical repeated reads.
            Values[(fact, component, stage, decision.Status, decision.Delta)] = decision;
        }

        internal System.Collections.Generic.IEnumerable<(object Fact, object Component, string Stage)> Missing => pending;
        internal bool Knows((object Fact, object Component, string Stage) candidate)
            => pending.Contains(candidate) || resolved.Contains(candidate);
    }

    internal enum EffectDisposition { Available, Applied, Included, Ineligible, Unsupported, ReadFailed, Suppressed }

    internal readonly struct EffectDecision
    {
        internal readonly EffectDisposition Status;
        internal readonly int Delta;
        internal EffectDecision(EffectDisposition status, int delta = 0) { Status = status; Delta = delta; }
    }

    internal static class AttackEffectRules
    {
        static EffectDecision Resolve(bool eligible, int value, bool stackable, bool included)
        {
            if (!eligible) return new EffectDecision(EffectDisposition.Ineligible);
            if (included) return new EffectDecision(EffectDisposition.Included);
            return stackable ? new EffectDecision(EffectDisposition.Applied, value)
                : new EffectDecision(EffectDisposition.Unsupported);
        }

        internal static EffectDecision Focus(string selected, string category, bool mythic, bool stackable, bool included = false)
        {
            if (selected == null || category == null) return new EffectDecision(EffectDisposition.ReadFailed);
            return Resolve(selected == category, mythic ? 2 : 1, stackable, included);
        }

        // Native damage calculation includes the minimum-one placeholder and
        // rounds the added typed packet to nearest, ties to even.
        internal static int OutgoingDamageBonus(double originalDamage, float factor)
            => System.Math.Max(1, (int)System.Math.Round((float)(originalDamage + 1) * factor));

        internal static int CriticalEdge(int baseEdge, bool doubleEdge, int edgeBonus)
            => System.Math.Max(1, 21 - (21 - baseEdge) * (doubleEdge ? 2 : 1) - edgeBonus);

        internal static int SpellDamageCriticalMultiplier(bool hasContextAbility, bool magus, int baseMultiplier, int currentMultiplier)
            => !hasContextAbility ? baseMultiplier : magus ? 2 : System.Math.Min(4, currentMultiplier);

        internal static bool MatchesDescriptorMask(ulong actual, ulong required) => (actual & required) == required;

        internal static bool? MatchesDamageAbility(System.Collections.Generic.IReadOnlyList<System.Guid?> listed,
            bool identitiesKnown, params System.Guid?[] identities)
        {
            if (listed == null) return null;
            bool incomplete = !identitiesKnown;
            foreach (var entry in listed)
            {
                if (!entry.HasValue) { incomplete = true; continue; }
                foreach (var identity in identities)
                    if (entry == identity) return true;
            }
            return listed.Count > 0 && incomplete ? (bool?)null : false;
        }

        internal static EffectDecision SrBypass(bool allSpells, bool? listed)
        {
            if (allSpells || listed == true) return new EffectDecision(EffectDisposition.Applied);
            return new EffectDecision(listed.HasValue ? EffectDisposition.Ineligible : EffectDisposition.ReadFailed);
        }

        internal static bool? UsesSkillForResistance(int casterLevel, int? progressedStat)
            => progressedStat.HasValue ? (bool?)(progressedStat.Value > casterLevel) : null;

        internal static int MythicPenetration(int rank, bool hasGreater) => hasGreater ? rank : rank / 2;

        internal static bool TryAddDamage(ref int total, int? amount, int multiplier, out int delta)
        {
            delta = 0;
            if (!amount.HasValue) return false;
            long change = (long)amount.Value * multiplier;
            long sum = total + change;
            if (change < int.MinValue || change > int.MaxValue || sum < int.MinValue || sum > int.MaxValue) return false;
            delta = (int)change;
            total = (int)sum;
            return true;
        }

        internal static bool TryWeaponGroupValue(int perRank, int rank, long additional, out int value)
        {
            long total = (long)perRank * rank + additional;
            bool valid = total >= int.MinValue && total <= int.MaxValue;
            value = valid ? (int)total : 0;
            return valid;
        }

        internal static bool TargetFactAttackApplies(bool ownsFact, bool negated, bool hasWeapon)
            => negated ? !ownsFact : hasWeapon && ownsFact;

        internal static bool TargetDamageApplies(bool disabled, bool weapon, bool applyToSpell,
            bool checkCaster, bool isOwner, bool checkFriend, bool sameGroup)
            => !disabled && (weapon || applyToSpell) &&
                ((checkCaster && isOwner) || (checkFriend && !isOwner && sameGroup));

        internal static EffectDecision Distance(bool eligible, float distance, float range, float targetRadius,
            float actorRadius, int value, bool stackable, bool included = false)
        {
            if (eligible && float.IsNaN(distance + range + targetRadius + actorRadius))
                return new EffectDecision(EffectDisposition.ReadFailed);
            return Resolve(eligible && distance <= range + targetRadius + actorRadius, value, stackable, included);
        }
    }
}
