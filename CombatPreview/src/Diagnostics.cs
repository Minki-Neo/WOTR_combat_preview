using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace CombatPreview
{
    // The condition revision must cover buffs/equipment/actions/defenses and rule
    // configuration. A turn ID alone is not a proof of equal conditions.
    public sealed class DiagnosticContext
    {
        public string Attacker { get; private set; }
        public string Target { get; private set; }
        public string Weapon { get; private set; }
        public string Turn { get; private set; }
        public string Scene { get; private set; }
        public int AttackIndex { get; private set; }
        public string ConditionRevision { get; private set; }
        public bool Complete { get; private set; }
        internal string Slot { get { return string.Join("", new[] { Attacker, Target, Weapon, Turn, Scene, AttackIndex.ToString(CultureInfo.InvariantCulture) }
            .Select(v => v.Length.ToString(CultureInfo.InvariantCulture) + ":" + v).ToArray()); } }
        public DiagnosticContext(string attacker, string target, string weapon, string turn, string scene,
            int attackIndex, string conditionRevision, bool complete)
        {
            Attacker = attacker ?? ""; Target = target ?? ""; Weapon = weapon ?? ""; Turn = turn ?? ""; Scene = scene ?? "";
            AttackIndex = attackIndex; ConditionRevision = conditionRevision ?? "";
            Complete = complete && attackIndex >= 0 && new[] { Attacker, Target, Weapon, Turn, Scene, ConditionRevision }.All(s => s.Length > 0);
        }
        public bool SameConditions(DiagnosticContext other)
        { return other != null && Complete && other.Complete && Slot == other.Slot && ConditionRevision == other.ConditionRevision; }
    }
    public sealed class DiagnosticPrediction
    {
        public DiagnosticContext Context { get; private set; }
        public int AttackBonus { get; private set; }
        public int TargetAC { get; private set; }
        public int Penalty { get; private set; }
        public double Hit { get; private set; }
        public double Crit { get; private set; }
        public int Min { get; private set; }
        public int Max { get; private set; }
        public string DamageSignature { get; private set; }
        public string DefenseSource { get; private set; }
        public string ReductionsSignature { get; private set; }
        public SnapshotOrigin Origin { get; private set; }
        public DiagnosticPrediction(DiagnosticContext context, int ab, int ac, int penalty, double hit, double crit,
            int min, int max, string damageSignature, string defenseSource, string reductionsSignature, SnapshotOrigin origin)
        {
            if (context == null) throw new ArgumentNullException("context");
            DamageMath.Expected(hit, crit, 0, 0);
            if (min < 0 || max < min) throw new ArgumentOutOfRangeException("range");
            Context = context; AttackBonus = ab; TargetAC = ac; Penalty = penalty; Hit = hit; Crit = crit;
            Min = min; Max = max; DamageSignature = damageSignature; DefenseSource = defenseSource;
            ReductionsSignature = reductionsSignature; Origin = origin;
        }
    }
    public sealed class ActualAttackObservation
    {
        public DiagnosticContext Context { get; private set; }
        public int AttackBonus { get; private set; }
        public int TargetAC { get; private set; }
        public bool Rolled { get; private set; }
        public bool Hit { get; private set; }
        public double? Damage { get; private set; }
        public string DamageSignature { get; private set; }
        public string ReductionsSignature { get; private set; }
        public int? Penalty { get; private set; }
        public bool? FullAttack { get; private set; }
        public bool? CriticalConfirmed { get; private set; }
        public bool IsFake { get; private set; }
        public bool HasWeaponAttack { get; private set; }
        public IReadOnlyDictionary<string, object> Visibility { get; private set; }
        public IReadOnlyDictionary<string, object> RawInputs { get; private set; }
        public ActualAttackObservation(DiagnosticContext context, int ab, int ac, bool rolled, bool hit,
            double? damage = null, string damageSignature = null, string reductionsSignature = null,
            int? penalty = null, bool? fullAttack = null, bool? criticalConfirmed = null,
            bool isFake = false, bool hasWeaponAttack = false, IReadOnlyDictionary<string, object> visibility = null,
            IReadOnlyDictionary<string, object> rawInputs = null)
        {
            if (context == null) throw new ArgumentNullException("context");
            if (damage.HasValue && (double.IsNaN(damage.Value) || double.IsInfinity(damage.Value) || damage < 0))
                throw new ArgumentOutOfRangeException("damage");
            Context = context; AttackBonus = ab; TargetAC = ac; Rolled = rolled; Hit = hit;
            Damage = damage; DamageSignature = damageSignature; ReductionsSignature = reductionsSignature;
            Penalty = penalty; FullAttack = fullAttack; CriticalConfirmed = criticalConfirmed;
            IsFake = isFake; HasWeaponAttack = hasWeaponAttack;
            Visibility = visibility;
            RawInputs = rawInputs;
        }
    }
    public enum ComparisonStatus { NoPrediction, ConditionsChanged, SnapshotExpired, ManualScenario, UnverifiableConditions, Compared, UnassociatedRoll, BetaPreviewAssociated }
    public sealed class DiagnosticComparison
    {
        public ComparisonStatus Status { get; internal set; }
        public bool? AttackBonusMatches { get; internal set; }
        public bool? ArmorClassMatches { get; internal set; }
        public bool? DamageComponentsMatch { get; internal set; }
        public bool? ReductionsMatch { get; internal set; }
        // No random sample is ever compared with an expected value.
    }
    public sealed class DiagnosticRecorder
    {
        sealed class Pending { public string Id; public DiagnosticPrediction Value; public long Time; }
        readonly Dictionary<string, Pending> pending = new Dictionary<string, Pending>();
        readonly HashSet<string> seen = new HashSet<string>();
        readonly Queue<string> seenOrder = new Queue<string>();
        readonly Action<string> sink;
        readonly Func<long> clock;
        readonly object gate = new object();
        readonly string sessionId;
        string runtimeMetadata = "{}";
        bool enabled, busy;
        long sequence, recordSequence, window = long.MinValue;
        int written, rawWritten, reportWritten;
        public bool Faulted { get; private set; }
        public int Dropped { get; private set; }
        public int DroppedRaw { get; private set; }
        public int DroppedReports { get; private set; }
        public int IgnoredSimulated { get; private set; }
        public bool Enabled
        {
            get { lock (gate) return enabled; }
            set { lock (gate) { enabled = value && !Faulted; pending.Clear(); seen.Clear(); seenOrder.Clear(); effectLogTimes.Clear(); } }
        }
        public DiagnosticRecorder(Action<string> sink, Func<long> clock, string sessionId = null)
        {
            this.sink = sink ?? throw new ArgumentNullException("sink"); this.clock = clock ?? throw new ArgumentNullException("clock");
            // OS-generated ID; does not touch Unity or the game's RNG.
            this.sessionId = sessionId ?? Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(this.sessionId) || this.sessionId.Length > 128) throw new ArgumentException("Invalid session ID");
        }
        public void SetRuntimeMetadata(IDictionary<string, string> values)
        {
            lock (gate)
            {
                runtimeMetadata = "{" + string.Join(",", (values ?? new Dictionary<string, string>()).Take(16)
                    .Select(p => Quote(p.Key) + ":" + Quote(p.Value)).ToArray()) + "}";
            }
        }
        public bool RecordPerformanceWindow(IDictionary<string, object> report)
        {
            lock (gate)
            {
                if (!enabled || busy || report == null) return false;
                return Emit(clock(), "performance-window", "", new DiagnosticContext("", "", "", "", "", -1, "", false),
                    "\"performance\":" + DamageTrace.Json(report));
            }
        }
        public void IgnoreSimulated()
        { lock (gate) { if (enabled) IgnoredSimulated++; } }
        public void Invalidate()
        { lock (gate) { pending.Clear(); } }
        public string RecordPrediction(DiagnosticPrediction prediction)
        {
            lock (gate)
            {
                if (!enabled || busy || prediction == null) return null;
                long now = clock(); Prune(now);
                if (pending.Count >= 128 && !pending.ContainsKey(prediction.Context.Slot))
                    pending.Remove(pending.OrderBy(p => p.Value.Time).First().Key);
                string id = (++sequence).ToString(CultureInfo.InvariantCulture);
                bool emitted = Emit(now, "prediction", id, prediction.Context,
                    "\"ab\":" + prediction.AttackBonus + ",\"ac\":" + prediction.TargetAC + ",\"penalty\":" + prediction.Penalty
                    + ",\"hit\":" + Number(prediction.Hit) + ",\"crit\":" + Number(prediction.Crit)
                    + ",\"normalHitMin\":" + prediction.Min + ",\"normalHitMax\":" + prediction.Max
                    + ",\"damageComponents\":" + Quote(prediction.DamageSignature) + ",\"defenseSource\":" + Quote(prediction.DefenseSource)
                    + ",\"reductions\":" + Quote(prediction.ReductionsSignature) + ",\"origin\":" + Quote(prediction.Origin.ToString()));
                // Never link an observation to a prediction missing from the log.
                pending.Remove(prediction.Context.Slot);
                if (!emitted) return null;
                pending[prediction.Context.Slot] = new Pending { Id = id, Value = prediction, Time = now };
                return id;
            }
        }
        public DiagnosticComparison Observe(string eventId, ActualAttackObservation actual, string betaPreviewId = null)
        {
            lock (gate)
            {
                if (enabled && !busy && actual != null && actual.IsFake) { IgnoredSimulated++; return null; }
                if (!enabled || busy || actual == null || string.IsNullOrEmpty(eventId) || !seen.Add(eventId)) return null;
                seenOrder.Enqueue(eventId);
                if (seenOrder.Count > 256) seen.Remove(seenOrder.Dequeue());
                var result = new DiagnosticComparison { Status = ComparisonStatus.NoPrediction };
                long now = clock(); Pending p;
                string id = "";
                if (!actual.HasWeaponAttack) result.Status = ComparisonStatus.UnassociatedRoll;
                else if (pending.TryGetValue(actual.Context.Slot, out p))
                {
                    pending.Remove(actual.Context.Slot); id = p.Id;
                    if (now < p.Time || now - p.Time > 1000) result.Status = ComparisonStatus.SnapshotExpired;
                    else if (p.Value.Origin == SnapshotOrigin.Manual)
                        result.Status = ComparisonStatus.ManualScenario;
                    else if ((p.Value.Origin != SnapshotOrigin.Target && p.Value.Origin != SnapshotOrigin.Fixture)
                        || !p.Value.Context.Complete || !actual.Context.Complete) result.Status = ComparisonStatus.UnverifiableConditions;
                    else if (!p.Value.Context.SameConditions(actual.Context)) result.Status = ComparisonStatus.ConditionsChanged;
                    else
                    {
                        result.Status = ComparisonStatus.Compared;
                        if (actual.Rolled) { result.AttackBonusMatches = actual.AttackBonus == p.Value.AttackBonus;
                            result.ArmorClassMatches = actual.TargetAC == p.Value.TargetAC; }
                        result.DamageComponentsMatch = Match(p.Value.DamageSignature, actual.DamageSignature);
                        result.ReductionsMatch = Match(p.Value.ReductionsSignature, actual.ReductionsSignature);
                    }
                }
                Prune(now);
                if (result.Status == ComparisonStatus.NoPrediction && !string.IsNullOrEmpty(betaPreviewId)) result.Status = ComparisonStatus.BetaPreviewAssociated;
                Emit(now, actual.HasWeaponAttack ? "observation" : "unassociated-observation", id, actual.Context, "\"eventId\":" + Quote(eventId)
                    + ",\"isFake\":false,\"hasWeaponAttack\":" + Bool(actual.HasWeaponAttack)
                    + ",\"betaPreviewId\":" + Quote(betaPreviewId)
                    + ",\"status\":" + Quote(result.Status.ToString()) + ",\"ab\":" + actual.AttackBonus + ",\"ac\":" + actual.TargetAC
                    + ",\"rolled\":" + Bool(actual.Rolled) + ",\"hit\":" + Bool(actual.Hit)
                    + ",\"visibility\":" + DamageTrace.Json(actual.Visibility)
                    + ",\"rawInputs\":" + DamageTrace.Json(actual.RawInputs)
                    + ",\"penalty\":" + (actual.Penalty.HasValue ? actual.Penalty.Value.ToString(CultureInfo.InvariantCulture) : "null")
                    + ",\"fullAttack\":" + Bool(actual.FullAttack) + ",\"criticalConfirmed\":" + Bool(actual.CriticalConfirmed)
                    + ",\"damage\":" + (actual.Damage.HasValue ? Number(actual.Damage.Value) : "null")
                    + ",\"damageComponents\":" + Quote(actual.DamageSignature) + ",\"reductions\":" + Quote(actual.ReductionsSignature)
                    + ",\"abMatches\":" + Bool(result.AttackBonusMatches) + ",\"acMatches\":" + Bool(result.ArmorClassMatches)
                    + ",\"componentsMatch\":" + Bool(result.DamageComponentsMatch) + ",\"reductionsMatch\":" + Bool(result.ReductionsMatch));
                return result;
            }
        }
        public bool RecordActionPlan(DiagnosticContext context, AttackActionPlan plan)
        {
            lock (gate)
            {
                if (!enabled || busy || context == null || plan == null) return false;
                return Emit(clock(), "action-plan", null, context,
                    "\"available\":" + Bool(plan.Available) + ",\"excludedFromTotal\":" + Bool(plan.Excluded)
                    + ",\"fullAttack\":" + Bool(plan.FullAttack) + ",\"reason\":" + Quote(plan.Reason)
                    + ",\"actionState\":" + Quote(plan.Input.Stamp));
            }
        }
        public void RecordDamage(string eventId, string rollEventId, DiagnosticContext context,
            int reportedDamage, int rawDamage, int beforeDifficulty, string defenseEvidence,
            IEnumerable<string> defenseMissing = null, IEnumerable<string> defenseObserved = null, bool hasWeaponAttack = false,
            IDictionary<string, object> damageTrace = null)
        {
            lock (gate)
            {
                if (!enabled || busy || context == null || string.IsNullOrEmpty(eventId) || !seen.Add(eventId)) return;
                seenOrder.Enqueue(eventId);
                if (seenOrder.Count > 256) seen.Remove(seenOrder.Dequeue());
                Emit(clock(), "damage-observation", "", context, "\"eventId\":" + Quote(eventId)
                    + ",\"rollEventId\":" + Quote(rollEventId) + ",\"reportedDamage\":" + reportedDamage
                    + ",\"rawDamage\":" + rawDamage + ",\"beforeDifficulty\":" + beforeDifficulty
                    + ",\"hasWeaponAttack\":" + Bool(hasWeaponAttack)
                    + ",\"defenseEvidence\":" + Quote(defenseEvidence)
                    + ",\"defenseMissing\":" + StringArray(defenseMissing)
                    + ",\"defenseObserved\":" + StringArray(defenseObserved)
                    + ",\"damageTrace\":" + DamageTrace.Json(damageTrace)
                    + ",\"comparison\":\"NotCompared: no verified damage snapshot\"");
            }
        }
        static string BetaComponents(IEnumerable<DamageComponentSnapshot> components)
        {
            return components == null ? "null" : "[" + string.Join(",", components.Select(c => "{\"kind\":" + Quote(c.Kind.ToString())
                + ",\"rolls\":" + c.Rolls + ",\"sides\":" + c.Sides + ",\"bonus\":" + c.Bonus + ",\"multiplies\":" + Bool(c.Multiplies)
                + ",\"ignoreReduction\":" + Bool(c.IgnoreReduction) + ",\"ignoreImmunities\":" + Bool(c.IgnoreImmunities)
                + ",\"primaryWeaponDamage\":" + Bool(c.PrimaryWeaponDamage) + ",\"reality\":" + c.Reality
                + ",\"enhancementTotal\":" + NullableNumber(c.EnhancementTotal) + ",\"precision\":" + Bool(c.Precision)
                + ",\"weaponBranch\":" + Quote(c.WeaponBranch.ToString())
                + ",\"openingAttackOnly\":" + Bool(c.OpeningAttackOnly)
                + (c.FirstHitKey == null ? "" : c.HitCycleThreshold > 0
                    ? ",\"hitCycleThreshold\":" + c.HitCycleThreshold + ",\"hitCycleRank\":" + c.HitCycleRank
                    : ",\"firstHitOnly\":true,\"firstHitSpentAtPreview\":" + Bool(c.FirstHitSpent))
                + (c.SourceEvidence == null ? "" : ",\"sourceFact\":" + DamageTrace.Json(c.SourceEvidence)) + "}").ToArray()) + "]";
        }
        public void RecordSpellObservation(string eventId, DiagnosticContext context, IDictionary<string, object> details)
        {
            lock (gate)
            {
                if (!enabled || busy || context == null) return;
                bool hasCandidate = details?.ContainsKey("previewCandidateId") == true;
                Emit(clock(), "spell-observation", null, context, "\"eventId\":" + Quote(eventId)
                    + ",\"details\":" + DamageTrace.Json(details) + ",\"comparison\":"
                    + Quote(hasCandidate ? "PreviewCandidate: matching ability instance, caster, target and turn"
                        : "ObservedOnly: no verified cast-to-preview association"));
            }
        }
        readonly Dictionary<string, long> effectLogTimes = new Dictionary<string, long>();
        internal bool RecordEffectSkips(DiagnosticContext context, string channel, string signature, Func<Dictionary<string, object>[]> collect, bool truncated)
        {
            lock (gate)
            {
                if (!enabled || busy || context == null || collect == null) return false;
                long now = clock();
                string key = context.Slot + "|" + channel + "|" + truncated + "|" + signature;
                if (effectLogTimes.TryGetValue(key, out long last) && now >= last && now - last < 60000) return false;
                if (!HasBudget(now)) { Dropped++; return false; }
                var entries = collect();
                if (entries == null || entries.Length == 0) return false;
                string payload = "\"channel\":" + Quote(channel) + ",\"truncated\":" + Bool(truncated || entries.Length > 48)
                    + ",\"effects\":" + DamageTrace.Json(entries.Take(48).ToArray());
                if (!Emit(now, "effect-skipped", null, context, payload)) return false;
                if (effectLogTimes.Count >= 256 && !effectLogTimes.ContainsKey(key))
                    effectLogTimes.Remove(effectLogTimes.OrderBy(p => p.Value).First().Key);
                effectLogTimes[key] = now;
                return true;
            }
        }
        public bool RecordSpellPreview(DiagnosticContext context, string ability, IEnumerable<string> checks, bool observedTargets,
            IEnumerable<SpellCheckRecord> checkDetails = null, IDictionary<string, object> metadata = null)
        {
            lock (gate)
            {
                if (!enabled || busy || context == null) return false;
                long now = clock();
                if (!HasBudget(now)) { Dropped++; return false; }
                return Emit(now, "spell-preview", null, context,
                    "\"ability\":" + Quote(ability) + ",\"quality\":\"PartialEstimate\",\"fullConditionsVerified\":false"
                    + ",\"observedTargetMembership\":" + Bool(observedTargets) + ",\"checks\":" + StringArray(checks)
                    + ",\"checkDetails\":" + DamageTrace.Json(checkDetails == null ? null : checkDetails.Select(c => c.Data()).ToArray())
                    + ",\"spellMetadata\":" + DamageTrace.Json(metadata));
            }
        }
        public bool RecordBetaPreview(BetaSnapshot preview, DefenseProfile manualScenario = null,
            string observerStatus = null, long observedAB = 0, long observedAC = 0, long observedCounts = 0, long observedBaseAB = 0, long observedWeaponStats = 0, string nativeCacheStatus = null, IDictionary<string, object> externalReference = null)
        {
            lock (gate)
            {
                if (!enabled || busy || preview == null) return false;
                var scenarios = preview.Rows.Select(row => BetaModel.ScenarioDamage(preview.Input, row, manualScenario)).ToArray();
                string rows = "[" + string.Join(",", preview.Rows.Select((r, i) => "{\"index\":" + r.Index + ",\"penalty\":" + r.Penalty
                    + ",\"fullAttackPosition\":" + NullableNumber(preview.Input.AttackPositions?[r.Index])
                    + ",\"ab\":" + r.AB + ",\"ac\":" + r.AC + ",\"hit\":" + NullableNumber(r.RollProbabilityAvailable ? (double?)r.Hit : null) + ",\"crit\":" + NullableNumber(r.RollProbabilityAvailable ? (double?)r.Crit : null)
                    + ",\"hitAcOnly\":" + NullableNumber(r.RollProbabilityAvailable ? (double?)r.HitAcOnly : null)
                    + ",\"rollProbabilityAvailable\":" + Bool(r.RollProbabilityAvailable)
                    + ",\"basicHitEstimate\":" + Bool(r.BasicHitEstimate)
                    + ",\"attackSource\":" + Quote(preview.Input.Source)
                    + ",\"weaponScope\":" + Quote(preview.Input.WeaponScope)
                    + ",\"mirrorImageConsumed\":" + Number(r.MirrorImageConsumed)
                    + (preview.Input.MirrorImages > 0 && r.BeforeImages is { } before
                        ? ",\"beforeImages\":{\"hit\":" + Number(before.Hit) + ",\"crit\":" + Number(before.Critical)
                            + ",\"nearMiss\":" + Number(before.NearMiss) + "}" : "")
                    + ",\"requiredD20\":" + AttackThreshold.Required(r.AB, r.AC)
                    + ",\"meanOnHitRaw\":" + NullableNumber(r.MeanOnHit)
                    + ",\"expectedManualScenario\":" + NullableNumber(scenarios[i] != null && scenarios[i].Available ? scenarios[i].Expected : (double?)null)
                    + ",\"meanOnHitManualScenario\":" + NullableNumber(scenarios[i] != null && scenarios[i].Available && r.Hit > 0 ? scenarios[i].Expected / r.Hit : (double?)null)
                    + ",\"expectedRaw\":" + NullableNumber(r.ExpectedRaw)
                    + ",\"expectedAfterDefense\":" + NullableNumber(r.AfterDefense != null && r.AfterDefense.Available ? r.AfterDefense.Expected : (double?)null)
                    + ",\"meanOnHitAfterDefense\":" + NullableNumber(r.AfterDefense != null && r.AfterDefense.Available && r.Hit > 0 ? r.AfterDefense.Expected / r.Hit : (double?)null)
                    + ",\"meanOnNormalHitAfterDefense\":" + NullableNumber(r.AfterDefense != null && r.AfterDefense.Available ? r.AfterDefense.Normal.Mean : (double?)null)
                    + ",\"meanOnCriticalHitAfterDefense\":" + NullableNumber(r.AfterDefense != null && r.AfterDefense.Available ? r.AfterDefense.Critical.Mean : (double?)null)
                    + ",\"afterDefenseReason\":" + Quote(r.AfterDefense?.Reason)
                    + ",\"afterDefenseApproximate\":" + Bool(r.AfterDefense?.Approximate)
                    + ",\"approximationAssumptions\":" + Quote(r.AfterDefense?.ApproximationAssumptions) + "}").ToArray()) + "]";
                return Emit(clock(), "beta-preview", preview.Id, preview.Context(), "\"previewId\":" + Quote(preview.Id)
                    + ",\"betaActorId\":" + Quote(preview.Input.Actor) + ",\"betaTargetId\":" + Quote(preview.Input.Target) + ",\"betaWeaponId\":" + Quote(preview.Input.Weapon)
                    + ",\"quality\":\"PartialEstimate\",\"basis\":" + Quote(preview.Input.Source) + ",\"fullConditionsVerified\":false"
                    + ",\"totalsObserved\":" + Bool(preview.Input.PairObserved)
                    + ",\"concealmentMiss\":" + NullableNumber(preview.Input.ConcealmentMiss)
                    + ",\"mirrorImages\":" + preview.Input.MirrorImages
                    + ",\"firstHitMark\":" + DamageTrace.Json(preview.Input.Mark?.Data())
                    + ",\"sequenceScope\":" + Quote(preview.SequenceScope)
                    + ",\"clusteredPhysicalDR\":" + Bool(preview.Input.Defense?.ClusteredPhysicalDR == true)
                    + ",\"clusteredState\":" + Quote(preview.Input.Defense?.ClusteredStamp)
                    + ",\"naturalWeapon\":" + Bool(preview.Input.NaturalWeapon)
                    + ",\"grip\":" + Quote(preview.Input.Grip)
                    + ",\"fullAttack\":" + Bool(preview.Input.FullAttack) + ",\"bab\":" + preview.Input.BAB
                    + ",\"attackCountSource\":" + Quote(preview.Input.AttackCountSource)
                    + ",\"attackCountReasons\":" + StringArray(preview.Input.AttackCountReasons)
                    + ",\"completedRuleObserver\":" + Quote(observerStatus)
                    + ",\"observedABResults\":" + observedAB + ",\"observedACResults\":" + observedAC
                    + ",\"observedAttackCounts\":" + observedCounts
                    + ",\"nativeCacheStatus\":" + Quote(nativeCacheStatus)
                    + ",\"observedBaseABResults\":" + observedBaseAB + ",\"observedWeaponStats\":" + observedWeaponStats
                    + ",\"attackObserved\":" + Bool(preview.Input.AttackObserved) + ",\"acObserved\":" + Bool(preview.Input.ACObserved)
                    + ",\"damageObserved\":" + Bool(preview.Input.DamageObserved)
                    + ",\"pendingAttackModifier\":" + preview.Input.PendingAttack + ",\"pendingDamageModifier\":" + preview.Input.PendingDamage
                    + ",\"modifierNotes\":" + StringArray(preview.Input.ModifierNotes)
                    + ",\"defenseNotes\":" + StringArray(preview.Input.DefenseNotes)
                    + ",\"d20Model\":" + DamageTrace.Json(preview.Input.AttackRollModel?.Data())
                    + ",\"physicalDamageFactor\":" + (preview.Input.Defense == null ? "null" : Number(preview.Input.Defense.PhysicalDecline))
                    + ",\"criticalImmune\":" + (preview.Input.Defense == null ? "null" : Bool(preview.Input.Defense.CriticalImmune))
                    + ",\"defense\":" + DamageTrace.Json(DisplayedCombatEvidence.DefenseData(preview.Input.Defense))
                    + ",\"healthProjection\":" + DamageTrace.Json(preview.DisplayedHealth)
                    + ",\"outgoingDamageFactor\":" + Number(preview.Input.OutgoingDamageFactor)
                    + ",\"damageComponents\":" + BetaComponents(preview.Input.Components)
                    + ",\"manualScenario\":" + Bool(manualScenario != null)
                    + ",\"openingAttackKnown\":" + Bool(preview.Input.OpeningAttackKnown)
                    + ",\"defensePartPresent\":" + Bool(preview.Input.DefensePartPresent)
                    + ",\"afterDefenseAvailable\":" + Bool(preview.Rows.All(r => r.AfterDefense != null && r.AfterDefense.Available))
                    + ",\"hcoReference\":" + DamageTrace.Json(externalReference) + ",\"ruleCoverage\":" + DamageTrace.Json(preview.RuleCoverage)
                    + ",\"weaponDamageFormulaTrace\":" + DamageTrace.Json(preview.Input.DamageTrace?.Data(preview.Input.Components))
                    + ",\"scopeNotes\":" + StringArray(preview.Notes) + ",\"rows\":" + rows);
            }
        }
        public void RecordBetaComparison(BetaComparison comparison, DiagnosticContext actual, string rollEventId)
        {
            lock (gate)
            {
                if (!enabled || busy || comparison == null || actual == null) return;
                Emit(clock(), "beta-comparison", comparison.Preview.Id, actual, "\"previewId\":" + Quote(comparison.Preview.Id)
                    + ",\"betaActorId\":" + Quote(comparison.Preview.Input.Actor) + ",\"betaTargetId\":" + Quote(comparison.Preview.Input.Target) + ",\"betaWeaponId\":" + Quote(comparison.Preview.Input.Weapon)
                    + ",\"rollEventId\":" + Quote(rollEventId) + ",\"status\":" + Quote(comparison.Status.ToString())
                    + ",\"inputChanges\":" + StringArray(comparison.InputChanges ?? new string[0])
                    + ",\"displayAgeAtBeginMs\":" + comparison.DisplayAgeAtBeginMs
                    + ",\"attackDurationMs\":" + comparison.AttackDurationMs
                    + ",\"scope\":\"partial model inputs only\",\"fullConditionsVerified\":false"
                    + ",\"predictedAB\":" + (comparison.Row == null ? "null" : comparison.Row.AB.ToString(CultureInfo.InvariantCulture))
                    + ",\"predictedAC\":" + (comparison.Row == null ? "null" : comparison.Row.AC.ToString(CultureInfo.InvariantCulture))
                    + ",\"actualAB\":" + comparison.ActualAB + ",\"actualAC\":" + comparison.ActualAC
                    + ",\"displayedInputs\":" + DamageTrace.Json(DisplayedCombatEvidence.Freeze(comparison))
                    + ",\"abDelta\":" + (comparison.Row == null ? "null" : ((long)comparison.ActualAB - comparison.Row.AB).ToString(CultureInfo.InvariantCulture))
                    + ",\"acDelta\":" + (comparison.Row == null ? "null" : ((long)comparison.ActualAC - comparison.Row.AC).ToString(CultureInfo.InvariantCulture))
                    + ",\"numericDeltaScope\":\"values-only; state changes still invalidate accuracy comparison\""
                    + ",\"previousPreviewAB\":" + NullableNumber(comparison.PreviousRow?.AB)
                    + ",\"previousPreviewAC\":" + NullableNumber(comparison.PreviousRow?.AC)
                    + ",\"previousPreviewABDelta\":" + NullableNumber(comparison.Rolled && comparison.PreviousRow != null
                        ? (double?)((long)comparison.ActualAB - comparison.PreviousRow.AB) : null)
                    + ",\"previousPreviewACDelta\":" + NullableNumber(comparison.Rolled && comparison.PreviousRow != null
                        ? (double?)((long)comparison.ActualAC - comparison.PreviousRow.AC) : null)
                    + ",\"actualRolls\":" + NullableNumber(comparison.ActualRolls) + ",\"actualSides\":" + NullableNumber(comparison.ActualSides)
                    + ",\"actualBonus\":" + NullableNumber(comparison.ActualBonus)
                    + ",\"actualDamageComponents\":" + BetaComponents(comparison.ActualComponents)
                    + ",\"predictedRolls\":" + comparison.Preview.Input.Rolls + ",\"predictedSides\":" + comparison.Preview.Input.Sides
                    + ",\"predictedBonus\":" + comparison.Preview.Input.Bonus
                    + ",\"differentFields\":" + StringArray(comparison.Differences)
                    + ",\"comparedFields\":" + StringArray(comparison.ComparedFields)
                    + ",\"warning\":\"Model difference may reflect omitted effects; not proof of a game bug. Random damage is not compared with expected damage.\"");
            }
        }
        void Prune(long now)
        { foreach (var key in pending.Where(p => now < p.Value.Time || now - p.Value.Time > 1000).Select(p => p.Key).ToArray()) pending.Remove(key); }
        bool HasBudget(long now, bool raw = false, bool report = false)
        {
            if (now < window || window == long.MinValue || now - window >= 1000) { window = now; written = rawWritten = reportWritten = 0; }
            return report ? reportWritten < 4 : raw ? rawWritten < 256 : written < 20;
        }
        bool Emit(long now, string kind, string id, DiagnosticContext c, string values)
        {
            bool raw = kind == "observation" || kind == "unassociated-observation" || kind == "damage-observation"
                || kind == "spell-observation" || kind == "beta-comparison";
            bool report = kind == "performance-window";
            if (!HasBudget(now, raw, report)) { Dropped++; if (raw) DroppedRaw++; if (report) DroppedReports++; return false; }
            busy = true;
            try
            {
                sink("{\"schema\":2,\"sessionId\":" + Quote(sessionId) + ",\"recordSequence\":" + (++recordSequence)
                    + ",\"rateLimitedRecords\":" + Dropped + ",\"ignoredSimulatedEvents\":" + IgnoredSimulated
                    + ",\"rawRateLimitedRecords\":" + DroppedRaw
                    + ",\"reportRateLimitedRecords\":" + DroppedReports
                    + ",\"runtime\":" + runtimeMetadata + ",\"kind\":" + Quote(kind) + ",\"predictionId\":" + Quote(id)
                    + ",\"elapsedMs\":" + now + ",\"attacker\":" + Quote(c.Attacker) + ",\"target\":" + Quote(c.Target)
                    + ",\"weapon\":" + Quote(c.Weapon) + ",\"turn\":" + Quote(c.Turn) + ",\"scene\":" + Quote(c.Scene)
                    + ",\"attackIndex\":" + c.AttackIndex + ",\"conditionRevision\":" + Quote(c.ConditionRevision)
                    + ",\"conditionsComplete\":" + Bool(c.Complete) + "," + values + "}");
                if (raw) rawWritten++; else if (report) reportWritten++; else written++;
                return true;
            }
            catch { Faulted = true; enabled = false; pending.Clear(); return false; }
            finally { busy = false; }
        }
        static bool? Match(string a, string b) { return string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) ? (bool?)null : a == b; }
        static string Bool(bool? b) { return b.HasValue ? (b.Value ? "true" : "false") : "null"; }
        static string Number(double d) { return d.ToString("R", CultureInfo.InvariantCulture); }
        static string NullableNumber(double? d) { return d.HasValue ? Number(d.Value) : "null"; }
        static string StringArray(IEnumerable<string> values)
        {
            var copy = (values ?? new string[0]).Take(33).ToArray();
            var limited = copy.Take(32).Select(Quote).ToList();
            if (copy.Length > 32) limited.Add(Quote("[additional entries truncated]"));
            return "[" + string.Join(",", limited.ToArray()) + "]";
        }
        internal static string Quote(string text)
        {
            if (text == null) return "null";
            // Bound each user-derived field. Escape every control character and
            // surrogate code unit, so arbitrary names still produce valid JSONL.
            var s = new StringBuilder();
            AppendQuoted(s, text);
            return s.ToString();
        }

        internal static void AppendQuoted(StringBuilder s, string text)
        {
            if (text == null) { s.Append("null"); return; }
            s.Append('"');
            int length = Math.Min(512, text.Length);
            if (length < text.Length && length > 0 && char.IsHighSurrogate(text[length - 1]) && char.IsLowSurrogate(text[length])) length--;
            for (int i = 0; i < length; i++)
            {
                char c = text[i];
                if (c == '"' || c == '\\') s.Append('\\').Append(c);
                else if (char.IsHighSurrogate(c) && i + 1 < length && char.IsLowSurrogate(text[i + 1]))
                { s.Append("\\u").Append(((int)c).ToString("x4")).Append("\\u").Append(((int)text[++i]).ToString("x4")); }
                else if (char.IsSurrogate(c)) s.Append("\\ufffd");
                else if (c < 32) s.Append("\\u").Append(((int)c).ToString("x4"));
                else s.Append(c);
            }
            if (text.Length > length) s.Append("[truncated]");
            s.Append('"');
        }
    }
    // The game thread submits immutable JSON only. One worker owns file writes
    // and rotation, so accepted records retain their original order.
    internal sealed class BackgroundDiagnosticLog
    {
        readonly Action<string> write;
        readonly int maximumCharacters;
        readonly Queue<string> pending = new Queue<string>();
        readonly object gate = new object();
        int characters, dropped;
        bool running, faulted;
        internal BackgroundDiagnosticLog(Action<string> write, int maximumCharacters = 4 * 1024 * 1024)
        { this.write = write; this.maximumCharacters = maximumCharacters; }
        internal int Dropped { get { lock (gate) return dropped; } }
        internal bool Faulted { get { lock (gate) return faulted; } }
        internal void Enqueue(string line)
        {
            lock (gate)
            {
                if (faulted || pending.Count >= 512 || line.Length > maximumCharacters - characters)
                { dropped++; return; }
                pending.Enqueue(line);
                characters += line.Length;
                if (running) return;
                running = true;
                ThreadPool.QueueUserWorkItem(_ => WritePending());
            }
        }
        void WritePending()
        {
            while (true)
            {
                string line;
                lock (gate)
                {
                    if (pending.Count == 0)
                    {
                        running = false;
                        Monitor.PulseAll(gate);
                        return;
                    }
                    line = pending.Dequeue();
                    characters -= line.Length;
                }
                try { write(line); }
                catch (Exception)
                {
                    lock (gate)
                    {
                        faulted = true;
                        dropped += pending.Count + 1;
                        pending.Clear();
                        characters = 0;
                    }
                }
            }
        }
        internal bool Flush(int timeoutMs)
        {
            var clock = Stopwatch.StartNew();
            lock (gate)
            {
                while (running)
                {
                    long remaining = timeoutMs - clock.ElapsedMilliseconds;
                    if (remaining <= 0) return false;
                    Monitor.Wait(gate, (int)remaining);
                }
                return !faulted;
            }
        }
    }

    public sealed class LocalDiagnosticLog
    {
        readonly string path;
        readonly int limit;
        readonly object gate = new object();
        public LocalDiagnosticLog(string path, int byteLimit = 8388608)
        { this.path = path ?? throw new ArgumentNullException("path"); if (byteLimit < 16384) throw new ArgumentOutOfRangeException("byteLimit"); limit = byteLimit; }
        public void Write(string line)
        {
            lock (gate)
            {
                int size = Encoding.UTF8.GetByteCount(line + "\n");
                if (size > limit) throw new InvalidOperationException("Diagnostic record exceeds file budget");
                if (File.Exists(path) && new FileInfo(path).Length + size > limit)
                { if (File.Exists(path + ".prev")) File.Delete(path + ".prev"); File.Move(path, path + ".prev"); }
                File.AppendAllText(path, line + "\n", new UTF8Encoding(false));
            }
        }
    }
}
