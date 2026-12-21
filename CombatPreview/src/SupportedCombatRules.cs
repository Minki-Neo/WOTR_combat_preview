using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    // Copied scalars only. These calculations never dispatch a game rule or consume a pool.
    public static class SupportedCombatRules
    {
        public static int AttackModifier(int value, int bab, int rank, bool scale, int multiplier = 1)
        { return checked(value * (scale ? 1 + bab / 4 : 1) * rank * multiplier); }
        public static int DamageModifier(int value, int bab, int rank, bool scale, bool powerScaling,
            bool secondary, bool twoHands, bool mythic, bool greater)
        {
            int amount = checked((value + (mythic ? 1 : 0)) * (scale ? 1 + bab / 4 : 1));
            if (powerScaling) amount = secondary ? amount / 2 : !twoHands ? amount : greater ? amount * 2 : mythic ? amount * 5 / 3 : amount * 3 / 2;
            return checked(amount * rank);
        }
        // Any intersection within a material/form/alignment mask, AND/OR between clauses.
        // Unknown is retained unless the other clauses already decide the result.
        public static bool? Bypass(bool any, IEnumerable<bool?> clauses)
        {
            var values = clauses.ToArray();
            if (values.Length == 0) return false;
            if (any && values.Any(v => v == true)) return true;
            if (!any && values.Any(v => v == false)) return false;
            if (values.Any(v => !v.HasValue)) return null;
            return !any;
        }
        // Hit() in the supported WotR assembly reverses the epic predicate
        // in its all-conditions branch, including the null-weapon case.
        internal static bool? EpicClause(bool any, bool hasWeapon, int? cost, bool ownerMatches)
        {
            bool? epic = !hasWeapon ? false : ownerMatches ? true : cost.HasValue ? cost.Value > 5 : (bool?)null;
            return any ? epic : !epic;
        }
        public static bool? MaskBypass(int required, int actual, bool known)
        { return known ? (required & actual) != 0 : (bool?)null; }
        public static bool? MaterialBypass(int required, int actual, int enhancement, int coldIronAndSilver, int adamantite, bool known)
        {
            if (enhancement >= 3) actual |= coldIronAndSilver;
            if (enhancement >= 4) actual |= adamantite;
            return MaskBypass(required, actual, known);
        }
        public static bool? AlignmentBypass(int required, int actual, int enhancementTotal, bool known)
        { return known ? (required & actual) != 0 || enhancementTotal >= 5 : (bool?)null; }
        // Game physical immunity combines all active masks and requires coverage
        // of every form on the incoming damage (not just one intersecting bit).
        public static bool? PhysicalImmunity(int immuneForms, int damageForms, bool formsKnown)
        {
            if (immuneForms == 0) return false;
            if (!formsKnown) return null;
            return damageForms != 0 && (damageForms & ~immuneForms) == 0;
        }
        public static void AddCompleteImmunity(DefenseProfile profile)
        {
            foreach (DamageKind kind in Enum.GetValues(typeof(DamageKind)))
                if (kind != DamageKind.Unknown) profile.Immunities.Add(kind);
        }
        internal static int EnergyResistanceAmount(int value, int multiplier, int rank)
        {
            long amount = (long)value * multiplier;
            return amount >= 0 && amount <= 1000000 && rank >= 0 && amount * rank <= 1000000
                ? (int)(amount * rank) : -1;
        }

        internal static bool? MagicBypass(WeaponTraits traits, int minimum)
            => traits.EnhancementTotalKnown ? traits.EnhancementTotal >= minimum : (bool?)null;

        internal static bool PhysicalPropertyDelivery(bool allPhysical, bool hasWeapon, bool naturalOnly,
            bool isNatural, bool excludeUnarmed, bool isUnarmed)
            => (allPhysical || hasWeapon) && (!naturalOnly || hasWeapon && isNatural && (!excludeUnarmed || !isUnarmed));

        internal static int ApplyPhysicalDamageProperties(WeaponTraits traits, bool addMagic, int material, int form,
            int alignment = 0, int reality = 0)
        {
            int enhancementDelta = 0;
            if (addMagic && traits.Enhancement < 1)
            {
                traits.Enhancement = 1;
                traits.EnhancementTotal = checked(traits.EnhancementTotal + 1);
                enhancementDelta = 1;
            }
            traits.Materials |= material;
            traits.Form |= form;
            traits.Alignment |= alignment;
            traits.RealityMask |= reality;
            traits.Reality = traits.Reality | reality;
            return enhancementDelta;
        }

        internal static double IncorporealDifficultyFactor(bool targetIsEnemy, bool removeDecline, bool reduceDecline,
            bool unenhancedPhysical = false)
        {
            double normal = unenhancedPhysical ? 0 : .5;
            if (!targetIsEnemy) return normal;
            if (removeDecline) return 1;
            if (reduceDecline) return unenhancedPhysical ? .5 : .75;
            return normal;
        }

        // The game compares equality with Ghost after applying reality masks.
        internal const int GhostDamageReality = 2;

        internal static bool GhostDamageApplies(DefenseProfile profile, DamageKind kind, GhostDamagePacket packet)
        {
            if (!profile.GhostDamageDefense) return false;
            int reality = kind == DamageKind.Physical ? profile.SpellPhysicalReality ?? packet.Reality : packet.Reality;
            if ((reality & GhostDamageReality) != 0 && packet.HasWeapon != false) return false;
            return GhostAffectsKind(kind);
        }

        internal static bool GhostAffectsKind(DamageKind kind)
        {
            switch (kind)
            {
                case DamageKind.Force: case DamageKind.Direct: case DamageKind.PositiveEnergy:
                case DamageKind.Holy: case DamageKind.Unholy: case DamageKind.Divine: case DamageKind.Unknown:
                    return false;
                default: return true;
            }
        }

        internal static double IncorporealSpellFactor(DefenseProfile profile, DamageKind kind, bool ghostDamage)
        {
            if (kind == DamageKind.Physical && profile.SpellPhysicalReality.HasValue)
                ghostDamage = profile.SpellPhysicalReality == GhostDamageReality;
            if (ghostDamage) return 1;
            if (kind == DamageKind.Physical) return profile.IncorporealPhysicalFactor;
            switch (kind)
            {
                case DamageKind.Fire: case DamageKind.Cold: case DamageKind.Electricity:
                case DamageKind.Acid: case DamageKind.Sonic: case DamageKind.Magic:
                    return profile.IncorporealEnergyFactor;
                default:
                    return 1;
            }
        }

        internal static double SpellDamageDecline(DefenseProfile profile, DamageKind kind, bool ghostDamage, GhostDamagePacket? packet)
        {
            double divisor = IncorporealSpellFactor(profile, kind, ghostDamage) * profile.DurabilityFor(kind);
            if (!packet.HasValue || !GhostDamageApplies(profile, kind, packet.Value)
                || profile.EnergyBypassSources.ContainsKey(kind)) return divisor;
            if (packet.Value.Precision || kind == DamageKind.Physical && profile.SpellPhysicalEnhancementTotal == 0) return 0;
            return Math.Min(divisor, .5 * profile.DurabilityFor(kind));
        }

        internal const int LiveDefenseOrderLimit = 256;

        internal static void AddEnergyResistance(DefenseProfile profile, DamageKind kind, int amount,
            int order = -1, int? remainingPool = null)
        {
            if (!profile.EnergySequenceSources.TryGetValue(kind, out var sequence))
                profile.EnergySequenceSources[kind] = sequence = new List<(int Order, int Remaining, int PerHit)>();
            sequence.Add((order, remainingPool ?? -1, amount));
            if (remainingPool.HasValue)
            {
                profile.HasConsumablePool = true;
                if (profile.EnergyPools.ContainsKey(kind)) profile.MultipleEnergyPools.Add(kind);
                profile.EnergyPools[kind] = (remainingPool.Value, amount);
                amount = Math.Min(amount, remainingPool.Value);
            }
            else
            {
                profile.ConstantEnergyResistance.TryGetValue(kind, out int previous);
                profile.ConstantEnergyResistance[kind] = Math.Max(previous, amount);
            }
            AddReduction(profile, kind, amount);
        }

        internal static void SetEnergyPoolOrder(DefenseProfile profile, bool knownSources, ISet<DamageKind> dependentKinds)
        {
            profile.OrderedEnergyPoolKinds.Clear();
            var pooled = profile.EnergySequenceSources.Where(pair => pair.Value.Any(source => source.Remaining > 0 && source.PerHit > 0)).ToArray();
            if (knownSources)
                foreach (var pair in pooled)
                    if (!dependentKinds.Contains(pair.Key) && pair.Value.All(source => source.Order >= 0) &&
                        pair.Value.Select(source => source.Order).Distinct().Count() == pair.Value.Count)
                        profile.OrderedEnergyPoolKinds.Add(pair.Key);
            profile.OrderedEnergySourcesKnown = knownSources && profile.EnergyBypassSources.Count == 0 &&
                pooled.All(pair => profile.OrderedEnergyPoolKinds.Contains(pair.Key));
        }

        internal static void AddEnergyImmunity(DefenseProfile profile, DamageKind kind)
            => profile.Immunities.Add(kind);

        public static void AddReduction(DefenseProfile profile, DamageKind kind, int value)
        {
            if (value < 0 || value > 1000000) throw new ArgumentOutOfRangeException("value");
            int existing; profile.Reduction.TryGetValue(kind, out existing);
            profile.Reduction[kind] = Math.Max(existing, value);
        }
        public static DamageComponentSnapshot[] ProjectPendingDamage(IReadOnlyList<DamageComponentSnapshot> original, int bonus)
            => ProjectWeaponDamage(original, bonus, 0);

        internal static DamageComponentSnapshot[] ProjectWeaponDamage(IReadOnlyList<DamageComponentSnapshot> original,
            int weaponStatsBonus, int firstComponentBonus)
        {
            var copy = original.ToArray();
            if (weaponStatsBonus != 0)
            {
                int index = PendingDamageComponentIndex(copy);
                if (index < 0) throw new NotSupportedException("예약 무기 피해를 적용할 물리 구성이 없습니다.");
                AddDamageBonus(copy, index, weaponStatsBonus);
            }
            if (firstComponentBonus != 0) AddDamageBonus(copy, 0, firstComponentBonus);
            return copy;
        }

        static void AddDamageBonus(DamageComponentSnapshot[] copy, int index, int bonus)
        {
            var part = copy[index];
            var term = part.ToTerm();
            term.Bonus = checked(term.Bonus + bonus);
            copy[index] = new DamageComponentSnapshot(term, part.BypassKnown, part.BypassTraits);
        }
        internal static int PendingDamageComponentIndex(IReadOnlyList<DamageComponentSnapshot> parts)
        {
            for (int index = 0; index < parts.Count; index++)
                if (parts[index].Kind == DamageKind.Physical) return index;
            return -1;
        }
        public static string DefenseStamp(DefenseProfile p)
        {
            return p == null ? "unavailable" : p.Complete + ":" + p.HasConsumablePool + ":" + p.UnavailableReason
                + ":" + p.PhysicalPool
                + ":" + p.IncorporealEnergyFactor + ":" + p.IncorporealPhysicalFactor + ":" + p.IncorporealUnenhancedWeaponFactor
                + ":" + p.PrimaryWeaponRealityMask + ":" + p.PrimaryWeaponEnhancementTotal + ":" + p.SpellPhysicalReality
                + ":physical-decline:" + p.PhysicalDecline + ":" + p.GeneralPhysicalDeclineFactor
                + ":hardness:" + string.Join(",", p.Hardness.OrderBy(x => x.Key))
                + ":object-durability:" + string.Join(",", p.ObjectDurability.OrderBy(x => x.Key))
                + ":critical-immunity:" + p.CriticalImmune + ":" + p.CriticalImmunityBypassed + ":"
                + p.CriticalDamageRule + ":" + p.WeaponCriticalThreats
                + ":ghost-damage:" + p.GhostDamageDefense + ":"
                + p.SpellPhysicalEnhancementTotal + ":" + p.GhostPrimaryWeaponReality
                + ":clustered-DR:" + p.ClusteredStamp
                + ":pool-approx:" + p.PoolApproximationAllowed
                + ":physical-sources:" + p.PhysicalSequenceStamp
                + ":energy-sources:" + p.EnergyPoolsComplete + ":" + p.EnergySequenceStamp
                + ":energy-bypass:" + string.Join(",", p.EnergyBypassSources.OrderBy(x => x.Key).Select(x => x.Key + "=" + x.Value))
                + ":" + string.Join(",", p.Reduction.OrderBy(x => x.Key).Select(x => x.Key + "=" + x.Value))
                + ":" + string.Join(",", p.Immunities.OrderBy(x => x));
        }
        public static DefenseProfile Copy(DefenseProfile source)
        {
            if (source == null) return null;
            var copy = new DefenseProfile { Complete = source.Complete, Source = source.Source,
                UnavailableReason = source.UnavailableReason, HasConsumablePool = source.HasConsumablePool,
                PhysicalPool = source.PhysicalPool, IncorporealEnergyFactor = source.IncorporealEnergyFactor,
                IncorporealPhysicalFactor = source.IncorporealPhysicalFactor,
                IncorporealUnenhancedWeaponFactor = source.IncorporealUnenhancedWeaponFactor,
                PrimaryWeaponRealityMask = source.PrimaryWeaponRealityMask,
                PrimaryWeaponEnhancementTotal = source.PrimaryWeaponEnhancementTotal, SpellPhysicalReality = source.SpellPhysicalReality,
                PhysicalDecline = source.PhysicalDecline, GeneralPhysicalDeclineFactor = source.GeneralPhysicalDeclineFactor, CriticalImmune = source.CriticalImmune,
                CriticalImmunityBypassed = source.CriticalImmunityBypassed, WeaponCriticalThreats = source.WeaponCriticalThreats,
                CriticalDamageRule = source.CriticalDamageRule,
                GhostDamageDefense = source.GhostDamageDefense, SpellPhysicalEnhancementTotal = source.SpellPhysicalEnhancementTotal,
                GhostPrimaryWeaponReality = source.GhostPrimaryWeaponReality,
                ClusteredStart = source.ClusteredStart, ClusteredWeapon = source.ClusteredWeapon,
                ClusteredCarry = source.ClusteredCarry, ClusteredSpent = source.ClusteredSpent,
                PoolApproximationAllowed = source.PoolApproximationAllowed, OrderedPhysicalSourcesKnown = source.OrderedPhysicalSourcesKnown,
                UniformPhysicalSources = source.UniformPhysicalSources,
                OrderedEnergySourcesKnown = source.OrderedEnergySourcesKnown, EnergyPoolsComplete = source.EnergyPoolsComplete };
            foreach (var p in source.Reduction) copy.Reduction.Add(p.Key, p.Value);
            foreach (var p in source.Hardness) copy.Hardness.Add(p.Key, p.Value);
            foreach (var p in source.ObjectDurability) copy.ObjectDurability.Add(p.Key, p.Value);
            foreach (var k in source.Immunities) copy.Immunities.Add(k);
            copy.PhysicalSequenceSources.AddRange(source.PhysicalSequenceSources);
            copy.OrderedEnergyPoolKinds.UnionWith(source.OrderedEnergyPoolKinds);
            foreach (var entry in source.EnergySequenceSources)
                copy.EnergySequenceSources[entry.Key] = new List<(int Order, int Remaining, int PerHit)>(entry.Value);
            foreach (var entry in source.EnergyPools) copy.EnergyPools[entry.Key] = entry.Value;
            foreach (var entry in source.EnergyBypassSources) copy.EnergyBypassSources[entry.Key] = entry.Value;
            foreach (var entry in source.ConstantEnergyResistance) copy.ConstantEnergyResistance[entry.Key] = entry.Value;
            foreach (var kind in source.MultipleEnergyPools) copy.MultipleEnergyPools.Add(kind);
            return copy;
        }
    }
}
