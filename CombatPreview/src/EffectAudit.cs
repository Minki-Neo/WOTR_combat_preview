using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Blueprints.Items.Ecnchantments;
using Kingmaker.EntitySystem;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.PubSubSystem;

namespace CombatPreview
{
    // Quality survives disabled logging. Decisions describe the reader stage, not final totals.
    internal sealed class EffectAudit : IDisposable
    {
        [ThreadStatic] static EffectAudit current;
        readonly EffectAudit previous;
        readonly object actor, target, action;
        readonly string channel;
        readonly Dictionary<(object, Type, string, string, string), object> skipped =
            new Dictionary<(object, Type, string, string, string), object>();
        [Flags]
        enum SubscriptionRole { Unspecified = 0, Initiator = 1, Target = 2, Global = 4 }

        static readonly Dictionary<Type, Dictionary<string, SubscriptionRole>> eventTypes =
            new Dictionary<Type, Dictionary<string, SubscriptionRole>>();
        static readonly Dictionary<(Type, Type), Dictionary<string, SubscriptionRole>> runtimeEvents =
            new Dictionary<(Type, Type), Dictionary<string, SubscriptionRole>>();
        readonly bool logging = Main.Settings != null && Main.Settings.LocalDiagnostics && Main.Diagnostics != null;
        readonly RuleDecisions ledger = new RuleDecisions();
        static readonly Dictionary<(Type, string, string), string[]> registered = new Dictionary<(Type, string, string), string[]>();
        readonly HashSet<UnitEntityData> indexedUnits = new HashSet<UnitEntityData>();
        readonly HashSet<UnitEntityData> indexedEquipment = new HashSet<UnitEntityData>();
        readonly HashSet<EntityFactComponent> inspectedComponents = new HashSet<EntityFactComponent>();
        readonly HashSet<string> evaluatedStages = new HashSet<string>();
        // Inventory is independent of reader selection. An unregistered subscription
        // may be irrelevant or already included in an engine value.
        const int SourceSampleLimit = 48;
        readonly HashSet<(Type Component, string Event, string Role)> unregistered =
            new HashSet<(Type, string, string)>();
        HashSet<(Type Component, string Event, string Role, object Fact)> unregisteredSources;
        bool unregisteredSourcesTruncated;
        HashSet<(object Fact, object Component, string Stage)> surveyCandidates;
        int subscriptions;
        internal static void Evaluate(string stage) => current?.evaluatedStages.Add(stage);
        internal static bool TraceSources => current?.logging == true && Main.Settings?.TraceCombatSources == true;
        internal static object TracedSource(object fact) => TraceSources ? Source(fact) : null;
        readonly IDisposable indexScope;
        readonly IDisposable equipmentScope, favoredScope;
        HashSet<string> partialStages, completedStages;
        bool discoveryIncomplete, diagnosticSurvey, surveying;

        internal static void UseCompletedValue(string stage)
        {
            if (current != null) (current.completedStages ??= new HashSet<string>()).Add(stage);
        }

        bool UsesEstimate(string stage) => completedStages?.Contains(stage) != true;

        static Dictionary<string, SubscriptionRole> HandlerEvents(Type type)
        {
            if (eventTypes.TryGetValue(type, out var handlers)) return handlers;
            handlers = new Dictionary<string, SubscriptionRole>();
            foreach (var implemented in type.GetInterfaces())
            {
                if (!implemented.IsGenericType) continue;
                var contract = implemented.GetGenericTypeDefinition();
                SubscriptionRole role;
                if (contract == typeof(IInitiatorRulebookHandler<>)) role = SubscriptionRole.Initiator;
                else if (contract == typeof(ITargetRulebookHandler<>)) role = SubscriptionRole.Target;
                else if (contract == typeof(IGlobalRulebookHandler<>)) role = SubscriptionRole.Global;
                else if (contract == typeof(IRulebookHandler<>)) role = SubscriptionRole.Unspecified;
                else continue;
                var evt = implemented.GetGenericArguments()[0];
                var name = evt.FullName ?? evt.Name;
                handlers.TryGetValue(name, out var previousRole);
                handlers[name] = previousRole | role;
            }
            eventTypes[type] = handlers;
            return handlers;
        }

        static Dictionary<string, SubscriptionRole> HandlerEvents(Type source, Type runtime)
        {
            var key = (source, runtime);
            if (runtimeEvents.TryGetValue(key, out var handlers)) return handlers;
            handlers = new Dictionary<string, SubscriptionRole>(HandlerEvents(source));
            foreach (var entry in HandlerEvents(runtime))
            {
                handlers.TryGetValue(entry.Key, out var previousRole);
                handlers[entry.Key] = previousRole | entry.Value;
            }
            runtimeEvents[key] = handlers;
            return handlers;
        }

