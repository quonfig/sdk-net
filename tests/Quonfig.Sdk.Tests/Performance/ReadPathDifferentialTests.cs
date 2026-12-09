#pragma warning disable CA1303 // assertion messages are diagnostic-only, not user-facing
#pragma warning disable CA1849 // File.WriteAllTextAsync does not exist on net48
#pragma warning disable CA5394 // Random drives a deterministic test sequence, not security
#pragma warning disable CA1031 // a read that throws is recorded as its outcome and compared
#pragma warning disable CA2249 // string.Contains(string, StringComparison) does not exist on net48
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Quonfig.Sdk.Telemetry;
using Xunit;

namespace Quonfig.Sdk.Tests.Performance;

/// <summary>
/// Differential tests for the read-path performance work (bead qfg-hcu43.6). Two clients run the
/// same sequence of reads over the same datadir: one with the old code paths switched back on
/// through test-only switches, one with the new ones. Every read must return the same thing, and
/// every telemetry window drained from the collectors must serialize to the same bytes. Only the
/// wall-clock fields (<c>timestamp</c>, <c>start</c>, <c>end</c>) are replaced before comparing.
/// </summary>
public sealed class ReadPathDifferentialTests : IDisposable
{
    private readonly string _dir;

    public ReadPathDifferentialTests()
    {
        _dir = MakeDatadir();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task LayeredContexts_GiveSameResultsAndTelemetryAsDeepMerge()
    {
        await using var oldPath = NewClient(_dir);
        await using var newPath = NewClient(_dir);
        oldPath.UseMergedContextsForTesting = true;

        var (oldReads, oldWindows) = Run(oldPath, seed: 42);
        var (newReads, newWindows) = Run(newPath, seed: 42);

        AssertSame(oldReads, newReads, "read");
        AssertSame(oldWindows, newWindows, "telemetry window");
        Assert.True(newWindows.Count(w => w.IndexOf("\"exampleContexts\"", StringComparison.Ordinal) >= 0) >= 3,
            "too few telemetry windows carried example contexts to compare anything");
    }

    [Fact]
    public async Task TelemetryFastPaths_FlushSameWindowsAsLegacyPaths()
    {
        await using var oldPath = NewClient(_dir);
        await using var newPath = NewClient(_dir);
        oldPath.UseLegacyTelemetryForTesting = true;
        oldPath.CountFastPathsForTesting = true;
        newPath.CountFastPathsForTesting = true;

        var (oldReads, oldWindows) = Run(oldPath, seed: 7);
        var (newReads, newWindows) = Run(newPath, seed: 7);

        AssertSame(oldReads, newReads, "read");
        AssertSame(oldWindows, newWindows, "telemetry window");

        // The legacy client never takes a fast path; the new one must take them often enough for
        // the comparison to mean something.
        Assert.Equal(0, oldPath.SkippedSummaryCount);
        Assert.Equal(0, oldPath.ExampleContexts!.FastKeyCount);
        Assert.True(newPath.SkippedSummaryCount >= 300,
            $"only {newPath.SkippedSummaryCount} summary observations were skipped; the fast path is not exercised");
        Assert.True(newPath.ExampleContexts!.FastKeyCount >= 1_000,
            $"only {newPath.ExampleContexts.FastKeyCount} example keys took the fast path; it is not exercised");
        Assert.True(newWindows.Count(w => w.IndexOf("\"summaries\":{", StringComparison.Ordinal) >= 0) >= 3,
            "too few telemetry windows carried evaluation summaries to compare anything");
    }

    [Fact]
    public async Task FastPathCounters_AreNotWrittenUnlessATestTurnsThemOn()
    {
        // The counters are shared by every thread that reads through the client. Writing them on
        // every read would bounce one cache line between cores under concurrent load, so the
        // read path only counts when a test asks for it.
        await using var client = NewClient(_dir);

        Run(client, seed: 7);

        Assert.Equal(0, client.SkippedSummaryCount);
        Assert.Equal(0, client.ExampleContexts!.FastKeyCount);
    }

    [Fact]
    public async Task AllNewPaths_GiveSameResultsAndTelemetryAsAllOldPaths()
    {
        await using var oldPath = NewClient(_dir);
        await using var newPath = NewClient(_dir);
        oldPath.UseMergedContextsForTesting = true;
        oldPath.UseLegacyTelemetryForTesting = true;

        var (oldReads, oldWindows) = Run(oldPath, seed: 1234);
        var (newReads, newWindows) = Run(newPath, seed: 1234);

        AssertSame(oldReads, newReads, "read");
        AssertSame(oldWindows, newWindows, "telemetry window");
    }

    private static void AssertSame(List<string> expected, List<string> actual, string what)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.True(
                string.Equals(expected[i], actual[i], StringComparison.Ordinal),
                $"{what} {i} differs:\nold: {expected[i]}\nnew: {actual[i]}");
        }
    }

    // ---------------------------------------------------------------------------------------------
    // The sequence: reads through every getter family, with global, bound and per-call contexts
    // that collide on named contexts, empty contexts and repeated contexts, drained every 50 reads.
    // ---------------------------------------------------------------------------------------------

    private const int Reads = 2_000;
    private const int WindowSize = 50;

    private static (List<string> Reads, List<string> Windows) Run(Quonfig client, int seed)
    {
        var rnd = new Random(seed);
        var reads = new List<string>(Reads);
        var windows = new List<string>();
        for (int i = 0; i < Reads; i++)
        {
            var ctx = RandomContext(rnd);
            reads.Add(i + ": " + OneRead(client, rnd.Next(12), ctx, rnd));
            if ((i + 1) % WindowSize == 0) windows.Add(DrainWindow(client));
        }
        windows.Add(DrainWindow(client));
        return (reads, windows);
    }

    private static string OneRead(Quonfig client, int kind, ContextSet? ctx, Random rnd)
    {
        try
        {
            switch (kind)
            {
                case 0: return "GetString log " + client.GetString("log-level.app", ctx);
                case 1: return "GetString cfg " + client.GetString("cfg.app", ctx);
                case 2: return "IsFeatureEnabled " + client.IsFeatureEnabled("role-flag", ctx);
                case 3: return "GetBool seg " + client.GetBool("seg-flag", ctx, defaultValue: false);
                case 4: return "GetStringDetails " + Describe(client.GetStringDetails("cfg.app", ctx));
                case 5: return "GetBoolDetails " + Describe(client.GetBoolDetails("role-flag", ctx));
                case 6: return "GetLogLevel " + client.GetLogLevel(LoggerPaths[rnd.Next(LoggerPaths.Length)], ctx);
                case 7: return "ShouldLog " + client.ShouldLog("log-level.app.x", LogLevel.Info, ctx);
                case 8:
                    {
                        var bound = client.WithContext(RandomContext(rnd) ?? new ContextSet());
                        if (ctx is not null) bound = bound.WithContext(ctx);
                        return "bound GetString " + bound.GetString("cfg.app") + " " + Describe(bound.GetBoolDetails("role-flag"));
                    }
                case 9: return "EvaluateDetails " + Describe(client.EvaluateDetails("cfg.app", ctx));
                case 10: return "GetString missing " + client.GetString("no.such.key", ctx, "dflt");
                default: return "GetJson " + JsonSerializer.Serialize(client.GetJson("json.cfg", ctx));
            }
        }
        catch (Exception ex)
        {
            return "exception " + ex.GetType().Name + ": " + ex.Message;
        }
    }

    private static readonly string[] LoggerPaths =
    {
        "log-level.app", "log-level.app.a.b", "log-level", "Microsoft.AspNetCore.Hosting", "other",
    };

    private static string Describe<T>(EvaluationDetails<T> d)
    {
        var sb = new StringBuilder();
        sb.Append(d.Value is null ? "null" : JsonSerializer.Serialize(d.Value));
        sb.Append(' ').Append(d.Reason).Append(' ').Append(d.Variant).Append(' ').Append(d.VariantIndex);
        sb.Append(' ').Append(d.ErrorCode).Append(' ').Append(d.ErrorMessage).Append(' ').Append(d.ValueType);
        foreach (var kv in d.Metadata) sb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value);
        return sb.ToString();
    }

    private static readonly string[] Users = { "u1", "u2", "u3", "u4" };
    private static readonly string[] Plans = { "free", "pro", "enterprise" };
    private static readonly string[] Roles = { "primary", "replica", "edge" };

    // Null, empty, an "app" context that replaces the global one wholesale, user contexts that
    // repeat (so the example collector deduplicates them), a request context and an unnamed one.
    private static ContextSet? RandomContext(Random rnd)
    {
        int shape = rnd.Next(8);
        if (shape == 0) return null;
        if (shape == 1) return new ContextSet();
        var set = new ContextSet();
        if (shape == 2 || shape == 5)
        {
            // Replaces the whole global "app" context: no "key" unless given here.
            var app = new ContextProperties { ["role"] = Roles[rnd.Next(Roles.Length)] };
            if (rnd.Next(2) == 0) app["key"] = "app-" + rnd.Next(3);
            set["app"] = app;
        }
        if (shape >= 3)
        {
            set["user"] = new ContextProperties
            {
                ["key"] = Users[rnd.Next(Users.Length)],
                ["plan"] = Plans[rnd.Next(Plans.Length)],
                ["age"] = rnd.Next(10, 60),
            };
        }
        if (shape == 4 || shape == 7)
        {
            set["request"] = new ContextProperties
            {
                ["status"] = rnd.Next(2) == 0 ? 200 : 500,
                ["method"] = rnd.Next(2) == 0 ? "GET" : "OPTIONS",
                ["route"] = rnd.Next(2) == 0 ? "configs" : "eval-with-context",
            };
        }
        if (shape == 6)
        {
            set[""] = new ContextProperties { ["trackingId"] = "t-" + rnd.Next(5), ["beta"] = rnd.Next(2) == 0 };
        }
        return set;
    }

    private static string DrainWindow(Quonfig client)
    {
        var events = new List<IDictionary<string, object?>?>
        {
            client.EvaluationSummaries?.Drain(),
            client.ContextShapes?.Drain(),
            client.ExampleContexts?.Drain(),
        };
        return NormalizeClock(JsonSerializer.Serialize(events));
    }

    // The collectors stamp windows and examples with the wall clock; nothing else varies.
    private static string NormalizeClock(string json) =>
        System.Text.RegularExpressions.Regex.Replace(json, "\"(timestamp|start|end)\":[0-9]+", "\"$1\":0");

    private sealed class NoopSender : ITelemetrySender
    {
        public Task SendAsync(IDictionary<string, object?> payload, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static Quonfig NewClient(string dir) => new(new QuonfigOptions
    {
        Datadir = dir,
        Environment = "production",
        DatadirAutoReload = false,
        EnableQuonfigUserContext = false,
        // Collectors at their defaults; the reporter never drains them during the test.
        TelemetrySender = new NoopSender(),
        TelemetryInitialDelay = TimeSpan.FromHours(1),
        TelemetryFlushInterval = TimeSpan.FromHours(1),
        GlobalContext = new ContextSet
        {
            ["app"] = new ContextProperties { ["key"] = "api", ["role"] = "primary" },
            ["user"] = new ContextProperties { ["key"] = "global-user", ["plan"] = "free" },
        },
    });

    private static string MakeDatadir()
    {
        var root = Path.Combine(Path.GetTempPath(), "quonfig-differential-" + Path.GetRandomFileName());
        foreach (var d in new[] { "log-levels", "configs", "feature-flags", "segments" })
        {
            Directory.CreateDirectory(Path.Combine(root, d));
        }
        File.WriteAllText(Path.Combine(root, "quonfig.json"), "{\"environments\":[\"production\"]}");
        File.WriteAllText(Path.Combine(root, "log-levels", "log-level.app.json"), """
        {
          "id": "17000000000000001", "key": "log-level.app", "type": "log_level", "valueType": "log_level",
          "default": { "rules": [
            { "criteria": [ { "propertyName": "request.status", "operator": "PROP_GREATER_THAN_OR_EQUAL",
                              "valueToMatch": { "type": "int", "value": 400 } } ],
              "value": { "type": "log_level", "value": "DEBUG" } },
            { "criteria": [ { "propertyName": "quonfig-sdk-logging.key", "operator": "PROP_STARTS_WITH_ONE_OF",
                              "valueToMatch": { "type": "string_list", "value": ["log-level.app.a"] } } ],
              "value": { "type": "log_level", "value": "ERROR" } },
            { "criteria": [ { "operator": "ALWAYS_TRUE" } ], "value": { "type": "log_level", "value": "WARN" } } ] }
        }
        """);
        File.WriteAllText(Path.Combine(root, "log-levels", "log-level.json"), """
        {
          "id": "17000000000000006", "key": "log-level", "type": "log_level", "valueType": "log_level",
          "default": { "rules": [
            { "criteria": [ { "propertyName": "user.plan", "operator": "PROP_IS_ONE_OF",
                              "valueToMatch": { "type": "string_list", "value": ["pro"] } } ],
              "value": { "type": "log_level", "value": "TRACE" } } ] }
        }
        """);
        File.WriteAllText(Path.Combine(root, "configs", "cfg-app.json"), """
        {
          "id": "17000000000000003", "key": "cfg.app", "type": "config", "valueType": "string",
          "default": { "rules": [
            { "criteria": [ { "propertyName": "app.role", "operator": "PROP_IS_ONE_OF",
                              "valueToMatch": { "type": "string_list", "value": ["replica"] } } ],
              "value": { "type": "string", "value": "replica-value" } },
            { "criteria": [ { "propertyName": "user.age", "operator": "PROP_GREATER_THAN",
                              "valueToMatch": { "type": "int", "value": 40 } } ],
              "value": { "type": "weighted_values", "value": { "hashByPropertyName": "user.key", "weightedValues": [
                  { "weight": 1, "value": { "type": "string", "value": "older-a" } },
                  { "weight": 1, "value": { "type": "string", "value": "older-b" } } ] } } },
            { "criteria": [ { "propertyName": "app.key", "operator": "PROP_IS_ONE_OF",
                              "valueToMatch": { "type": "string_list", "value": ["api"] } } ],
              "value": { "type": "string", "value": "api-value" } } ] }
        }
        """);
        File.WriteAllText(Path.Combine(root, "configs", "json-cfg.json"), """
        {
          "id": "17000000000000007", "key": "json.cfg", "type": "config", "valueType": "json",
          "default": { "rules": [
            { "criteria": [ { "propertyName": "beta", "operator": "PROP_IS_ONE_OF",
                              "valueToMatch": { "type": "string_list", "value": ["true"] } } ],
              "value": { "type": "json", "value": "{\"beta\":true,\"n\":[1,2]}" } },
            { "criteria": [], "value": { "type": "json", "value": "{\"beta\":false}" } } ] }
        }
        """);
        File.WriteAllText(Path.Combine(root, "feature-flags", "role-flag.json"), """
        {
          "id": "17000000000000002", "key": "role-flag", "type": "feature_flag", "valueType": "bool",
          "default": { "rules": [
            { "criteria": [ { "propertyName": "app.role", "operator": "PROP_IS_ONE_OF",
                              "valueToMatch": { "type": "string_list", "value": ["primary", "edge"] } },
                            { "propertyName": "user.plan", "operator": "PROP_IS_NOT_ONE_OF",
                              "valueToMatch": { "type": "string_list", "value": ["free"] } } ],
              "value": { "type": "bool", "value": true } } ] }
        }
        """);
        File.WriteAllText(Path.Combine(root, "feature-flags", "seg-flag.json"), """
        {
          "id": "17000000000000004", "key": "seg-flag", "type": "feature_flag", "valueType": "bool",
          "default": { "rules": [
            { "criteria": [ { "operator": "IN_SEG", "valueToMatch": { "type": "string", "value": "pro-users" } } ],
              "value": { "type": "bool", "value": true } },
            { "criteria": [ { "operator": "ALWAYS_TRUE" } ], "value": { "type": "bool", "value": false } } ] }
        }
        """);
        File.WriteAllText(Path.Combine(root, "segments", "pro-users.json"), """
        {
          "id": "17000000000000005", "key": "pro-users", "type": "segment", "valueType": "bool",
          "default": { "rules": [
            { "criteria": [ { "propertyName": "user.plan", "operator": "PROP_IS_ONE_OF",
                              "valueToMatch": { "type": "string_list", "value": ["pro", "enterprise"] } } ],
              "value": { "type": "bool", "value": true } } ] }
        }
        """);
        return root;
    }
}
