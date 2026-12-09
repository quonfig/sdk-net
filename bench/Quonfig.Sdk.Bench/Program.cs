using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using YamlDotNet.RepresentationModel;

namespace Quonfig.Sdk.Bench;

/// <summary>
/// The canonical benchmark runner for integration-test-data <c>bench/</c>, following
/// <c>bench/README.md</c>: the bench workspace loaded through the public datadir option, the
/// public typed getters timed, telemetry <c>off</c> and <c>default</c> (SDK key plus a local sink
/// that answers 200), contexts built <c>per_call</c> or <c>reused</c>, one JSON line per
/// scenario x case x telemetry x context_mode.
///
/// <para>Usage: <c>scripts/bench.sh [--itd DIR] [--out FILE] [--sdk-version V]</c>. Wall-clock time
/// is rough on a busy machine; bytes per operation (the calling thread's
/// <see cref="GC.GetAllocatedBytesForCurrentThread"/> delta) are exact.</para>
/// </summary>
internal static class Program
{
    private const string BenchSdkKey = "123-production-bench-SDK"; // gitleaks:allow (dummy key, never leaves the machine)
    private static readonly TimeSpan Warmup = TimeSpan.FromSeconds(2);
    private const int WarmupMinOps = 10_000;
    private static readonly TimeSpan RunLength = TimeSpan.FromSeconds(1);
    private const int Runs = 5;

    // Results land here so the JIT cannot drop the getter call.
    private static long s_sink;