        void Observe(Type type, string evt, string role, object fact, object component)
        {
            subscriptions++;
            if (!registered.TryGetValue((type, evt, role), out var stages))
                registered[(type, evt, role)] = stages = RegisteredStages.For(type.FullName, evt, role);
            if (stages.Length == 0)
            {
                unregistered.Add((type, evt, role));
                if (!TraceSources || !PreviewEvent(evt)) return;
                var sources = unregisteredSources ??= new HashSet<(Type, string, string, object)>();
                if (sources.Count < SourceSampleLimit) sources.Add((type, evt, role, fact));
                else if (!sources.Contains((type, evt, role, fact))) unregisteredSourcesTruncated = true;
                return;
            }
            foreach (var stage in stages)
            {
                if (surveying) (surveyCandidates ??= new HashSet<(object, object, string)>()).Add((fact, component, stage));
                else ledger.Discover(fact, component, stage);
            }
        }

        internal static void Discover(UnitEntityData unit, ActiveEffectIndex entries)
        {
            var audit = current;
            if (audit == null || !audit.indexedUnits.Add(unit)) return;
            bool isActor = ReferenceEquals(unit, audit.actor);
            bool isTarget = ReferenceEquals(unit, audit.target);
            foreach (var runtime in entries)
            {
                if (!runtime.IsSubscribedOnEventBus) continue;
                audit.DiscoverComponent(runtime, isActor, isTarget);
            }
        }

        internal static void DiscoverEquipment(UnitEntityData unit, EquippedEffectIndex entries)
        {
            var audit = current;
            if (audit == null || !audit.indexedEquipment.Add(unit)) return;
            if (!entries.Complete)
            {
                audit.DiscoveryFailure(null, null, "EquippedEffectsIncomplete");
            }
            bool isActor = ReferenceEquals(unit, audit.actor);
            bool isTarget = ReferenceEquals(unit, audit.target);
            foreach (var runtime in entries.Components)
                audit.DiscoverComponent(runtime, isActor, isTarget);
        }

        void DiscoverComponent(EntityFactComponent runtime, bool isActor, bool isTarget)
        {
            if (!inspectedComponents.Add(runtime)) return;
            object fact = null;
            object component = null;
            try
            {
                fact = runtime.Fact;
                component = runtime.SourceBlueprintComponent;
                if (component == null)
                {
                    DiscoveryFailure(fact, runtime, "MissingComponent");
                    return;
                }
                var type = component.GetType();
                foreach (var entry in HandlerEvents(type, runtime.GetType()))
                {
                    var direction = entry.Value;
                    bool initiatorHandler = (direction & SubscriptionRole.Initiator) != 0;
                    // The defender is the initiator of a saving throw and its d20.
                    bool savingThrow = entry.Key == "Kingmaker.RuleSystem.Rules.RuleSavingThrow";
                    bool savingDie = channel == "spell" && entry.Key == "Kingmaker.RuleSystem.Rules.RuleRollD20";
                    if (isActor && initiatorHandler && !savingThrow)
                        Observe(type, entry.Key, "actor", fact, component);
                    if (isTarget && ((direction & SubscriptionRole.Target) != 0 || initiatorHandler && (savingThrow || savingDie)))
                        Observe(type, entry.Key, "target", fact, component);
                    if ((direction & SubscriptionRole.Global) != 0)
                        Observe(type, entry.Key, "global", fact, component);
                    if (direction == SubscriptionRole.Unspecified)
                        Observe(type, entry.Key, "unknown", fact, component);
                }
            }
            catch (Exception)
            {
                DiscoveryFailure(fact, component ?? runtime, "HandlerInspection");
            }
        }

        void DiscoveryFailure(object fact, object component, string reason)
        {
            discoveryIncomplete = true;
            Skip(fact, component, "discovery", reason, surveying ? "unclassified" : "readFailed");
        }

        void SurveyParticipants()
        {
            if (diagnosticSurvey || !TraceSources) return;
            diagnosticSurvey = surveying = true;
            try
            {
                Survey(actor as UnitEntityData);
                if (!ReferenceEquals(actor, target)) Survey(target as UnitEntityData);
            }
            finally { surveying = false; }

            void Survey(UnitEntityData unit)
            {
                if (unit == null) return;
                if (!indexedUnits.Contains(unit))
                    try { ActiveEffectIndex.Read(unit); }
                    catch (Exception) { DiscoveryFailure(unit, null, "ParticipantFactsUnavailable"); }
                if (!indexedEquipment.Contains(unit))
                    try { EquippedEffectIndex.Read(unit); }
                    catch (Exception) { DiscoveryFailure(unit, null, "ParticipantEquipmentUnavailable"); }
            }
        }

