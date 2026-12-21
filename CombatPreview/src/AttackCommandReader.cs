using System.Collections;
using System.Collections.Generic;
using Kingmaker.Items;
using Kingmaker.RuleSystem.Rules;
namespace CombatPreview
{
    internal static class AttackCommandReader
    {
        internal static AttackRowLink Read(RuleAttackWithWeapon rule)
        {
            var result = new AttackRowLink { GlobalIndex = rule.AttackNumber, Penalty = rule.AttackBonusPenalty, Status = "ActiveCommandRuleNotFound" };
            var commands = CombatFields.Read(rule.Initiator?.Commands, "m_Commands") as IEnumerable;
            if (commands == null) { result.Status = "CommandSlotsUnavailable"; return result; }
            var actor = rule.Initiator;
            WeaponHandState hands = null;
            result.ActualWeaponId = rule.Weapon == null ? null : BetaIdentity.Id(rule.Weapon);
            var seen = new HashSet<object>(); int commandCount = 0;
            bool inspectedPlan = false;
            foreach (var command in commands)
            {
                if (command == null || !seen.Add(command)) continue;
                if (++commandCount > 16) { result.Status = "CommandScanLimit"; return result; }
                var plan = CombatFields.Read(command, "m_AllAttacks") as IList;
                if (plan == null) continue;
                if (plan.Count > 128) { result.Status = "AttackPlanScanLimit"; continue; }
                inspectedPlan = true;
                for (int index = 0; index < plan.Count; index++)
                {
                    var entry = plan[index];
                    if (!ReferenceEquals(CombatFields.Read(entry, "<Rule>k__BackingField"), rule)) continue;
                    result.CommandId = BetaIdentity.Id(command);
                    result.PlanIndex = index;
                    var hand = CombatFields.Read(entry, "Hand");
                    bool? slotMatches = hand == null || rule.WeaponSlot == null ? (bool?)null : ReferenceEquals(hand, rule.WeaponSlot);
                    int? penalty = CombatFields.Read(entry, "AttackBonusPenalty") as int?;
                    var weapon = slotMatches == true ? rule.Weapon : ReadSlotWeapon(hand);
                    result.PlanWeaponId = weapon == null ? null : BetaIdentity.Id(weapon);
                    result.PlanWeaponSource = slotMatches == true ? "EngineBoundSlot" : "CachedSlot";
                    result.MatchPlan(weapon == null || rule.Weapon == null ? (bool?)null : ReferenceEquals(weapon, rule.Weapon),
                        penalty, slotMatches);
                    if (!result.Exact) return result;

                    int ordinal = 0;
                    for (int previous = 0; previous < index; previous++)
                    {
                        var earlier = plan[previous];
                        var earlierHand = CombatFields.Read(earlier, "Hand");
                        var earlierRule = CombatFields.Read(earlier, "<Rule>k__BackingField") as RuleAttackWithWeapon;
                        // UnitAttack binds its rule to this entry and sets WeaponSlot
                        // before dispatch. A later slot read can see a different item.
                        var earlierWeapon = earlierRule == null ? ReadSlotWeapon(earlierHand)
                            : ReferenceEquals(earlierRule.Initiator, actor)
                                && earlierHand != null && ReferenceEquals(earlierHand, earlierRule.WeaponSlot)
                                && (CombatFields.Read(earlier, "AttackBonusPenalty") as int?) == earlierRule.AttackBonusPenalty
                                ? earlierRule.Weapon : null;
                        if (earlierWeapon == null)
                        {
                            result.Exact = false;
                            result.Status = "CommandPlanWeaponOrdinalUnavailable";
                            return result;
                        }
                        if (ReferenceEquals(earlierWeapon, rule.Weapon)) ordinal++;
                    }
                    result.WeaponOrdinal = ordinal;
                    // Capture the actual command when all planned weapon entries
                    // can be read. Failure to read future entries does not undo
                    // an already-proven row identity.
                    var penalties = new List<int>();
                    var positions = new List<int>();
                    var groups = new HashSet<ItemEntityWeapon>();
                    for (int position = 0; position < plan.Count; position++)
                    {
                        var row = plan[position];
                        var rowHand = CombatFields.Read(row, "Hand");
                        var rowRule = CombatFields.Read(row, "<Rule>k__BackingField") as RuleAttackWithWeapon;
                        var rowPenalty = CombatFields.Read(row, "AttackBonusPenalty") as int?;
                        var rowWeapon = rowRule == null ? ReadSlotWeapon(rowHand)
                            : ReferenceEquals(rowRule.Initiator, actor) && ReferenceEquals(rowHand, rowRule.WeaponSlot)
                                && rowPenalty == rowRule.AttackBonusPenalty ? rowRule.Weapon : null;
                        if (rowWeapon == null || !rowPenalty.HasValue || rowPenalty < 0 || rowPenalty > 100) return result;
                        groups.Add(rowWeapon);
                        if (!ReferenceEquals(rowWeapon, rule.Weapon)) continue;
                        penalties.Add(rowPenalty.Value);
                        positions.Add(position);
                    }
                    if (penalties.Count != 0 && penalties.Count <= 24)
                    {
                        result.CommandWeaponPenalties = penalties.ToArray();
                        result.CommandWeaponPositions = positions.ToArray();
                        result.CommandWeaponGroups = groups.Count;
                    }
                    return result;
                }
            }
            if (inspectedPlan && result.Status == "ActiveCommandRuleNotFound") result.RuleObjectMatched = false;
            return result;

            ItemEntityWeapon ReadSlotWeapon(object slot)
            {
                if (slot == null) return null;
                if (ReferenceEquals(slot, actor.Body?.PrimaryHand) || ReferenceEquals(slot, actor.Body?.SecondaryHand))
                {
                    hands ??= EquippedEffectIndex.Read(actor).Hands(actor);
                    if (!hands.Complete) return null;
                    return ReferenceEquals(slot, actor.Body.PrimaryHand) ? hands.PrimaryWeapon : hands.SecondaryWeapon;
                }
                return BetaReader.SlotItemForWeaponRule(slot, out bool complete) is ItemEntityWeapon weapon && complete
                    && CombatFields.Bool(slot, "m_Active") ? weapon : null;
            }
        }
    }
}
