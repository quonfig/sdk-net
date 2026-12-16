namespace Quonfig.Sdk.Chaos.Tests;

/// <summary>
/// Per-expectation progress through one chaos run, shared by the default suite loop
/// (<see cref="ChaosTests"/>) and the failover/ordering loop (<see cref="FailoverChaosTests"/>).
/// </summary>
internal sealed class ExpectationTimeline
{
    public ExpectationTimeline(ChaosScenario.Expectation exp) { Exp = exp; }

    public ChaosScenario.Expectation Exp { get; }

    /// <summary>Elapsed ms when the current (unbroken) hold started; null when not holding.</summary>
    public long? HoldStartMs { get; set; }

    /// <summary>Elapsed ms when the hold that produced PASS started; -1 until PASS.</summary>
    public long HitAtMs { get; set; } = -1;

    public bool Passed { get; set; }
    public bool Failed { get; set; }
    public bool Skipped { get; set; }

    /// <summary>Rule 5 terminal status: never PASS, never SKIPPED, not a failure.</summary>
    public bool NotApplicable { get; set; }

    /// <summary>Rule 5: some tick had a client object while init was pending.</summary>
    public bool ClientWhilePending { get; set; }

    /// <summary>Rule 5: ticks skipped as not applicable (no client object while init pending).</summary>
    public int NotApplicableTicks { get; set; }

    public bool Terminal => Passed || Failed || Skipped || NotApplicable;

    /// <summary>
    /// Rule 5: the hold never completed (caller checks), the key is declared, no tick had a client
    /// object while pending, and at least one tick was skipped as not applicable.
    /// </summary>
    internal bool IsNotApplicableOutcome =>
        Exp.NotApplicable is not null && !ClientWhilePending && NotApplicableTicks > 0;
}

/// <summary>
/// The runner's view at one tick (chaos README "Timeline rules" rule 5): whether it holds a client
/// object, and the runner-tracked <c>initState()</c> (<c>'pending'</c>, <c>'returned'</c>,
/// <c>'raised'</c>), or null when the scenario makes no init call.
/// </summary>
internal readonly record struct RunnerView(bool HasClient, string? InitState)
{
    /// <summary>A runner that holds a client and makes no init call: a not_applicable key is inert.</summary>
    public static readonly RunnerView ClientNoInit = new(true, null);
}

/// <summary>
/// The pure per-tick step of the chaos expectation loop, implementing the chaos README
/// "Timeline rules (every harness)". Extracted from the two run loops so the timing contract is
/// unit-testable without a chaos rig.
/// </summary>
internal static class ExpectationStep
{
    /// <summary>
    /// Advance <paramref name="t"/> by one sample at <paramref name="elapsedMs"/> from t=0.
    /// <paramref name="evaluate"/> samples the assertion; it is not called while the expectation
    /// is gated by <c>after_ms</c> (except for a shape-skipped row, whose evaluation reads no
    /// probe state). Returns true when the expectation is terminal after the step.
    /// </summary>
    public static bool Apply(ExpectationTimeline t, long elapsedMs, System.Func<ExpressionEvaluator.Verdict> evaluate)
        => Apply(t, elapsedMs, evaluate, RunnerView.ClientNoInit);

    /// <summary>
    /// As above, with the runner's <paramref name="view"/> this tick for rule 5
    /// (<c>not_applicable: when: no_client_object_while_init_pending</c>). A tick where the runner
    /// holds no client object while init is pending is not evaluated: the hold neither starts nor
    /// resets and it is not a failure. Any tick with a client object while pending makes the
    /// expectation a normal test for the whole window.
    /// </summary>
    public static bool Apply(ExpectationTimeline t, long elapsedMs, System.Func<ExpressionEvaluator.Verdict> evaluate, RunnerView view)
    {
        if (t.Terminal) return true;
        var declared = t.Exp.NotApplicable is not null;
        var pending = view.InitState == "pending";
        if (declared && pending && view.HasClient) t.ClientWhilePending = true;
        // Rule 1: SKIPPED depends on the expression's shape, not time, so after_ms does not
        // affect it. Evaluate once so the caller can record the skip notes.
        if (ExpressionEvaluator.IsShapeSkipped(t.Exp.AssertExpr))
        {
            evaluate();
            t.Skipped = true;
            return true;
        }
        // Rule 1: before after_ms the expectation is not evaluated at all: no PASS, no hold
        // start, not terminal. within_ms is unchanged (the validator keeps after_ms < within_ms).
        if (elapsedMs < t.Exp.AfterMs) return false;
        // Rule 5: a not-applicable tick. No sample, no hold start or reset, no failure.
        if (declared && !t.ClientWhilePending && pending && !view.HasClient)
        {
            t.NotApplicableTicks++;
            if (elapsedMs > t.Exp.WithinMs) t.NotApplicable = true;
            return t.Terminal;
        }
        var v = evaluate();
        if (v == ExpressionEvaluator.Verdict.Skipped)
        {
            t.Skipped = true;
            return true;
        }
        if (v == ExpressionEvaluator.Verdict.Pass)
        {
            t.HoldStartMs ??= elapsedMs;
            if (elapsedMs - t.HoldStartMs.Value >= t.Exp.MustHoldForMs)
            {
                t.Passed = true;
                t.HitAtMs = t.HoldStartMs.Value;
            }
        }
        else
        {
            t.HoldStartMs = null;
        }
        if (!t.Passed && elapsedMs > t.Exp.WithinMs)
        {
            if (t.IsNotApplicableOutcome) t.NotApplicable = true;
            else t.Failed = true;
        }
        return t.Terminal;
    }

    /// <summary>
    /// End of the wall clock: anything still open is NOT_APPLICABLE under rule 5, otherwise FAIL.
    /// A terminal expectation is left as is.
    /// </summary>
    public static void Finish(ExpectationTimeline t)
    {
        if (t.Terminal) return;
        if (t.IsNotApplicableOutcome) t.NotApplicable = true;
        else t.Failed = true;
    }
}