        static bool PreviewEvent(string evt)
        {
            switch (evt.Substring(evt.LastIndexOf('.') + 1))
            {
                case "RuleCastSpell": case "RuleCalculateArcaneSpellFailureChance":
                case "RuleCalculateAbilityParams": case "RuleSpellResistanceCheck": case "RuleSavingThrow": case "RuleSkillCheck":
                case "RuleCalculateAttackBonus": case "RuleCalculateAttackBonusWithoutTarget": case "RuleCalculateAC":
                case "RuleCalculateWeaponStats": case "RuleCalculateAttacksCount": case "RuleCalculateAttacksCountLimbs":
                case "RuleAttackRoll": case "RuleAttackWithWeapon": case "RuleRollD20":
                case "RuleCalculateDamage": case "RulePrepareDamage": case "RuleDealDamage": return true;
                default: return false;
            }
        }

        internal static void Decide(object fact, object component, string stage, EffectDecision decision)
        {
            if (current == null) return;
            current.ledger.Record(fact, component, stage, decision);
            if (decision.Status == EffectDisposition.Unsupported || decision.Status == EffectDisposition.ReadFailed)
                (current.partialStages ??= new HashSet<string>()).Add(stage);
        }

        internal Dictionary<string, object> Summary()
        {
            SurveyParticipants();
            var decisions = ledger.Values.Where(pair => UsesEstimate(pair.Key.Stage));
            int missing = 0, unvisited = 0, outsideReader = 0;
            foreach (var candidate in ledger.Missing)
            {
                if (!UsesEstimate(candidate.Stage)) continue;
                if (!evaluatedStages.Contains(candidate.Stage))
                {
                    unvisited++;
                    if (diagnosticSurvey) Skip(candidate.Fact, candidate.Component, candidate.Stage, "RegisteredStageNotEvaluated", "unclassified");
                    continue;
                }
                missing++;
                Skip(candidate.Fact, candidate.Component, candidate.Stage, "RegisteredCandidateNotResolved", "partial");
            }
            if (surveyCandidates != null)
                foreach (var candidate in surveyCandidates)
                {
                    if (!UsesEstimate(candidate.Stage) || ledger.Knows(candidate)) continue;
                    outsideReader++;
                    Skip(candidate.Fact, candidate.Component, candidate.Stage, "RegisteredCandidateOutsideReader", "unclassified");
                }
            if (unregisteredSources != null)
                foreach (var entry in unregisteredSources)
                    RecordSkip(entry.Fact, entry.Component, entry.Event, "UnregisteredSubscription/" + entry.Role, "unclassified");
            var result = new Dictionary<string, object> {
                { "unregisteredSubscriptions", unregistered.Count },
                { "unresolvedRegistered", missing },
                { "unevaluatedRegistered", unvisited }, { "diagnosticParticipantSurvey", diagnosticSurvey },
                { "outsideReaderRegistered", outsideReader },
                { "scope", "instrumented readers only; before final aggregation" },
                { "indexedUnits", indexedUnits.Count }, { "indexedEquipmentUnits", indexedEquipment.Count },
                { "discoveredSubscriptions", subscriptions }, { "discoveryIncomplete", discoveryIncomplete },
                { "partial", partialStages?.Any(UsesEstimate) == true }, { "truncated", truncated || unregisteredSourcesTruncated }
            };
            if (completedStages != null) result["completedValueStages"] = completedStages.ToArray();
            if (unregisteredSources != null)
            {
                result["unregisteredSamples"] = unregisteredSources.Select(entry => new Dictionary<string, object> {
                    { "component", entry.Component.FullName }, { "event", entry.Event },
                    { "role", entry.Role }, { "exampleSource", Source(entry.Fact) },
                    { "sourceItemInstanceId", SourceItemId(entry.Fact) }
                }).ToArray();
                result["unregisteredSamplesTruncated"] = unregisteredSourcesTruncated;
            }
            int decisionCount = 0;
            foreach (var pair in decisions)
            {
                decisionCount++;
                string name = pair.Value.Status.ToString();
                result[name] = result.TryGetValue(name, out var count) ? (int)count + 1 : 1;
            }
            result["decisions"] = decisionCount;
            if (logging && Main.Settings.TraceCombatSources)
                result["sources"] = decisions.Take(48).Select(pair => new Dictionary<string, object> {
                    { "source", Source(pair.Key.Fact) }, { "component", pair.Key.Component?.GetType().FullName },
                    { "stage", pair.Key.Stage }, { "status", pair.Value.Status.ToString() }, { "delta", pair.Value.Delta }
                }).ToArray();
            if (decisionCount > 48 && result.ContainsKey("sources")) result["truncated"] = true;
            return result;
        }
        bool truncated;
        int candidates;
        EffectAudit(object actor, object target, object action, string channel, bool shareIndex)
        {
            this.actor = actor; this.target = target; this.action = action; this.channel = channel;
            indexScope = shareIndex ? ScopedReadMemo<UnitEntityData, ActiveEffectIndex>.BeginShared()
                : ScopedReadMemo<UnitEntityData, ActiveEffectIndex>.Begin();
            equipmentScope = ScopedReadMemo<UnitEntityData, EquippedEffectIndex>.BeginShared();
            favoredScope = ScopedReadMemo<(UnitEntityData, UnitEntityData), FavoredEnemyReader.Projection>.BeginShared();
            previous = current; current = this;
        }
        internal static EffectAudit Begin(object actor, object target, object action, string channel, bool shareIndex = false)
            => new EffectAudit(actor, target, action, channel, shareIndex);

