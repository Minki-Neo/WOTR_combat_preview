using System;
using System.Collections.Generic;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using HarmonyLib;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.EntitySystem.Stats;
using Kingmaker.Items;
using Kingmaker.Blueprints.Items.Weapons;
using Kingmaker.PubSubSystem;
using Kingmaker.RuleSystem;
using Kingmaker.RuleSystem.Rules;
using Kingmaker.Enums.Damage;
using Kingmaker.UnitLogic.Parts;
using Kingmaker.Utility;

namespace CombatPreview
{
    internal static class BetaIdentity
    {
        sealed class Token { internal string Id; }
        static readonly ConditionalWeakTable<object, Token> ids = new ConditionalWeakTable<object, Token>();
        static long next;
        internal static string Id(object value)
        { return value == null ? "none" : ids.GetValue(value, v => new Token { Id = Interlocked.Increment(ref next).ToString(CultureInfo.InvariantCulture) }).Id; }
    }
    internal static partial class BetaReader
    {
        internal const string KnownMvid = "90a9869c-2792-4c7b-bfb7-5a8b33da7c82";
        internal static bool Supported { get { return typeof(RuleAttackRoll).Module.ModuleVersionId.ToString() == KnownMvid; } }
        static int Cached(ModifiableValue value)
        {
            if (value == null) throw new NotSupportedException("저장된 능력치가 없습니다.");
            return CombatFields.CachedStat(value) ?? throw new NotSupportedException("능력치 필드 구성이 다릅니다.");
        }
        static string Number(int value) { return value.ToString(CultureInfo.InvariantCulture); }
        internal static bool ReadHealth(UnitEntityData target, out long current, out int maximum, out int temporary)
        {
            current = maximum = temporary = 0;
            try
            {
                if (!Supported || target?.Stats == null) return false;
                maximum = Cached(target.Stats.HitPoints);
                if (maximum <= 0) return false;
                current = Math.Max(0L, (long)maximum - target.Damage);
                temporary = Cached(target.Stats.TemporaryHitPoints);
                return true;
            }
            catch (Exception) { current = maximum = temporary = 0; return false; }
        }
        static int Ability(UnitEntityData unit, string stat)
        {
            switch (stat)
            {
                case "Strength": return Cached(unit.Stats.Strength);
                case "Dexterity": return Cached(unit.Stats.Dexterity);
                case "Constitution": return Cached(unit.Stats.Constitution);
                case "Intelligence": return Cached(unit.Stats.Intelligence);
                case "Wisdom": return Cached(unit.Stats.Wisdom);
                case "Charisma": return Cached(unit.Stats.Charisma);
                default: throw new NotSupportedException("명중 능력치를 판독할 수 없습니다.");
            }
        }
        internal static int AbilityModifier(UnitEntityData unit, string stat) { return (int)Math.Floor((Ability(unit, stat) - 10) / 2.0); }
        internal static ItemEntityWeapon Secondary(UnitEntityData unit) { return SlotWeapon(unit?.Body?.SecondaryHand); }
        static string State(UnitEntityData unit)
        {
            string cached;
            if (ScopedReadMemo<UnitEntityData, string>.TryGet(unit, out cached)) return cached;
            var p = unit.Position;
            var result = string.Join(",", new[] { p.x.ToString("R", CultureInfo.InvariantCulture), p.y.ToString("R", CultureInfo.InvariantCulture),
                p.z.ToString("R", CultureInfo.InvariantCulture), Number(unit.Damage),
                "size:" + unit.State.Size,
                "extra-enhancement:" + unit.State.Features.FakeEnhancement.Value + ":" + unit.State.Features.AdvancedFakeEnhancement.Value,
                "level:" + unit.Progression.CharacterLevel + ":" + unit.Progression.MythicLevel,
                "engagers:" + string.Join(";", unit.CombatState.EngagedBy.Select(BetaIdentity.Id).OrderBy(id => id)),
                string.Join(";", unit.Facts.List.Select(f => CombatFields.FactStamp(f)).OrderBy(s => s).ToArray()) });
            ScopedReadMemo<UnitEntityData, string>.Put(unit, result);
            return result;
        }
        internal static ItemEntityWeapon Primary(UnitEntityData unit)
        {
            // Do not call MaybeWeapon/EmptyHandWeapon (unarmed creation) or
            // EntityRef.Entity (proxy cache refresh). Read the existing slot's
            // cached reference/proxy only; unavailable data stays unavailable.
            var slot = unit?.Body?.PrimaryHand;
            var item = SlotWeapon(slot);
            if (item != null) return item;
            // Existing natural/empty-hand item only. Never create or initialize it.
            return unit?.Body == null ? null : CombatFields.Field(unit.Body.GetType(), "m_EmptyHandWeapon")?.GetValue(unit.Body) as ItemEntityWeapon;
        }
        internal static ItemEntity SlotItem(object slot) => ReadSlotItem(slot, false, out _);

        internal static ItemEntity SlotItemForWeaponRule(object slot, out bool complete)
            => ReadSlotItem(slot, true, out complete);

