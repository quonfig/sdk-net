#if NET8_0_OR_GREATER
#pragma warning disable CA1303 // assertion messages are diagnostic-only, not user-facing
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Quonfig.Sdk.Telemetry;
using Xunit;
using Xunit.Abstractions;

namespace Quonfig.Sdk.Tests.Performance;

/// <summary>
/// Allocation guard for the read path (bead qfg-hcu43.6). Each scenario warms up, then counts the
/// bytes the calling thread allocates over many reads with
/// <see cref="GC.GetAllocatedBytesForCurrentThread"/> and fails if bytes per read go above the
/// ceiling. It is single-threaded and does not use wall-clock time, so it is not flaky the way a
/// timing test is. It runs on the net8.0 test target only, because the JIT removes different
/// allocations on other runtimes.
///
/// <para>The ceilings sit just above what the code needed when the guard was added. If a change
/// lowers a number, lower the ceiling with it. If a change has to raise one, say why in the PR.
/// Set <c>QUONFIG_ALLOC_GUARD_REPORT=1</c> to print every number.</para>
///
/// <para>Every scenario runs with telemetry off and with telemetry on (a no-op sender, so the
/// collectors run with their default settings). Contexts are built once outside the loop; their
/// construction is the caller's cost, not the SDK's.</para>
/// </summary>
[Collection("AllocationGuard")]
public sealed class AllocationGuardTests : IDisposable
{
    private const int Warmup = 20_000;
    private const int Iterations = 20_000;

    private readonly ITestOutputHelper _output;
    private readonly string _dir;

