using Xunit;
using V = Quonfig.Sdk.Chaos.Tests.ExpressionEvaluator.Verdict;

namespace Quonfig.Sdk.Chaos.Tests;

/// <summary>
/// Pins the chaos README "Timeline rules (every harness)" on the extracted per-tick step:
/// after_ms gating (rule 1), hold reset on a false sample, FAIL past within_ms, and shape-based
/// SKIPPED for a whole-expression server_metric row.
/// </summary>
public class ExpectationStepTests
{
    private static ExpectationTimeline T(int within, int hold = 0, int after = 0, string expr = "client.processStillAlive() == true") =>
        new(new ChaosScenario.Expectation { WithinMs = within, MustHoldForMs = hold, AfterMs = after, AssertExpr = expr });

    [Fact]
    public void AfterMsGatesAnAlreadyTrueExpectation()
    {
        var t = T(within: 5000, after: 1000);
        var calls = 0;
        V Always() { calls++; return V.Pass; }

        Assert.False(ExpectationStep.Apply(t, 0, Always));
        Assert.False(ExpectationStep.Apply(t, 999, Always));
        Assert.False(t.Passed);
        Assert.Null(t.HoldStartMs);
        Assert.Equal(0, calls);

        Assert.True(ExpectationStep.Apply(t, 1000, Always));
        Assert.True(t.Passed);
        Assert.Equal(1000, t.HitAtMs);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void AfterMsHoldStartsAtOrAfterTheGate()
    {
        var t = T(within: 10000, hold: 2000, after: 1000);
        V Always() => V.Pass;
        ExpectationStep.Apply(t, 500, Always);
        Assert.Null(t.HoldStartMs);
        ExpectationStep.Apply(t, 1200, Always);
        Assert.Equal(1200, t.HoldStartMs);
        ExpectationStep.Apply(t, 3000, Always);
        Assert.False(t.Passed);
        ExpectationStep.Apply(t, 3200, Always);
        Assert.True(t.Passed);
        Assert.Equal(1200, t.HitAtMs);
    }

    [Fact]
    public void AfterMsThenFalseFailsPastWithin()
    {
        var t = T(within: 3000, after: 1000);
        V Never() => V.Fail;
        ExpectationStep.Apply(t, 1500, Never);
        Assert.False(t.Terminal);
        ExpectationStep.Apply(t, 3001, Never);
        Assert.True(t.Failed);
    }

    [Fact]
    public void FalseSampleResetsHoldAndUnfinishedHoldFailsPastWithin()
    {
        var t = T(within: 5000, hold: 3000);
        ExpectationStep.Apply(t, 0, () => V.Pass);
        Assert.Equal(0, t.HoldStartMs);
        ExpectationStep.Apply(t, 2000, () => V.Fail);
        Assert.Null(t.HoldStartMs);
        ExpectationStep.Apply(t, 2500, () => V.Pass);
        Assert.Equal(2500, t.HoldStartMs);
        ExpectationStep.Apply(t, 5001, () => V.Pass);
        Assert.False(t.Passed);
        Assert.True(t.Failed);
    }

    [Fact]
    public void ServerMetricWithAfterMsIsSkippedNotGated()
    {
        var t = T(within: 5000, after: 1000, expr: "server_metric('quonfig_sse_connections') >= 1");
        Assert.True(ExpectationStep.Apply(t, 0, () => V.Skipped));
        Assert.True(t.Skipped);
        ExpectationStep.Finish(t);
        Assert.False(t.Failed);
    }

    [Fact]
    public void GatedExpectationNeverReachedFailsAtFinish()
    {
        var t = T(within: 5000, after: 1000);
        ExpectationStep.Apply(t, 0, () => V.Pass);
        ExpectationStep.Finish(t);
        Assert.True(t.Failed);
    }

    // ----- not_applicable (chaos README "Timeline rules" rule 5, ITD v2026.12.14) -----

    private static readonly RunnerView NoClientPending = new(HasClient: false, InitState: "pending");
    private static readonly RunnerView ClientPending = new(HasClient: true, InitState: "pending");
    private static readonly RunnerView ClientReturned = new(HasClient: true, InitState: "returned");

    private static ExpectationTimeline Na(int within, int hold = 0) =>
        new(new ChaosScenario.Expectation
        {
            WithinMs = within,
            MustHoldForMs = hold,
            AssertExpr = "client.initState() == 'pending'",
            NotApplicable = new ChaosScenario.NotApplicableSpec
            {
                When = "no_client_object_while_init_pending",
                Reason = "the constructor is the init call",
            },
        });

    /// <summary>Drive ticks every 250ms to <paramref name="until"/>, then Finish.</summary>
    private static int Drive(ExpectationTimeline t, System.Func<long, V> sample, System.Func<long, RunnerView> view, long until)
    {
        var sampled = 0;
        for (long ms = 0; ms <= until; ms += 250)
        {
            if (ExpectationStep.Apply(t, ms, () => { sampled++; return sample(ms); }, view(ms))) break;
        }
        ExpectationStep.Finish(t);
        return sampled;
    }

    [Fact]
    public void NoClientWhilePendingForTheWholeWindowIsNotApplicableNeverPass()
    {
        var t = Na(within: 2000);
        var sampled = Drive(t, _ => V.Fail, _ => NoClientPending, 5000);
        Assert.True(t.NotApplicable);
        Assert.False(t.Passed);
        Assert.False(t.Failed);
        Assert.False(t.Skipped);
        Assert.True(t.Terminal);
        Assert.Equal(0, sampled);
        Assert.True(t.NotApplicableTicks > 0);
    }

    [Fact]
    public void NotApplicableWithoutFinishIsTerminalPastWithin()
    {
        var t = Na(within: 1000);
        Assert.False(ExpectationStep.Apply(t, 500, () => V.Fail, NoClientPending));
        Assert.True(ExpectationStep.Apply(t, 1001, () => V.Fail, NoClientPending));
        Assert.True(t.NotApplicable);
        Assert.False(t.Failed);
    }

    [Fact]
    public void NotApplicableTickNeitherStartsNorResetsTheHold()
    {
        var t = Na(within: 5000, hold: 1000);
        // Hold starts at 0 with a client; a later no-client pending tick would reset it if sampled
        // (the sample would say Fail), but it is skipped, so the hold completes from 0.
        ExpectationStep.Apply(t, 0, () => V.Pass, ClientReturned);
        Assert.Equal(0, t.HoldStartMs);
        ExpectationStep.Apply(t, 500, () => V.Fail, NoClientPending);
        Assert.Equal(0, t.HoldStartMs);
        ExpectationStep.Apply(t, 1000, () => V.Pass, ClientReturned);
        Assert.True(t.Passed);
        Assert.Equal(0, t.HitAtMs);
    }

    [Fact]
    public void NotApplicableTickDoesNotStartAHold()
    {
        var t = Na(within: 5000, hold: 1000);
        ExpectationStep.Apply(t, 0, () => V.Pass, NoClientPending);
        Assert.Null(t.HoldStartMs);
        ExpectationStep.Apply(t, 500, () => V.Pass, ClientReturned);
        Assert.Equal(500, t.HoldStartMs);
    }

    [Fact]
    public void AnyTickWithAClientWhilePendingMakesItANormalTest()
    {
        var t = Na(within: 2000);
        Drive(t, _ => V.Fail, ms => ms == 250 ? ClientPending : NoClientPending, 5000);
        Assert.False(t.NotApplicable);
        Assert.True(t.Failed);
    }

    [Fact]
    public void ClientWhilePendingBeforeAfterMsStillCounts()
    {
        var exp = Na(within: 3000).Exp;
        exp.AfterMs = 1000;
        var t = new ExpectationTimeline(exp);
        ExpectationStep.Apply(t, 0, () => V.Fail, ClientPending);
        Drive(t, _ => V.Fail, _ => NoClientPending, 5000);
        Assert.False(t.NotApplicable);
        Assert.True(t.Failed);
    }

    [Fact]
    public void InertForARunnerThatAlwaysHoldsAClient()
    {
        // sdk-net constructs the client before InitAsync, so it always holds one while pending.
        var fails = Na(within: 2000);
        Drive(fails, _ => V.Fail, _ => ClientPending, 5000);
        Assert.False(fails.NotApplicable);
        Assert.True(fails.Failed);

        var passes = Na(within: 2000, hold: 500);
        Drive(passes, _ => V.Pass, _ => ClientPending, 5000);
        Assert.True(passes.Passed);
        Assert.False(passes.NotApplicable);
    }

    [Fact]
    public void WithoutTheKeyANoClientTickIsSampledAndFailsNormally()
    {
        var t = T(within: 2000);
        var sampled = Drive(t, _ => V.Fail, _ => NoClientPending, 5000);
        Assert.True(sampled > 0);
        Assert.True(t.Failed);
        Assert.False(t.NotApplicable);
    }

    [Fact]
    public void NoClientWhileNotPendingIsSampledNormally()
    {
        var t = Na(within: 2000);
        var sampled = Drive(t, _ => V.Fail, _ => new RunnerView(HasClient: false, InitState: "returned"), 5000);
        Assert.True(sampled > 0);
        Assert.True(t.Failed);
        Assert.False(t.NotApplicable);
    }

    [Fact]
    public void HoldCompletedAfterNotApplicableTicksIsPass()
    {
        var t = Na(within: 5000, hold: 500);
        Drive(t, _ => V.Pass, ms => ms < 1000 ? NoClientPending : ClientReturned, 6000);
        Assert.True(t.Passed);
        Assert.False(t.NotApplicable);
        Assert.Equal(1000, t.HitAtMs);
    }

    [Fact]
    public void NotApplicableTicksThenUnfinishedHoldIsNotApplicable()
    {
        // Rule 5: "if the hold never completed and no tick ever had a client object while pending,
        // the result is NOT_APPLICABLE".
        var t = Na(within: 2000);
        Drive(t, _ => V.Fail, ms => ms < 1000 ? NoClientPending : ClientReturned, 5000);
        Assert.True(t.NotApplicable);
        Assert.False(t.Failed);
    }
}