        static ItemEntity ReadSlotItem(object slot, bool forWeaponRule, out bool complete)
        {
            complete = slot != null;
            if (slot == null) return null;
            if (CombatFields.Bool(slot, "m_IsItemFake"))
                return forWeaponRule ? CombatFields.Read(slot, "m_FakeItem") as ItemEntity : null;
            var reference = CombatFields.Read(slot, "m_ItemRef");
            var proxy = CombatFields.Read(reference, "m_Proxy");
            if (forWeaponRule && (proxy == null || CombatFields.Bool(proxy, "<IsDisposed>k__BackingField"))
                && CombatFields.Read(reference, "Id") is string entityId && entityId.Length > 0)
            {
                proxy = ExistingEntityProxy(entityId, out bool registryKnown);
                if (registryKnown && proxy == null) return null;
            }
            var item = CombatFields.Read(proxy, "<Entity>k__BackingField") as ItemEntity;
            if (forWeaponRule && (CombatFields.Bool(proxy, "<IsDisposed>k__BackingField") || proxy == null && item == null &&
                CombatFields.Read(reference, "Id") is string id && id.Length != 0))
            {
                complete = false;
                return null;
            }
            if (CombatFields.Bool(item, "<RemoveFromSlotInProgress>k__BackingField")) return null;
            return item;
        }
        internal static object ExistingEntityProxy(string id, out bool known)
        {
            known = false;
            var instanceProxy = CombatFields.Field(typeof(Kingmaker.EntitySystem.EntityService), "s_InstanceProxy")?.GetValue(null);
            var service = instanceProxy?.GetType().GetProperty("Instance")?.GetValue(instanceProxy, null);
            if (!(CombatFields.Read(service, "m_Entities") is IDictionary entities)) return null;
            var sync = CombatFields.Read(service, "m_EntitiesLock");
            if (sync == null) return null;
            lock (sync)
            {
                known = true;
                return entities.Contains(id) ? entities[id] : null;
            }
        }
        static ItemEntityWeapon SlotWeapon(object slot) { return SlotItem(slot) as ItemEntityWeapon; }
        static UnitEntityData PartEntity(object partReference)
        {
            if (partReference == null) return null;
            var reference = CombatFields.Field(partReference.GetType(), "m_Ref")?.GetValue(partReference);
            var proxy = reference == null ? null : CombatFields.Field(reference.GetType(), "m_Proxy")?.GetValue(reference);
            return proxy == null ? null : CombatFields.Field(proxy.GetType(), "<Entity>k__BackingField")?.GetValue(proxy) as UnitEntityData;
        }
        internal static UnitEntityData Mount(UnitEntityData rider)
        {
            var part = rider?.Get<UnitPartRider>();
            var mount = part == null ? null : PartEntity(CombatFields.Field(part.GetType(), "m_SaddledUnitRef")?.GetValue(part));
            var saddled = mount?.Get<UnitPartSaddled>();
            var back = saddled == null ? null : PartEntity(CombatFields.Field(saddled.GetType(), "m_RiderRef")?.GetValue(saddled));
            return back == rider && mount != null && !mount.Descriptor.State.IsDead ? mount : null;
        }
        internal static UnitEntityData Rider(UnitEntityData mount)
        {
            var part = mount?.Get<UnitPartSaddled>();
            var rider = part == null ? null : PartEntity(CombatFields.Field(part.GetType(), "m_RiderRef")?.GetValue(part));
            return rider != null && Mount(rider) == mount && !rider.Descriptor.State.IsDead ? rider : null;
        }
        internal static IEnumerable<ItemEntityWeapon> Weapons(UnitEntityData unit, bool full)
        {
            var primary = Primary(unit);
            if (primary != null) yield return primary;
            if (!full || unit?.Body == null) yield break;
            var secondary = SlotWeapon(unit.Body.SecondaryHand);
            if (secondary != null && secondary != primary && LoadedNatural(secondary)) yield return secondary;
            bool poly = CombatFields.Field(unit.Body.GetType(), "<IsPolymorphed>k__BackingField")?.GetValue(unit.Body) as bool? == true;
            var limbs = CombatFields.Field(unit.Body.GetType(), poly ? "m_PolymorphAdditionalLimbs" : "m_AdditionalLimbs")?.GetValue(unit.Body) as IList;
            if (limbs == null || limbs.Count > 16) yield break;
            var seen = new HashSet<ItemEntityWeapon> { primary, secondary };
            foreach (var limb in limbs)
            {
                var weapon = SlotWeapon(limb);
                if (weapon != null && seen.Add(weapon) && LoadedNatural(weapon)) yield return weapon;
            }
        }
        static bool LoadedNatural(ItemEntityWeapon weapon)
        {
            return WeaponTypeReady(weapon) && weapon.Blueprint.IsNatural;
        }
        internal static bool WeaponTypeReady(ItemEntityWeapon weapon)
        {
            var bp = weapon.Blueprint;
            var reference = CombatFields.Field(bp.GetType(), "m_Type")?.GetValue(bp);
            return reference != null && CombatFields.Field(reference.GetType(), "<Cached>k__BackingField")?.GetValue(reference) != null;
        }
        internal static string EquipmentStamp(UnitEntityData actor)
        {
            var primary = Primary(actor); var secondary = Secondary(actor);
            var equipped = EquippedEffectIndex.Read(actor);
            return BetaIdentity.Id(primary) + ":" + BetaIdentity.Id(secondary) + ":" + CombatFields.Read(actor.Body?.CurrentHandsEquipmentSet, "m_GripType")
                + ":" + string.Join(";", primary == null ? new string[0] : ActiveCombatReader.Enchantments(primary).Select(CombatFields.FactStamp))
                + ":" + string.Join(";", secondary == null ? new string[0] : ActiveCombatReader.Enchantments(secondary).Select(CombatFields.FactStamp))
                + "|equipped:" + equipped.Stamp + "|hands:" + equipped.Hands(actor).Stamp;
        }
        internal static string NativeStamp(UnitEntityData actor, ItemEntityWeapon weapon)
        {
            return CountStamp(actor, weapon) + "|" + Cached(actor.Stats.Strength) + ":" + Cached(actor.Stats.Dexterity) + ":" + Cached(actor.Stats.Wisdom)
                + ":" + Cached(actor.Stats.Intelligence) + ":" + Cached(actor.Stats.Charisma) + ":" + Cached(actor.Stats.Constitution)
                + ":" + Cached(actor.Stats.AdditionalAttackBonus) + "|damage:" + WeaponGroupDamageReader.DamageStat(actor).Stamp;
        }
        internal static string CountStamp(UnitEntityData actor, ItemEntityWeapon weapon)
        {
            return BetaIdentity.Id(actor) + ":" + BetaIdentity.Id(weapon) + ":" + BetaIdentity.Id(Game.Instance?.TurnBasedCombatController?.CurrentTurn)
                + ":" + FullMode(actor) + ":" + Cached(actor.Stats.BaseAttackBonus) + "|" + State(actor) + "|" + EquipmentStamp(actor);
        }
        internal static string PairStamp(UnitEntityData unit, UnitEntityData target)
        {
            var turn = Game.Instance?.TurnBasedCombatController?.CurrentTurn;
            var favored = FavoredEnemyReader.Read(unit, target);
            return BetaIdentity.Id(unit) + ":" + BetaIdentity.Id(target) + ":" + BetaIdentity.Id(turn) + ":" + FullMode(unit) + "|" + State(unit) + "|" + State(target)
                // AB/AC rules can temporarily scope extra AB/AC modifiers. Their
                // completed result must survive that scope's cleanup. This is a
                // LIMITED context key, not a complete stat/condition revision.
                + "|" + Cached(unit.Stats.BaseAttackBonus)
                + ":" + Cached(unit.Stats.Strength) + ":" + Cached(unit.Stats.Dexterity) + ":" + Cached(unit.Stats.Wisdom)
                + ":" + Cached(unit.Stats.Intelligence) + ":" + Cached(unit.Stats.Charisma) + ":" + Cached(unit.Stats.Constitution)
                + "|damage:" + WeaponGroupDamageReader.DamageStat(unit).Stamp + "|favored:" + favored.Attack + ":" + favored.Damage
                + "|" + EquipmentStamp(unit);
        }
        internal static bool FullMode(UnitEntityData actor)
        {
            var state = ActionState(actor);
            var activeTurn = Game.Instance?.TurnBasedCombatController?.CurrentTurn;
            if (state?.IsSurprise == true || CombatFields.Bool(activeTurn, "m_ActingInSurpriseRound")) return false;
            if (state?.Standard?.AttackActivityStateCurrent == Kingmaker.TurnBasedMode.Controllers.CombatAction.ActivityState.Available
                && state?.Move?.AttackActivityStateCurrent != Kingmaker.TurnBasedMode.Controllers.CombatAction.ActivityState.Available) return false;
            if (state != null && state.IsAttack())
            {
                var action = state.Standard?.AttackActivityStatePredicted == Kingmaker.TurnBasedMode.Controllers.CombatAction.ActivityState.WillBeUsed ? state.Standard : state.Move;
                if (CombatFields.Read(action, "<Type>k__BackingField")?.ToString() == "SingleAttack") return false;
                if ((CombatFields.Read(state.Move, "PredictedMoveDistance") as float?) > .01f
                    || (CombatFields.Read(state.Standard, "PredictedMoveDistance") as float?) > .01f) return false;
            }
            if (actor != null && !actor.IsDirectlyControllable) return true;
            var turn = Game.Instance?.TurnBasedCombatController?.CurrentTurn;
            var selected = TurnBased.Controllers.CombatController.SelectedUnit;
            if (actor != selected && Rider(actor) == null) return true;
            string field = actor == selected ? "m_AttackMode" : "m_MountAttackMode";
            var mode = turn == null ? null : CombatFields.Field(turn.GetType(), field)?.GetValue(turn);
            return mode != null && Convert.ToInt32(mode, CultureInfo.InvariantCulture) == 1;
        }
        internal static Kingmaker.TurnBasedMode.ActionsState ActionState(UnitEntityData actor)
        {
            var turn = Game.Instance?.TurnBasedCombatController?.CurrentTurn;
            return turn == null ? null : CombatFields.Field(turn.GetType(), Rider(actor) == null ? "m_RiderActionState" : "m_MountActionState")?.GetValue(turn)
                as Kingmaker.TurnBasedMode.ActionsState;
        }
        internal static BetaSnapshot BasicDisplay(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon, string reason, FullAttackReader.Group planned = null)
        {
            int Stat(Func<int?> read, int fallback) { try { return read() ?? fallback; } catch (Exception) { return fallback; } }
            int bab = Math.Max(0, Math.Min(100, Stat(() => CombatFields.CachedStat(actor.Stats.BaseAttackBonus), 0)));
            int strength = Stat(() => CombatFields.CachedStat(actor.Stats.Strength), 10);
            int dex = Stat(() => CombatFields.CachedStat(actor.Stats.Dexterity), 10);
            int ac = Stat(() => CombatFields.CachedStat(target.Stats.AC), 10);
            int rolls = 1, sides = 3; bool ranged = false, readDice = false;
            if (weapon != null)
            {
                try { if (!WeaponTypeReady(weapon)) throw new NotSupportedException(); var dice = weapon.Blueprint.BaseDamage; ranged = weapon.Blueprint.IsRanged;
                    rolls = Math.Max(0, Math.Min(100, dice.Rolls)); sides = Math.Max(1, Math.Min(100, dice.Dice.Sides())); readDice = true; }
                catch (Exception) { }
            }
            int ability = (int)Math.Floor(((ranged ? dex : strength) - 10) / 2.0);
            int ab = bab + Stat(() => CombatFields.CachedStat(actor.Stats.AdditionalAttackBonus), 0);
            int bonus = ranged ? 0 : (int)Math.Floor((strength - 10) / 2.0);
            using var audit = EffectAudit.Begin(actor, target, weapon, "weaponFallback");
            EffectAudit.Skip(null, null, "weaponFallback", "BasicDisplay", "partial");
            var notes = new List<string> { reason, readDice ? "기본 무기 주사위 · 단일 공격 추정" : "무기 미확인 · 단일 1d3 공격 가정" };
            var damageTrace = EffectAudit.TraceSources && readDice ? new WeaponDamageTrace(0, "basic-weapon-estimate") : null;
            DefenseProfile defense = null;
            List<string> defenseNotes = null;
            WeaponTraits fallbackTraits = null;
            if (readDice)
            {
                bool twoHands = Stat(() => TwoHandedGrip(actor, weapon) ? 1 : 0, 0) == 1;
                foreach (var entry in ActiveEffectIndex.Read(actor))
                {
                    if (!entry.IsSubscribedOnEventBus) continue;
                    if (TwoWeaponAttackReader.TryRead(actor, weapon, planned != null, entry.Fact, entry.SourceBlueprintComponent, out int penalty))
                        ab += penalty;
                    else AttackAbilityReader.TryApply(actor, weapon, entry.Fact, entry.SourceBlueprintComponent, ref ability, null);
                }
                ab += Stat(() => AttackEffectReader.Active(actor, target, weapon.Blueprint.Category.ToString(), ranged, false, null), 0);
                ab += Stat(() =>
                {
                    var modifiers = new List<ProjectedModifier>();
                    WeaponGroupAttackReader.Append(actor, weapon.Blueprint.FighterGroup, modifiers);
                    return RuleBonusMath.Sum(modifiers);
                }, 0);
                var favored = FavoredEnemyReader.Read(actor, target);
                favored.Report(notes, damage: true);
                ab += favored.Attack;
                int targetDamage = favored.Damage;
                try { targetDamage = checked(targetDamage + SpellBonusReader.TargetBonus(actor, target, notes, true, allowPartial: true).GetValueOrDefault()); }
                catch (Exception) { EffectAudit.Skip(null, null, "targetDamage", "FallbackDamageStageFailed", "readFailed"); }
                targetDamage = checked(targetDamage + TargetCombatReader.TargetFactDamage(actor, target, notes));
                ab += Stat(() => TargetCombatReader.Attack(actor, target, weapon, ranged, notes), 0);
                bonus = WeaponDamageProjection.Read(actor, target, weapon, bab, 0, twoHands, targetDamage, notes, fallbackAbility: bonus, trace: damageTrace);
            }
            else bonus += Stat(() => CombatFields.CachedStat(actor.Stats.AdditionalDamage), 0);
            if (readDice)
            {
                try
                {
                    fallbackTraits = ActiveCombatReader.Traits(weapon, actor);
                    TargetCombatReader.ProjectEnhancement(actor, target, weapon, fallbackTraits, true);
                    defense = AutomaticDefenseReader.ReadWeapon(actor, target, weapon, fallbackTraits, out defenseNotes);
                }
                catch (Exception) { EffectAudit.Skip(null, null, "defense", "BasicWeaponDefense", "readFailed"); }
            }
            ab += ability;
            string signature = string.Join("/", BetaIdentity.Id(actor), BetaIdentity.Id(target), BetaIdentity.Id(weapon), ab, ac, rolls, sides, bonus, reason,
                SupportedCombatRules.DefenseStamp(defense));
            var input = new BetaInput(BetaIdentity.Id(actor), BetaIdentity.Id(target), BetaIdentity.Id(weapon), "basic", signature,
                bab, ab, ac, rolls, sides, bonus, 20, 2, planned != null, true, false, source: "basic-display",
                components: readDice ? new[] { BaseWeaponComponent(weapon, rolls, sides, bonus) }
                    .Concat((IEnumerable<DamageComponentSnapshot>)fallbackTraits?.EnergyDice ?? Array.Empty<DamageComponentSnapshot>()) : null,
                defense: defense, defenseNotes: defenseNotes, modifierNotes: notes).WithDamageTrace(damageTrace);
            if (planned != null) input = input.WithPlannedAttacks(planned.Penalties, planned.Positions, planned.Partial, planned.TotalGroups, planned.OpeningKnown);
            var display = BetaModel.ForDisplay(BetaModel.Build(input.WithFortification(CriticalConfirmationReader.Fortification(target)), signature));
            display.RuleCoverage = audit.Summary();
            return display;
        }

