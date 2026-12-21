using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CombatPreview;
static class PreviewSchedulingTests
{
    static int count;
    static void Check(bool value, string message) { count++; if (!value) throw new Exception(message); }
    public static void Run()
    {
        var timing = new PreviewFrameTiming();
        timing.Advance(40, .2f);
        timing.Mark(PreviewFrameWork.Weapon);
        timing.Advance(40, .2f);
        timing.Advance(41, .021f);
        Check(timing.For(PreviewFrameWork.Weapon).Frames == 1 && timing.For(PreviewFrameWork.Weapon).Over33Ms == 0,
            "only the next frame's interval belongs to the weapon work");
        timing.Mark(PreviewFrameWork.Weapon);
        timing.Mark(PreviewFrameWork.Spell);
        timing.Clear(keepCurrentFrame: true);
        timing.Advance(42, .12f);
        var both = timing.For(PreviewFrameWork.WeaponAndSpell);
        Check(both.Frames == 1 && both.Over33Ms == 1 && both.Over100Ms == 1,
            "an automatic report carries pending work into the next window and counts a combined frame once");
        Check(timing.For(PreviewFrameWork.None).Frames == 0, "initial unclassified frame does not become idle work");
        timing.Advance(45, .3f);
        timing.Advance(46, .040f);
        Check(timing.For(PreviewFrameWork.None).Frames == 1 && timing.For(PreviewFrameWork.None).Over100Ms == 0,
            "a missing frame is dropped; an observed frame without work is recorded");
        timing.Mark(PreviewFrameWork.Spell);
        timing.Clear(keepCurrentFrame: false);
        timing.Advance(47, .15f);
        Check(timing.For(PreviewFrameWork.Spell).Frames == 0, "a settings boundary drops an interval spanning both configurations");
        timing.Mark(PreviewFrameWork.Spell);
        timing.Advance(48, .015f);
        Check(timing.For(PreviewFrameWork.Spell).Frames == 1, "spell work uses its own frame count after a setting change");

        var turn = new PreviewContextTransition();
        Check(!turn.Update(eligible: true), "first eligible frame preserves the initial cache");
        Check(turn.Update(eligible: false), "leaving an eligible turn clears the preview and caches");
        for (int frame = 0; frame < 600; frame++)
            Check(!turn.Update(eligible: false), "waiting outside an eligible turn never repeats the clear");
        Check(turn.Update(eligible: true), "entering clears observations made while outside an eligible turn");
        Check(!turn.Update(eligible: true), "remaining in the same eligibility state preserves cached previews");
        var grace = new SpellAimDisplayGrace();
        Check(!grace.Active && grace.Hold(1), "first empty aim sample retains the displayed area");
        Check(grace.Hold(1.12) && !grace.Hold(1.21), "repeated empty frames cannot extend the display deadline");
        grace.Reset();
        Check(!grace.Active && grace.Hold(2), "fresh targets or a new context reset display grace");
        Check(!grace.Hold(1.9), "clock reversal cannot keep stale rows");
        foreach (double cost in new[] { .001, .005 })
        {
            var targets = Enumerable.Range(0, 32).Select(value => "target-" + value).ToArray();
            var queue = new PreviewWorkQueue<string>();
            queue.Begin(targets, targets[19]);
            var seen = new HashSet<string>(); int frames = 0;
            while (queue.PendingCount > 0)
            {
                int processed = 0; double elapsed = 0;
                queue.Reconcile(targets, targets[19]);
                while (PreviewWorkQueue<string>.CanContinue(processed, elapsed) && queue.Take(out var target))
                {
                    if (seen.Count == 0) Check(target == targets[19], "cursor target is evaluated first");
                    Check(seen.Add(target), "stable observations never requeue completed targets");
                    processed++; elapsed += cost;
                }
                Check(processed == (cost > .003 ? 1 : 2), "per-frame count and soft time budget");
                frames++;
            }
            Check(seen.Count == 32 && frames == (cost > .003 ? 32 : 16), "all AoE targets eventually complete without one-frame burst");
        }
        var changed = new PreviewWorkQueue<string>();
        changed.Begin(new[] { "old", "keep", "keep" }, null);
        changed.Reconcile(new[] { "keep", "new" }, "new");
        Check(changed.PendingCount == 2 && changed.Take(out var first) && first == "new", "new priority enters and obsolete target leaves");
        Check(changed.Take(out var second) && second == "keep", "remaining original member is not starved");
        changed.Reconcile(new[] { "keep", "new" }, "new");
        Check(changed.PendingCount == 0, "membership refresh is not a cycle reset");
        changed.Clear(); changed.Begin(new[] { "keep" }, null);
        Check(changed.PendingCount == 1, "new ability/turn can restart a clean cycle");
        Check(PreviewWorkQueue<string>.CanContinue(0, 1), "one heavy target must still make progress");
        Check(!PreviewWorkQueue<string>.CanContinue(1, .004), "heavy first target ends this frame's work");
        Check(!PreviewWorkQueue<string>.CanContinue(2, 0), "fast targets still respect the hard count cap");
        var refresh = new PreviewWorkQueue<string>();
        refresh.Begin(new[] { "hover", "other", "last" }, "hover");
        refresh.Take(out _);
        refresh.RefreshPriority("hover");
        Check(refresh.Take(out var reacquired) && reacquired == "hover", "completed hover can refresh without waiting for area cycle");
        Check(refresh.PendingCount == 2, "priority refresh preserves other work");
        refresh.RefreshPriority("excluded");
        Check(refresh.PendingCount == 2, "refresh cannot re-add excluded targets");
        refresh.RefreshPriority("other"); refresh.RefreshPriority("other");
        Check(refresh.PendingCount == 2, "repeated priority requests do not duplicate work");
        long now = 0; int written = 0; bool enumerated = false;
        var recorder = new DiagnosticRecorder(line => written++, () => now, "budget-test") { Enabled = true };
        var context = new DiagnosticContext("caster", "target", "spell", "turn", "scene", 0, "", false);
        for (int i = 0; i < 20; i++) Check(recorder.RecordSpellPreview(context, "spell", new[] { "ok" }, true), "initial log allowance");
        IEnumerable<string> Expensive()
        { enumerated = true; yield return "would serialize metadata"; }
        Check(!recorder.RecordSpellPreview(context, "spell", Expensive(), true), "excess preview is rate limited");
        Check(!enumerated && recorder.Dropped == 1 && written == 20, "dropped preview never enumerates payload before rate check");
        now = 1000;
        Check(recorder.RecordSpellPreview(context, "spell", Expensive(), true) && enumerated && written == 21, "next log window restores serialization");
        var rawLines = new List<string>();
        var separateBudget = new DiagnosticRecorder(rawLines.Add, () => 0, "raw-budget") { Enabled = true };
        for (int i = 0; i < 20; i++) separateBudget.RecordSpellPreview(context, "spell", new[] { "preview" }, true);
        separateBudget.RecordSpellObservation("actual-save", context, new Dictionary<string, object> { ["checkKind"] = "save", ["dc"] = 25 });
        Check(rawLines.Count == 21 && separateBudget.DroppedRaw == 0, "preview budget exhaustion cannot consume actual-event budget");
        for (int i = 0; i < 256; i++) separateBudget.RecordSpellObservation("actual-" + i, context, new Dictionary<string, object> { ["checkKind"] = "save" });
        Check(separateBudget.DroppedRaw == 1, "raw cap is counted separately");
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var delivered = new List<string>();
            var background = new BackgroundDiagnosticLog(line =>
            {
                entered.Set();
                if (!release.Wait(5000)) throw new TimeoutException();
                delivered.Add(line);
            }, maximumCharacters: 6);
            try
            {
                background.Enqueue("first");
                Check(entered.Wait(5000), "file work starts off the submitting thread");
                background.Enqueue("next");
                background.Enqueue("overflow");
                Check(background.Dropped == 1, "a full file queue counts drops without blocking");
                Check(!background.Flush(0), "flush reports a blocked writer");
            }
            finally { release.Set(); background.Flush(5000); }
            Check(delivered.SequenceEqual(new[] { "first", "next" }), "accepted diagnostic lines write in order");
        }
        var broken = new BackgroundDiagnosticLog(_ => throw new InvalidOperationException());
        broken.Enqueue("line");
        Check(!broken.Flush(5000) && broken.Faulted && broken.Dropped == 1, "write failure is visible to diagnostics");
        Console.WriteLine("PASS: " + count + " AoE scheduling / early log budget assertions");
    }
}
