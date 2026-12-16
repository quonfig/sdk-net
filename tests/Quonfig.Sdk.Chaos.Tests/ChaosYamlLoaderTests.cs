using System.Linq;
using Xunit;

namespace Quonfig.Sdk.Chaos.Tests;

/// <summary>
/// Unit tests for the YAML scenario parser. Pin the snake_case → PascalCase shovelling so the
/// runner can rely on the model shape without a live chaos boot. Mirrors sdk-java's expectations
/// in <c>ChaosYamlLoaderTest</c>.
/// </summary>
public class ChaosYamlLoaderTests
{
    [Fact]
    public void ParsesScenarioMetadataAndSetupBlock()
    {
        const string yaml = @"
function: sse_resilience
tests:
  - name: ""01 baseline""
    description: |
      healthy baseline.
    setup:
      sdk: any
      sse_endpoint: chaos
      http_endpoint: chaos
      wall_clock_seconds: 30
      user_callback: throw
    chaos: []
    expectations:
      - within_ms: 5000
        assert: ""client.connectionState() == 'connected'""
";
        var s = ChaosYamlLoader.LoadString(yaml);
        Assert.Equal("sse_resilience", s.Function);
        Assert.Single(s.Tests);
        var run = s.Tests[0];
        Assert.Equal("01 baseline", run.Name);
        Assert.Equal("any", run.Setup.Sdk);
        Assert.Equal("chaos", run.Setup.SseEndpoint);
        Assert.Equal(30, run.Setup.WallClockSeconds);
        Assert.Equal("throw", run.Setup.UserCallback);
        Assert.Single(run.Expectations);
        Assert.Equal(5000, run.Expectations[0].WithinMs);
        Assert.Equal("client.connectionState() == 'connected'", run.Expectations[0].AssertExpr);
    }

    [Fact]
    public void ParsesInjectAliasesAndClearEvents()
    {
        const string yaml = @"
function: sse_resilience
tests:
  - name: ""silent stall""
    setup:
      wall_clock_seconds: 200
    chaos:
      - at_ms: 5000
        inject:
          name: stall
          sse_silent_stall_after_ms: 0
      - at_ms: 125000
        clear: stall
    expectations: []
";
        var s = ChaosYamlLoader.LoadString(yaml);
        var ev = s.Tests[0].Chaos;
        Assert.Equal(2, ev.Count);
        Assert.NotNull(ev[0].Inject);
        Assert.Equal("stall", ev[0].Inject!.Name);
        Assert.Equal(0, ev[0].Inject!.SseSilentStallAfterMs);
        Assert.Equal(125000, ev[1].AtMs);
        Assert.Equal("stall", ev[1].Clear);
    }

    [Fact]
    public void ParsesRawToxicEscapeHatch()
    {
        const string yaml = @"
function: sse_resilience
tests:
  - name: ""bandwidth""
    setup:
      wall_clock_seconds: 60
    chaos:
      - at_ms: 5000
        inject:
          proxy: sse
          toxic:
            type: bandwidth
            attributes:
              rate: 1
    expectations: []
";
        var s = ChaosYamlLoader.LoadString(yaml);
        var inj = s.Tests[0].Chaos[0].Inject!;
        Assert.Equal("sse", inj.Proxy);
        Assert.NotNull(inj.Toxic);
        Assert.Equal("bandwidth", inj.Toxic!["type"]);
        var attrs = (System.Collections.Generic.Dictionary<string, object?>)inj.Toxic["attributes"]!;
        Assert.Equal(1, attrs["rate"]);
    }

    [Fact]
    public void ParsesAfterMs()
    {
        const string yaml = @"
function: sse_resilience
tests:
  - name: ""gated""
    expectations:
      - within_ms: 5000
        after_ms: 1000
        must_hold_for_ms: 2000
        assert: ""client.connectionState() == 'connected'""
";
        var e = ChaosYamlLoader.LoadString(yaml).Tests[0].Expectations[0];
        Assert.Equal(1000, e.AfterMs);
        Assert.Equal(2000, e.MustHoldForMs);
        Assert.Equal(5000, e.WithinMs);
    }