    public static async Task<int> Main(string[] args)
    {
        string? itd = null;
        string? outPath = null;
        string? sdkVersion = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--itd": itd = args[++i]; break;
                case "--out": outPath = args[++i]; break;
                case "--sdk-version": sdkVersion = args[++i]; break;
                default:
                    Console.Error.WriteLine($"unknown argument {args[i]}; usage: [--itd DIR] [--out FILE] [--sdk-version V]");
                    return 2;
            }
        }

        try
        {
            var benchDir = LocateBench(itd);
            var spec = Scenarios.Load(Path.Combine(benchDir, "scenarios.yaml"));
            var workspace = Path.Combine(benchDir, spec.Workspace);
            var meta = new RunMeta(sdkVersion ?? SdkVersion(), RuntimeInformation.FrameworkDescription.Replace(".NET ", "dotnet ", StringComparison.Ordinal), Cpu(), spec.Version);
            Console.Error.WriteLine($"bench: {benchDir}; sdk-net {meta.SdkVersion}; {meta.Runtime}; {meta.Cpu}");

            using var sink = TelemetrySink.Start();
            using var output = outPath is null ? null : new StreamWriter(outPath, append: false, new UTF8Encoding(false));
            var telemetryModes = new[] { "off", "default" };
            var clients = new Dictionary<(string Telemetry, string Scenario), Quonfig>();
            try
            {
                foreach (var telemetry in telemetryModes)
                {
                    foreach (var scenario in spec.Items)
                    {
                        var client = NewClient(workspace, spec.Environment, scenario, telemetry, sink.Url);
                        clients[(telemetry, scenario.Id)] = client;
                        CheckCorrectness(client, scenario);
                    }
                }

                // Every "default" client must have sent telemetry before it is measured. sdk-net's
                // first POST comes one TelemetryFlushInterval (60s by default) after construction,
                // so wait for one per client, reading meanwhile so each window has data.
                var defaults = spec.Items.Select(s => (clients[("default", s.Id)], s)).ToList();
                await sink.WaitForPostsAsync(defaults, TimeSpan.FromSeconds(120));
                Console.Error.WriteLine($"bench: telemetry sink received {sink.Posts} POSTs before measuring");

                foreach (var telemetry in telemetryModes)
                {
                    foreach (var scenario in spec.Items)
                    {
                        var client = clients[(telemetry, scenario.Id)];
                        foreach (var kase in scenario.Cases)
                        {
                            var modes = kase.Context is null ? new[] { "none" } : new[] { "per_call", "reused" };
                            foreach (var mode in modes)
                            {
                                var (ns, bytes) = Measure(client, scenario, kase, mode);
                                string line = JsonLine(scenario, kase, telemetry, mode, ns, bytes, meta);
                                Console.WriteLine(line);
                                output?.WriteLine(line);
                                output?.Flush();
                            }
                        }
                    }
                }
            }
            finally
            {
                foreach (var c in clients.Values) await c.DisposeAsync();
            }
            Console.Error.WriteLine($"bench: telemetry sink received {sink.Posts} POSTs");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("bench: FAILED: " + ex.Message);
            return 1;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Client.
    // ---------------------------------------------------------------------------------------------

    private static Quonfig NewClient(string workspace, string environment, Scenario scenario, string telemetry, string sinkUrl)
    {
        var options = new QuonfigOptions
        {
            Datadir = workspace,
            Environment = environment,
            GlobalContext = scenario.GlobalContext is null ? null : ToContextSet(scenario.GlobalContext.Build()),
            // The dev-only quonfig-user context reads ~/.quonfig/tokens.json; leave it out so a
            // developer machine runs the same contexts as CI.
            EnableQuonfigUserContext = false,
        };
        if (telemetry == "off")
        {
            // sdk-net's public telemetry switches: with both off no reporter is built.
            options.CollectEvaluationSummaries = false;
            options.ContextUploadMode = ContextUploadMode.None;
        }
        else
        {
            // Defaults for everything else: shapes, example contexts, summaries, flush interval,
            // and the SDK's own HTTP sender.
            options.SdkKey = BenchSdkKey;
            options.TelemetryUrl = sinkUrl;
        }
        return new Quonfig(options);
    }

    // ---------------------------------------------------------------------------------------------
    // Correctness before warmup.
    // ---------------------------------------------------------------------------------------------

    private static void CheckCorrectness(Quonfig client, Scenario scenario)
    {
        foreach (var kase in scenario.Cases)
        {
            int times = kase.Expected.OneOf is null ? 1 : 200;
            for (int i = 0; i < times; i++)
            {
                object? got = Read(client, scenario, kase.Context is null ? null : ToContextSet(kase.Context.Build()));
                if (!kase.Expected.Matches(got))
                {
                    throw new InvalidOperationException(
                        $"{scenario.Id}/{kase.Id}: got {Show(got)}, expected {kase.Expected}");
                }
            }
        }
    }

    private static string Show(object? v) => v switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        _ => v.ToString() ?? "",
    };

    /// <summary>
    /// One public typed read. <c>bool</c>: GetBool, with defaultValue false for a key that does not
    /// exist (the README's "if the getter takes a default, pass false"); <c>string</c>: GetString.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object? Read(Quonfig client, Scenario scenario, ContextSet? ctx) =>
        scenario.Getter == "bool"
            ? scenario.IsMiss ? client.GetBool(scenario.Key, ctx, defaultValue: false) : client.GetBool(scenario.Key, ctx)
            : client.GetString(scenario.Key, ctx);

    // ---------------------------------------------------------------------------------------------
    // Measurement.
    // ---------------------------------------------------------------------------------------------

    private static (double NsPerOp, double BytesPerOp) Measure(Quonfig client, Scenario scenario, Case kase, string mode)
    {
        Func<long> op = Op(client, scenario, kase, mode);

        // Warmup: at least WarmupMinOps operations and Warmup of wall clock (tiered JIT settles).
        var sw = Stopwatch.StartNew();
        long warm = 0;
        while (warm < WarmupMinOps || sw.Elapsed < Warmup)
        {
            for (int i = 0; i < 1000; i++) s_sink += op();
            warm += 1000;
        }

        var ns = new List<double>(Runs);
        var bytes = new List<double>(Runs);
        for (int r = 0; r < Runs; r++)
        {
            long ops = 0;
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            sw.Restart();
            while (sw.Elapsed < RunLength)
            {
                for (int i = 0; i < 1000; i++) s_sink += op();
                ops += 1000;
            }
            sw.Stop();
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            ns.Add(sw.Elapsed.TotalMilliseconds * 1_000_000.0 / ops);
            bytes.Add((allocAfter - allocBefore) / (double)ops);
        }
        return (Median(ns), Median(bytes));
    }

    /// <summary>
    /// The timed operation. <c>per_call</c> builds a fresh nested Dictionary from the case's literal
    /// values (boxing numbers and bools as a literal would), converts it to a <see cref="ContextSet"/>
    /// and calls the getter; <c>reused</c> builds both once; <c>none</c> passes no context.
    /// </summary>
    private static Func<long> Op(Quonfig client, Scenario scenario, Case kase, string mode)
    {
        switch (mode)
        {
            case "none":
                return () => Fold(client, scenario, null);
            case "reused":
                {
                    var ctx = ToContextSet(kase.Context!.Build());
                    return () => Fold(client, scenario, ctx);
                }
            case "per_call":
                {
                    var literal = kase.Context!;
                    return () => Fold(client, scenario, ToContextSet(literal.Build()));
                }
            default:
                throw new ArgumentException("unknown mode " + mode);
        }
    }

    /// <summary>
    /// The same public read as <see cref="Read"/>, folded to a number without boxing the result, so
    /// the harness adds no allocation of its own to the timed loop.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Fold(Quonfig client, Scenario scenario, ContextSet? ctx)
    {
        if (scenario.Getter == "bool")
        {
            bool? b = scenario.IsMiss ? client.GetBool(scenario.Key, ctx, defaultValue: false) : client.GetBool(scenario.Key, ctx);
            return b is null ? -1 : b.Value ? 1 : 0;
        }
        return client.GetString(scenario.Key, ctx)?.Length ?? -1;
    }

    private static double Median(List<double> xs)
    {
        var s = xs.OrderBy(x => x).ToList();
        int n = s.Count;
        return n % 2 == 1 ? s[n / 2] : (s[(n / 2) - 1] + s[n / 2]) / 2;
    }

    /// <summary>The SDK's context type from a native nested map (what request middleware does).</summary>
    private static ContextSet ToContextSet(Dictionary<string, Dictionary<string, object>> map)
    {
        var set = new ContextSet();
        foreach (var named in map)
        {
            var props = new ContextProperties();
            foreach (var p in named.Value)
            {
                props[p.Key] = p.Value switch
                {
                    string s => new ContextValueString(s),
                    long l => new ContextValueLong(l),
                    double d => new ContextValueDouble(d),
                    bool b => new ContextValueBool(b),
                    _ => throw new InvalidOperationException("unsupported context value " + p.Value),
                };
            }
            set[named.Key] = props;
        }
        return set;
    }

    // ---------------------------------------------------------------------------------------------
    // Output.
    // ---------------------------------------------------------------------------------------------

    private sealed record RunMeta(string SdkVersion, string Runtime, string Cpu, int ScenariosVersion);

    private static string JsonLine(Scenario scenario, Case kase, string telemetry, string mode, double ns, double bytes, RunMeta meta)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("scenario", scenario.Id);
            w.WriteString("case", kase.Id);
            w.WriteString("telemetry", telemetry);
            w.WriteString("context_mode", mode);
            w.WriteNumber("ns_per_op", Math.Round(ns, 1));
            // .NET counts bytes exactly per thread but not objects.
            w.WriteNull("allocs_per_op");
            w.WriteNumber("bytes_per_op", Math.Round(bytes));
            w.WriteString("alloc_method", "exact");
            w.WriteString("sdk", "sdk-net");
            w.WriteString("sdk_version", meta.SdkVersion);
            w.WriteString("runtime", meta.Runtime);
            w.WriteString("cpu", meta.Cpu);
            w.WriteString("date", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            w.WriteNumber("scenarios_version", meta.ScenariosVersion);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// <c>&lt;version&gt;</c> when HEAD carries the release tag, else <c>&lt;version&gt;+&lt;short sha&gt;</c>.
    /// The version and sha come from the built Quonfig.Sdk assembly (SourceLink stamps the commit).
    /// </summary>
    private static string SdkVersion()
    {
        var info = typeof(Quonfig).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        var parts = info.Split('+');
        string version = parts[0];
        if (parts.Length < 2) return version;
        string sha = parts[1].Length > 7 ? parts[1].Substring(0, 7) : parts[1];
        try
        {
            var psi = new ProcessStartInfo("git", "tag --points-at " + parts[1]) { RedirectStandardOutput = true, UseShellExecute = false };
            using var p = Process.Start(psi)!;
            string tags = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (tags.Split('\n').Any(t => t.Trim() == "v" + version)) return version;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // no git: report the commit
        }
        return version + "+" + sha;
    }

    private static string Cpu()
    {
        string arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        if (arch == "x64") arch = "x86_64";
        string model = "unknown CPU";
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                var psi = new ProcessStartInfo("sysctl", "-n machdep.cpu.brand_string") { RedirectStandardOutput = true, UseShellExecute = false };
                using var p = Process.Start(psi)!;
                model = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
            }
            else if (File.Exists("/proc/cpuinfo"))
            {
                var line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
                if (line is not null) model = line.Substring(line.IndexOf(':', StringComparison.Ordinal) + 1).Trim();
            }
            else
            {
                model = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? model;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // keep "unknown CPU"
        }
        return model + " " + arch;
    }

    // ---------------------------------------------------------------------------------------------
    // Locating bench/: the same walk-up the generated integration tests use for
    // integration-test-data, from the working directory and from the binary directory.
    // ---------------------------------------------------------------------------------------------

    private static string LocateBench(string? itd)
    {
        if (itd is not null)
        {
            var explicitDir = Path.GetFullPath(Path.Combine(itd, "bench"));
            if (File.Exists(Path.Combine(explicitDir, "scenarios.yaml"))) return explicitDir;
            throw new DirectoryNotFoundException($"{explicitDir}/scenarios.yaml not found");
        }
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            string? dir = start;
            for (int i = 0; i < 12 && dir is not null; i++)
            {
                var candidate = Path.GetFullPath(Path.Combine(dir, "integration-test-data", "bench"));
                if (File.Exists(Path.Combine(candidate, "scenarios.yaml"))) return candidate;
                dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
        }
        throw new DirectoryNotFoundException(
            "integration-test-data/bench/scenarios.yaml not found walking up; check integration-test-data out next to sdk-net (tag v2026.12.09 or later) or pass --itd");
    }

    // ---------------------------------------------------------------------------------------------
    // Telemetry sink: answers 200 to everything, discards the body, counts POSTs.
    // ---------------------------------------------------------------------------------------------

    private sealed class TelemetrySink : IDisposable
    {
        private readonly HttpListener _listener;
        private int _posts;

        private TelemetrySink(HttpListener listener, string url)
        {
            _listener = listener;
            Url = url;
        }

        public string Url { get; }

        public int Posts => Volatile.Read(ref _posts);

        public static TelemetrySink Start()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            string url = $"http://127.0.0.1:{port}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(url);
            listener.Start();
            var sink = new TelemetrySink(listener, url.TrimEnd('/'));
            _ = Task.Run(sink.LoopAsync);
            return sink;
        }

        private async Task LoopAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync();
                }
                catch (HttpListenerException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                await ctx.Request.InputStream.CopyToAsync(Stream.Null);
                if (string.Equals(ctx.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref _posts);
                }
                ctx.Response.StatusCode = 200;
                ctx.Response.Close();
            }
        }

        /// <summary>
        /// Keeps reading through every client until the sink has received at least one POST per
        /// client, or fails the run: a "default" line from a client that sent no telemetry would be
        /// mislabeled.
        /// </summary>
        public async Task WaitForPostsAsync(IReadOnlyList<(Quonfig Client, Scenario Scenario)> clients, TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            while (Posts < clients.Count)
            {
                if (sw.Elapsed > timeout)
                {
                    throw new InvalidOperationException(
                        $"telemetry sink received {Posts} POSTs within {timeout.TotalSeconds}s from {clients.Count} clients with telemetry at default settings");
                }
                foreach (var (client, scenario) in clients)
                {
                    foreach (var kase in scenario.Cases)
                    {
                        s_sink += Fold(client, scenario, kase.Context is null ? null : ToContextSet(kase.Context.Build()));
                    }
                }
                await Task.Delay(100);
            }
        }

        public void Dispose()
        {
            _listener.Stop();
            _listener.Close();
        }
    }

    // ---------------------------------------------------------------------------------------------
    // scenarios.yaml
    // ---------------------------------------------------------------------------------------------

    /// <summary>A context as literal values; <see cref="Build"/> makes a fresh native nested map.</summary>
    private sealed class ContextLiteral
    {
        private readonly (string Name, (string Key, Scalar Value)[] Props)[] _named;

        public ContextLiteral(YamlMappingNode node)
        {
            _named = node.Children
                .Select(kv => (((YamlScalarNode)kv.Key).Value!,
                    ((YamlMappingNode)kv.Value).Children
                        .Select(p => (((YamlScalarNode)p.Key).Value!, Scalar.From((YamlScalarNode)p.Value)))
                        .ToArray()))
                .ToArray();
        }

        /// <summary>
        /// A new Dictionary per call, as request middleware writes one; a number or bool is boxed
        /// here every call, as a literal in a dictionary initializer is.
        /// </summary>
        public Dictionary<string, Dictionary<string, object>> Build()
        {
            var map = new Dictionary<string, Dictionary<string, object>>(_named.Length);
            foreach (var (name, props) in _named)
            {
                var inner = new Dictionary<string, object>(props.Length);
                foreach (var (key, value) in props) inner[key] = value.Box();
                map[name] = inner;
            }
            return map;
        }
    }

    /// <summary>A YAML scalar with the type YAML gives it (plain 500 is an integer, quoted "500" a string).</summary>
    private readonly struct Scalar
    {
        private readonly int _kind; // 0 string, 1 long, 2 double, 3 bool
        private readonly string _s;
        private readonly long _l;
        private readonly double _d;

        private Scalar(int kind, string s, long l, double d)
        {
            _kind = kind;
            _s = s;
            _l = l;
            _d = d;
        }

        public static Scalar From(YamlScalarNode node)
        {
            string v = node.Value ?? "";
            if (node.Style == YamlDotNet.Core.ScalarStyle.Plain)
            {
                if (long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return new Scalar(1, v, l, 0);
                if (v.IndexOfAny(['.', 'e', 'E']) >= 0 && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return new Scalar(2, v, 0, d);
                if (v is "true" or "false") return new Scalar(3, v, v == "true" ? 1 : 0, 0);
            }
            return new Scalar(0, v, 0, 0);
        }

        public object Box() => _kind switch
        {
            1 => _l,
            2 => _d,
            3 => _l == 1,
            _ => _s,
        };

        public override string ToString() => _s;
    }

    private sealed class Expected
    {
        public string? Value { get; init; }
        public IReadOnlyList<string>? OneOf { get; init; }
        public bool NotFound { get; init; }

        public bool Matches(object? got)
        {
            string? text = got switch
            {
                null => null,
                bool b => b ? "true" : "false",
                string s => s,
                _ => got.ToString(),
            };
            // A missing key read with defaultValue false reports "not found" by returning false.
            if (NotFound) return text is null || text == "false";
            if (OneOf is not null) return text is not null && OneOf.Contains(text);
            return text == Value;
        }

        public override string ToString() =>
            NotFound ? "found: false" : OneOf is not null ? "one_of [" + string.Join(", ", OneOf) + "]" : Value ?? "null";
    }

    private sealed class Case
    {
        public required string Id { get; init; }
        public ContextLiteral? Context { get; init; }
        public required Expected Expected { get; init; }
    }

    private sealed class Scenario
    {
        public required string Id { get; init; }
        public required string Key { get; init; }
        public required string Getter { get; init; }
        public ContextLiteral? GlobalContext { get; init; }
        public required IReadOnlyList<Case> Cases { get; init; }

        public bool IsMiss { get; init; }
    }

    private sealed class Scenarios
    {
        public int Version { get; private init; }
        public required string Workspace { get; init; }
        public required string Environment { get; init; }
        public required IReadOnlyList<Scenario> Items { get; init; }

        public static Scenarios Load(string path)
        {
            var yaml = new YamlStream();
            using (var reader = new StreamReader(path)) yaml.Load(reader);
            var root = (YamlMappingNode)yaml.Documents[0].RootNode;
            var items = new List<Scenario>();
            foreach (YamlMappingNode s in (YamlSequenceNode)root["scenarios"])
            {
                var cases = new List<Case>();
                foreach (YamlMappingNode c in (YamlSequenceNode)s["cases"])
                {
                    var exp = (YamlMappingNode)c["expected"];
                    Expected expected;
                    if (exp.Children.ContainsKey("value"))
                    {
                        expected = new Expected { Value = ((YamlScalarNode)exp["value"]).Value };
                    }
                    else if (exp.Children.ContainsKey("one_of"))
                    {
                        expected = new Expected { OneOf = ((YamlSequenceNode)exp["one_of"]).Select(n => ((YamlScalarNode)n).Value!).ToList() };
                    }
                    else if (exp.Children.ContainsKey("found"))
                    {
                        expected = new Expected { NotFound = true };
                    }
                    else
                    {
                        throw new InvalidDataException("case without expected value/one_of/found");
                    }
                    cases.Add(new Case { Id = Str(c, "id"), Context = Ctx(c, "context"), Expected = expected });
                }
                items.Add(new Scenario
                {
                    Id = Str(s, "id"),
                    Key = Str(s, "key"),
                    Getter = Str(s, "getter"),
                    GlobalContext = Ctx(s, "global_context"),
                    Cases = cases,
                    IsMiss = cases.All(c => c.Expected.NotFound),
                });
            }
            return new Scenarios
            {
                Version = int.Parse(Str(root, "version"), CultureInfo.InvariantCulture),
                Workspace = Str(root, "workspace"),
                Environment = Str(root, "environment"),
                Items = items,
            };
        }

        private static string Str(YamlMappingNode n, string key) => ((YamlScalarNode)n[key]).Value!;

        private static ContextLiteral? Ctx(YamlMappingNode n, string key) =>
            n.Children.TryGetValue(new YamlScalarNode(key), out var v) && v is YamlMappingNode m ? new ContextLiteral(m) : null;
    }
}