        internal static void Skip(object fact, object component, string stage, string reason, string status = "unsupported")
            => current?.RecordSkip(fact, component?.GetType(), stage, reason, status);

        void RecordSkip(object fact, Type component, string stage, string reason, string status)
        {
            if (status != "unclassified") (partialStages ??= new HashSet<string>()).Add(stage);
            if (!logging) return;
            var key = (fact, component, stage, reason, status);
            if (skipped.ContainsKey(key)) return;
            if (skipped.Count >= 48 || status == "unclassified" && candidates >= 16) { truncated = true; return; }
            if (status == "unclassified") candidates++;
            skipped.Add(key, null);
        }

        // An event interface alone cannot establish applicability or prove a missing bonus.
        internal static void Candidate(object fact, object component, string stage)
        {
            if (current == null || !current.logging || component == null) return;
            try
            {
                foreach (var entry in HandlerEvents(component.GetType()))
                {
                    if (entry.Value == SubscriptionRole.Target) continue;
                    var full = entry.Key;
                    if (RegisteredStages.For(component.GetType().FullName, full).Length > 0) continue;
                    var name = full.Substring(full.LastIndexOf('.') + 1);
                    bool damage = name == "RuleCalculateDamage" || name == "RulePrepareDamage" || name == "RuleDealDamage";
                    if (damage || stage == "weapon" && (name == "RuleCalculateAttackBonus" ||
                        name == "RuleCalculateAttackBonusWithoutTarget" || name == "RuleCalculateWeaponStats" || name == "RuleAttackRoll"))
                        Skip(fact, component, stage, name, "unclassified");
                }
            }
            catch (Exception) { Skip(fact, component, stage, "HandlerInspection", "readFailed"); }
        }

        static object Source(object fact)
        {
            try { return CompletedAttackEvidence.Fact(fact); }
            catch (Exception) { return new Dictionary<string, object> { { "instanceId", BetaIdentity.Id(fact) }, { "readFailed", true } }; }
        }

        static string SourceItemId(object fact)
        {
            try { return fact is ItemEnchantment enchantment ? BetaIdentity.Id(enchantment.Owner) : null; }
            catch (Exception) { return null; }
        }

        public void Dispose()
        {
            current = previous;
            favoredScope.Dispose();
            equipmentScope.Dispose();
            indexScope.Dispose();
            if (skipped.Count == 0) return;
            try
            {
                var relevantSkips = skipped.Keys.Where(k => UsesEstimate(k.Item3));
                if (!relevantSkips.Any()) return;
                object selected = action;
                if (selected == null && channel == "weapon" && actor is Kingmaker.EntitySystem.Entities.UnitEntityData unit)
                    selected = BetaReader.Primary(unit);
                var context = new DiagnosticContext(BetaIdentity.Id(actor), BetaIdentity.Id(target), BetaIdentity.Id(selected),
                    BetaIdentity.Id(Kingmaker.Game.Instance?.TurnBasedCombatController?.CurrentTurn), "unknown", 0, "", false);
                string signature = string.Join("|", relevantSkips.Select(k =>
                    BetaIdentity.Id(k.Item1) + ":" + k.Item2?.FullName + ":" + k.Item3 + ":" + k.Item4 + ":" + k.Item5));
                Main.Diagnostics?.EffectSkips(context, channel, signature, () => relevantSkips.Select(k =>
                    new Dictionary<string, object> {
                        { "status", k.Item5 }, { "stage", k.Item3 }, { "reason", k.Item4 },
                        { "component", k.Item2?.FullName }, { "source", Source(k.Item1) },
                        { "sourceItemInstanceId", SourceItemId(k.Item1) }
                    }).ToArray(), truncated);
            }
            catch (Exception) { /* Diagnostic failures must never replace the preview. */ }
        }
    }
}