        static DamageComponentSnapshot BaseWeaponComponent(ItemEntityWeapon weapon, int rolls, int sides, int bonus)
        {
            var description = weapon.Blueprint.DamageType;
            var term = new DamageTerm(rolls, sides, bonus, true) { Kind = DamageKind.Physical, PrimaryWeaponDamage = true,
                Reality = (int?)description?.Common?.Reality ?? 0, EnhancementTotal = description?.Physical?.EnhancementTotal,
                Precision = description?.Common?.Precision == true };
            return new DamageComponentSnapshot(term, false, null);
        }

        internal static (int Bab, int Extra, int Armor, bool TwoHands, WeaponTraits Traits, CombatModifiers Modifiers,
            FavoredEnemyReader.Projection Favored) ReadWeaponAttack(UnitEntityData unit, UnitEntityData target,
                ItemEntityWeapon weapon, bool full, SpellAttackDelivery armorType, string forcedAttribute = null,
                bool includeDamageSources = false)
        {
            var bp = weapon.Blueprint;
            string stat = forcedAttribute ?? bp.AttackBonusStat.ToString();
            if (stat == "Unknown") stat = bp.IsRanged ? "Dexterity" : "Strength";
            int ability = AbilityModifier(unit, stat);
            int bab = Cached(unit.Stats.BaseAttackBonus), extra = Cached(unit.Stats.AdditionalAttackBonus);
            bool twoHands = TwoHandedGrip(unit, weapon);
            var traits = ActiveCombatReader.Traits(weapon, unit);
            TargetCombatReader.ProjectEnhancement(unit, target, weapon, traits, true);
            var modifiers = ActiveCombatReader.Read(unit, target, weapon, bab, full, twoHands, ability, traits,
                forcedAttribute != null);
            var favored = FavoredEnemyReader.Read(unit, target);
            favored.Report(modifiers.Notes, damage: includeDamageSources);
            extra += modifiers.Attack + TargetCombatReader.Attack(unit, target, weapon, bp.IsRanged, modifiers.Notes)
                + favored.Attack;
            int armor = TargetCombatReader.Armor(unit, target, armorType.Ranged, armorType.Touch, modifiers.Notes, weapon);
            return (bab, extra, armor, twoHands, traits, modifiers, favored);
        }