    [Fact]
    public void RejectsUnknownExpectationKeyNamingIt()
    {
        // chaos README "Timeline rules" rule 4: a harness pinned to a newer ITD than it implements
        // must fail loudly, not silently drop a timing field.
        const string yaml = @"
function: sse_resilience
tests:
  - name: ""typo""
    expectations:
      - within_ms: 5000
        not_before_ms: 1000
        assert: ""client.connectionState() == 'connected'""
";
        var ex = Assert.Throws<System.IO.InvalidDataException>(() => ChaosYamlLoader.LoadString(yaml));
        Assert.Contains("not_before_ms", ex.Message);
    }

    private const string NaYamlHead = @"
function: init_failure
tests:
  - name: ""na""
    expectations:
      - within_ms: 5000
        assert: ""client.initState() == 'pending'""
        not_applicable:
";

    [Fact]
    public void ParsesNotApplicable()
    {
        // chaos README "Timeline rules" rule 5 (ITD v2026.12.14).
        var s = ChaosYamlLoader.LoadString(NaYamlHead + @"          when: no_client_object_while_init_pending
          reason: ""the constructor is the init call""
");
        var na = s.Tests[0].Expectations[0].NotApplicable;
        Assert.NotNull(na);
        Assert.Equal("no_client_object_while_init_pending", na!.When);
        Assert.Equal("the constructor is the init call", na.Reason);
    }

    [Fact]
    public void ExpectationWithoutNotApplicableHasNone()
    {
        var s = ChaosYamlLoader.LoadString(@"
function: f
tests:
  - name: ""plain""
    expectations:
      - within_ms: 5000
        assert: ""client.ready() == true""
");
        Assert.Null(s.Tests[0].Expectations[0].NotApplicable);
    }

    [Theory]
    [InlineData("missing reason", "          when: no_client_object_while_init_pending\n")]
    [InlineData("missing when", "          reason: \"r\"\n")]
    [InlineData("empty reason", "          when: no_client_object_while_init_pending\n          reason: \"\"\n")]
    [InlineData("blank reason", "          when: no_client_object_while_init_pending\n          reason: \"   \"\n")]
    [InlineData("unknown when", "          when: something_else\n          reason: \"r\"\n")]
    [InlineData("extra key", "          when: no_client_object_while_init_pending\n          reason: \"r\"\n          extra: 1\n")]
    public void RejectsInvalidNotApplicable(string label, string body)
    {
        var ex = Assert.Throws<System.IO.InvalidDataException>(() => ChaosYamlLoader.LoadString(NaYamlHead + body));
        Assert.Contains("not_applicable", ex.Message);
        Assert.False(string.IsNullOrEmpty(label));
    }

    [Fact]
    public void RejectsNotApplicableThatIsNotAMapping()
    {
        var yaml = NaYamlHead.TrimEnd('\n', '\r') + " no_client_object_while_init_pending\n";
        var ex = Assert.Throws<System.IO.InvalidDataException>(() => ChaosYamlLoader.LoadString(yaml));
        Assert.Contains("not_applicable", ex.Message);
    }

    [Fact]
    public void LoadsEveryRealScenarioWithExpectations()
    {
        // Sanity: every scenarios/*.yaml shipped with integration-test-data must parse cleanly
        // and yield at least one expectation. Catches grammar drift that the schema validator
        // alone wouldn't catch (e.g. a new convenience alias landing in YAML before the loader
        // knows about it would silently round-trip as Inject=null with all aliases null).
        var dir = ChaosPaths.ScenariosDir();
        if (!System.IO.Directory.Exists(dir))
        {
            // CI builds without integration-test-data sibling can't run this; skip cleanly.
            return;
        }
        foreach (var path in System.IO.Directory.EnumerateFiles(dir, "*.yaml").OrderBy(x => x))
        {
            var s = ChaosYamlLoader.Load(path);
            Assert.True(s.Tests.Count >= 1, $"{path}: no tests parsed");
            foreach (var run in s.Tests)
            {
                Assert.True(run.Expectations.Count >= 1, $"{path}: no expectations parsed for {run.Name}");
                foreach (var e in run.Expectations)
                {
                    Assert.True(e.WithinMs > 0, $"{path}: expectation has within_ms<=0 for {run.Name}");
                    Assert.False(string.IsNullOrWhiteSpace(e.AssertExpr), $"{path}: empty assert for {run.Name}");
                }
            }
        }
    }
}
