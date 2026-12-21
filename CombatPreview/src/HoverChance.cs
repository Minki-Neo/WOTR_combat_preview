using System;
using System.Linq;
using System.Collections.Generic;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.GameModes;
using Kingmaker.Items;
using Kingmaker.PubSubSystem;
using Kingmaker.View;
using TurnBased.Controllers;
using UnityEngine;

namespace CombatPreview
{
    partial class HoverChance : MonoBehaviour, IUnitDirectHoverUIHandler
    {
        static HoverChance instance;
        UnitEntityData hovered, m_Target, attacker;
        UnitEntityData highlightedFallback;
        float nextHoverScan;
        bool m_Full;
        float nextRefresh;
        BetaSnapshot panelSnapshot;
        string panelReason;
        bool targetHealthKnown;
        long targetCurrentHP;
        int targetMaximumHP, targetTemporaryHP;
        string panelTurn;
        bool panelHeld;
        readonly PreviewContextTransition previewContext = new PreviewContextTransition();
        readonly PanelRetention retention = new PanelRetention();
        readonly List<PanelAttack> panelAttacks = new List<PanelAttack>();
        Rect panelScreenRect;
        sealed class PanelAttack
        {
            internal string Actor, Weapon, Role, Reason;
            internal UnitEntityData ActorUnit;
            internal Kingmaker.Items.ItemEntityWeapon SourceWeapon;
            internal string ActionText;
            internal bool Excluded;
            internal bool PartialEquipment;
            internal FullAttackReader.Group Planned;
            internal BetaSnapshot Snapshot;
            internal string DiceText, DefenseText;
        }
        static bool Key(string name, KeyCode fallback)
        {
            KeyCode code;
            if (!Enum.TryParse(name, true, out code) || code == KeyCode.None) code = fallback;
            return Input.GetKeyDown(code);
        }
        bool OverPanel()
        {
            var p = Input.mousePosition;
            return m_Target != null && panelScreenRect.Contains(new Vector2(p.x, Screen.height - p.y));
        }
        internal static void Create()
        {
            if (instance != null) return;
            var go = new GameObject("CombatPreviewPanel");
            try
            {
                DontDestroyOnLoad(go); instance = go.AddComponent<HoverChance>(); EventBus.Subscribe(instance);
            }
            catch
            {
                if (instance != null) EventBus.Unsubscribe(instance);
                Destroy(go); instance = null; throw;
            }
        }
        internal static void DestroyOwned()
        { if (instance != null) Destroy(instance.gameObject); }
        public void HandleHoverChange(UnitEntityView view, bool isHover)
        {
            if (view == null) return;
            if (isHover) hovered = view.EntityData;
            else if (hovered == view.EntityData) hovered = null;
            nextHoverScan = 0;
        }
        UnitEntityData HoveredTarget()
        {
            var highlighted = CombatFields.Read(Game.Instance?.TurnBasedCombatController?.CurrentTurn, "m_HighlightedUnit") as UnitEntityData;
            if (highlighted != null && highlighted.IsInGame && highlighted.IsVisibleForPlayer && !highlighted.State.IsDead)
                return highlighted;
            if (hovered?.View != null && hovered.View.MouseHighlighted) return hovered;
            if (Time.unscaledTime >= nextHoverScan)
            {
                highlightedFallback = Game.Instance.State.Units.FirstOrDefault(u => u.View != null && u.View.MouseHighlighted);
                nextHoverScan = Time.unscaledTime + .1f;
            }
            return highlightedFallback?.View != null && highlightedFallback.View.MouseHighlighted ? highlightedFallback : hovered;
        }
        void Update()
        { PreviewPerformance.Tick(); OverlayReference.Tick(); using (PreviewPerformance.Measure("preview-update")) UpdatePanel(); }
        void UpdatePanel()
        {
            UnitEntityData activeActor = null, activeTarget = null;
            try
            {
                var game = Game.Instance;
                if (!BetaRuntime.Enabled || game == null || !CombatController.IsInTurnBasedCombat()
                    || (game.CurrentMode != GameModeType.Default && game.CurrentMode != GameModeType.Pause))
                { SuspendPreview(); return; }
                var turn = game.TurnBasedCombatController.CurrentTurn;
                var unit = CombatController.SelectedUnit;
                if (turn == null || unit == null || !unit.IsDirectlyControllable) { SuspendPreview(); return; }
                if (previewContext.Update(eligible: true)) BetaRuntime.Invalidate();
                // Warm/cache HUD bounds while the preview is active, before the
                // first enemy hover. OnGUI normally only reads the cached bounds.
                if (Main.Settings.AnchorLeft) PortraitTop();
                if (m_Target != null && Key(Main.Settings.DetailsKey, KeyCode.F6))
                {
                    Main.Settings.PanelDetails = !Main.Settings.PanelDetails;
                    if (panelSpellAbility != null) panelScroll = Vector2.zero;
                }
                if (SpellPreviewRuntime.SelectedAbility != null)
                {
                    UpdateSpellPanel(SpellPreviewRuntime.SelectedAbility, unit);
                    return;
                }
                if (panelSpellAbility != null) { Hide(); panelSpellAbility = null; }
                if (m_Target != null && Key(Main.Settings.PinKey, KeyCode.F7)) retention.TogglePin();
                long now = (long)(Time.unscaledTime * 1000);
                var hoveredTarget = HoveredTarget();
                bool oldValid = m_Target != null && m_Target.View != null && m_Target.IsVisibleForPlayer
                    && !m_Target.Descriptor.State.IsDead && game.State.Units.Contains(m_Target);
                bool keep = retention.Keep(BetaIdentity.Id(unit), BetaIdentity.Id(turn), BetaIdentity.Id(m_Target), oldValid, OverPanel(), now);
                bool worldEnemy = hoveredTarget != null && hoveredTarget.IsPlayersEnemy && hoveredTarget.IsVisibleForPlayer && !hoveredTarget.Descriptor.State.IsDead;
                var target = keep && (retention.Pinned || OverPanel() || !worldEnemy) ? m_Target : hoveredTarget;
                if (target == null || target.View == null || !target.IsPlayersEnemy || !target.IsVisibleForPlayer || target.Descriptor.State.IsDead)
                { Hide(); return; }
                activeActor = unit; activeTarget = target;
                bool held = keep && target == m_Target && (OverPanel() || hoveredTarget != m_Target);
                if (held && panelTurn == BetaIdentity.Id(turn) && attacker == unit)
                { panelHeld = true; return; }
                if (panelHeld) nextRefresh = 0;
                panelHeld = false;
                if (target == hoveredTarget && !OverPanel()) retention.Hover(BetaIdentity.Id(unit), BetaIdentity.Id(turn), BetaIdentity.Id(target), now);
                bool full;
                try { full = BetaReader.FullMode(unit); }
                catch (Exception) { full = false; }
                if (unit != attacker || target != m_Target || panelTurn != BetaIdentity.Id(turn) || full != m_Full || Time.unscaledTime >= nextRefresh)
                {
                    bool pairChanged = unit != attacker || target != m_Target || panelTurn != BetaIdentity.Id(turn);
                    PreviewPerformance.MarkFrameWork(PreviewFrameWork.Weapon);
                    using (PreviewPerformance.Measure(pairChanged ? "weapon-first-target" : "weapon-refresh"))
                    using (ScopedReadMemo<UnitEntityData, string>.Begin())
                    using (ScopedReadMemo<UnitEntityData, ActiveD20Reader.PartyRollSources>.Begin())
                    using (ScopedReadMemo<UnitEntityData, ActorWeaponEffects.SourceSnapshot>.Begin())
                    using (ScopedReadMemo<UnitEntityData, ActiveEffectIndex>.Begin())
                    using (ScopedReadMemo<UnitEntityData, EquippedEffectIndex>.Begin())
                    {
                    if (pairChanged) BetaRuntime.InvalidateDisplayed();
                    panelSnapshot = null; panelReason = null; panelAttacks.Clear();
                    attacker = unit; m_Target = target; m_Full = full;
                    panelTurn = BetaIdentity.Id(turn);
                    targetHealthKnown = BetaReader.ReadHealth(target, out targetCurrentHP, out targetMaximumHP, out targetTemporaryHP);
                    UnitEntityData mount = null, rider = null;
                    try { mount = BetaReader.Mount(unit); if (mount == null) rider = BetaReader.Rider(unit); }
                    catch (Exception e) { Main.Error("Mounted partner unavailable", e); }
                    AddActorAttacks(unit, target, mount != null ? "기수" : rider != null ? "탈것" : "공격자");
                    if ((mount ?? rider) != null) AddActorAttacks(mount ?? rider, target, mount != null ? "탈것" : "기수");
                    var availableAttacks = panelAttacks.Where(attack => attack.Snapshot != null && !attack.Excluded).ToArray();
                    var sequenced = availableAttacks.Select(attack => attack.Snapshot).ToArray();
                    try { sequenced = BetaModel.BuildSequence(sequenced); }
                    catch (Exception e)
                    {
                        foreach (var attack in availableAttacks) attack.ActionText += " · 공격 순서별 소모 미반영";
                        Main.Error("Using independent weapon estimates", e);
                    }
                    for (int index = 0; index < availableAttacks.Length; index++)
                    {
                        var attack = availableAttacks[index];
                        try { attack.Snapshot = BetaModel.ForDisplay(sequenced[index]); }
                        catch (Exception e) { attack.Snapshot = BetaReader.BasicDisplay(attack.ActorUnit, target, attack.SourceWeapon, e.Message, attack.Planned); }
                        if (attack.Snapshot.PartialRules && !(attack.ActionText ?? "").Contains("일부 추정"))
                            attack.ActionText += " · 일부 추정";
                        OverlayReference.Bind(attack.Snapshot, attack.ActorUnit, target);
                    }
                    panelSnapshot = panelAttacks.Select(a => a.Snapshot).FirstOrDefault(snap => snap != null);
                    if (panelSnapshot == null) panelReason = "공격 정보를 읽을 수 없습니다. 각 공격자 상태를 확인하세요.";
                    CapturePanelHealthEvidence();
                    nextRefresh = Time.unscaledTime + .2f;
                    }
                }
            }
            catch (Exception e)
            {
                var ability = SpellPreviewRuntime.SelectedAbility;
                if (ability != null)
                {
                    BetaRuntime.InvalidateDisplayed();
                    ShowSpellWaiting(ability, "주문 정보 판독 오류 · " + e.GetType().Name);
                    nextRefresh = Time.unscaledTime + 2;
                    Main.Error("Spell panel waiting after failure", e);
                    return;
                }
                BetaRuntime.InvalidateDisplayed();
                panelAttacks.Clear(); panelSnapshot = null;
                if (activeActor != null && activeTarget != null)
                {
                    attacker = activeActor; m_Target = activeTarget;
                    panelSnapshot = BetaReader.BasicDisplay(attacker, m_Target, null, e.GetType().Name);
                    panelAttacks.Add(new PanelAttack { Actor = attacker.CharacterName, ActorUnit = attacker, Snapshot = panelSnapshot,
                        ActionText = "정보 판독 중 · 단일 공격 추정", DiceText = PanelPresentation.DiceLines(panelSnapshot.Input) });
                    firstHit = null; partialWeaponDamage = true; exactWeaponHealthLoss = null; weaponHealthInputs = null;
                    targetHealthKnown = BetaReader.ReadHealth(m_Target, out targetCurrentHP, out targetMaximumHP, out targetTemporaryHP);
                    weaponExpectedDamage = ExpectedHealthDamage(out var expected) ? (double?)expected : null;
                }
                else Hide();
                nextRefresh = Time.unscaledTime + .5f;
                Main.Error("Weapon preview using basic estimate", e);
            }
        }
        void AddActorAttacks(UnitEntityData actor, UnitEntityData target, string role)
        {
            string name = role;
            try { name = actor.CharacterName ?? role; } catch (Exception e) { Main.Error("Actor label unavailable", e); }
            AttackActionPlan plan;
            try { plan = BetaReader.AttackPlan(actor, target); }
            catch (Exception) { plan = AttackActionPolicy.Decide(new AttackActionInput()); }
            try { Main.Diagnostics?.ActionPlan(new DiagnosticContext(BetaIdentity.Id(actor), BetaIdentity.Id(target), "action-plan",
                panelTurn, "unknown", -1, "", false), plan); }
            catch (Exception e) { Main.Error("Attack plan diagnostic unavailable", e); }
            if (!plan.Available && plan.Excluded)
            {
                panelAttacks.Add(new PanelAttack { Actor = name, Role = role, Reason = plan.Reason, Excluded = true });
                return;
            }
            bool full = plan.Available && plan.FullAttack;
            string failure = null, partialPlan = null;
            FullAttackReader.Group[] groups = null;
            if (full)
                try { groups = BetaRuntime.ReadFullAttack(actor, target, out partialPlan); }
                catch (NotSupportedException) { partialPlan = "FullAttackInputsUnavailable"; }
            if (groups?.Length == 0 && partialPlan == null)
            {
                panelAttacks.Add(new PanelAttack { Actor = name, Role = role, Reason = "현재 사거리 안의 전력 공격 타격 없음", Excluded = true });
                return;
            }
            if (groups?.Length > 0)
            {
                foreach (var group in groups) AddWeapon(group.Weapon, group);
            }
            else
            {
                var weapons = PreviewEquipment.ReadAvailable(BetaReader.Weapons(actor, full), out failure);
                if (weapons.Count == 0) weapons.Add(null);
                foreach (var weapon in weapons) AddWeapon(weapon, null);
            }

            void AddWeapon(ItemEntityWeapon weapon, FullAttackReader.Group planned)
            {
                var entry = new PanelAttack { Actor = name, ActorUnit = actor, SourceWeapon = weapon, Role = role, ActionText = plan.Reason,
                    PartialEquipment = failure != null || partialPlan != null, Planned = planned };
                try { entry.Snapshot = weapon == null ? BetaReader.BasicDisplay(actor, target, null, failure ?? "무기 미로드", planned)
                    : BetaRuntime.Capture(actor, target, full, weapon, planned, partialPlan); }
                catch (Exception e) { entry.Snapshot = BetaReader.BasicDisplay(actor, target, weapon, e.Message, planned); }
                if (!plan.Available) entry.ActionText += " · 단일 공격 가정";
                if (failure != null) entry.ActionText += " · 장비 일부 판독 불가";
                if (partialPlan != null) entry.ActionText += " · 전력 공격 일부 추정";
                panelAttacks.Add(entry);
                try
                {
                    entry.Weapon = weapon?.Blueprint?.Name;
                    entry.DiceText = PanelPresentation.DiceLines(entry.Snapshot.Input);
                    entry.DefenseText = PanelPresentation.DefenseLabel(entry.Snapshot.Input);
                }
                catch (Exception e) { Main.Error("Weapon detail labels unavailable", e); }
            }
        }
        void SuspendPreview()
        {
            if (!previewContext.Update(eligible: false)) return;
            Hide();
            BetaRuntime.Invalidate();
        }
        void Hide() { panelSpellAbility = null; ClearSpellWork(); spellRows.Clear(); panelSnapshot = null; panelReason = null; m_Target = null; attacker = null; nextRefresh = 0; panelAttacks.Clear(); retention.Clear(); panelHeld = false; HidePanelBlocker(); }
        internal static void Invalidate()
        { if (instance != null) { instance.Hide(); instance.hovered = null; } BetaRuntime.Invalidate(); }
        void OnApplicationQuit()
        { PreviewPerformance.Flush("application-quit"); Main.Diagnostics?.FlushFileOnExit(); }
        void OnDestroy()
        { PreviewPerformance.Flush("preview-destroyed"); DisposePanel(); EventBus.Unsubscribe(this); BetaRuntime.Invalidate(); if (instance == this) instance = null; }
    }
}