        internal static BetaInput Capture(UnitEntityData unit, UnitEntityData target, bool full, ItemEntityWeapon selectedWeapon = null)
        {
            if (!Supported) throw new NotSupportedException("이 게임 DLL은 읽기 전용 베타 판독이 검증되지 않았습니다.");
            var weapon = selectedWeapon ?? Primary(unit);
            if (unit == null || target == null || weapon == null) throw new NotSupportedException("장착된 주무기가 필요합니다.");
            var bp = weapon.Blueprint;
            var typeReference = CombatFields.Field(bp.GetType(), "m_Type")?.GetValue(bp);
            if (typeReference == null || CombatFields.Field(typeReference.GetType(), "<Cached>k__BackingField")?.GetValue(typeReference) == null)
                throw new NotSupportedException("무기 종류 데이터가 아직 로드되지 않았습니다. 게임의 장비 화면을 연 뒤 다시 확인하세요.");
            var turn = Game.Instance?.TurnBasedCombatController?.CurrentTurn;
            if (turn == null) throw new NotSupportedException("턴제 전투에서 사용할 수 있습니다.");
            var (bab, extra, ac, twoHands, traits, modifiers, favored) =
                ReadWeaponAttack(unit, target, weapon, full, new SpellAttackDelivery(bp.AttackType), includeDamageSources: true);
            int ability = modifiers.Ability;
            int? versusTarget = SpellBonusReader.TargetBonus(unit, target, modifiers.Notes, true, allowPartial: true);
            var damageTrace = EffectAudit.TraceSources ? new WeaponDamageTrace(0, "independent-weapon-estimate") : null;
            int bonus = WeaponDamageProjection.Read(unit, target, weapon, bab, modifiers.Damage, twoHands,
                checked(versusTarget.GetValueOrDefault() + favored.Damage + TargetCombatReader.TargetFactDamage(unit, target, modifiers.Notes)), modifiers.Notes, trace: damageTrace);
            List<string> defenseNotes;
            var defense = AutomaticDefenseReader.ReadWeapon(unit, target, weapon, traits, out defenseNotes);
            modifiers.Notes.AddRange(traits.Notes);
            string countSource; List<string> countReasons;
            var pattern = ActiveExtraAttackPattern(unit, weapon, bab, full, out countSource, out countReasons);
            var observedPattern = BetaRuntime.ReadAttackPattern(unit, weapon);
            if (full && observedPattern != null)
            { pattern = observedPattern; countSource = "observed-attack-count-rule"; }
            var dice = WeaponFallbackReader.Dice(unit, weapon, modifiers.Notes);
            int rolls = dice.Rolls, sides = rolls == 0 ? 1 : dice.Dice.Sides();
            bool known = versusTarget.HasValue && bp.DamageType != null && bp.DamageType.Type.ToString() == "Physical";
            bool defensePart = target.Get<UnitPartDamageReduction>() != null;
            string actor = BetaIdentity.Id(unit), victim = BetaIdentity.Id(target), item = BetaIdentity.Id(weapon), turnId = BetaIdentity.Id(turn);
            string actorState = State(unit), targetState = State(target), actionPlanState = AttackPlan(unit, target).Input.Stamp;
            string values = string.Join("|", new[] { actor, victim, item, turnId, full.ToString(), Number(bab), Number(ability), Number(extra),
                Number(ac), Number(rolls), Number(sides), Number(bonus), Number(bp.CriticalRollEdge), Number(bp.CriticalModifier.IntValue()),
                actorState, targetState, actionPlanState, defensePart.ToString(), twoHands.ToString(), string.Join(",", pattern),
                string.Join(";", modifiers.Notes), string.Join(";", defenseNotes), SupportedCombatRules.DefenseStamp(defense),
                string.Join(";", traits.EnergyDice.Select(part => part.FormulaStamp)) });
            string signature;
            using (var sha = SHA256.Create()) signature = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(values))).Replace("-", "");
            return new BetaInput(actor, victim, item, turnId, signature, bab, checked(bab + ability + extra), ac,
                rolls, sides, bonus, bp.CriticalRollEdge, bp.CriticalModifier.IntValue(), full, known, defensePart,
                components: new[] { BaseWeaponComponent(weapon, rolls, sides, bonus) }.Concat(traits.EnergyDice),
                naturalWeapon: bp.IsNatural, attackPenalties: pattern, attackCountSource: countSource, attackCountReasons: countReasons,
                grip: bp.IsRanged ? "ranged" : twoHands ? "two-handed" : "one-handed/basic-natural",
                defense: defense, modifierNotes: modifiers.Notes, defenseNotes: defenseNotes, pendingAttack: modifiers.PendingAttack, pendingDamage: modifiers.PendingDamage,
                actorState: actorState, targetState: targetState, actionPlanState: actionPlanState).WithDamageTrace(damageTrace);
        }
    }
    internal static class BetaRuntime
    {
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static readonly BetaTracker tracker = new BetaTracker();
        static readonly ObservedPreviewCache observed = new ObservedPreviewCache();
        static bool observedFaulted;
        static readonly Dictionary<string, BetaSnapshot> built = new Dictionary<string, BetaSnapshot>();
        static readonly CompletedRuleCache ruleValues = new CompletedRuleCache();
        static readonly NativeCombatValueCache nativeWeapons = new NativeCombatValueCache();
        static readonly Dictionary<string, BetaInput> ruleWeapons = new Dictionary<string, BetaInput>();
        static readonly Dictionary<string, WeaponTraits> ruleTraits = new Dictionary<string, WeaponTraits>();
        internal static string NativeCacheStatus { get; private set; }
        internal static long ObservedCounts;
        internal static long ObservedAB, ObservedAC, ObservedBaseAB, ObservedWeaponStats;
        static long sequence;
        static int mainThread;
        internal static string Alert;
        static long alertUntil, lastAlert = -10000;
        internal static long DifferenceCount;
        internal static bool Enabled { get { return Main.Settings != null && Main.Settings.Enabled && Main.Settings.ShowOnHover && Compatibility.CanPreview; } }
        internal static void Initialize() { mainThread = Thread.CurrentThread.ManagedThreadId; }
        internal static BetaSnapshot Capture(UnitEntityData actor, UnitEntityData target, bool full, ItemEntityWeapon weapon = null,
            FullAttackReader.Group planned = null, string partialPlan = null)
        {
            using var energy = ScopedReadMemo<UnitEntityData, EnergyBypassReader>.Begin();
            using var audit = EffectAudit.Begin(actor, target, weapon, "weapon", shareIndex: true);
            if (partialPlan != null) EffectAudit.Skip(null, null, "full-attack-order", partialPlan, "partial");
            var input = CaptureInput(actor, target, full, weapon, planned);
            string key = input.Actor + "|" + input.Target + "|" + input.Weapon;
            BetaSnapshot snapshot;
            if (!built.TryGetValue(key, out snapshot) || snapshot.Input.Signature != input.Signature ||
                snapshot.Input.DamageTrace?.Stamp != input.DamageTrace?.Stamp)
            {
                if (built.Count > 32) built.Clear();
                using (PreviewPerformance.Measure("weapon-model-build"))
                    snapshot = BetaModel.Build(input, "beta-" + (++sequence).ToString(CultureInfo.InvariantCulture));
                built[key] = snapshot;
            }
            snapshot.RuleCoverage = audit.Summary();
            OverlayReference.Bind(snapshot, actor, target);
            return snapshot;
        }
        internal static BetaInput CaptureInput(UnitEntityData actor, UnitEntityData target, bool full, ItemEntityWeapon weapon = null,
            FullAttackReader.Group planned = null)
        {
            using (ScopedReadMemo<UnitEntityData, string>.BeginShared())
            using (ScopedReadMemo<UnitEntityData, ActiveD20Reader.PartyRollSources>.BeginShared())
            using (ScopedReadMemo<UnitEntityData, EquippedEffectIndex>.BeginShared())
            using (ScopedReadMemo<UnitEntityData, WeaponGroupDamageReader.StatSnapshot>.BeginShared())
            using (ScopedReadMemo<(UnitEntityData, UnitEntityData), FavoredEnemyReader.Projection>.BeginShared())
            using (PreviewPerformance.Measure("capture-input"))
            {
                var input = CaptureInputCore(actor, target, full, weapon);
                if (planned != null) input = input.WithPlannedAttacks(planned.Penalties, planned.Positions, planned.Partial, planned.TotalGroups, planned.OpeningKnown);
                var selected = weapon ?? BetaReader.Primary(actor);
                input = input.WithWeaponScope(selected.Blueprint.IsUnarmed, selected.Blueprint.Double);
                var conditionalDamage = new List<string>();
                var prepared = new List<DamageComponentSnapshot>();
                FirstHitMark mark;
                using (PreviewPerformance.Measure("weapon-additional-damage"))
                    mark = TargetCombatReader.AdditionalWeaponDamage(actor, target, selected, full, input.OpeningAttackKnown, conditionalDamage, prepared);
                var convertedDamage = WeaponDamageConversion.Read(actor, target, conditionalDamage);
                bool automaticConfirmation = CriticalConfirmationReader.Automatic(actor, target, selected.Blueprint, selected, out int masteryMultiplier);
                input = input.WithFortification(CriticalConfirmationReader.Fortification(target))
                    .WithAutomaticConfirmation(automaticConfirmation, input.Source.StartsWith("observed-") ? 0 : masteryMultiplier)
                    .WithConfirmation(CriticalConfirmationReader.Read(actor, selected.Blueprint, selected))
                    .WithConfirmationArmor(CriticalConfirmationReader.ArmorDelta(actor, target))
                    .WithMark(mark)
                    .WithPreparedDamage(prepared)
                    .WithDamageConversion(convertedDamage);
                var miss = AttackConcealment.MissChance(actor, target, selected);
                int images = AttackConcealment.MirrorImages(actor, target);
                bool alwaysChance = GameRules.AlwaysChance(actor);
                input = input.WithConcealment(miss, input.Signature + "|concealment:" + miss?.ToString(CultureInfo.InvariantCulture)
                    + "|images:" + images + "|alwaysChance:" + alwaysChance, images, alwaysChance);
                if (full && actor.State.Features.Manyshot && !actor.State.Features.SuppressedManyshot
                    && selected.Blueprint.FighterGroup.Contains(WeaponFighterGroup.Bows) && selected.WeaponVisualParameters?.Projectiles?.Length == 1)
                {
                    bool bowOpensAttack = planned == null ? selected == BetaReader.Primary(actor)
                        : planned.OpeningKnown && planned.Positions[0] == 0;
                    if (bowOpensAttack) input = input.WithManyshot();
                    else if (planned != null && !planned.OpeningKnown)
                        EffectAudit.Skip(null, null, "full-attack-order", "ManyshotOpeningAttackUnavailable", "partial");
                }
                input = TargetCombatReader.AddOutgoingWeaponDamage(actor, target, input, conditionalDamage)
                    .WithConditionalDamageSources(conditionalDamage);
                var rolls = ActiveD20Reader.Read(actor, target, "attack");
                return rolls.Modifiers.Count == 0 && !rolls.ReplaceOneWithMax && rolls.AfterRoll.Count == 0 && rolls.Complete ? input : input.WithRollModel(rolls, DamageTrace.Json(rolls.Data()));
            }
        }
        static BetaInput CaptureInputCore(UnitEntityData actor, UnitEntityData target, bool full, ItemEntityWeapon weapon)
        {
            var input = BetaReader.Capture(actor, target, full, weapon);
            bool observe = Main.Settings.UseObservedPreview;
            var equipment = EquippedEffectIndex.Read(actor);
            var hands = equipment.Hands(actor);
            bool equipmentComplete = equipment.Complete;
            if (!full && hands.HasDistinctSecondary && hands.UsesTwoWeapons() != false)
            {
                NativeCacheStatus = "SingleAttackDualWeaponContext";
                return input;
            }
            NativeCacheStatus = !observe ? "Disabled" : equipmentComplete ? "TargetRulesSelected" : "IncompleteEquipment";
            if (observe && equipmentComplete)
            {
                var selected = weapon ?? BetaReader.Primary(actor);
                string pair = BetaReader.PairStamp(actor, target);
                string key = pair + "|weapon:" + input.Weapon;
                int? ab = ruleValues.Read(key, clock.ElapsedMilliseconds);
                int? ac = ruleValues.Read(key + "|AC:" + selected.Blueprint.AttackType, clock.ElapsedMilliseconds);
                BetaInput native;
                if (ab.HasValue && ruleWeapons.TryGetValue(key, out native) && native.FullAttack == full)
                {
                    WeaponTraits traits; ruleTraits.TryGetValue(key, out traits);
                    List<string> defenseNotes;
                    var defense = AutomaticDefenseReader.ReadWeapon(actor, target, selected, traits ?? ActiveCombatReader.Traits(selected, actor), out defenseNotes);
                    var damage = native.DamageKnown ? native : input;
                    if (native.DamageKnown) WeaponDamageProjection.UseCompletedWeaponStats();
                    var completed = new BetaInput(input.Actor, input.Target, input.Weapon, input.Turn,
                        input.Signature + "|defense:" + SupportedCombatRules.DefenseStamp(defense) + "|rules:" + ab.Value + ":" + ac + ":" + native.Signature,
                        input.BAB, ab.Value, ac ?? input.AC, damage.Rolls, damage.Sides, damage.Bonus, native.CriticalEdge, native.Multiplier,
                        full, damage.DamageKnown, input.DefensePartPresent, damage.Components, ac.HasValue ? "observed-completed-rules" : "observed-target-attack/estimated-ac", input.NaturalWeapon,
                        input.AttackPenalties, input.AttackCountSource, input.AttackCountReasons, input.Grip, defense, native.ModifierNotes, defenseNotes, native.PendingAttack, native.PendingDamage,
                actorState: input.ActorState, targetState: input.TargetState, actionPlanState: input.ActionPlanState)
                        .WithDamageTrace(EffectAudit.TraceSources ? damage.DamageTrace : null);
                    return completed.WithEstimatedDamage(!native.DamageObserved);
                }
            }
            if (observe && equipmentComplete)
            {
                var fake = !observedFaulted ? observed.Read(input, clock.ElapsedMilliseconds) : input;
                if (fake != input)
                {
                    if (fake.DamageKnown) WeaponDamageProjection.UseCompletedWeaponStats();
                    NativeCacheStatus = "ExistingEstimateSelected";
                    return EffectAudit.TraceSources ? fake : fake.WithDamageTrace(null);
                }
                var selected = weapon ?? BetaReader.Primary(actor);
                var nativeStamp = BetaReader.NativeStamp(actor, selected);
                NativeCacheStatus = nativeWeapons.ReadStatus(nativeStamp, clock.ElapsedMilliseconds);
                var native = nativeWeapons.Read(nativeStamp, clock.ElapsedMilliseconds);
                if (native != null)
                {
                    List<string> notes;
                    var traits = new WeaponTraits { ExtraEnhancement = native.ExtraEnhancement, Enhancement = native.Enhancement,
                        EnhancementTotal = native.EnhancementTotal, Materials = native.Materials, Alignment = native.Alignment,
                        Form = native.Form, Known = native.TraitsKnown, PrimaryKind = native.Components[0].Kind,
                        Reality = native.Components[0].Reality, RealityMask = native.WeaponRealityMask };
                    int enhancement = TargetCombatReader.ProjectEnhancement(actor, target, selected, traits, false);
                    var defense = AutomaticDefenseReader.ReadWeapon(actor, target, selected, traits, out notes);
                    var targetNotes = new List<string>(traits.Notes);
                    int targetAttack = TargetCombatReader.Attack(actor, target, weapon ?? BetaReader.Primary(actor),
                        (weapon ?? BetaReader.Primary(actor)).Blueprint.IsRanged, targetNotes);
                    var favored = FavoredEnemyReader.Read(actor, target);
                    favored.Report(targetNotes, damage: true);
                    targetAttack += favored.Attack + enhancement;
                    var versusTarget = SpellBonusReader.TargetBonus(actor, target, targetNotes, true, allowPartial: true);
                    if (!versusTarget.HasValue) return input;
                    var projected = WeaponDamageProjection.Completed(actor, target, selected.Blueprint.IsRanged, native.Components,
                        checked(favored.Damage + enhancement + TargetCombatReader.TargetFactDamage(actor, target, targetNotes)), versusTarget.Value, input.PendingDamage, targetNotes, EffectAudit.TraceSources);
                    var completed = native.ApplyProjected(input, defense, notes, targetAttack, targetNotes, projected.WeaponStats, projected.FirstComponent)
                        .WithDamageTrace(projected.Trace);
                    WeaponDamageProjection.UseCompletedWeaponStats();
                    return completed;
                }
            }
            return input;
        }
        internal static bool IsMainThread => Thread.CurrentThread.ManagedThreadId == mainThread;
        internal static bool IsPanelActor(UnitEntityData actor)
        {
            var selected = TurnBased.Controllers.CombatController.SelectedUnit;
            return actor != null && selected != null && (actor == selected || actor == BetaReader.Mount(selected) || actor == BetaReader.Rider(selected));
        }
        internal static void ObserveABResult(RuleCalculateAttackBonus evt)
        {
            if (!Enabled || !Main.Settings.UseObservedPreview || Thread.CurrentThread.ManagedThreadId != mainThread) return;
            if (evt == null || !IsPanelActor(evt.Initiator) || evt.Target == null || evt.Weapon == null) return;
            if (!BetaReader.WeaponTypeReady(evt.Weapon)) return;
            // Cached AB is the base for every row. A completed iterative roll
            // already includes its own penalty, including on natural weapons.
            if (evt.AttackBonusPenalty != 0) return;
            var turn = Game.Instance?.TurnBasedCombatController?.CurrentTurn;
            if (turn == null) return;
            bool full = BetaReader.FullMode(evt.Initiator);
            var attack = evt.Reason.Rule as RuleAttackWithWeapon;
            if (attack != null && attack.IsFullAttack != full) return;
            var inner = CombatFields.Field(typeof(RuleCalculateAttackBonus), "m_InnerRule")?.GetValue(evt) as RuleCalculateAttackBonusWithoutTarget;
            string attackScope = AttackPacketRejection(inner?.WeaponStats, attack);
            if (attackScope != null) { ReportDamageObservationSkip(evt.Initiator, evt.Target, evt.Weapon, "target-attack", attackScope); return; }
            var input = BetaReader.Capture(evt.Initiator, evt.Target, full, evt.Weapon);
            var components = CopyDamage(inner?.WeaponStats, out string rejection);
            ReportDamageObservationSkip(evt.Initiator, evt.Target, evt.Weapon, "target-attack", rejection);
            var nativeTraits = inner?.WeaponStats == null ? ActiveCombatReader.Traits(evt.Weapon) : ActiveCombatReader.CompletedTraits(inner.WeaponStats);
            int enhancement = inner?.WeaponStats != null && inner.WeaponStats.AttackWithWeapon == null
                ? TargetCombatReader.ProjectEnhancement(evt.Initiator, evt.Target, evt.Weapon, nativeTraits, false) : 0;
            WeaponDamageTrace damageTrace = null;
            bool estimatedDamage = false;
            if (components != null) components = ProjectWeaponStatsDamage(evt.Initiator, evt.Target, components, input, inner.WeaponStats,
                enhancement, out damageTrace, out estimatedDamage);
            var first = components == null ? input.Components[0] : components[0];
            List<string> defenseNotes;
            var defense = AutomaticDefenseReader.ReadWeapon(evt.Initiator, evt.Target, evt.Weapon, nativeTraits, out defenseNotes);
            string values = components == null ? "base-damage" : string.Join(";", components.Select(c => c.FormulaStamp));
            string pair = BetaReader.PairStamp(evt.Initiator, evt.Target);
            string key = pair + "|weapon:" + input.Weapon;
            if (ruleWeapons.Count > 64) { ruleWeapons.Clear(); ruleTraits.Clear(); }
            ruleTraits[key] = nativeTraits;
            ruleWeapons[key] = new BetaInput(input.Actor, input.Target, input.Weapon, input.Turn, values,
                input.BAB, checked(evt.Result + input.PendingAttack + enhancement), input.AC, first.Rolls, first.Sides, first.Bonus, inner?.WeaponStats?.CriticalEdge ?? input.CriticalEdge, inner?.WeaponStats == null ? input.Multiplier : GameRules.CriticalMultiplier(inner.WeaponStats),
                input.FullAttack, components != null, input.DefensePartPresent, components ?? input.Components,
                "observed-completed-rules", input.NaturalWeapon, input.AttackPenalties, input.AttackCountSource, input.AttackCountReasons, input.Grip, defense,
                new[] { "게임 명중 보정 합계 " + evt.Result.ToString("+0;-0;0") }.Concat(evt.AllBonuses.Select(m => m.Value.ToString("+0;-0;0") + " " + m.Descriptor + " " + (m.Fact == null ? m.Stat.ToString() : CombatFields.Label(m.Fact))))
                    .Concat(input.PendingAttack != 0 || input.PendingDamage != 0 ? new[] { "공격 시 예약 효과: AB " + input.PendingAttack + ", 피해 " + input.PendingDamage } : new string[0]),
                defenseNotes, input.PendingAttack, input.PendingDamage,
                actorState: input.ActorState, targetState: input.TargetState, actionPlanState: input.ActionPlanState)
                .WithDamageTrace(damageTrace).WithEstimatedDamage(estimatedDamage);
            ruleValues.Put(key, checked(evt.Result + input.PendingAttack + enhancement), clock.ElapsedMilliseconds);
            ObservedAB++;
        }
        // An attack-linked stats event already contains its favored-enemy modifier.
        static DamageComponentSnapshot[] ProjectWeaponStatsDamage(UnitEntityData actor, UnitEntityData target,
            IReadOnlyList<DamageComponentSnapshot> parts, BetaInput input, RuleCalculateWeaponStats stats, int enhancement,
            out WeaponDamageTrace damageTrace, out bool estimatedDamage)
        {
            damageTrace = null;
            estimatedDamage = false;
            var notes = new List<string>();
            var targetBonus = SpellBonusReader.TargetBonus(actor, target, notes, true, allowPartial: true);
            if (!targetBonus.HasValue) return null;
            int favored = stats.AttackWithWeapon == null ? FavoredEnemyReader.Read(actor, target).Damage : 0;
            var projected = WeaponDamageProjection.Completed(actor, target, stats.Weapon?.Blueprint.IsRanged == true, parts,
                checked(favored + enhancement + TargetCombatReader.TargetFactDamage(actor, target, notes, stats.AttackWithWeapon != null)), targetBonus.Value, input.PendingDamage, notes,
                Main.Settings?.LocalDiagnostics == true && Main.Settings.TraceCombatSources && Main.Diagnostics != null);
            damageTrace = projected.Trace;
            estimatedDamage = projected.WeaponStats != 0 || projected.FirstComponent != 0;
            return SupportedCombatRules.ProjectWeaponDamage(parts, checked(input.PendingDamage + projected.WeaponStats), projected.FirstComponent);
        }

        static string AttackPacketRejection(RuleCalculateWeaponStats stats, RuleAttackWithWeapon attack)
        {
            var linked = stats?.AttackWithWeapon;
            return WeaponModelRules.AttackPacketRejection(attack?.SkipMainDamage == true || linked?.SkipMainDamage == true,
                attack != null && attack.Maximized || linked != null && linked.Maximized, stats?.TacticalCriticalModifier ?? 1);
        }

        static DamageComponentSnapshot[] CopyDamage(RuleCalculateWeaponStats stats, out string rejection)
        {
            rejection = null;
            var list = stats?.DamageDescription;
            if (list == null || list.Count == 0) return null;
            if (list.Count > 32) { rejection = "WeaponDamageDescriptionLimit"; return null; }
            var copy = new DamageComponentSnapshot[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                var d = list[i];
                if (d?.TypeDescription == null) { rejection = "MissingWeaponDamageDescription"; return null; }
                rejection = WeaponModelRules.DamageDescriptionRejection(d.EvaluatedBonus != null, d.CausedByCheckFail);
                if (rejection != null) return null;
                var kind = DefenseReader.Classify(d.TypeDescription);
                if (kind == DamageKind.Unknown) { rejection = "UnknownWeaponDamageType"; return null; }
                var dice = d.ModifiedDiceFormula;
                // CreateDamage assigns the critical modifier to the first emitted description only.
                copy[i] = new DamageComponentSnapshot(new DamageTerm(dice.Rolls,
                    dice.Rolls == 0 ? 1 : dice.Dice.Sides(), d.Bonus, i == 0)
                    { Kind = kind, IgnoreReduction = d.IgnoreReduction, IgnoreImmunities = d.IgnoreImmunities,
                        PrimaryWeaponDamage = i == 0, Reality = (int?)d.TypeDescription.Common?.Reality ?? 0,
                        EnhancementTotal = d.TypeDescription.Physical?.EnhancementTotal,
                        Precision = d.TypeDescription.Common?.Precision == true }, false, null);
            }
            return copy;
        }

        static void ReportDamageObservationSkip(UnitEntityData actor, UnitEntityData target, ItemEntityWeapon weapon, string path, string reason)
        {
            if (reason == null || Main.Settings?.LocalDiagnostics != true || Main.Diagnostics == null) return;
            try
            {
                var context = new DiagnosticContext(BetaIdentity.Id(actor), BetaIdentity.Id(target), BetaIdentity.Id(weapon),
                    BetaIdentity.Id(Game.Instance?.TurnBasedCombatController?.CurrentTurn), "unknown", 0, "", false);
                Main.Diagnostics.EffectSkips(context, "weapon-observation", path + "|" + reason,
                    () => new[] { new Dictionary<string, object> {
                        { "status", "partial" }, { "stage", path }, { "reason", reason }
                    } }, false);
            }
            catch (Exception) { /* Diagnostic failures must never disable the observer. */ }
        }
        internal static void ObserveWeaponResult(RuleCalculateWeaponStats stats, int? ab = null, IEnumerable<string> modifiers = null)
        {
            if (!Enabled || !Main.Settings.UseObservedPreview || Thread.CurrentThread.ManagedThreadId != mainThread || stats?.Weapon == null || !IsPanelActor(stats.Initiator)) return;
            if (!BetaReader.WeaponTypeReady(stats.Weapon)) return;
            // This cache is actor/weapon-only. A real attack's weapon stats can
            // contain favored-enemy and other target-specific damage bonuses;
            // those belong only in the separate actor/target completed-rule cache.
            if (stats.AttackWithWeapon != null) return;
            string rejection = AttackPacketRejection(stats, null);
            var copy = rejection == null ? CopyDamage(stats, out rejection) : null;
            ReportDamageObservationSkip(stats.Initiator, null, stats.Weapon, "weapon-stats", rejection);
            if (copy == null) return;
            if (ab.HasValue) ObservedBaseAB++; else ObservedWeaponStats++;
            // Pure calculated-property getters on the completed event, no trigger/evaluator.
            int edge = stats.CriticalEdge, multiplier = GameRules.CriticalMultiplier(stats);
            var traits = ActiveCombatReader.CompletedTraits(stats);
            if (edge < 2 || edge > 20 || multiplier < 1 || multiplier > 10) return;
            nativeWeapons.Put(BetaReader.NativeStamp(stats.Initiator, stats.Weapon), new NativeCombatValues(ab, edge, multiplier, copy,
                modifiers ?? new[] { "게임 RuleCalculateWeaponStats의 최종 피해" }, traits.Enhancement, traits.EnhancementTotal, traits.Materials, traits.Alignment, traits.Form, traits.Known, traits.ExtraEnhancement, traits.RealityMask), clock.ElapsedMilliseconds);
        }
        internal static void ObserveBaseABResult(RuleCalculateAttackBonusWithoutTarget evt)
        {
            if (!Enabled || !Main.Settings.UseObservedPreview || Thread.CurrentThread.ManagedThreadId != mainThread) return;
            if (evt == null || evt.AttackBonusPenalty != 0) return;
            ObserveWeaponResult(evt.WeaponStats, evt.Result, new[] { "게임 명중 보정 합계 " + evt.Result.ToString("+0;-0;0") }.Concat(evt.AllBonuses.Select(m => m.Value.ToString("+0;-0;0") + " " + m.Descriptor + " " + (m.Fact == null ? m.Stat.ToString() : CombatFields.Label(m.Fact)))));
        }
        internal static void ObserveACResult(RuleCalculateAC evt)
        {
            if (!Enabled || !Main.Settings.UseObservedPreview || Thread.CurrentThread.ManagedThreadId != mainThread) return;
            if (evt == null || evt.IsCritical || !IsPanelActor(evt.Initiator) || evt.Target == null) return;
            // The surrounding weapon rule can add target modifiers that a
            // standalone AC rule or another weapon never receives.
            var roll = Rulebook.CurrentContext?.PreviousEvent as RuleAttackRoll;
            if (roll == null || roll.IsFake || roll.RuleAttackWithWeapon == null || roll.Weapon == null
                || roll.Initiator != evt.Initiator || roll.Target != evt.Target || roll.AttackType != evt.AttackType) return;
            if (AttackPacketRejection(roll.WeaponStats, roll.RuleAttackWithWeapon) != null) return;
            string key = BetaReader.PairStamp(evt.Initiator, evt.Target) + "|weapon:" + BetaIdentity.Id(roll.Weapon);
            ruleValues.Put(key + "|AC:" + evt.AttackType, evt.Result, clock.ElapsedMilliseconds);
            ObservedAC++;
        }
        internal static int[] ReadAttackPattern(UnitEntityData actor, ItemEntityWeapon weapon)
            => Main.Settings?.UseObservedPreview == true ? FullAttackReader.ReadPrimaryPattern(actor, weapon, clock.ElapsedMilliseconds) : null;

        internal static FullAttackReader.Group[] ReadFullAttack(UnitEntityData actor, UnitEntityData target, out string partial)
        {
            if (Main.Settings?.UseObservedPreview == true) return FullAttackReader.Read(actor, target, clock.ElapsedMilliseconds, out partial);
            var hands = EquippedEffectIndex.Read(actor).Hands(actor);
            partial = !hands.Complete || hands.HasDistinctSecondary || actor.Body?.AdditionalLimbs.Count > 0
                ? "FullAttackCountsObservationDisabled" : null;
            return null;
        }
        internal static void ObserveCountResult(RuleCalculateAttacksCount evt)
        {
            if (!Enabled || !Main.Settings.UseObservedPreview || Thread.CurrentThread.ManagedThreadId != mainThread) return;
            if (evt != null && IsPanelActor(evt.Initiator) && FullAttackReader.Observe(evt, clock.ElapsedMilliseconds)) ObservedCounts++;
        }
        internal static void ObserveLimbCountResult(RuleCalculateAttacksCountLimbs evt)
        {
            if (Thread.CurrentThread.ManagedThreadId == mainThread && evt != null && IsPanelActor(evt.Initiator))
                FullAttackReader.Observe(evt, clock.ElapsedMilliseconds);
        }
        internal static void ObserveGameEstimate(RuleAttackRoll evt)
        {
            if (!Enabled || !Main.Settings.UseObservedPreview) return;
            using (ScopedReadMemo<UnitEntityData, string>.Begin())
            using (PreviewPerformance.Measure("game-estimate")) ObserveGameEstimateCore(evt);
        }
        static void ObserveGameEstimateCore(RuleAttackRoll evt)
        {
            if (!Enabled || !Main.Settings.UseObservedPreview || observedFaulted || evt == null
                || Thread.CurrentThread.ManagedThreadId != mainThread) return;
            try
            {
                if (!evt.IsFake || evt.AttackBonusPenalty != 0 || evt.Initiator == null || evt.Target == null
                    || evt.Initiator != TurnBased.Controllers.CombatController.SelectedUnit
                    || evt.Weapon == null || evt.Weapon != BetaReader.Primary(evt.Initiator)) return;
                var turn = Game.Instance?.TurnBasedCombatController?.CurrentTurn;
                if (turn == null) return;
                string rejection = AttackPacketRejection(evt.WeaponStats, evt.RuleAttackWithWeapon);
                var parts = rejection == null ? CopyDamage(evt.WeaponStats, out rejection) : null;
                ReportDamageObservationSkip(evt.Initiator, evt.Target, evt.Weapon, "game-estimate", rejection);
                if (parts == null) return;
                var input = BetaReader.Capture(evt.Initiator, evt.Target, BetaReader.FullMode(evt.Initiator));
                var traits = ActiveCombatReader.CompletedTraits(evt.WeaponStats);
                int enhancement = evt.WeaponStats.AttackWithWeapon == null
                    ? TargetCombatReader.ProjectEnhancement(evt.Initiator, evt.Target, evt.Weapon, traits, false) : 0;
                var projected = ProjectWeaponStatsDamage(evt.Initiator, evt.Target, parts, input, evt.WeaponStats, enhancement,
                    out var damageTrace, out bool estimatedDamage);
                if (projected == null) return;
                var first = projected[0];
                List<string> defenseNotes;
                var defense = AutomaticDefenseReader.ReadWeapon(evt.Initiator, evt.Target, evt.Weapon, traits, out defenseNotes);
                string signature = input.Signature + "|defense:" + SupportedCombatRules.DefenseStamp(defense) + "|observed:" + evt.AttackBonus + ":" + evt.TargetAC + ":"
                    + string.Join(";", projected.Select(p => p.FormulaStamp));
                var copy = new BetaInput(input.Actor, input.Target, input.Weapon, input.Turn, signature,
                    input.BAB, checked(evt.AttackBonus + input.PendingAttack + enhancement),
                    evt.RuleAttackWithWeapon != null ? evt.TargetAC : input.AC, first.Rolls, first.Sides, first.Bonus,
                    evt.WeaponStats.CriticalEdge, GameRules.CriticalMultiplier(evt.WeaponStats), input.FullAttack, true, input.DefensePartPresent,
                    projected, "observed-existing-estimate/basic-primary-iteratives", input.NaturalWeapon,
                    input.AttackPenalties, input.AttackCountSource, input.AttackCountReasons, input.Grip, defense,
                    new[] { "게임 미리보기의 무기 판정값 사용" }, defenseNotes, input.PendingAttack, input.PendingDamage,
                actorState: input.ActorState, targetState: input.TargetState, actionPlanState: input.ActionPlanState)
                    .WithDamageTrace(damageTrace).WithEstimatedDamage(estimatedDamage);
                observed.Store(input, copy, clock.ElapsedMilliseconds);
            }
            catch (NotSupportedException) { return; }
            catch (Exception e)
            {
                observed.Clear(); observedFaulted = true;
                Main.Error("Observed game estimate unavailable; using basic model", e);
            }
        }
        internal static void Shown(BetaSnapshot snapshot)
        {
            if (!Enabled) return;
            tracker.Shown(snapshot, clock.ElapsedMilliseconds);
            using (PreviewPerformance.Measure("preview-log")) Main.Diagnostics?.PreviewShown(snapshot);
        }
        internal static void Invalidate() { tracker.Invalidate(); observed.Clear(); built.Clear(); ruleValues.Clear(); ruleWeapons.Clear(); ruleTraits.Clear(); nativeWeapons.Clear(); FullAttackReader.Clear(); }
        internal static void InvalidateDisplayed() { tracker.Invalidate(); built.Clear(); }
        internal static bool AlertVisible { get { return Enabled && Main.Settings.BetaAlerts && clock.ElapsedMilliseconds < alertUntil; } }
        internal static void Before(RuleAttackWithWeapon evt)
        {
            if (!Enabled || !Main.Settings.CompareBeta || Thread.CurrentThread.ManagedThreadId != mainThread || evt == null) return;
            // Reactions can arrive after the turn has closed. Never reuse a prior comparison.
            if (Game.Instance?.TurnBasedCombatController?.CurrentTurn == null)
            {
                tracker.Cancel(BetaIdentity.Id(evt));
                return;
            }
            if (!tracker.HasPair(BetaIdentity.Id(evt.Initiator), BetaIdentity.Id(evt.Target))) return;
            try
            {
                var link = AttackCommandReader.Read(evt);
                FullAttackReader.Group planned = null;
                if (evt.IsFullAttack)
                {
                    if (link?.Exact == true && link.CommandWeaponPenalties != null)
                        planned = new FullAttackReader.Group { Weapon = evt.Weapon, Penalties = link.CommandWeaponPenalties,
                            Positions = link.CommandWeaponPositions, OpeningKnown = true, TotalGroups = link.CommandWeaponGroups };
                    else planned = ReadFullAttack(evt.Initiator, evt.Target, out _)?.FirstOrDefault(group => group.Weapon == evt.Weapon);
                }
                var input = CaptureInput(evt.Initiator, evt.Target, evt.IsFullAttack, evt.Weapon, planned);
                var armor = link?.Exact == true ? CompletedAttackEvidence.ArmorState(evt.Target, evt.Initiator) : null;
                tracker.Begin(BetaIdentity.Id(evt), input, evt.AttackNumber, evt.IsFullAttack,
                    clock.ElapsedMilliseconds, BetaIdentity.Id(evt.Weapon), link, armor);
            }
            catch (Exception e) { Main.Error("Beta comparison input capture", e); tracker.Cancel(BetaIdentity.Id(evt)); }
        }
        internal static BetaComparison After(RuleAttackRoll evt)
        {
            if (!Enabled || !Main.Settings.CompareBeta || Thread.CurrentThread.ManagedThreadId != mainThread || evt?.RuleAttackWithWeapon == null || evt.IsFake) return null;
            string rejection = AttackPacketRejection(evt.WeaponStats, evt.RuleAttackWithWeapon);
            var components = rejection == null ? CopyDamage(evt.WeaponStats, out rejection) : null;
            ReportDamageObservationSkip(evt.Initiator, evt.Target, evt.Weapon, "attack-comparison", rejection);
            var first = components?[0];
            var result = tracker.Finish(BetaIdentity.Id(evt.RuleAttackWithWeapon), BetaIdentity.Id(evt.Initiator), BetaIdentity.Id(evt.Target),
                BetaIdentity.Id(evt.Weapon), GameRules.Die(evt) > 0, evt.AttackBonus, evt.TargetAC, first?.Rolls, first?.Sides, first?.Bonus,
                clock.ElapsedMilliseconds, components?.Length ?? -1, components);
            if (result != null && result.HasDifference)
            {
                DifferenceCount++;
                long now = clock.ElapsedMilliseconds;
                if (now - lastAlert >= 3000)
                {
                    Alert = "베타 모델 차이: " + string.Join(", ", result.Differences.ToArray()) + " (미반영 효과 가능; 로그 기록)";
                    alertUntil = now + 7000; lastAlert = now;
                }
            }
            return result;
        }
        internal static void End(RuleAttackWithWeapon evt)
        { if (evt != null && Enabled) tracker.Cancel(BetaIdentity.Id(evt)); }
    }
    // Runs at the beginning of the REAL attack's before-event phase. No new rule
    // is created, triggered, copied or cleaned up by this hook.
    internal sealed class BetaAttackHook : IRulebookEventAboutToTriggerHook, IGlobalRulebookHandler<RuleAttackWithWeapon>
    {
        public void OnBeforeEventAboutToTrigger(RulebookEvent evt) { if (!OverlayReference.Active) BetaRuntime.Before(evt as RuleAttackWithWeapon); }
        public void OnEventAboutToTrigger(RuleAttackWithWeapon evt) { }
        public void OnEventDidTrigger(RuleAttackWithWeapon evt) { if (!OverlayReference.Active) BetaRuntime.End(evt); }
    }
}