    public AllocationGuardTests(ITestOutputHelper output)
    {
        _output = output;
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

    // scenario -> (telemetry off ceiling, telemetry on ceiling), bytes per read. Measured when the
    // guard was added (net8.0, 64-bit): rule a 192/192, rule d 336/336, weighted 288/288,
    // WithContext 192/192, IsFeatureEnabled 216/240, no rule matched 168/168, missing key 0/0,
    // GetLogLevel exact 336/392, 3 misses then hit 336/408, no config 0/0, GetStringDetails 960/960.
    // Before the qfg-hcu43.6 changes: rule a 2,504/3,056, rule d 3,288/3,840, GetLogLevel with 3
    // misses 6,009/6,681, no config 4,560/4,560, GetStringDetails 2,504/3,056.
    private static readonly Dictionary<string, (int Off, int On)> Ceilings = new(StringComparer.Ordinal)
    {
        ["GetString log-level rule a"] = (240, 240),
        ["GetString log-level rule d (catch-all)"] = (384, 384),
        ["GetString config rule c (weighted)"] = (336, 336),
        ["GetString via WithContext"] = (240, 240),
        ["IsFeatureEnabled"] = (264, 288),
        ["GetBool flag, no rule matched"] = (216, 216),
        ["GetString missing key with default"] = (16, 16),
        ["GetLogLevel exact"] = (384, 440),
        ["GetLogLevel 3 misses then hit"] = (384, 456),
        ["GetLogLevel no config anywhere"] = (16, 16),
        ["GetStringDetails"] = (1024, 1024),
    };

    [Fact]
    public async Task ReadPathStaysUnderAllocationCeilings()
    {
        var failures = new List<string>();
        foreach (var telemetry in new[] { false, true })
        {
            await using var client = NewClient(_dir, telemetry);
            var bound = client.WithContext(Req(500, "GET", "configs"));
            var a = Req(500, "GET", "configs");
            var c = Req(200, "GET", "eval-with-context");
            var d = Req(200, "GET", "configs");

            Check(failures, telemetry, "GetString log-level rule a", () => Sink(client.GetString("log-level.app", a)), "DEBUG");
            Check(failures, telemetry, "GetString log-level rule d (catch-all)", () => Sink(client.GetString("log-level.app", d)), "DEBUG");
            Check(failures, telemetry, "GetString config rule c (weighted)", () => Sink(client.GetString("cfg.app", c)), null);
            Check(failures, telemetry, "GetString via WithContext", () => Sink(bound.GetString("log-level.app")), "DEBUG");
            Check(failures, telemetry, "IsFeatureEnabled", () => Sink(client.IsFeatureEnabled("bench-flag", d) ? "true" : "false"), "true");
            Check(failures, telemetry, "GetBool flag, no rule matched", () => Sink(client.GetBool("no-match-flag", d, defaultValue: true) == true ? "true" : "false"), "true");
            Check(failures, telemetry, "GetString missing key with default", () => Sink(client.GetString("no.such.key", d, "fallback")), "fallback");
            Check(failures, telemetry, "GetLogLevel exact", () => Sink(client.GetLogLevel("log-level.app")?.ToString()), "Debug");
            Check(failures, telemetry, "GetLogLevel 3 misses then hit", () => Sink(client.GetLogLevel("log-level.app.a.b.c")?.ToString()), "Debug");
            Check(failures, telemetry, "GetLogLevel no config anywhere", () => Sink(client.GetLogLevel("Microsoft.AspNetCore.Hosting.Diagnostics")?.ToString()), null);
            Check(failures, telemetry, "GetStringDetails", () => Sink(client.GetStringDetails("log-level.app", a).Value), "DEBUG");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private void Check(List<string> failures, bool telemetry, string name, Func<string?> read, string? expect)
    {
        var first = read();
        if (expect is not null) Assert.Equal(expect, first);

        double bytes = BytesPerRead(read);
        var (off, on) = Ceilings[name];
        int ceiling = telemetry ? on : off;
        string line = $"{name}, telemetry {(telemetry ? "on" : "off")}: {bytes:F1} B/read (ceiling {ceiling})";
        if (Environment.GetEnvironmentVariable("QUONFIG_ALLOC_GUARD_REPORT") == "1") Console.WriteLine("ALLOC " + line);
        _output.WriteLine(line);
        if (bytes > ceiling) failures.Add(line);
    }

    private static string? _sink;

    private static string? Sink(string? v)
    {
        _sink = v;
        return v;
    }

    // Lowest of three measured rounds: a background tier-up or a one-off lazy initialization on
    // this thread can only add bytes, never remove them.
    private static double BytesPerRead(Func<string?> read)
    {
        for (int i = 0; i < Warmup; i++) read();
        Thread.Sleep(50);
        for (int i = 0; i < Warmup; i++) read();
        double best = double.MaxValue;
        for (int round = 0; round < 3; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < Iterations; i++) read();
            long after = GC.GetAllocatedBytesForCurrentThread();
            best = Math.Min(best, (double)(after - before) / Iterations);
        }
        return best;
    }

    private sealed class NoopSender : ITelemetrySender
    {
        public Task SendAsync(IDictionary<string, object?> payload, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static Quonfig NewClient(string dir, bool telemetry)
    {
        var o = new QuonfigOptions
        {
            Datadir = dir,
            Environment = "production",
            DatadirAutoReload = false,
            EnableQuonfigUserContext = false,
            GlobalContext = new ContextSet
            {
                ["app"] = new ContextProperties { ["key"] = "api", ["role"] = "primary" },
            },
        };
        if (telemetry)
        {
            // Datadir mode builds the collectors only when a sender is injected; they then use
            // their defaults (summaries on, periodic examples).
            o.TelemetrySender = new NoopSender();
        }
        else
        {
            o.CollectEvaluationSummaries = false;
            o.ContextUploadMode = ContextUploadMode.None;
        }
        return new Quonfig(o);
    }

    private static ContextSet Req(int status, string method, string route) => new()
    {
        ["request"] = new ContextProperties
        {
            ["status"] = status,
            ["method"] = method,
            ["route"] = route,
        },
    };

    // The four-rule log-level document of the cross-SDK workload (plan sdk-eval-performance.md),
    // the same rules as a string config (the summary collector skips log_level rows), a two-rule
    // bool flag and a flag whose only rule never matches.
    private static string Rules(string key, string id, string type, string valueType, string vtype) => $$"""
    {
      "id": "{{id}}",
      "key": "{{key}}",
      "type": "{{type}}",
      "valueType": "{{valueType}}",
      "default": {
        "rules": [
          { "criteria": [ { "propertyName": "request.status", "operator": "PROP_GREATER_THAN_OR_EQUAL",
                            "valueToMatch": { "type": "int", "value": 400 } } ],
            "value": { "type": "{{vtype}}", "value": "DEBUG" } },
          { "criteria": [ { "propertyName": "request.method", "operator": "PROP_IS_ONE_OF",
                            "valueToMatch": { "type": "string_list", "value": ["OPTIONS"] } } ],
            "value": { "type": "{{vtype}}", "value": "WARN" } },
          { "criteria": [ { "propertyName": "request.route", "operator": "PROP_IS_ONE_OF",
                            "valueToMatch": { "type": "string_list", "value": ["eval-with-context"] } } ],
            "value": { "type": "weighted_values", "value": { "weightedValues": [
                { "weight": 50000, "value": { "type": "{{vtype}}", "value": "INFO" } },
                { "weight": 50000, "value": { "type": "{{vtype}}", "value": "WARN" } } ] } } },
          { "criteria": [ { "operator": "ALWAYS_TRUE" } ],
            "value": { "type": "{{vtype}}", "value": "DEBUG" } }
        ]
      }
    }
    """;

    private const string BoolFlag = """
    {
      "id": "17000000000000002", "key": "bench-flag", "type": "feature_flag", "valueType": "bool",
      "default": { "rules": [
        { "criteria": [ { "propertyName": "request.method", "operator": "PROP_IS_ONE_OF",
                          "valueToMatch": { "type": "string_list", "value": ["OPTIONS"] } } ],
          "value": { "type": "bool", "value": false } },
        { "criteria": [ { "operator": "ALWAYS_TRUE" } ], "value": { "type": "bool", "value": true } } ] }
    }
    """;

    private const string NoMatchFlag = """
    {
      "id": "17000000000000004", "key": "no-match-flag", "type": "feature_flag", "valueType": "bool",
      "default": { "rules": [
        { "criteria": [ { "propertyName": "user.plan", "operator": "PROP_IS_ONE_OF",
                          "valueToMatch": { "type": "string_list", "value": ["enterprise"] } } ],
          "value": { "type": "bool", "value": true } } ] }
    }
    """;

    private static string MakeDatadir()
    {
        var root = Path.Combine(Path.GetTempPath(), "quonfig-alloc-guard-" + Path.GetRandomFileName());
        Directory.CreateDirectory(Path.Combine(root, "log-levels"));
        Directory.CreateDirectory(Path.Combine(root, "configs"));
        Directory.CreateDirectory(Path.Combine(root, "feature-flags"));
        File.WriteAllText(Path.Combine(root, "quonfig.json"), "{\"environments\":[\"production\"]}");
        File.WriteAllText(
            Path.Combine(root, "log-levels", "log-level.app.json"),
            Rules("log-level.app", "17000000000000001", "log_level", "log_level", "log_level"));
        File.WriteAllText(
            Path.Combine(root, "configs", "cfg-app.json"),
            Rules("cfg.app", "17000000000000003", "config", "string", "string"));
        File.WriteAllText(Path.Combine(root, "feature-flags", "bench-flag.json"), BoolFlag);
        File.WriteAllText(Path.Combine(root, "feature-flags", "no-match-flag.json"), NoMatchFlag);
        return root;
    }
}
#endif
