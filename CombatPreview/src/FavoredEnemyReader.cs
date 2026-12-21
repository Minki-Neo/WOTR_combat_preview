using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Designers.Mechanics.Facts;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;
using Kingmaker.UnitLogic.Parts;

namespace CombatPreview
{
    internal static class FavoredEnemyReader
    {
        const string AttackStage = "favored-enemy-attack", DamageStage = "favored-enemy-damage";

        internal sealed class Projection
        {
            internal int Attack, Damage;
            internal EntityFact OwnSource;
            internal int Own;
            internal readonly List<(EntityFactComponent Entry, int Value, EffectDisposition Attack, EffectDisposition Damage)> Shares
                = new List<(EntityFactComponent, int, EffectDisposition, EffectDisposition)>();

            internal void Report(List<string> notes, bool damage)
            {
                EffectAudit.Evaluate(AttackStage);
                if (damage) EffectAudit.Evaluate(DamageStage);
                if (Own > 0) notes?.Add(CombatFields.Label(OwnSource) + " · 주적 보정 " + Own.ToString("+0;-0;0"));
                foreach (var share in Shares)
                {
                    object component = share.Entry.SourceBlueprintComponent;
                    var fact = share.Entry.Fact;
                    EffectAudit.Decide(fact, component, AttackStage, new EffectDecision(share.Attack,
                        share.Attack == EffectDisposition.Applied ? share.Value : 0));
                    if (damage) EffectAudit.Decide(fact, component, DamageStage, new EffectDecision(share.Damage,
                        share.Damage == EffectDisposition.Applied ? share.Value : 0));
                    if (share.Attack == EffectDisposition.Applied || damage && share.Damage == EffectDisposition.Applied)
                        notes?.Add(CombatFields.Label(fact) + " · 공유 주적 " + share.Value.ToString("+0;-0;0"));
                }
            }
        }

        internal static Projection Read(UnitEntityData actor, UnitEntityData target)
        {
            var key = (actor, target);
            if (ScopedReadMemo<(UnitEntityData, UnitEntityData), Projection>.TryGet(key, out var cached)) return cached;
            var own = Match(actor, target);
            var value = new Projection { Own = own.Bonus, OwnSource = own.Source, Attack = own.Bonus, Damage = own.Bonus };
            var shares = new List<(EntityFactComponent Entry, EntityFact Source, int Value)>();
            foreach (var entry in ActiveEffectIndex.Read(actor))
            {
                if (!entry.IsSubscribedOnEventBus || entry.SourceBlueprintComponent?.GetType() != typeof(ShareFavoredEnemies)) continue;
                var share = (ShareFavoredEnemies)entry.SourceBlueprintComponent;
                var provider = share.ToPet ? actor.Master : entry.Fact.MaybeContext?.MaybeCaster;
                var match = Match(provider, target);
                int bonus = share.Half ? match.Bonus / 2 : match.Bonus;
                shares.Add((entry, match.Source, bonus));
                value.Attack = Math.Max(value.Attack, bonus);
            }

            bool attackSelected = own.Bonus == value.Attack;
            var seen = new List<(EntityFact Source, int Value)>();
            foreach (var share in shares)
            {
                int amount = share.Value;
                if (amount <= 0)
                {
                    value.Shares.Add((share.Entry, 0, EffectDisposition.Ineligible, EffectDisposition.Ineligible));
                    continue;
                }
                var attack = EffectDisposition.Suppressed;
                if (!attackSelected && amount == value.Attack)
                {
                    attack = EffectDisposition.Applied;
                    attackSelected = true;
                }
                var damage = EffectDisposition.Suppressed;
                if (!seen.Any(entry => ReferenceEquals(entry.Source, share.Source) && entry.Value == amount))
                {
                    seen.Add((share.Source, amount));
                    bool included = WeaponGroupDamageReader.DamageStat(actor).Modifiers.Any(modifier =>
                        modifier.ModDescriptor == ModifierDescriptor.FavoredEnemy && modifier.SourceComponent == null &&
                        ReferenceEquals(modifier.Source, share.Source) && modifier.ModValue == amount);
                    damage = included ? EffectDisposition.Included : EffectDisposition.Applied;
                    if (!included && !AttackEffectRules.TryAddDamage(ref value.Damage, amount, 1, out _))
                    {
                        damage = EffectDisposition.ReadFailed;
                        EffectAudit.Skip(share.Entry.Fact, share.Entry.SourceBlueprintComponent, DamageStage, "FavoredDamageOutOfRange", "readFailed");
                    }
                }
                value.Shares.Add((share.Entry, amount, attack, damage));
            }
            ScopedReadMemo<(UnitEntityData, UnitEntityData), Projection>.Put(key, value);
            return value;
        }

        static (int Bonus, EntityFact Source) Match(UnitEntityData actor, UnitEntityData target)
        {
            var entries = actor?.Get<UnitPartFavoredEnemy>()?.Entries;
            if (entries == null || target == null) return default;
            int best = 0, count = 0;
            EntityFact source = null;
            foreach (var entry in entries)
            {
                if (++count > 128)
                {
                    EffectAudit.Skip(null, null, AttackStage, "FavoredEnemyEntriesTruncated", "partial");
                    break;
                }
                // The game's HasFact check does not require an active target fact.
                // Use the existing list rather than populating the game's cache.
                bool matches = entry.CheckedFeatures?.Any(feature =>
                    feature != null && target.Facts.List.Any(fact => ReferenceEquals(fact.Blueprint, feature))) == true;
                int next = WeaponEffectMath.FavoredStep(best, matches, entry.Bonus);
                if (next == best) continue;
                best = next;
                source = entry.Source;
            }
            return (best, source);
        }
    }
}
