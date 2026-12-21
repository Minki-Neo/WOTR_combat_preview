using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatPreview
{
    // A deliberately partial basic weapon model. No game objects, events or RNG.
    public sealed class BetaInput
    {
        public readonly string Actor, Target, Weapon, Turn;
        internal readonly string ActorState, TargetState, ActionPlanState;
        public string Signature { get; private set; }
        public readonly int BAB, AC, Rolls, Sides, CriticalEdge, PendingAttack, PendingDamage;
        public int AttackBonus { get; private set; }
        public int Bonus { get; private set; }
        public int Multiplier { get; private set; }
        public readonly bool FullAttack, DamageKnown, DefensePartPresent;
        public readonly string Source;
        public double? ConcealmentMiss { get; private set; }
        public int MirrorImages { get; private set; }
        internal bool AlwaysChance { get; private set; }
        internal string WeaponScope { get; private set; }
        internal BetaInput WithWeaponScope(bool unarmed, bool doubleWeapon)
        {
            if (AttackPositions != null) doubleWeapon = false;
            if (!unarmed && !doubleWeapon) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.WeaponScope = doubleWeapon ? "이중 무기 · 주 공격 기준 추정, 보조 공격 미확인"
                : "비무장 · 현재 맨손 공격 기준 추정";
            copy.Signature += doubleWeapon ? "|double-weapon" : "|unarmed";
            return copy;
        }
        internal IReadOnlyList<string> ConditionalDamageSources { get; private set; } = Array.Empty<string>();
        internal BetaInput WithConditionalDamageSources(List<string> sources)
        {
            if (sources.Count == 0) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.ConditionalDamageSources = Array.AsReadOnly(sources.Distinct().OrderBy(name => name, StringComparer.Ordinal).ToArray());
            copy.Signature += "|conditionalDamage:" + string.Join("|", copy.ConditionalDamageSources);
            return copy;
        }
        internal int FortificationChance { get; private set; }
        internal BetaInput WithFortification(int chance)
        {
            chance = Math.Min(100, Math.Max(0, chance));
            if (chance == FortificationChance) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.FortificationChance = chance;
            copy.Signature += "|fortification:" + chance;
            return copy;
        }

        internal bool AutomaticHit { get; private set; }
        internal bool AutomaticThreat { get; private set; }
        internal bool AutomaticConfirmation { get; private set; }

        internal BetaInput WithActionAttackFlags(bool hit, bool threat, bool confirm)
        {
            if (!hit && !threat && !confirm) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.AutomaticHit = hit;
            copy.AutomaticThreat = threat;
            copy.AutomaticConfirmation |= confirm;
            copy.Signature += "|actionAttackFlags:" + hit + "/" + threat + "/" + confirm;
            return copy;
        }
        internal BetaInput WithAutomaticConfirmation(bool automatic, int masteryBonus)
        {
            if (!automatic && masteryBonus == 0) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.AutomaticConfirmation = automatic;
            copy.Multiplier = checked(Multiplier + masteryBonus);
            copy.Signature += "|automaticConfirmation:" + automatic + "|masteryMultiplier:" + masteryBonus;
            return copy;
        }

        internal int ConfirmationArmorDelta { get; private set; }
        internal BetaInput WithConfirmationArmor(int delta)
        {
            if (delta == ConfirmationArmorDelta) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.ConfirmationArmorDelta = delta;
            copy.Signature += "|confirmAC:" + delta;
            return copy;
        }

        internal int? ConfirmationBonus { get; private set; } = 0;
        internal BetaInput WithConfirmation(int? value)
        {
            if (value == ConfirmationBonus) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.ConfirmationBonus = value;
            copy.Signature += "|confirm:" + (value?.ToString() ?? "?");
            return copy;
        }
        internal bool Manyshot { get; private set; }
        internal BetaInput WithManyshot()
        {
            var copy = (BetaInput)MemberwiseClone();
            copy.Manyshot = true;
            copy.Signature += "|manyshot";
            return copy;
        }
        internal D20RollModel AttackRollModel { get; private set; }
        public bool ACObserved { get { return Source == "observed-completed-rules" || Source.StartsWith("observed-existing-estimate"); } }
        public bool PairObserved { get { return ACObserved && AttackObserved; } }
        public bool AttackObserved { get { return PendingAttack == 0 && (ACObserved || Source.StartsWith("observed-weapon-rules/") || Source.StartsWith("observed-target-attack/")); } }
        bool estimatedDamage;
        public bool DamageObserved { get { return DamageKnown && !estimatedDamage && PendingDamage == 0 && Source.StartsWith("observed-"); } }
        internal BetaInput WithEstimatedDamage(bool estimated = true)
        {
            if (!estimated || estimatedDamage) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.estimatedDamage = true;
            return copy;
        }
        public IReadOnlyList<DamageComponentSnapshot> Components { get; private set; }
        internal bool IsOpeningAttack(int rowIndex) => OpeningAttackKnown &&
            (AttackPositions == null ? rowIndex == 0 : AttackPositions[rowIndex] == 0);
        internal bool UsesOpeningAttackDamage(int rowIndex) => IsOpeningAttack(rowIndex)
            && Components.Any(component => component.OpeningAttackOnly);
        internal bool HasFirstHitRiders => Components.Any(component => component.FirstHitKey != null);
        internal (DamageTerm[] Normal, DamageTerm[] Critical) DamageTerms(bool openingAttack = false,
            Func<string, bool> includeFirstHit = null)
        {
            if (Components.All(component => component.WeaponBranch == WeaponDamageBranch.AnyHit && !component.OpeningAttackOnly && component.FirstHitKey == null))
            {
                var all = Components.Select(component => component.ToTerm()).ToArray();
                return (all, all);
            }
            var selected = openingAttack ? Components : Components.Where(component => !component.OpeningAttackOnly);
            var normal = new List<DamageTerm>();
            List<DamageTerm> critical = null;
            foreach (var component in selected)
            {
                if (component.FirstHitKey != null && includeFirstHit?.Invoke(component.FirstHitKey) != true) continue;
                var term = component.ToTerm();
                if (component.WeaponBranch != WeaponDamageBranch.AnyHit && critical == null)
                    critical = new List<DamageTerm>(normal);
                if (component.AppliesTo(WeaponDamageBranch.NormalHit, openingAttack)) normal.Add(term);
                if (component.AppliesTo(WeaponDamageBranch.CriticalHit, openingAttack)) critical?.Add(term);
            }
            var normalTerms = normal.ToArray();
            return (normalTerms, critical?.ToArray() ?? normalTerms);
        }
        internal WeaponDamageTrace DamageTrace { get; private set; }
        internal BetaInput WithDamageTrace(WeaponDamageTrace trace)
        {
            if (ReferenceEquals(trace, DamageTrace)) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.DamageTrace = trace;
            return copy;
        }
        internal FirstHitMark Mark { get; private set; }
        internal BetaInput WithMark(FirstHitMark mark)
        {
            if (mark == null) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.Mark = mark;
            copy.Signature += "|mark:" + mark.Id + "/" + mark.Damage.FormulaStamp + mark.Damage.SourceStamp;
            return copy;
        }
        internal int WeaponStatsComponentCount { get; private set; }
        internal BetaInput WithPreAttackModifiers(int attack, int damage)
        {
            if (attack == 0 && damage == 0) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.AttackBonus = checked(AttackBonus + attack);
            copy.Bonus = checked(Bonus + damage);
            if (damage != 0)
            {
                copy.Components = Array.AsReadOnly(SupportedCombatRules.ProjectPendingDamage(Components, damage));
                copy.estimatedDamage = true;
                if (DamageTrace != null && DamageTrace.ComponentIndex == SupportedCombatRules.PendingDamageComponentIndex(Components))
                    copy.DamageTrace = DamageTrace.WithAdjustment("pre-attack-action", damage);
            }
            copy.Signature += "|actionModifiers:" + attack + "/" + damage;
            return copy;
        }

        internal BetaInput WithPreparedDamage(List<DamageComponentSnapshot> additions)
        {
            if (additions.Count == 0) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.Components = Array.AsReadOnly(Components.Concat(additions).ToArray());
            copy.defenseForDamage = copy.SelectDefenseForDamage();
            copy.estimatedDamage = true;
            copy.Signature += "|prepared:" + string.Join(",", additions.Select(d => d.FormulaStamp + d.SourceStamp));
            return copy;
        }
        internal BetaInput WithDamageConversion(DamageKind? kind)
        {
            if (!kind.HasValue || Components.All(component => component.Kind == kind.Value)
                && (Mark == null || Mark.Damage.Kind == kind.Value)) return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.Components = Array.AsReadOnly(Components.Select(component => component.WithKind(kind.Value)).ToArray());
            if (Mark != null)
                copy.Mark = new FirstHitMark { Id = Mark.Id, Label = Mark.Label, DamageSourceBlueprintId = Mark.DamageSourceBlueprintId,
                    Damage = Mark.Damage.WithKind(kind.Value) };
            copy.defenseForDamage = copy.SelectDefenseForDamage();
            copy.estimatedDamage = true;
            copy.Signature += "|convertedDamage:" + kind.Value;
            return copy;
        }

        internal float OutgoingDamageFactor { get; private set; }

        internal BetaInput WithOutgoingDamageBonus(DamageKind kind, float factor)
        {
            var defense = defenseForDamage;
            // In this scope, each original pre-reduction value reaches HP intact.
            // The bonus can therefore be drawn from the same packet distribution.
            if (!DamageKnown || !Enum.IsDefined(typeof(DamageKind), kind) || kind == DamageKind.Physical || kind == DamageKind.Unknown
                || !(factor > 0 && factor <= 1) || Manyshot || Mark != null || HasFirstHitRiders || defense?.Complete != true
                || defense.HasConsumablePool || defense.HasPhysicalPool || defense.HasEnergyPool
                || defense.CriticalDamageRule != CriticalDamageMode.Normal
                || Components.Any(component => component.Precision || component.HasDefenseBypass
                    || component.OpeningAttackOnly || component.WeaponBranch != WeaponDamageBranch.AnyHit)
                || Components.Sum(component => (long)(component.Rolls * component.Sides + Math.Max(0, component.Bonus))) * Multiplier > 1024
                || Components.Any(component => MitigationMath.DamageFactor(defense, component.ToTerm()) != 1
                    || defense.Immunities.Contains(component.Kind) || MitigationMath.Reduction(defense, component.Kind, false) != 0
                    || defense.HardnessFor(component.Kind) != 0)
                || defense.Immunities.Contains(kind) || MitigationMath.Reduction(defense, kind, false) != 0 || defense.HardnessFor(kind) != 0)
                return this;
            var copy = (BetaInput)MemberwiseClone();
            copy.OutgoingDamageFactor = factor;
            copy.estimatedDamage = true;
            copy.Signature += "|outgoingDamageFactor:" + factor.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return copy;
        }

        public readonly bool NaturalWeapon;
        public IReadOnlyList<int> AttackPenalties { get; private set; }
        internal IReadOnlyList<int> AttackPositions { get; private set; }
        internal int FullAttackGroupCount { get; private set; }
        bool openingPositionKnown;
        internal bool OpeningAttackKnown => !FullAttack || openingPositionKnown;
        public string AttackCountSource { get; private set; }
        public readonly string Grip;

        internal BetaInput WithPlannedAttacks(int[] penalties, int[] positions, bool partial = false, int groupCount = 0, bool openingKnown = true)
        {
            if (penalties.Length == 0 || penalties.Length > 24 || penalties.Length != positions.Length)
                throw new ArgumentException("Invalid planned attack rows");
            var copy = (BetaInput)MemberwiseClone();
            copy.AttackPenalties = Array.AsReadOnly((int[])penalties.Clone());
            copy.AttackPositions = Array.AsReadOnly((int[])positions.Clone());
            copy.FullAttackGroupCount = groupCount;
            copy.openingPositionKnown = !partial && openingKnown;
            copy.AttackCountSource = partial ? "partial-completed-full-attack-counts" : "completed-full-attack-counts";
            copy.Signature += "|" + copy.AttackCountSource + ":" + groupCount + ":" + copy.openingPositionKnown + ":" + string.Join(",", penalties) + "@" + string.Join(",", positions);
            return copy;
        }
        readonly DefenseProfile defense;
        DefenseProfile defenseForDamage;
        public DefenseProfile Defense { get { return SupportedCombatRules.Copy(defense); } }
        internal DefenseProfile DefenseForDamage => SupportedCombatRules.Copy(defenseForDamage);
        internal bool UniformPhysicalSources => defenseForDamage?.UniformPhysicalSources == true;
        internal bool HasPhysicalProtection => defenseForDamage?.HasPhysicalPool == true;
        internal bool HasEnergyProtection => defenseForDamage?.HasEnergyPool == true;
        internal bool HasOtherConsumableDefense => defenseForDamage?.HasConsumablePool == true;
        public readonly IReadOnlyList<string> ModifierNotes, DefenseNotes;
        public readonly IReadOnlyList<string> AttackCountReasons;
        public BetaInput(string actor, string target, string weapon, string turn, string signature,
            int bab, int ab, int ac, int rolls, int sides, int bonus, int edge, int multiplier,
            bool fullAttack, bool damageKnown, bool defensePartPresent,
            IEnumerable<DamageComponentSnapshot> components = null, string source = "cached-stats/basic-primary-weapon", bool naturalWeapon = false,
            IEnumerable<int> attackPenalties = null, string attackCountSource = "basic-bab", IEnumerable<string> attackCountReasons = null, string grip = "unknown",
            DefenseProfile defense = null, IEnumerable<string> modifierNotes = null, IEnumerable<string> defenseNotes = null, int pendingAttack = 0, int pendingDamage = 0,
            double? concealmentMiss = null, string actorState = null, string targetState = null, string actionPlanState = null)
        {
            if (new[] { actor, target, weapon, turn, signature }.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Missing beta identity");
            if (bab < 0 || bab > 100 || edge < 2 || edge > 20 || multiplier < 1 || multiplier > 10
                || rolls < 0 || rolls > 100 || sides < 1 || sides > 100) throw new ArgumentOutOfRangeException("beta input");
            Actor = actor; Target = target; Weapon = weapon; Turn = turn; Signature = signature;
            ActorState = actorState; TargetState = targetState; ActionPlanState = actionPlanState;
            PendingAttack = pendingAttack; PendingDamage = pendingDamage;
            BAB = bab; AttackBonus = ab; AC = ac; Rolls = rolls; Sides = sides; Bonus = bonus;
            CriticalEdge = edge; Multiplier = multiplier; FullAttack = fullAttack; DamageKnown = damageKnown;
            DefensePartPresent = defensePartPresent;
            Source = source;
            ConcealmentMiss = concealmentMiss;
            NaturalWeapon = naturalWeapon;
            var penalties = (attackPenalties ?? WeaponModelRules.BasicPattern(bab, fullAttack, naturalWeapon, 0, 0)).ToArray();
            if (penalties.Length == 0 || penalties.Length > 24 || penalties.Any(p => p < 0 || p > 100)) throw new ArgumentException("Invalid attack pattern");
            AttackPenalties = Array.AsReadOnly(penalties);
            AttackCountSource = attackCountSource; Grip = grip;
            this.defense = SupportedCombatRules.Copy(defense);
            ModifierNotes = Array.AsReadOnly((modifierNotes ?? new string[0]).ToArray());
            DefenseNotes = Array.AsReadOnly((defenseNotes ?? new string[0]).ToArray());
            AttackCountReasons = Array.AsReadOnly((attackCountReasons ?? new string[0]).ToArray());
            var copy = (components ?? new[] { new DamageComponentSnapshot(new DamageTerm(rolls, sides, bonus, true)
                { Kind = DamageKind.Physical }, false, null) }).ToArray();
            if (copy.Length == 0 || copy.Length > 32 || copy.Any(c => c == null)) throw new ArgumentException("Invalid damage components");
            Components = Array.AsReadOnly(copy);
            WeaponStatsComponentCount = copy.Length;
            DamageKnown = damageKnown && copy.All(c => c.Kind != DamageKind.Unknown && Enum.IsDefined(typeof(DamageKind), c.Kind));
            defenseForDamage = SelectDefenseForDamage();
        }

        DefenseProfile SelectDefenseForDamage()
        {
            if (!DamageKnown || defense?.Complete != true ||
                !defense.HasPhysicalPool && !defense.EnergyPoolsComplete) return defense;

            bool ignorePhysical = Components.All(component => component.Kind != DamageKind.Physical) &&
                (defense.HasPhysicalPool || defense.PhysicalSequenceSources.Count > 0 || !defense.OrderedPhysicalSourcesKnown);
            var unusedEnergy = defense.EnergyPoolsComplete
                ? defense.EnergyPools.Keys.Where(kind => Components.All(component => component.Kind != kind)).ToArray()
                : Array.Empty<DamageKind>();
            bool activeTypedEnergy = defense.EnergyPoolsComplete && defense.HasEnergyPool;
            bool orderedEnergy = defense.OrderedEnergySourcesKnown || activeTypedEnergy &&
                !defense.EnergyBypassSources.Keys.Any(kind => Components.Any(component => component.Kind == kind)) &&
                defense.EnergySequenceSources.Where(entry => entry.Value.Any(source => source.Remaining > 0 && source.PerHit > 0) &&
                    Components.Any(component => component.Kind == entry.Key))
                    .All(entry => defense.OrderedEnergyPoolKinds.Contains(entry.Key));
            if (!ignorePhysical && unusedEnergy.Length == 0 && orderedEnergy == defense.OrderedEnergySourcesKnown &&
                !(defense.EnergyPoolsComplete && defense.HasConsumablePool && !activeTypedEnergy)) return defense;

            var selected = SupportedCombatRules.Copy(defense);
            if (ignorePhysical)
            {
                selected.PhysicalPool = null;
                selected.PhysicalSequenceSources.Clear();
                selected.Reduction.Remove(DamageKind.Physical);
                selected.OrderedPhysicalSourcesKnown = true;
            }
            foreach (var kind in unusedEnergy)
            {
                selected.EnergyPools.Remove(kind);
                selected.OrderedEnergyPoolKinds.Remove(kind);
                selected.EnergySequenceSources.Remove(kind);
                selected.MultipleEnergyPools.Remove(kind);
                selected.Reduction.Remove(kind);
            }
            if (selected.EnergyPoolsComplete) selected.HasConsumablePool = selected.HasEnergyPool;
            selected.OrderedEnergySourcesKnown = orderedEnergy;
            return selected;
        }

        internal BetaInput WithConcealment(double? miss, string signature, int mirrorImages = 0, bool alwaysChance = false)
        {
            var copy = (BetaInput)MemberwiseClone();
            copy.ConcealmentMiss = miss;
            copy.MirrorImages = mirrorImages;
            copy.AlwaysChance = alwaysChance;
            copy.Signature = signature;
            return copy;
        }
        internal BetaInput WithRollModel(D20RollModel model, string stamp)
        { var copy = (BetaInput)MemberwiseClone(); copy.AttackRollModel = model; copy.Signature += "|d20:" + stamp; return copy; }
    }
    // The verified mark grants non-multiplying divine damage once on a qualifying hit.
    internal sealed class FirstHitMark
    {
        internal string Id, Label;
        internal string DamageSourceBlueprintId { get; set; }
        internal DamageComponentSnapshot Damage;
        internal int Dice => Damage.Rolls;
        internal int Sides => Damage.Sides;
        internal Dictionary<string, object> Data() => new Dictionary<string, object> {
            { "markInstanceId", Id }, { "label", Label }, { "damageSourceBlueprintId", DamageSourceBlueprintId },
            { "dice", Dice }, { "sides", Sides }, { "kind", Damage.Kind.ToString() },
            { "sourceFact", Damage.SourceEvidence }, { "rowMeanIncludesDamage", false }
        };
        internal DamageTerm Term => Damage.ToTerm();
    }

    internal sealed class FirstHitProjection
    {
        internal FirstHitMark Mark;
        internal double MissAll = 1;
        internal bool Known, Immune;
        internal double ExpectedRaw => (1 - MissAll) * Mark.Dice * (Mark.Sides + 1.0) / 2;
        internal double ExpectedAfter => Immune ? 0 : ExpectedRaw;

        internal static FirstHitProjection Read(BetaSnapshot[] attacks)
        {
            var mark = attacks.Select(attack => attack?.Input.Mark).FirstOrDefault(value => value != null);
            if (mark == null) return null;
            var result = new FirstHitProjection { Mark = mark };
            if (string.IsNullOrEmpty(mark.Id)) return result;
            var term = mark.Term;
            bool? immune = null;
            foreach (var attack in attacks)
            {
                var input = attack?.Input;
                var defense = input?.Defense;
                if (input?.Mark?.Id != mark.Id || input.Mark.Dice != mark.Dice || input.Mark.Sides != mark.Sides || defense?.Complete != true
                    || !input.ConcealmentMiss.HasValue
                    || defense.HasConsumablePool && !(defense.HasEnergyPool && defense.OrderedEnergySourcesKnown)
                    || defense.EnergyPools.ContainsKey(term.Kind)
                    || defense.EnergySequenceSources.TryGetValue(term.Kind, out var sources)
                        && sources.Any(source => source.Remaining > 0 && source.PerHit > 0)
                    || MitigationMath.Reduction(defense, term.Kind, term.IgnoreReduction) > 0
                    || MitigationMath.DamageFactor(defense, term) != 1)
                    return result;
                bool blocked = MitigationMath.IsImmune(defense, term);
                if (immune.HasValue && immune != blocked) return result;
                immune = blocked;
            }
            double? missAll = BetaModel.WeaponAllMissProbability(attacks);
            if (!missAll.HasValue) return result;
            result.MissAll = missAll.Value;
            result.Known = true;
            result.Immune = immune == true;
            return result;
        }
    }

    public sealed class BetaRow
    {
        internal bool BasicHitEstimate;
        internal BetaRow CopyForDisplay() => (BetaRow)MemberwiseClone();
        internal AttackOutcome? BeforeImages;
        internal ProjectileRerollSequence RerollTransition;
        public bool RollProbabilityAvailable { get; internal set; } = true;
        public int Index { get; internal set; }
        public int Penalty { get; internal set; }
        public int AB { get; internal set; }
        public int AC { get; internal set; }
        public double Hit { get; internal set; }
        public double HitAcOnly { get; internal set; }
        public double MirrorImageConsumed { get; internal set; }
        public double Crit { get; internal set; }
        public DamageSummary? Normal { get; internal set; }
        public DamageSummary? Critical { get; internal set; }
        public double? ExpectedRaw { get; internal set; }
        public MitigatedResult AfterDefense { get; internal set; }
        public double? MeanOnHit { get { return ExpectedRaw.HasValue && Hit > 0 ? ExpectedRaw.Value / Hit : (double?)null; } }
    }
    public sealed class BetaSnapshot
    {
        public string Id { get; private set; }
        public BetaInput Input { get; private set; }
        public IReadOnlyList<BetaRow> Rows { get; private set; }
        public IReadOnlyList<string> Notes { get; private set; }
        internal string SequenceScope;
        internal Dictionary<string, object> RuleCoverage;
        internal bool PartialRules => RuleCoverage != null && RuleCoverage.TryGetValue("partial", out var value) && Equals(value, true);
        internal FrozenDiagnosticJson DisplayedHealth;
        internal BetaSnapshot(string id, BetaInput input, IList<BetaRow> rows)
        {
            Id = id; Input = input; Rows = Array.AsReadOnly(rows.ToArray());
            Notes = Array.AsReadOnly(new[] {
                input.AttackPositions == null ? "판독된 추가/반복 공격을 반영합니다. 전체 타격 순서는 미확인입니다."
                    : "게임의 양손·자연 무기 공격 횟수로 타격 순서를 계산합니다.",
                input.Source.StartsWith("observed-")
                    ? "최근 게임 추정의 AB/AC/피해 구성 사본입니다. 첫 공격을 기본 반복 모델에 적용하며 완전한 조건 일치는 미확정입니다."
                    : "지원된 활성 효과·무기 강화·명중 능력치 치환을 반영합니다. 상세에 판독 내역을 표시합니다.",
                input.Source.StartsWith("observed-")
                    ? "추정 당시 일부 보정이 포함될 수 있지만 공격 시 조건부 효과·난이도 보정은 별도 검증되지 않았습니다."
                    : "지원 목록 밖의 조건부 효과·난이도 보정은 미확인입니다.",
                input.ACObserved
                    ? "AC는 관측된 추정 이벤트의 값입니다. 공격별 특수 보정은 별도입니다."
                    : "AC는 저장된 일반 AC입니다. 협공·무방비·공격별 특수 보정은 별도입니다.",
                "방어 후 수치는 현재 상태의 지원된 DR·저항·면역 모델입니다. 소모형 보호막·특수 방어는 미확인 시 계산하지 않습니다."
            });
        }
        public DiagnosticContext Context(int index = -1)
        { return new DiagnosticContext(Input.Actor, Input.Target, Input.Weapon, Input.Turn, "unknown", index, Input.Signature, false); }
    }
    public static partial class BetaModel
    {
        const int HealthWorkLimit = 100000;
        internal static BetaSnapshot ForDisplay(BetaSnapshot snapshot)
        {
            var input = snapshot.Input;
            bool basic = input.Source == "basic-display";
            bool Amount(double? value) => value >= 0 && value < double.PositiveInfinity;
            bool HasHit(BetaRow r) => r.RollProbabilityAvailable && r.Hit >= 0 && r.Hit <= 1;
            bool HasRoll(BetaRow r) => HasHit(r) && r.Crit >= 0 && r.Crit <= r.Hit;
            bool Ready(BetaRow r) => HasRoll(r) && Amount(r.ExpectedRaw) && r.AfterDefense?.Available == true
                && Amount(r.AfterDefense.Expected) && (!basic || r.BasicHitEstimate && r.AfterDefense.Reason == "basic-display");
            if (snapshot.Rows.All(Ready)) return snapshot;
            var defense = input.DefenseForDamage;
            var standard = input.DamageTerms();
            var rows = new List<BetaRow>();
            foreach (var source in snapshot.Rows)
            {
                if (Ready(source))
                { rows.Add(source); continue; }
                var row = source.CopyForDisplay();
                var (terms, criticalTerms) = input.UsesOpeningAttackDamage(row.Index)
                    ? input.DamageTerms(openingAttack: true) : standard;
                row.BasicHitEstimate |= basic;
                if (row.Hit > 1 && row.Hit <= 1 + 1e-10) row.Hit = 1;
                if (row.Crit > row.Hit && row.Crit <= row.Hit + 1e-10) row.Crit = row.Hit;
                bool repairRoll = !HasRoll(row);
                if (repairRoll)
                {
                    double miss = input.ConcealmentMiss.GetValueOrDefault();
                    double delivery = (1 - (miss >= 0 && miss <= 1 ? miss : 0)) / (1.0 + Math.Max(0, input.MirrorImages));
                    if (!HasHit(row))
                    {
                        row.BasicHitEstimate = true;
                        row.HitAcOnly = SpellPreviewMath.AttackHit(row.AB, row.AC, input.AlwaysChance);
                        row.Hit = row.HitAcOnly * delivery;
                    }
                    var roll = new AttackRollProjection(row.AB, row.AC, input.AlwaysChance);
                    double threat = roll.Evaluate(null, input.AutomaticThreat ? 1 : input.CriticalEdge).Threat;
                    double confirmation = input.AutomaticConfirmation ? 1 : roll.Confirmation(null,
                        input.ConfirmationBonus.GetValueOrDefault(), checked(row.AC + input.ConfirmationArmorDelta));
                    row.Crit = defense?.SuppressesWeaponCriticalThreats == true ? 0 :
                        Math.Min(row.Hit, AttackRollProjection.Critical(threat, confirmation, input.FortificationChance) * delivery);
                    if (input.AutomaticHit)
                    {
                        row.HitAcOnly = row.Hit = 1;
                        row.Crit = input.AutomaticThreat && input.AutomaticConfirmation ? 1 : 0;
                    }
                    row.RollProbabilityAvailable = true;
                }
                double Mean(DamageTerm[] components, int multiplier, bool mitigated)
                {
                    double value = 0;
                    foreach (var group in components.GroupBy(c => c.Kind))
                    {
                        if (mitigated && (defense?.HasIncorporealWeaponMitigation == true || group.Any(c => c.HasDefenseBypass)))
                            foreach (var component in group) Add(new[] { component }, component);
                        else Add(group, group.First());
                    }
                    return value;

                    void Add(IEnumerable<DamageTerm> groupTerms, DamageTerm term)
                    {
                        if (mitigated && MitigationMath.IsImmune(defense, term)) return;
                        int reduction = mitigated ? MitigationMath.Reduction(defense, term.Kind, term.IgnoreReduction) : 0;
                        var appliedDefense = mitigated ? defense : null;
                        double amount = groupTerms.Sum(c => DamageMath.RawValue(c.Rolls, c.Sides, c.Bonus,
                            c.Multiplies ? MitigationMath.DamageMultiplier(appliedDefense, c.Kind, multiplier) : 1,
                            appliedDefense?.CriticalDamageRule ?? CriticalDamageMode.Normal));
                        double factor = mitigated ? MitigationMath.DamageFactor(defense, term) : 1;
                        if (factor >= 0 && factor <= 1) amount *= factor;
                        if (mitigated && defense?.HasIncorporealWeaponMitigation == true)
                            amount = Math.Max(1, Math.Floor(amount));
                        value += Math.Max(0, amount - reduction);
                    }
                }
                bool extraArrow = input.Manyshot && row.Index == 0;
                var extraNormal = extraArrow ? AdditionalArrowTerms(terms) : Array.Empty<DamageTerm>();
                double Normal(bool mitigated) => Mean(terms, 1, mitigated) + Mean(extraNormal, 1, mitigated);
                double Critical(bool mitigated) => Mean(criticalTerms, input.Multiplier, mitigated) +
                    (extraArrow ? Mean(AdditionalArrowTerms(criticalTerms, input.Multiplier, mitigated ? defense : null), 1, mitigated) : 0);
                if (repairRoll || !Amount(row.ExpectedRaw)) row.ExpectedRaw = DamageMath.Expected(row.Hit, row.Crit, Normal(false), Critical(false));
                if (basic || repairRoll || row.AfterDefense?.Available != true || !Amount(row.AfterDefense.Expected))
                {
                    double normal = Normal(true), critical = Critical(true);
                    row.AfterDefense = new MitigatedResult { Available = true, Approximate = true,
                        Expected = DamageMath.Expected(row.Hit, row.Crit, normal, critical),
                        Normal = new DamageSummary { Mean = normal }, Critical = new DamageSummary { Mean = critical },
                        Reason = "basic-display", ApproximationAssumptions = "기본 명중·평균 주사위·확인된 방어 기준 · " + (basic ? input.ModifierNotes.FirstOrDefault() ?? input.Source : source.AfterDefense?.Reason ?? input.Source) };
                }
                rows.Add(row);
            }
            return new BetaSnapshot(snapshot.Id, input, rows) { SequenceScope = snapshot.SequenceScope, RuleCoverage = snapshot.RuleCoverage };
        }

        static DamageSummary Combine(DamageSummary first, DamageSummary second) => new DamageSummary {
            Min = first.Min + second.Min, Max = first.Max + second.Max, Mean = first.Mean + second.Mean
        };
        static DamageTerm ExtraCriticalTerm(DamageTerm term, int multiplier) =>
            new DamageTerm(term.Multiplies ? checked(term.Rolls * multiplier) : term.Rolls,
                term.Sides, term.Bonus, false) { Kind = term.Kind, IgnoreReduction = term.IgnoreReduction, IgnoreImmunities = term.IgnoreImmunities,
                    PrimaryWeaponDamage = term.PrimaryWeaponDamage, Reality = term.Reality, EnhancementTotal = term.EnhancementTotal,
                    Precision = term.Precision };

        internal static MitigatedResult ScenarioDamage(BetaInput input, BetaRow row, DefenseProfile scenario)
        {
            if (!input.DamageKnown || !row.RollProbabilityAvailable || scenario == null) return null;
            var (normalTerms, criticalTerms) = input.DamageTerms(input.UsesOpeningAttackDamage(row.Index));
            var first = MitigationMath.Calculate(normalTerms, criticalTerms, input.Multiplier, row.Hit, row.Crit, scenario);
            if (input.Manyshot && row.Index == 0)
                first = AddExtraArrow(first, normalTerms, criticalTerms, input.Multiplier, scenario, row.Hit, row.Crit);
            if (first.Available && input.OutgoingDamageFactor > 0)
            {
                first.Approximate = true;
                first.ApproximationAssumptions = "수동 방어 시나리오에서 비례 피해 생략";
            }
            if (first.Available && input.HasFirstHitRiders)
            {
                first.Approximate = true;
                first.ApproximationAssumptions = "수동 방어 시나리오에서 첫 명중 소모 효과 생략";
            }
            return first;
        }

        static MitigatedResult AddExtraArrow(MitigatedResult first, DamageTerm[] terms, DamageTerm[] criticalTerms,
            int multiplier, DefenseProfile defense, double hit, double crit)
        {
            if (!first.Available) return first;
            var extraNormal = AdditionalArrowTerms(terms);
            var extraCritical = AdditionalArrowTerms(criticalTerms, multiplier, defense);
            if (extraNormal.Length != 0)
            {
                var normal = MitigationMath.Calculate(extraNormal, 1, 1, 0, defense);
                if (!normal.Available) return new MitigatedResult { Reason = "후속 화살 방어 미확인" };
                first.Normal = Combine(first.Normal, normal.Normal);
            }
            if (extraCritical.Length != 0)
            {
                var critical = MitigationMath.Calculate(extraCritical, 1, 1, 0, defense);
                if (!critical.Available) return new MitigatedResult { Reason = "후속 화살 방어 미확인" };
                first.Critical = Combine(first.Critical, critical.Normal);
            }
            first.Expected = DamageMath.Expected(hit, crit, first.Normal.Mean, first.Critical.Mean);
            return first;
        }

        static DamageTerm[] AdditionalArrowTerms(DamageTerm[] terms, int multiplier = 1, DefenseProfile defense = null)
        {
            if (terms.Length == 0 || multiplier == 1 && !terms.Any(term => term.Precision)) return terms;
            // The native additional projectile suppresses precision before damage is calculated.
            return terms.Where(term => !term.Precision).Select(term => multiplier == 1 ? term :
                ExtraCriticalTerm(term, DamageMath.CriticalDiceMultiplier(MitigationMath.DamageMultiplier(defense, term.Kind, multiplier),
                    defense?.CriticalDamageRule ?? CriticalDamageMode.Normal))).ToArray();
        }

        static double[] ConvolveCapped(double[] first, double[] extra, int cap, ref int work)
        {
            int a = Array.FindLastIndex(first, value => value > 0);
            int b = Array.FindLastIndex(extra, value => value > 0);
            work += (a + 1) * (b + 1);
            if (work > HealthWorkLimit) return null;
            var pair = new double[cap + 1];
            for (int i = 0; i <= a; i++)
                for (int j = 0; j <= b; j++)
                    pair[Math.Min(cap, i + j)] += first[i] * extra[j];
            return pair;
        }

        internal static double[] WeaponDamageDistribution(DamageTerm[] terms, int multiplier, DefenseProfile defense, int cap, ref int work,
            float outgoingFactor = 0)
        {
            double[] total = null, hardened = null;
            int hardness = defense?.Hardness.Count > 0 && !MitigationMath.HasStatefulProtection(defense)
                ? terms.Where(term => !MitigationMath.IsImmune(defense, term))
                    .Select(term => defense.HardnessFor(term.Kind)).Where(value => value > 0).DefaultIfEmpty(0).Min() : 0;
            int hardenedCap = checked(cap + hardness);
            if (hardenedCap > 1000000) return null;
            foreach (var term in terms)
            {
                if (MitigationMath.IsImmune(defense, term)) continue;
                bool wearsHardness = hardness > 0 && defense.HardnessFor(term.Kind) > 0;
                bool physical = term.Kind == DamageKind.Physical;
                var component = SpellDamageMath.CappedDamageDistribution(term, MitigationMath.DamageMultiplier(defense, term.Kind, multiplier), wearsHardness ? hardenedCap : cap,
                    physical || outgoingFactor > 0 || defense?.HasIncorporealWeaponMitigation == true ? 1 : 0, MitigationMath.Reduction(defense, term.Kind, term.IgnoreReduction),
                    MitigationMath.DamageFactor(defense, term), defense?.CriticalDamageRule ?? CriticalDamageMode.Normal);
                if (component == null) return null;
                if (wearsHardness)
                {
                    hardened = hardened == null ? component : ConvolveCapped(hardened, component, hardenedCap, ref work);
                    if (hardened == null) return null;
                }
                else
                {
                    total = total == null ? component : ConvolveCapped(total, component, cap, ref work);
                    if (total == null) return null;
                }
            }
            if (hardened != null)
            {
                var afterHardness = new double[cap + 1];
                for (int value = 0; value < hardened.Length; value++)
                    afterHardness[Math.Min(cap, Math.Max(0, value - hardness))] += hardened[value];
                total = total == null ? afterHardness : ConvolveCapped(total, afterHardness, cap, ref work);
                if (total == null) return null;
            }
            if (total == null) { total = new double[cap + 1]; total[0] = 1; }
            if (outgoingFactor <= 0) return total;
            var adjusted = new double[cap + 1];
            for (int value = 0; value < total.Length; value++)
                adjusted[Math.Min(cap, value + OutgoingBonus(value, outgoingFactor))] += total[value];
            return adjusted;
        }

        // RuleCalculateDamage floors the zero-dice placeholder to one before the
        // factor is evaluated. Math.Round matches Mathf.RoundToInt's ties-to-even.
        static int OutgoingBonus(int value, float factor)
            => AttackEffectRules.OutgoingDamageBonus(value, factor);

        static DamageSummary? SummarizeOutgoingDamage(DamageTerm[] terms, int multiplier, DefenseProfile defense, float factor)
        {
            int maximum = terms.Sum(term => Math.Max(1, term.Rolls * term.Sides + term.Bonus)) * multiplier;
            int cap = maximum + OutgoingBonus(maximum, factor);
            int work = 0;
            var distribution = WeaponDamageDistribution(terms, multiplier, defense, cap, ref work, factor);
            if (distribution == null) return null;
            var summary = new DamageSummary { Min = Array.FindIndex(distribution, probability => probability > 0),
                Max = Array.FindLastIndex(distribution, probability => probability > 0) };
            for (int value = summary.Min; value <= summary.Max; value++) summary.Mean += value * distribution[value];
            return summary;
        }

        public static BetaSnapshot Build(BetaInput input, string id)
        {
            var snapshot = BuildCore(input, id, null);
            bool bypass = input.Components.Any(component => component.HasDefenseBypass && component.Kind == DamageKind.Physical);
            var defense = input.DefenseForDamage;
            bool clustered = input.FullAttack && defense?.ClusteredPhysicalDR == true;
            bool rerollWithProtection = (input.AttackRollModel?.CanResolveSingleProjectileConsumption == true
                || snapshot.Rows.Any(row => row.RerollTransition?.ByRemoved != null))
                && (input.HasPhysicalProtection || clustered);
            if (input.HasFirstHitRiders || bypass || input.HasPhysicalProtection && clustered || HasMultiplePhysicalShields(defense)
                || input.HasEnergyProtection || rerollWithProtection || UsesSharedPhysicalReduction(input)
                || input.Manyshot && (input.HasPhysicalProtection || clustered))
                return ProjectPhysicalDefenseRows(new[] { snapshot }, ClusteredDr.Create(new[] { input }))[0];
            return snapshot;
        }

        // Use the same weapon and defense state as the displayed strike sequence.
        internal static (double Main, double Temporary)? ExactHealthLoss(IEnumerable<BetaSnapshot> snapshots,
            long currentHp, int temporaryHp, out string reason)
            => ExactHealthLoss(snapshots, currentHp, temporaryHp, out reason, out _);

        internal static (double Main, double Temporary)? ExactHealthLoss(IEnumerable<BetaSnapshot> snapshots,
            long currentHp, int temporaryHp, out string reason, out string basis, FirstHitProjection firstHit = null)
        {
            basis = null;
            reason = "joint-defense-or-damage-unavailable";
            if (currentHp < 0 || temporaryHp < 0 || currentHp > 512 || currentHp + temporaryHp > 512)
            { reason = "health-distribution-budget"; return null; }

            int cap = (int)currentHp + temporaryHp;
            var attacks = snapshots as BetaSnapshot[] ?? snapshots.ToArray();
            var cluster = ClusteredDr.Create(attacks.Select(snapshot => snapshot.Input).ToArray());
            if (cluster?.Unavailable != null) { reason = "clustered-health-order-or-defense"; return null; }
            var shield = OrderedPhysicalShield.Read(attacks, cluster, includeSinglePhysicalPool: true);
            bool trackedReroll = UsesWeaponReroll(attacks);
            bool tracksImages = attacks.Any(snapshot => snapshot.Input.MirrorImages > 0 && !snapshot.Input.AutomaticHit);
            if (tracksImages && attacks.Any(snapshot => !snapshot.Input.AutomaticHit && !snapshot.Input.ConcealmentMiss.HasValue))
            { reason = "weapon-health-image-visibility-unknown"; return null; }
            if (tracksImages && !HasKnownWeaponOrder(attacks.Select(snapshot => snapshot.Input).ToArray()))
            { reason = "weapon-health-image-order-unknown"; return null; }
            bool hasFirstHitRiders = attacks.Any(snapshot => snapshot.Input.HasFirstHitRiders);
            bool orderedDefense = cluster != null || shield != null || tracksImages || UsesIndependentWeaponFacts(attacks)
                || hasFirstHitRiders || attacks.Any(snapshot => UsesSharedPhysicalReduction(snapshot.Input));
            if (hasFirstHitRiders && ReadFirstHitDamagePlan(attacks) == null)
            { reason = "weapon-first-hit-sources-or-order"; return null; }
            if (cluster?.UsesShield == true && shield == null) { reason = "clustered-health-shield-sources"; return null; }
            if (trackedReroll && (!CanTrackWeaponReroll(attacks)
                || orderedDefense && !CanProjectOrderedPhysical(attacks, allowPooledEnergyGroups: shield != null)))
            { reason = "weapon-health-reroll-order-or-source"; return null; }
            if (trackedReroll && shield == null && attacks.Any(snapshot => snapshot.Input.HasPhysicalProtection ||
                snapshot.Input.HasEnergyProtection || snapshot.Input.HasOtherConsumableDefense))
            { reason = "weapon-health-reroll-defense-order-or-source"; return null; }
            foreach (var snapshot in attacks)
            {
                var input = snapshot.Input;
                var defense = input.DefenseForDamage;
                if (!input.DamageKnown || (defense?.Complete != true && shield == null)
                    || !CanSeparateWeaponDamage(input, defense, allowPooledEnergyGroups: shield != null)
                    || shield == null && (defense.HasConsumablePool || HasPhysicalPool(defense) || defense.HasEnergyPool)
                    || snapshot.Rows.Any(row => !row.RollProbabilityAvailable || row.AfterDefense?.Available != true || row.AfterDefense.Approximate))
                    return null;
            }

            var mark = firstHit ?? FirstHitProjection.Read(attacks);
            if (trackedReroll && mark?.Known == false)
            { reason = "weapon-health-reroll-and-first-hit-mark"; return null; }
            if (orderedDefense && mark?.Known == false)
            { reason = "clustered-health-additional-hit"; return null; }
            if (orderedDefense && attacks.Select(snapshot => snapshot.Input.MirrorImages).Distinct().Count() != 1)
            { reason = "clustered-health-inconsistent-images"; return null; }
            if (orderedDefense && attacks.Any(snapshot => snapshot.Rows.Any(row => !row.BeforeImages.HasValue)))
            { reason = "clustered-health-missing-attack-branches"; return null; }

            if (orderedDefense && attacks.Any(snapshot => snapshot.Input.OutgoingDamageFactor > 0))
            { reason = "weapon-outgoing-bonus-ordered-defense"; return null; }
            if (orderedDefense && !CanProjectOrderedPhysical(attacks, allowPooledEnergyGroups: shield != null)) return null;

            int work = 0;
            var distribution = orderedDefense ? OrderedPhysicalHealthDistribution(attacks, cluster, cap, ref work, shield)
                : trackedReroll ? RerollWeaponHealthDistribution(attacks, cap, ref work)
                : IndependentWeaponHealthDistribution(attacks, cap, ref work);
            if (distribution == null) { reason = "health-distribution-budget"; return null; }
            if (mark?.Known == true && !mark.Immune)
            {
                // The all-miss probability, not the mass of zero weapon damage, is exempt.
                // A hit can apply the mark even when protection absorbs the entire weapon packet.
                distribution[0] = Math.Max(0, distribution[0] - mark.MissAll);
                var bonus = SpellDamageMath.CappedDamageDistribution(mark.Mark.Term, 1, cap, 0, 0, 1);
                distribution = bonus == null ? null : ConvolveCapped(distribution, bonus, cap, ref work);
                if (distribution == null) { reason = "health-distribution-budget"; return null; }
                distribution[0] += mark.MissAll;
            }
            double main = 0, temporary = 0;
            for (int damage = 0; damage <= cap; damage++)
            {
                main += distribution[damage] * Math.Max(0, damage - temporaryHp);
                temporary += distribution[damage] * Math.Min(damage, temporaryHp);
            }
            reason = null;
            basis = trackedReroll && tracksImages ? "capped-ordered-reroll-images-attack-distribution"
                : trackedReroll && orderedDefense ? "capped-ordered-reroll-defense-attack-distribution"
                : trackedReroll ? "capped-ordered-reroll-attack-distribution"
                : hasFirstHitRiders ? "capped-ordered-first-hit-attack-distribution"
                : tracksImages ? "capped-ordered-images-attack-distribution"
                : orderedDefense ? "capped-ordered-defense-attack-distribution" : "capped-independent-attack-distribution";
            return (main, temporary);
        }

        static double[] IndependentWeaponHealthDistribution(BetaSnapshot[] attacks, int cap, ref int work)
        {
            var distribution = new double[cap + 1];
            distribution[0] = 1;
            foreach (var snapshot in attacks)
            {
                var input = snapshot.Input;
                (double[] Normal, double[] Critical) standard = default;
                foreach (var row in snapshot.Rows)
                {
                    var single = input.UsesOpeningAttackDamage(row.Index)
                        ? WeaponHealthDamage(snapshot, true, cap, ref work)
                        : standard.Normal == null ? standard = WeaponHealthDamage(snapshot, false, cap, ref work) : standard;
                    if (single.Normal == null || single.Critical == null) return null;
                    var (onHit, onCrit) = WeaponHealthRowDamage(input, row, single, cap, ref work);
                    if (onHit == null || onCrit == null) return null;
                    var next = new double[cap + 1];
                    if (!AdvanceWeaponHealth(distribution, next, WeaponHealthOutcome(row), onHit, onCrit, cap, ref work))
                        return null;
                    distribution = next;
                }
            }

            return distribution;
        }

        internal static BetaSnapshot[] BuildSequence(IReadOnlyList<BetaSnapshot> displayed)
        {
            if (displayed.Count < 2 || displayed.Select(snapshot => snapshot.Input.Target).Distinct().Count() != 1)
                return displayed.ToArray();
            var context = new SequenceContext(displayed.Select(snapshot => snapshot.Input).ToArray());
            if (context.Images == null && context.Pool == null && context.Cluster == null && !context.RequiresJointPhysicalShield &&
                !displayed.Any(snapshot => snapshot.Input.HasFirstHitRiders
                    || snapshot.Input.AttackRollModel?.ConsumesEffect == true)) return displayed.ToArray();
            string order = string.Join(",", displayed.Select(snapshot => snapshot.Id));
            var schedule = InterleavedRows(displayed);
            if (schedule != null)
            {
                var rows = displayed.Select(snapshot => new BetaRow[snapshot.Rows.Count]).ToArray();
                foreach (var (group, index) in schedule)
                {
                    var snapshot = displayed[group];
                    var strike = BuildCore(snapshot.Input, snapshot.Id, context, index);
                    rows[group][index] = strike.Rows[0];
                }
                var rebuilt = displayed.Select((snapshot, group) => new BetaSnapshot(snapshot.Id + "-sequence:" + order, snapshot.Input, rows[group]) {
                    RuleCoverage = snapshot.RuleCoverage,
                    SequenceScope = "weapon counts and order from completed native rules; actor ordering remains estimated"
                }).ToArray();
                return ProjectPhysicalDefenseRows(rebuilt, context.Cluster);
            }
            var grouped = displayed.Select(snapshot => {
                var next = BuildCore(snapshot.Input, snapshot.Id + "-sequence:" + order, context);
                next.RuleCoverage = snapshot.RuleCoverage;
                return next;
            }).ToArray();
            return ProjectPhysicalDefenseRows(grouped, context.Cluster);
        }

        static List<(int Group, int Index)> InterleavedRows(IReadOnlyList<BetaSnapshot> displayed)
        {
            if (!displayed.Any(snapshot => snapshot.Input.AttackPositions != null)) return null;
            var result = new List<(int Group, int Index)>();
            bool changed = false;
            foreach (var actor in displayed.Select((snapshot, group) => (snapshot, group)).GroupBy(entry => entry.snapshot.Input.Actor))
            {
                var grouped = actor.SelectMany(entry => entry.snapshot.Rows.Select((row, index) => (entry.group, index,
                    Position: entry.snapshot.Input.AttackPositions?[index] ?? -1))).ToArray();
                var ordered = grouped;
                if (grouped.All(row => row.Position >= 0) && grouped.Select(row => row.Position).Distinct().Count() == grouped.Length)
                {
                    ordered = grouped.OrderBy(row => row.Position).ToArray();
                    changed |= !grouped.SequenceEqual(ordered);
                }
                result.AddRange(ordered.Select(row => (row.group, row.index)));
            }
            return changed ? result : null;
        }
        sealed class SequenceContext
        {
            internal readonly Dictionary<string, int> Rolls = new Dictionary<string, int>();
            internal readonly Dictionary<string, double> RemainingRerolls = new Dictionary<string, double>();
            internal bool UnknownImages, UnknownIndependentAttacks;
            internal readonly Dictionary<string, D20RollLifecycle.FactSlot> IndependentSlots;
            internal readonly AttackSequenceMarginal IndependentAttacks;
            internal readonly MirrorImageSequence Images;
            internal readonly bool TracksImageRerolls;
            internal readonly MitigationMath.PhysicalPoolSequence Pool;
            internal readonly bool RequiresJointPhysicalShield;
            internal readonly ClusteredDr Cluster;
            internal readonly MitigationMath.PhysicalPoolSequence ClusterPool;
            internal SequenceContext(BetaInput[] inputs)
            {
                int images = inputs.Max(input => input.MirrorImages);
                IndependentSlots = ReadIndependentWeaponSlots(inputs);
                if (IndependentSlots != null) IndependentAttacks = new AttackSequenceMarginal(images);
                if (images > 0)
                {
                    Images = new MirrorImageSequence(images);
                    TracksImageRerolls = inputs.All(input => input.MirrorImages == images) && HasSharedWeaponReroll(inputs);
                }
                var defenses = inputs.Select(input => input.DefenseForDamage).ToArray();
                RequiresJointPhysicalShield = NeedsJointPhysicalShield(inputs, defenses);
                var pools = defenses.Select(defense => defense?.PhysicalPool).Where(pool => pool.HasValue)
                    .Select(pool => pool.Value).Distinct().ToArray();
                int firstPool = Array.FindIndex(defenses, defense => defense?.PhysicalPool.HasValue == true);
                var first = firstPool >= 0 ? inputs[firstPool] : null;
                var physical = first?.Components.Where(term => term.Kind == DamageKind.Physical).Take(2).ToArray();
                if (!RequiresJointPhysicalShield && pools.Length == 1 && physical?.Length == 1)
                {
                    var term = physical[0].ToTerm();
                    var protection = defenses[firstPool];
                    Pool = new MitigationMath.PhysicalPoolSequence(MitigationMath.IsImmune(protection, term) ? null : term,
                        MitigationMath.DamageMultiplier(protection, DamageKind.Physical, first.Multiplier),
                        inputs.Sum(input => input.AttackPenalties.Count), pools[0], images, MitigationMath.DamageFactor(protection, term),
                        mode: protection.CriticalDamageRule);
                }
                Cluster = ClusteredDr.Create(inputs);
                ClusterPool = Cluster?.CreatePool(inputs.Sum(input => input.AttackPenalties.Count), images);
            }
        }

        sealed class ClusteredDr
        {
            internal string Unavailable;
            internal ClusteredAttackKind Kind;
            internal int Limit, InitialBlocked;
            internal bool UsesShield, NeedsBypassProjection;

            internal MitigationMath.PhysicalPoolSequence CreatePool(int count, int images) => Limit > 0 && !UsesShield && !NeedsBypassProjection
                ? new MitigationMath.PhysicalPoolSequence(new DamageTerm(0, 1, 0, true), 1, count,
                    (Limit, Limit), images, alreadyBlocked: InitialBlocked) : null;

            internal bool Applies(BetaInput input, DefenseProfile defense) => input.FullAttack && defense != null
                && (defense.ClusteredWeapon & Kind) != 0;

            internal static ClusteredDr Create(BetaInput[] inputs)
            {
                var candidates = inputs.Select(input => (Input: input, Defense: input.DefenseForDamage)).ToArray();
                if (!candidates.Any(row => row.Input.FullAttack && row.Defense?.ClusteredPhysicalDR == true)) return null;
                if (!HasKnownWeaponOrder(inputs))
                    return new ClusteredDr { Unavailable = "응집 공격의 첫 타격·무기 순서 미확인" };
                if (inputs.Length > 1) candidates = candidates.OrderBy(row => row.Input.AttackPositions[0]).ToArray();

                var first = candidates[0].Defense;
                var starts = first?.ClusteredStart ?? ClusteredAttackKind.None;
                var kind = starts != 0 ? starts : first?.ClusteredCarry ?? ClusteredAttackKind.None;
                if (kind == 0) return null;
                var result = new ClusteredDr { Kind = kind };
                if (kind != ClusteredAttackKind.Ranged && kind != ClusteredAttackKind.Unarmed)
                { result.Unavailable = "응집 공격의 초기 무기 유형 미확인"; return result; }
                var qualifying = candidates.Where(row => row.Input.FullAttack && row.Defense != null && (row.Defense.ClusteredWeapon & kind) != 0).ToArray();
                result.NeedsBypassProjection = qualifying.Any(row => row.Input.Components.Any(component => component.HasDefenseBypass && component.Kind == DamageKind.Physical));
                if (qualifying.Any(row => row.Defense.HasConsumablePool && !(row.Defense.HasEnergyPool && row.Defense.OrderedEnergySourcesKnown)))
                { result.Unavailable = "응집 공격과 추가 소모형 방어의 공동 감소 순서 미확인"; return result; }
                result.UsesShield = candidates.Any(row => HasPhysicalPool(row.Defense) || row.Defense?.HasEnergyPool == true);
                int maximum = qualifying.Select(row => Math.Max(PhysicalReduction(row.Defense,
                    row.Input.Components.Any(component => component.Kind == DamageKind.Physical && component.IgnoreImmunities)),
                    row.Defense.PhysicalSequenceSources.Where(source => source.Remaining > 0).Select(source => source.PerHit)
                        .DefaultIfEmpty(row.Defense.PhysicalPool?.PerHit ?? 0).Max())).DefaultIfEmpty().Max();
                if (maximum <= 0) return null;
                result.Limit = maximum;
                result.InitialBlocked = starts != 0 ? 0 : Math.Min(maximum, first.ClusteredSpent);
                return result;
            }

            internal static int PhysicalReduction(DefenseProfile defense, bool ignoreImmunities = false)
                => defense != null && !MitigationMath.IsImmune(defense, DamageKind.Physical, ignoreImmunities) &&
                    defense.Reduction.TryGetValue(DamageKind.Physical, out int reduction) ? reduction : 0;
        }

        static bool HasKnownWeaponOrder(BetaInput[] inputs)
        {
            if (inputs.Length < 2)
                return inputs.Length == 1 && (inputs[0].AttackPositions == null ||
                    inputs[0].AttackCountSource == "completed-full-attack-counts" && inputs[0].FullAttackGroupCount == 1);
            return inputs.All(input => input.Actor == inputs[0].Actor && input.Target == inputs[0].Target && input.AttackPositions != null &&
                (input.FullAttackGroupCount == 0 || input.FullAttackGroupCount == inputs.Length) && input.AttackCountSource == "completed-full-attack-counts") &&
                inputs.SelectMany(input => input.AttackPositions).Distinct().Count() == inputs.Sum(input => input.AttackPenalties.Count);
        }
        static BetaSnapshot BuildCore(BetaInput input, string id, SequenceContext sequence, int? strikeIndex = null)
        {
            if (input == null || string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Missing beta model input");
            var rows = new List<BetaRow>();
            var images = input.MirrorImages > 0 ? sequence?.Images ?? new MirrorImageSequence(input.MirrorImages) : null;
            int count = input.AttackPenalties.Count;
            var defense = input.DefenseForDamage;
            var standard = input.DamageKnown ? input.DamageTerms() : (null, null);
            DamageSummary? amplifiedNormal = null, amplifiedCritical = null;
            if (input.OutgoingDamageFactor > 0)
            {
                amplifiedNormal = SummarizeOutgoingDamage(standard.Item1, 1, defense, input.OutgoingDamageFactor);
                amplifiedCritical = SummarizeOutgoingDamage(standard.Item2, input.Multiplier, defense, input.OutgoingDamageFactor);
            }
            var physical = standard.Normal?.Where(term => term.Kind == DamageKind.Physical).Take(2).ToArray();
            MeanWeaponShieldApproximation shieldApproximation = null;
            var cluster = sequence != null ? sequence.Cluster : ClusteredDr.Create(new[] { input });
            bool clusterEligible = cluster?.Applies(input, defense) == true;
            int clusteredReduction = ClusteredDr.PhysicalReduction(defense);
            var clusteredDR = sequence != null ? sequence.ClusterPool : cluster?.CreatePool(count, input.MirrorImages);
            var physicalTerm = physical?.Length == 1 ? physical[0] : null;
            bool physicalImmune = MitigationMath.IsImmune(defense, physicalTerm);
            double physicalFactor = MitigationMath.DamageFactor(defense, physicalTerm);
            int physicalMultiplier = MitigationMath.DamageMultiplier(defense, DamageKind.Physical, input.Multiplier);
            var criticalDamageRule = defense?.CriticalDamageRule ?? CriticalDamageMode.Normal;
            bool clustered = clusterEligible && clusteredDR != null && clusteredReduction > 0 && physicalTerm != null && !physicalImmune;
            string clusterIssue = input.FullAttack && defense?.ClusteredPhysicalDR == true
                ? cluster?.Unavailable ?? (cluster?.UsesShield == true ? "응집 공격과 소모형 보호막의 공동 감소 상태 미확인" :
                    cluster?.NeedsBypassProjection == true ? "방어 무시와 응집 공격의 누적 감소 순서 미확인" : null) : null;
            if (clustered)
            {
                clusteredDR.SetDamage(physicalTerm, physicalMultiplier, physicalFactor, criticalDamageRule);
                defense = SupportedCombatRules.Copy(defense);
                defense.Reduction[DamageKind.Physical] = 0;
            }
            bool jointShield = sequence?.RequiresJointPhysicalShield == true || HasMultiplePhysicalShields(defense);
            bool usesPool = !jointShield && defense?.Complete == true && defense.PhysicalPool.HasValue
                && physicalTerm != null && !physicalImmune;
            var physicalPool = sequence?.Pool ?? (usesPool
                ? new MitigationMath.PhysicalPoolSequence(physicalTerm, physicalMultiplier, count, defense.PhysicalPool.Value, input.MirrorImages, physicalFactor,
                    mode: criticalDamageRule)
                : null);
            bool bypassWithPool = MitigationMath.HasStatefulProtection(defense) &&
                input.Components.Any(component => component.HasDefenseBypass);
            if (sequence?.Pool != null)
                physicalPool.SetDamage(usesPool ? physicalTerm : null, physicalMultiplier, physicalFactor, criticalDamageRule);
            if (!input.DamageKnown) physicalPool?.Invalidate();
            if (bypassWithPool) physicalPool?.Invalidate();
            if (clusterEligible && (!input.DamageKnown || defense?.Complete != true || physical?.Length > 1)) clusteredDR?.Invalidate();
            var model = input.AttackRollModel;
            var independentSlots = sequence == null ? ReadIndependentWeaponSlots(new[] { input }) : sequence.IndependentSlots;
            var independentAttacks = independentSlots == null ? null
                : sequence?.IndependentAttacks ?? new AttackSequenceMarginal(input.MirrorImages);
            bool unknownIndependentAttacks = sequence?.UnknownIndependentAttacks == true;
            var consuming = model?.ReadSingleConsumableAttackFact();
            bool suppressThreats = defense?.SuppressesWeaponCriticalThreats == true;
            bool criticalRuleUnknown = defense?.WeaponCriticalThreats == CriticalThreatState.Unknown;
            bool tracked = independentSlots == null && !input.AutomaticHit && consuming != null && !criticalRuleUnknown && input.ConcealmentMiss.HasValue
                && (images == null || (sequence?.TracksImageRerolls ?? HasSharedWeaponReroll(new[] { input })))
                && (suppressThreats || input.ConfirmationBonus.HasValue || input.AutomaticConfirmation)
                && (model.CanResolveSingleProjectileConsumption || defense?.HasConsumablePool != true && !usesPool && !clustered);
            bool rerollWithOrderedDefense = (tracked || independentSlots != null) && (clusterEligible || input.HasPhysicalProtection || input.HasEnergyProtection);
            double remaining = 1;
            if (tracked && sequence != null && sequence.RemainingRerolls.TryGetValue(consuming.FactKey, out var previous))
                remaining = previous;
            bool unknownRerollState = double.IsNaN(remaining);
            tracked &= !unknownRerollState;
            var remainingModifiers = tracked ? model.AttackModifiersAfterConsumption(consuming.FactKey) : null;
            bool uniform = tracked && model.Modifiers.All(modifier => !modifier.OnlyIfFailed && !modifier.OnlyIfSuccess);
            var uniformTrackedOutcomes = uniform ? D20.Outcomes(model.Modifiers, null, trackLifecycle: true) : null;
            var uniformDepletedOutcomes = uniform ? D20.Outcomes(remainingModifiers, null) : null;
            bool unknownImages = sequence?.UnknownImages == true;
            int end = strikeIndex.HasValue ? strikeIndex.Value + 1 : count;
            for (int i = strikeIndex ?? 0; i < end; i++)
            {
                var (terms, criticalTerms) = input.DamageKnown && input.UsesOpeningAttackDamage(i)
                    ? input.DamageTerms(openingAttack: true) : standard;
                var row = new BetaRow { Index = i, Penalty = input.AttackPenalties[i], AB = input.AttackBonus - input.AttackPenalties[i], AC = input.AC };
                var attack = new AttackRollProjection(row.AB, row.AC, input.AlwaysChance);
                int threatEdge = input.AutomaticThreat ? 1 : input.CriticalEdge;
                int confirmationArmor = checked(row.AC + input.ConfirmationArmorDelta);
                int confirmationBonus = input.ConfirmationBonus.GetValueOrDefault();
                double sightPass = 1 - input.ConcealmentMiss.GetValueOrDefault();
                (row.HitAcOnly, double threatChance, double nearMissChance) = attack.Evaluate(null, threatEdge);
                double confirmChance = input.AutomaticConfirmation ? 1 : attack.Confirmation(null, confirmationBonus, confirmationArmor);
                var rollModel = input.AutomaticHit ? null : input.AttackRollModel;
                (double Hit, double Critical, double NearMiss)? trackedAttack = null;
                ProjectileRerollSequence transition = null;
                if (independentAttacks != null && rollModel != null)
                {
                    if (!unknownIndependentAttacks && !criticalRuleUnknown && input.ConcealmentMiss.HasValue
                        && (suppressThreats || input.AutomaticConfirmation || input.ConfirmationBonus.HasValue))
                        transition = ProjectileRerollSequence.ReadIndependent(rollModel, row.AB, row.AC, suppressThreats ? 21 : threatEdge,
                            input.AlwaysChance, confirmationBonus, confirmationArmor, input.AutomaticConfirmation,
                            input.FortificationChance, sightPass, independentSlots, independentAttacks.RemovedStates);
                    row.RerollTransition = transition;
                    row.RollProbabilityAvailable = transition != null;
                    if (transition == null)
                    {
                        unknownIndependentAttacks = true;
                        if (sequence != null) sequence.UnknownIndependentAttacks = true;
                    }
                }
                else if (tracked)
                {
                    int edge = suppressThreats ? 21 : threatEdge;
                    var trackedOutcomes = uniformTrackedOutcomes ?? attack.Outcomes(model, trackLifecycle: true);
                    var depletedOutcomes = uniformDepletedOutcomes ?? attack.OutcomesWithoutConsumption(remainingModifiers);
                    transition = ProjectileRerollSequence.Read(trackedOutcomes, depletedOutcomes, row.AB, row.AC, edge,
                        input.AlwaysChance, confirmationBonus, confirmationArmor, input.AutomaticConfirmation, input.FortificationChance, sightPass);
                    row.RerollTransition = transition;
                    row.HitAcOnly = remaining * attack.Evaluate(trackedOutcomes, threatEdge).Hit
                        + (1 - remaining) * attack.Evaluate(depletedOutcomes, threatEdge).Hit;
                    trackedAttack = transition.Marginal(ref remaining);
                }
                else if (rollModel != null)
                {
                    int ordinal = i;
                    if (sequence != null)
                    { sequence.Rolls.TryGetValue(input.Actor, out ordinal); sequence.Rolls[input.Actor] = ordinal + 1; }
                    row.RollProbabilityAvailable = !unknownRerollState && rollModel.Complete && (!rollModel.ConsumesEffect || ordinal == 0);
                    if (row.RollProbabilityAvailable)
                    {
                        var outcomes = attack.Outcomes(rollModel);
                        (row.HitAcOnly, threatChance, nearMissChance) = attack.Evaluate(outcomes, threatEdge);
                        confirmChance = input.AutomaticConfirmation ? 1 : attack.Confirmation(rollModel, confirmationBonus, confirmationArmor);
                    }
                }
                bool unknownConfirmation = !input.AutomaticHit && (criticalRuleUnknown
                    || !suppressThreats && !input.AutomaticConfirmation && !input.ConfirmationBonus.HasValue);
                row.RollProbabilityAvailable &= input.AutomaticHit || !unknownImages && !unknownConfirmation;
                if (!row.RollProbabilityAvailable)
                {
                    // An unknown hit cannot advance shared defenses using a fair
                    // die fallback. Preserve the damage formula, invalidate totals.
                    physicalPool?.Invalidate();
                    clusteredDR?.Invalidate();
                    if (images != null) { unknownImages = true; if (sequence != null) sequence.UnknownImages = true; }
                    row.AfterDefense = new MitigatedResult { Reason = criticalRuleUnknown ? "치명타 면역 우회 조건 미확인"
                        : unknownConfirmation ? "치명타 확인 보정 미확인" : "재굴림의 동적/소모 효과 또는 앞선 거울상 소모 미확인" };
                    if (input.DamageKnown) { row.Normal = DamageMath.Summarize(terms, 1); row.Critical = DamageMath.Summarize(criticalTerms, input.Multiplier); }
                    rows.Add(row); continue;
                }
                row.HitAcOnly = DamageMath.NormalizeProbability(row.HitAcOnly);
                double hitBeforeImages = input.AutomaticHit ? 1 : trackedAttack?.Hit ?? row.HitAcOnly * sightPass;
                double nearMissBeforeImages = input.AutomaticHit ? 0 : trackedAttack?.NearMiss ?? nearMissChance * sightPass;
                double critBeforeImages = input.AutomaticHit
                    ? input.AutomaticThreat && input.AutomaticConfirmation ? 1 : 0
                    : suppressThreats ? 0 : Math.Min(hitBeforeImages, trackedAttack?.Critical
                        ?? AttackRollProjection.Critical(threatChance, confirmChance, input.FortificationChance) * sightPass);
                row.BeforeImages = AttackOutcome.FromRoll(hitBeforeImages, critBeforeImages, nearMissBeforeImages);
                if (independentAttacks != null)
                {
                    var result = independentAttacks.Advance(transition, row.BeforeImages.Value, ignoreImages: input.AutomaticHit);
                    if (input.AutomaticHit) row.HitAcOnly = 1;
                    else if (transition != null) row.HitAcOnly = DamageMath.NormalizeProbability(result.ArmorHit);
                    hitBeforeImages = result.BeforeHit;
                    critBeforeImages = result.BeforeCritical;
                    nearMissBeforeImages = result.BeforeNearMiss;
                    row.BeforeImages = AttackOutcome.FromRoll(hitBeforeImages, critBeforeImages, nearMissBeforeImages);
                    row.Hit = result.Hit;
                    row.Crit = result.Critical;
                    row.MirrorImageConsumed = result.ImagesUsed;
                }
                else if (input.AutomaticHit)
                {
                    // The explicit AutoHit branch returns before a confirmation die,
                    // mirror images and the d100 fortification check.
                    row.HitAcOnly = row.Hit = 1;
                    row.Crit = critBeforeImages;
                }
                else if (images != null && transition != null)
                {
                    (row.Hit, row.Crit) = images.Apply(transition);
                    row.MirrorImageConsumed = images.LastConsumed;
                }
                else
                {
                    double realTarget = images?.Apply(row.BeforeImages.Value) ?? 1;
                    row.MirrorImageConsumed = images?.LastConsumed ?? 0;
                    row.Hit = hitBeforeImages * realTarget;
                    row.Crit = critBeforeImages * realTarget;
                }
                if (input.DamageKnown)
                {
                    row.Normal = DamageMath.Summarize(terms, 1);
                    row.Critical = DamageMath.Summarize(criticalTerms, input.Multiplier);
                    row.ExpectedRaw = DamageMath.Expected(row.Hit, row.Crit, row.Normal.Value.Mean, row.Critical.Value.Mean);
                    row.AfterDefense = physical.Length > 1
                        ? new MitigatedResult { Reason = "여러 물리 피해 구성의 개별 관통/순서 미확인" }
                        : MitigationMath.Calculate(terms, criticalTerms, input.Multiplier, row.Hit, row.Crit, defense);
                    if (amplifiedNormal.HasValue && amplifiedCritical.HasValue && row.AfterDefense.Available)
                    {
                        row.Normal = row.AfterDefense.Normal = amplifiedNormal.Value;
                        row.Critical = row.AfterDefense.Critical = amplifiedCritical.Value;
                        row.ExpectedRaw = row.AfterDefense.Expected = DamageMath.Expected(row.Hit, row.Crit,
                            amplifiedNormal.Value.Mean, amplifiedCritical.Value.Mean);
                    }
                    else if (input.OutgoingDamageFactor > 0 && row.AfterDefense.Available)
                    {
                        row.AfterDefense.Approximate = true;
                        row.AfterDefense.ApproximationAssumptions = "비례 피해 주사위 분포 계산 한도";
                    }
                    if (bypassWithPool)
                        row.AfterDefense = new MitigatedResult { Reason = "방어 무시와 소모형 보호막의 잔량 변화 미확인" };
                    else if (jointShield && HasPhysicalPool(defense))
                        row.AfterDefense = new MitigatedResult { Reason = "여러 물리 보호막의 등록 순서와 잔량 변화 미확인" };
                    else if (physicalPool != null)
                        row.AfterDefense = physicalPool.Apply(row.AfterDefense, row.Hit, row.Crit,
                            hitBeforeImages, critBeforeImages, nearMissBeforeImages, input.AutomaticHit || input.MirrorImages == 0);
                    if (clustered)
                    {
                        row.AfterDefense = clusteredDR.Apply(row.AfterDefense, row.Hit, row.Crit,
                            hitBeforeImages, critBeforeImages, nearMissBeforeImages, input.AutomaticHit || input.MirrorImages == 0, clusteredReduction);
                        if (row.AfterDefense.Available) row.AfterDefense.Reason = "readonly-clustered-physical-DR";
                    }
                    else if (clusterIssue != null && defense.PhysicalPool.HasValue)
                        row.AfterDefense = new MitigatedResult { Reason = clusterIssue };
                    if (transition == null && rollModel?.ConsumesEffect == true)
                    {
                        row.ExpectedRaw = null;
                        row.AfterDefense = new MitigatedResult { Reason = "초기 명중 뒤 소모되는 재굴림 효과의 치명타 확인 미확인" };
                        physicalPool?.Invalidate();
                        clusteredDR?.Invalidate();
                    }
                    else if (row.AfterDefense?.Available != true)
                    {
                        if (shieldApproximation == null) shieldApproximation = new MeanWeaponShieldApproximation(input.DefenseForDamage, input.FullAttack);
                        var approximate = shieldApproximation.Apply(terms, criticalTerms, input.Multiplier, row.Hit, row.Crit);
                        if (approximate != null)
                        {
                            approximate.ApproximationAssumptions += " · 원래 미확인: " + row.AfterDefense?.Reason;
                            row.AfterDefense = approximate;
                        }
                    }
                }
                if (rerollWithOrderedDefense && row.AfterDefense?.Available == true && !row.AfterDefense.Approximate)
                {
                    // The sequential solver replaces this result when it can resolve both states.
                    row.AfterDefense.Approximate = true;
                    row.AfterDefense.ApproximationAssumptions = "재굴림 소모와 방어 잔량의 공동 분포 미확인";
                }
                if (!clustered) clusteredDR?.AdvanceImages(hitBeforeImages, nearMissBeforeImages, input.AutomaticHit || input.MirrorImages == 0);
                if (i == 0 && input.Manyshot && row.ExpectedRaw.HasValue)
                {
                    // The second projectile shares the hit. The observed critical dice
                    // formula carries over; the second arrow does not multiply flat bonuses.
                    var secondNormal = AdditionalArrowTerms(terms);
                    var extraNormal = secondNormal.Length == 0 ? default : DamageMath.Summarize(secondNormal, 1);
                    var secondCritical = AdditionalArrowTerms(criticalTerms, input.Multiplier);
                    var extraCrit = secondCritical.Length == 0 ? default : DamageMath.Summarize(secondCritical, 1);
                    row.Normal = Combine(row.Normal.Value, extraNormal);
                    row.Critical = Combine(row.Critical.Value, extraCrit);
                    row.ExpectedRaw = DamageMath.Expected(row.Hit, row.Crit, row.Normal.Value.Mean, row.Critical.Value.Mean);
                    bool unresolved = physicalPool != null || defense?.HasConsumablePool == true
                        || clustered && DamageMath.Summarize(physical, 1).Min * physicalFactor < clusteredReduction;
                    if (unresolved)
                    {
                        physicalPool?.Invalidate(); clusteredDR?.Invalidate();
                        row.AfterDefense = new MitigatedResult { Reason = "다중 사격의 후속 화살 보호막 잔량 미확인" };
                    }
                    else row.AfterDefense = AddExtraArrow(row.AfterDefense, terms, criticalTerms, input.Multiplier, defense, row.Hit, row.Crit);
                }
                if (clusterIssue != null && row.AfterDefense?.Available == true && !row.AfterDefense.Approximate)
                {
                    row.AfterDefense.Approximate = true;
                    row.AfterDefense.ApproximationAssumptions = clusterIssue + " · 타격별 DR 적용";
                }
                rows.Add(row);
            }
            if (sequence != null && independentSlots == null && model?.ConsumesEffect == true)
                foreach (var modifier in model.Modifiers)
                    if ((modifier.ConsumeWhenApplied || modifier.ConsumeOn20) && !string.IsNullOrEmpty(modifier.FactKey))
                        sequence.RemainingRerolls[modifier.FactKey] = tracked ? remaining : double.NaN;
            return new BetaSnapshot(id, input, rows) { SequenceScope = sequence == null ? null
                : "displayed attack order; shared mirror images and supported physical pool; actual scheduling order not certified" };
        }
    }

    internal sealed class MirrorImageSequence
    {
        readonly double[] remaining;
        double[] spent;
        internal double LastConsumed { get; private set; }

        internal MirrorImageSequence(int count)
        {
            remaining = new double[count + 1];
            remaining[count] = 1;
        }

        // Ascending order updates lower states after their original mass has been processed.
        internal double Apply(AttackOutcome outcome)
        {
            double consumed = 0;
            double realTarget = Advance(remaining, ref consumed);
            if (spent != null) realTarget += Advance(spent, ref consumed);
            LastConsumed = consumed;
            return realTarget;

            double Advance(double[] weights, ref double removedTotal)
            {
                double target = weights[0];
                for (int images = 1; images < weights.Length; images++)
                {
                    outcome.AgainstImages(images, out double consume);
                    target += weights[images] * AttackOutcome.BodyShare(images);
                    double removed = weights[images] * consume;
                    weights[images] -= removed;
                    weights[images - 1] += removed;
                    removedTotal += removed;
                }
                return target;
            }
        }

        internal (double Hit, double Crit) Apply(ProjectileRerollSequence transition)
            => AdvanceReroll(transition, default, includeHits: true, ignoreImages: false);

        internal void AdvanceAllMiss(ProjectileRerollSequence transition, AttackOutcome independent, bool ignoreImages)
            => AdvanceReroll(transition, independent, includeHits: false, ignoreImages);

        internal double AllMiss => DamageMath.NormalizeProbability(remaining.Sum() + (spent?.Sum() ?? 0));

        (double Hit, double Crit) AdvanceReroll(ProjectileRerollSequence transition, AttackOutcome independent,
            bool includeHits, bool ignoreImages)
        {
            spent ??= new double[remaining.Length];
            double hit = 0, crit = 0, consumed = 0;
            var retainedRoll = ProjectileRerollSequence.ForState(transition, independent, active: true);
            var spentRoll = ProjectileRerollSequence.ForState(transition, independent, active: false);
            // Both outcomes can only keep or lower the image count. Read the old spent
            // weight before writing branches that consume the reroll on this strike.
            for (int images = 0; images < remaining.Length; images++)
            {
                double wasRetained = remaining[images], wasSpent = spent[images];
                remaining[images] = spent[images] = 0;
                Advance(retainedRoll.Retained, wasRetained, remaining, images);
                Advance(retainedRoll.Spent, wasRetained, spent, images);
                Advance(spentRoll.Spent, wasSpent, spent, images);
            }
            LastConsumed = consumed;
            return (hit, crit);

            void Advance(AttackOutcome outcome, double weight, double[] destination, int images)
            {
                if (weight <= 0) return;
                var againstImages = outcome.AgainstImages(ignoreImages ? 0 : images, out double removed);
                hit += weight * againstImages.Hit;
                crit += weight * againstImages.Critical;
                destination[images] += weight * (includeHits ? againstImages.Total : againstImages.Miss);
                if (removed <= 0) return;
                destination[images - 1] += weight * removed;
                consumed += weight * removed;
            }
        }

        internal static double NearMiss(int ab, int ac, bool alwaysChance = false)
        {
            return new AttackRollProjection(ab, ac, alwaysChance).Evaluate(null, 21).NearMiss;
        }
    }
    public enum BetaComparisonStatus { ComparedPartialModel, InputsChanged, PreviewExpired, AttackModeChanged, UnmodeledAttack, PairChanged, NoComparableFields }
    public sealed class BetaComparison
    {
        public BetaSnapshot Preview { get; internal set; }
        internal FrozenDiagnosticJson HealthAtBegin;
        internal bool HealthCapturedAtBegin;
        internal FrozenDiagnosticJson InputAtBegin;
        internal FrozenDiagnosticJson RetainedDisplayEvidence;
        public AttackRowLink AttackLink { get; internal set; }
        public BetaRow Row { get; internal set; }
        internal BetaRow PreviousRow { get; set; }
        internal bool Rolled { get; set; }
        public BetaComparisonStatus Status { get; internal set; }
        public IReadOnlyList<string> InputChanges { get; internal set; }
        public long DisplayAgeAtBeginMs { get; internal set; }
        public long AttackDurationMs { get; internal set; }
        public int ActualAB { get; internal set; }
        public int ActualAC { get; internal set; }
        public int? ActualRolls { get; internal set; }
        public int? ActualSides { get; internal set; }
        public int? ActualBonus { get; internal set; }
        public IReadOnlyList<string> Differences { get; internal set; }
        public IReadOnlyList<string> ComparedFields { get; internal set; }
        public IReadOnlyList<DamageComponentSnapshot> ActualComponents { get; internal set; }
        public bool HasDifference { get { return Status == BetaComparisonStatus.ComparedPartialModel && Differences.Count > 0; } }
    }
    public sealed class BetaTracker
    {
        sealed class Pending { internal FrozenDiagnosticJson InputAtBegin; internal AttackRowLink Link; internal FrozenDiagnosticJson DisplayedHealth; internal BetaSnapshot Preview; internal BetaRow Row, PreviousRow; internal BetaComparisonStatus Status; internal long Time, DisplayAge; internal string[] Changes; }
        sealed class Displayed { internal FrozenDiagnosticJson Health; internal BetaSnapshot Preview; internal long Time; }
        readonly Dictionary<string, Displayed> shown = new Dictionary<string, Displayed>();
        readonly Dictionary<string, Pending> pending = new Dictionary<string, Pending>();
        static string Key(BetaInput input) { return input.Actor + "|" + input.Target + "|" + input.Weapon; }
        public void Shown(BetaSnapshot snapshot, long now)
        {
            if (shown.Count >= 32 && !shown.ContainsKey(Key(snapshot.Input))) shown.Remove(shown.OrderBy(p => p.Value.Time).First().Key);
            shown[Key(snapshot.Input)] = new Displayed { Preview = snapshot, Health = snapshot.DisplayedHealth, Time = now };
        }
        public void Invalidate() { shown.Clear(); pending.Clear(); }
        public bool HasPair(string actor, string target)
        { return shown.Values.Any(v => v.Preview.Input.Actor == actor && v.Preview.Input.Target == target); }
        public void Begin(string eventId, BetaInput current, int index, bool fullAttack, long now, string actualWeapon = null, AttackRowLink attackLink = null, Dictionary<string, object> targetArmorAtBegin = null)
        {
            foreach (var key in pending.Where(p => now < p.Value.Time || now - p.Value.Time > 10000).Select(p => p.Key).ToArray()) pending.Remove(key);
            if (current == null || !HasPair(current.Actor, current.Target) || string.IsNullOrEmpty(eventId)) return;
            Displayed displayed;
            if (!shown.TryGetValue(Key(current), out displayed)) displayed = shown.Values.First(v => v.Preview.Input.Actor == current.Actor && v.Preview.Input.Target == current.Target);
            var preview = displayed.Preview;
            if (pending.Count >= 32) pending.Remove(pending.OrderBy(p => p.Value.Time).First().Key);
            var changes = new List<string>();
            var previous = preview.Input;
            if (previous.Source != current.Source) changes.Add("Source");
            if (previous.AttackBonus != current.AttackBonus) changes.Add("AB");
            if (previous.AC != current.AC) changes.Add("AC");
            if (previous.BAB != current.BAB) changes.Add("BAB");
            if (previous.Rolls != current.Rolls || previous.Sides != current.Sides || previous.Bonus != current.Bonus) changes.Add("WeaponDamage");
            if (previous.CriticalEdge != current.CriticalEdge || previous.Multiplier != current.Multiplier) changes.Add("Critical");
            if (previous.PendingAttack != current.PendingAttack || previous.PendingDamage != current.PendingDamage) changes.Add("PendingModifiers");
            if (previous.Manyshot != current.Manyshot) changes.Add("Manyshot");
            if (previous.Components.Count != current.Components.Count || !previous.Components.Zip(current.Components,
                (left, right) => left.Kind == right.Kind && left.Rolls == right.Rolls && left.Sides == right.Sides
                    && left.Bonus == right.Bonus && left.Multiplies == right.Multiplies).All(equal => equal))
                changes.Add("DamageComponents");
            if (previous.Grip != current.Grip) changes.Add("Grip");
            if (!previous.AttackPenalties.SequenceEqual(current.AttackPenalties)) changes.Add("AttackPattern");
            if (!previous.ModifierNotes.SequenceEqual(current.ModifierNotes)) changes.Add("ModifierEvidence");
            if (!previous.DefenseNotes.SequenceEqual(current.DefenseNotes)) changes.Add("DefenseEvidence");
            if (previous.ConcealmentMiss != current.ConcealmentMiss) changes.Add("Concealment");
            if (previous.MirrorImages != current.MirrorImages) changes.Add("MirrorImages");
            if (previous.Defense?.PhysicalPool != current.Defense?.PhysicalPool) changes.Add("PhysicalPool");
            if (previous.ActorState != current.ActorState) changes.Add("ActorState");
            if (previous.TargetState != current.TargetState) changes.Add("TargetState");
            if (previous.ActionPlanState != current.ActionPlanState) changes.Add("ActionPlanState");
            if (previous.FullAttack != current.FullAttack) changes.Add("FullAttack");
            if (previous.Signature != current.Signature) changes.Add("ContextSignature");
            var beginEvidence = BetaInputEvidence.Capture(current);
            if (targetArmorAtBegin != null) beginEvidence["targetArmorAtBegin"] = targetArmorAtBegin;
            var p = new Pending { Preview = preview, DisplayedHealth = displayed.Health, Time = now, DisplayAge = now - displayed.Time,
                Changes = changes.ToArray(), Status = BetaComparisonStatus.ComparedPartialModel,
                Link = attackLink, InputAtBegin = FrozenDiagnosticJson.Capture(beginEvidence) };
            int rowIndex = attackLink != null ? attackLink.Exact ? attackLink.WeaponOrdinal : -1 : current.NaturalWeapon && index >= 0 ? 0 : index;
            bool linkedPenaltyMatches = attackLink == null || rowIndex >= 0 && rowIndex < preview.Rows.Count
                && preview.Rows[rowIndex].Penalty == attackLink.Penalty && (preview.Input.AttackPositions == null ||
                    preview.Input.AttackPositions[rowIndex] == attackLink.PlanIndex);
            if (now < displayed.Time || now - displayed.Time > 2000) p.Status = BetaComparisonStatus.PreviewExpired;
            else if (preview.Input.Weapon != current.Weapon || preview.Input.Weapon != (actualWeapon ?? current.Weapon) || preview.Input.Turn != current.Turn) p.Status = BetaComparisonStatus.PairChanged;
            else if (preview.Input.FullAttack != fullAttack) p.Status = BetaComparisonStatus.AttackModeChanged;
            else if (attackLink != null && (!attackLink.Exact || !linkedPenaltyMatches)) p.Status = BetaComparisonStatus.UnmodeledAttack;
            else if (preview.Input.Signature != current.Signature)
            {
                p.Status = BetaComparisonStatus.InputsChanged;
                if (rowIndex >= 0 && rowIndex < preview.Rows.Count) p.PreviousRow = preview.Rows[rowIndex];
            }
            else if (rowIndex < 0 || rowIndex >= preview.Rows.Count) p.Status = BetaComparisonStatus.UnmodeledAttack;
            else p.Row = preview.Rows[rowIndex];
            pending[eventId] = p;
        }
        public void Cancel(string eventId) { if (eventId != null) pending.Remove(eventId); }
        public BetaComparison Finish(string eventId, string actor, string target, string weapon, bool rolled,
            int ab, int ac, int? rolls, int? sides, int? bonus, long now, int componentCount = -1,
            IReadOnlyList<DamageComponentSnapshot> actualComponents = null)
        {
            Pending p;
            if (eventId == null || !pending.TryGetValue(eventId, out p)) return null;
            pending.Remove(eventId);
            var result = new BetaComparison { Preview = p.Preview, AttackLink = p.Link, InputAtBegin = p.InputAtBegin, HealthAtBegin = p.DisplayedHealth, HealthCapturedAtBegin = true, Row = p.Row, Status = p.Status,
                InputChanges = Array.AsReadOnly(p.Changes), DisplayAgeAtBeginMs = p.DisplayAge, AttackDurationMs = now - p.Time,
                ActualAB = ab, ActualAC = ac, ActualRolls = rolls, ActualSides = sides, ActualBonus = bonus,
                ActualComponents = actualComponents == null ? null : Array.AsReadOnly(actualComponents.ToArray()),
                Differences = Array.AsReadOnly(new string[0]), ComparedFields = Array.AsReadOnly(new string[0]) };
            result.Rolled = rolled;
            if (now < p.Time || now - p.Time > 10000) result.Status = BetaComparisonStatus.PreviewExpired;
            if (result.Status == BetaComparisonStatus.InputsChanged && p.Preview.Input.Actor == actor
                && p.Preview.Input.Target == target && p.Preview.Input.Weapon == weapon) result.PreviousRow = p.PreviousRow;
            if (result.Status != BetaComparisonStatus.ComparedPartialModel) return result;
            if (p.Preview.Input.Actor != actor || p.Preview.Input.Target != target || p.Preview.Input.Weapon != weapon)
            { result.Status = BetaComparisonStatus.PairChanged; return result; }
            var differences = new List<string>();
            var compared = new List<string>();
            if (rolled) { compared.Add("AB"); compared.Add("AC"); }
            if (rolled && p.Row.AB != ab) differences.Add("AB");
            if (rolled && p.Row.AC != ac) differences.Add("AC");
            if (p.Preview.Input.DamageKnown)
            {
                if (rolls.HasValue && sides.HasValue)
                { compared.Add("WeaponDice"); if (rolls != p.Preview.Input.Rolls || sides != p.Preview.Input.Sides) differences.Add("WeaponDice"); }
                if (bonus.HasValue)
                { compared.Add("WeaponBonus"); if (bonus != p.Preview.Input.Bonus) differences.Add("WeaponBonus"); }
                if (componentCount >= 0)
                { compared.Add("DamageComponents"); if (componentCount != p.Preview.Input.WeaponStatsComponentCount) differences.Add("DamageComponents"); }
                if (actualComponents != null)
                    for (int i = 0; i < Math.Min(actualComponents.Count, p.Preview.Input.WeaponStatsComponentCount); i++)
                    {
                        var actual = actualComponents[i]; var predicted = p.Preview.Input.Components[i];
                        string name = "Damage[" + (i + 1) + "]";
                        compared.Add(name);
                        if (actual.Kind != predicted.Kind || actual.Rolls != predicted.Rolls || actual.Sides != predicted.Sides || actual.Bonus != predicted.Bonus ||
                            actual.IgnoreReduction != predicted.IgnoreReduction || actual.IgnoreImmunities != predicted.IgnoreImmunities)
                            differences.Add(name);
                    }
            }
            result.Differences = Array.AsReadOnly(differences.ToArray());
            result.ComparedFields = Array.AsReadOnly(compared.ToArray());
            if (compared.Count == 0) result.Status = BetaComparisonStatus.NoComparableFields;
            return result;
        }
    }
}
