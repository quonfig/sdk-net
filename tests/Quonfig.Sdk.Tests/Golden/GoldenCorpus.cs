#pragma warning disable CA1303 // exception messages are diagnostic-only, not user-facing
#pragma warning disable CA1305 // every number is formatted with InvariantCulture explicitly
#pragma warning disable CA1031 // a read's failure is its output: every exception is recorded, never swallowed silently
#pragma warning disable CA1850, CA1870 // net48 shares this file: no SHA256.HashData or SearchValues there
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Quonfig.Sdk.Exceptions;

namespace Quonfig.Sdk.Tests.Golden;

/// <summary>
/// Replays integration-test-data <c>corpus/golden-v1/</c> through the PUBLIC <see cref="Quonfig"/>
/// client, following that directory's README ("Running a case", "Canonical output"). Produces this
/// SDK's canonical output stream (one line per case: the case id, then the canonical JSON of each
/// read, tab-separated) and the cases where that output differs from the corpus's expected output
/// (sdk-go v2.2.1's answer). The test (<see cref="GoldenCorpusReplayTests"/>) pins the stream's
/// SHA-256; the differences are only reported.
/// </summary>
internal sealed class GoldenCorpus
{
    /// <summary>The SDK key the README prescribes: a dummy in the shape some SDKs check.</summary>
    public const string SdkKey = "123-production-golden-SDK"; // gitleaks:allow (dummy key, never leaves the machine)

    public string Dir { get; }
    public string Workspace { get; }
    public string Environment { get; }
    public int HeaderCases { get; }
    public IReadOnlyDictionary<string, string> EnvVars { get; }
    public IReadOnlyCollection<string> UnsetEnvVars { get; }
    public IReadOnlyList<string> Reads { get; }

    private GoldenCorpus(string dir, JsonElement header)
    {
        Dir = dir;
        Workspace = Path.Combine(dir, header.GetProperty("workspace").GetString()!);
        Environment = header.GetProperty("environment").GetString()!;
        HeaderCases = header.GetProperty("cases").GetInt32();
        EnvVars = header.GetProperty("env_vars").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        UnsetEnvVars = header.GetProperty("unset_env_vars").EnumerateArray().Select(e => e.GetString()!).ToList();
        Reads = header.GetProperty("reads").EnumerateArray().Select(ReadName).ToList();
    }

    private static string ReadName(JsonElement r)
    {
        string fn = r.GetProperty("function").GetString()!;
        return r.TryGetProperty("type", out var t) ? fn + " " + t.GetString() : fn;
    }

    // -----------------------------------------------------------------------------------------
    // Locating the corpus: the same walk-up from the test binary directory that the generated
    // integration tests use (Integration/TestSetup.LocateDatadir). CI checks integration-test-data
    // out next to sdk-net; locally it is the monorepo sibling.
    // -----------------------------------------------------------------------------------------

    /// <summary>Finds <c>integration-test-data/corpus/golden-v1</c>, or throws: a missing corpus fails the test.</summary>
    public static string Locate()
    {
        var dir = AppContext.BaseDirectory;
        for (int i = 0; i < 12 && dir is not null; i++)
        {
            var candidate = Path.GetFullPath(Path.Combine(dir, "integration-test-data", "corpus", "golden-v1"));
            if (File.Exists(Path.Combine(candidate, "cases.jsonl.gz"))) return candidate;
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        throw new DirectoryNotFoundException(
            "integration-test-data/corpus/golden-v1/cases.jsonl.gz not found walking up from "
            + AppContext.BaseDirectory
            + ". Check integration-test-data out next to sdk-net at the tag the workflows pin (v2026.12.09 or later).");
    }

    public static GoldenCorpus Open(string dir, out List<string> caseLines)
    {
        caseLines = new List<string>();
        using var file = File.OpenRead(Path.Combine(dir, "cases.jsonl.gz"));
        using var gz = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, new UTF8Encoding(false));
        string? first = reader.ReadLine() ?? throw new InvalidDataException("empty corpus");
        using var header = JsonDocument.Parse(first);
        var corpus = new GoldenCorpus(dir, header.RootElement.Clone());
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length > 0) caseLines.Add(line);
        }
        return corpus;
    }

    /// <summary>
    /// The env-var lookup every client gets (<see cref="QuonfigOptions.EnvLookup"/>, a public option):
    /// the header's <c>env_vars</c> with exactly their values, <c>unset_env_vars</c> and every
    /// <c>QUONFIG_*</c> variable unset, anything else from the process. Equivalent to setting the
    /// process environment as the README says, without mutating it under xUnit's parallel test classes.
    /// </summary>
    public Func<string, string?> EnvLookup => name =>
    {
        if (EnvVars.TryGetValue(name, out var v)) return v;
        if (UnsetEnvVars.Contains(name)) return null;
        if (name.StartsWith("QUONFIG_", StringComparison.Ordinal)) return null;
        return System.Environment.GetEnvironmentVariable(name);
    };

    /// <summary>valueType of every key in the workspace, for grouping the report.</summary>
    public Dictionary<string, string> ValueTypes()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Workspace, "*.json", SearchOption.AllDirectories))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
            if (!doc.RootElement.TryGetProperty("key", out var k) || k.ValueKind != JsonValueKind.String) continue;
            string type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            string vt = doc.RootElement.TryGetProperty("valueType", out var v) ? v.GetString() ?? "" : "";
            result[k.GetString()!] = type + "/" + vt;
        }
        return result;
    }

    // -----------------------------------------------------------------------------------------
    // Running the corpus.
    // -----------------------------------------------------------------------------------------

    /// <summary>One read whose output differs from the corpus's expected output.</summary>
    public sealed record Difference(string CaseId, string Key, string Read, string Actual, string Expected, string ActualClass, string ExpectedClass);

    public sealed class Result
    {
        public string Stream { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public int Cases { get; set; }
        public int ReadsRun { get; set; }
        public List<Difference> Differences { get; } = new();
    }

    /// <summary>
    /// Runs every case through public clients pointed at <paramref name="telemetryUrl"/>, closes them
    /// (which flushes telemetry) and returns the canonical stream, its hash and the differences.
    /// </summary>
    public async Task<Result> RunAsync(IReadOnlyList<string> caseLines, string telemetryUrl)
    {
        var result = new Result();
        var stream = new StringBuilder(caseLines.Count * 256);
        var clients = new Dictionary<string, Quonfig>(StringComparer.Ordinal);
        try
        {
            foreach (var line in caseLines)
            {
                using var doc = JsonDocument.Parse(line);
                var c = doc.RootElement;
                string id = c.GetProperty("id").GetString()!;
                string key = c.GetProperty("key").GetString()!;
                var contexts = c.GetProperty("contexts");

                // One client per distinct global context ("absent" is its own client).
                string globalKey = contexts.TryGetProperty("global", out var g) ? g.GetRawText() : "<absent>";
                if (!clients.TryGetValue(globalKey, out var client))
                {
                    client = NewClient(contexts.TryGetProperty("global", out var gg) ? ToContextSet(gg) : null, telemetryUrl);
                    clients[globalKey] = client;
                }

                // block -> WithContext(block); local -> per-call argument, or a second WithContext on
                // the bound client (IBoundQuonfig getters take no per-call contexts).
                bool hasBlock = contexts.TryGetProperty("block", out var blockEl);
                bool hasLocal = contexts.TryGetProperty("local", out var localEl);
                IBoundQuonfig? bound = null;
                ContextSet? callContext = null;
                if (hasBlock)
                {
                    bound = client.WithContext(ToContextSet(blockEl));
                    if (hasLocal) bound = bound.WithContext(ToContextSet(localEl));
                }
                else if (hasLocal)
                {
                    callContext = ToContextSet(localEl);
                }

                var reads = c.GetProperty("reads").EnumerateArray().ToList();
                if (reads.Count != Reads.Count)
                {
                    throw new InvalidDataException($"{id}: {reads.Count} reads, header has {Reads.Count}");
                }

                stream.Append(id);
                for (int i = 0; i < reads.Count; i++)
                {
                    string readName = ReadName(reads[i]);
                    if (readName != Reads[i])
                    {
                        throw new InvalidDataException($"{id}: read {i} is {readName}, header says {Reads[i]}");
                    }
                    var (actual, actualClass) = RunRead(readName, key, client, bound, callContext);
                    result.ReadsRun++;

                    string written = actual;
                    if (reads[i].TryGetProperty("expected_one_of", out var oneOf))
                    {
                        var members = oneOf.EnumerateArray().Select(e => Canonicalize(readName, e)).ToList();
                        if (members.Any(m => m.Text == actual))
                        {
                            written = "one_of";
                        }
                        else
                        {
                            result.Differences.Add(new Difference(id, key, readName, actual,
                                "one of [" + string.Join(", ", members.Select(m => m.Text)) + "]",
                                actualClass, "one_of"));
                        }
                    }
                    else
                    {
                        var expected = Canonicalize(readName, reads[i].GetProperty("expected"));
                        if (expected.Text != actual)
                        {
                            result.Differences.Add(new Difference(id, key, readName, actual, expected.Text, actualClass, expected.Class));
                        }
                    }
                    stream.Append('\t').Append(written);
                }
                stream.Append('\n');
                result.Cases++;
            }
        }
        finally
        {
            foreach (var client in clients.Values) await client.DisposeAsync().ConfigureAwait(false);
        }

        result.Stream = stream.ToString();
        result.Sha256 = Sha256Hex(result.Stream);
        return result;
    }

    private Quonfig NewClient(ContextSet? global, string telemetryUrl) =>
        // Every other option stays at its default: telemetry (summaries, context shapes, example
        // contexts, flush interval) runs through the SDK's own HTTP sender; OnNoDefault is Throw,
        // the public raising form that names why a typed read has no value.
        new(new QuonfigOptions
        {
            Datadir = Workspace,
            Environment = Environment,
            SdkKey = SdkKey,
            TelemetryUrl = telemetryUrl,
            GlobalContext = global,
            EnableQuonfigUserContext = false,
            EnvLookup = EnvLookup,
        });

    public static string Sha256Hex(string stream)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(new UTF8Encoding(false).GetBytes(stream));
        return string.Concat(hash.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }

    // -----------------------------------------------------------------------------------------
    // One read through the public client.
    // -----------------------------------------------------------------------------------------

    private static (string Text, string Class) RunRead(string read, string key, Quonfig client, IBoundQuonfig? bound, ContextSet? ctx)
    {
        if (read == "enabled")
        {
            bool on = bound is not null ? bound.IsFeatureEnabled(key) : client.IsFeatureEnabled(key, ctx);
            return ("{\"value\":" + (on ? "true" : "false") + "}", on ? "value true" : "value false");
        }
        try
        {
            string? value = read switch
            {
                "get STRING" => Str(bound is not null ? bound.GetString(key) : client.GetString(key, ctx)),
                "get INT" => Lng(bound is not null ? bound.GetLong(key) : client.GetLong(key, ctx)),
                "get BOOLEAN" => Bln(bound is not null ? bound.GetBool(key) : client.GetBool(key, ctx)),
                "get DOUBLE" => Dbl(bound is not null ? bound.GetDouble(key) : client.GetDouble(key, ctx)),
                "get STRING_LIST" => Lst(bound is not null ? bound.GetStringList(key) : client.GetStringList(key, ctx)),
                "get DURATION" => Dur(bound is not null ? bound.GetDuration(key) : client.GetDuration(key, ctx)),
                "get JSON" => Jsn(bound is not null ? bound.GetJson(key) : client.GetJson(key, ctx)),
                _ => throw new InvalidDataException("unknown read " + read),
            };
            // Under OnNoDefault.Throw sdk-net's typed getter returns null WITHOUT throwing when the
            // key exists but no rule matched (it throws QuonfigKeyNotFoundException only for a key
            // that does not exist). That is the README's missing_default ("the key does not exist,
            // or no rule matched"; sdk-go: ok == false with a nil error), so it is written as such.
            return value is null
                ? (Error("missing_default"), "missing_default")
                : ("{\"found\":true,\"value\":" + value + "}", "found");
        }
        catch (QuonfigKeyNotFoundException) { return (Error("missing_default"), "missing_default"); }
        catch (QuonfigTypeMismatchException) { return (Error("type_mismatch"), "type_mismatch"); }
        catch (QuonfigCoercionException) { return (Error("unable_to_coerce_env_var"), "unable_to_coerce_env_var"); }
        catch (QuonfigEnvVarNotSetException) { return (Error("missing_env_var"), "missing_env_var"); }
        catch (QuonfigDecryptionException) { return (Error("unable_to_decrypt"), "unable_to_decrypt"); }
        catch (Exception ex)
        {
            string cls = "exception:" + ex.GetType().Name;
            return (Error(cls), cls);
        }
    }

    private static string Error(string cls) => "{\"found\":false,\"error\":" + GoldenCanonical.String(cls) + "}";

    private static string? Str(string? v) => v is null ? null : GoldenCanonical.String(v);

    private static string? Lng(long? v) => v?.ToString(CultureInfo.InvariantCulture);

    private static string? Bln(bool? v) => v is null ? null : v.Value ? "true" : "false";

    private static string? Dbl(double? v) => v is null ? null : GoldenCanonical.Double(v.Value);

    private static string? Lst(IReadOnlyList<string>? v) =>
        v is null ? null : "[" + string.Join(",", v.Select(GoldenCanonical.String)) + "]";

    private static string? Dur(TimeSpan? v)
    {
        if (v is null) return null;
        long ticks = v.Value.Ticks;
        return ticks % TimeSpan.TicksPerMillisecond == 0
            ? (ticks / TimeSpan.TicksPerMillisecond).ToString(CultureInfo.InvariantCulture)
            : GoldenCanonical.Double(ticks / (double)TimeSpan.TicksPerMillisecond);
    }

    // GetJson's null means JSON null only when the stored value is null, which valid data never
    // has; with no default it throws otherwise. Wrapped so a JSON null is still "found".
    private static string? Jsn(object? v) => v is null ? null : GoldenCanonical.JsonValue(v);

    // -----------------------------------------------------------------------------------------
    // Expected outputs, re-written in the same canonical text so comparison is structural.
    // -----------------------------------------------------------------------------------------

    private static (string Text, string Class) Canonicalize(string read, JsonElement e)
    {
        if (read == "enabled")
        {
            bool on = e.GetProperty("value").GetBoolean();
            return ("{\"value\":" + (on ? "true" : "false") + "}", on ? "value true" : "value false");
        }
        if (!e.GetProperty("found").GetBoolean())
        {
            string cls = e.GetProperty("error").GetString()!;
            return (Error(cls), cls);
        }
        var v = e.GetProperty("value");
        string text = read switch
        {
            "get STRING" => GoldenCanonical.String(v.GetString()!),
            "get INT" => v.GetInt64().ToString(CultureInfo.InvariantCulture),
            "get BOOLEAN" => v.GetBoolean() ? "true" : "false",
            "get DOUBLE" => GoldenCanonical.Double(v.GetDouble()),
            "get STRING_LIST" => "[" + string.Join(",", v.EnumerateArray().Select(x => GoldenCanonical.String(x.GetString()!))) + "]",
            "get DURATION" => v.GetInt64().ToString(CultureInfo.InvariantCulture),
            "get JSON" => GoldenCanonical.JsonValue(v),
            _ => throw new InvalidDataException("unknown read " + read),
        };
        return ("{\"found\":true,\"value\":" + text + "}", "found");
    }

    // -----------------------------------------------------------------------------------------
    // Context values (README, "Context values").
    // -----------------------------------------------------------------------------------------

    /// <summary>
    /// A context tier as a public <see cref="ContextSet"/>. <c>{}</c> is an empty set, a named
    /// context <c>{}</c> a named context with no properties.
    /// </summary>
    public static ContextSet ToContextSet(JsonElement tier)
    {
        var set = new ContextSet();
        foreach (var named in tier.EnumerateObject())
        {
            var props = new ContextProperties();
            foreach (var p in named.Value.EnumerateObject())
            {
                props[p.Name] = ToContextValue(p.Value);
            }
            set[named.Name] = props;
        }
        return set;
    }

    /// <summary>
    /// string -> string; a number with no '.', 'e' or 'E' -> 64-bit integer, else double; bool;
    /// null -> null as the property's value (the property is present, as the README says; the
    /// public <see cref="ContextProperties"/> indexer accepts it at runtime). An array is passed as
    /// <see cref="ContextValueStringList"/>, the only list type sdk-net's public context API has:
    /// non-string elements (some <c>tags</c> lists mix strings, numbers and bools) are written in
    /// the README's hash-input string form, which is what a .NET caller would have to do.
    /// </summary>
    public static ContextValue ToContextValue(JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.String:
                return new ContextValueString(v.GetString()!);
            case JsonValueKind.True:
                return new ContextValueBool(true);
            case JsonValueKind.False:
                return new ContextValueBool(false);
            case JsonValueKind.Number:
                {
                    string raw = v.GetRawText();
                    return raw.IndexOfAny(new[] { '.', 'e', 'E' }) < 0
                        ? new ContextValueLong(long.Parse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture))
                        : new ContextValueDouble(double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture));
                }
            case JsonValueKind.Null:
                return null!;
            case JsonValueKind.Array:
                return new ContextValueStringList(v.EnumerateArray().Select(ListElement).ToList());
            default:
                throw new InvalidDataException("unsupported context value " + v.GetRawText());
        }
    }

    private static string ListElement(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString()!,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => e.GetRawText().IndexOfAny(new[] { '.', 'e', 'E' }) < 0
            ? e.GetRawText()
            : GoldenCanonical.HashDouble(double.Parse(e.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture)),
        _ => throw new InvalidDataException("unsupported list element " + e.GetRawText()),
    };

    // -----------------------------------------------------------------------------------------
    // Report.
    // -----------------------------------------------------------------------------------------

    /// <summary>
    /// The reference report: differing reads grouped by shape (read, document type/valueType,
    /// expected class, actual class), each group with its case ids and two example answers.
    /// </summary>
    public static string Report(Result result, IReadOnlyDictionary<string, string> valueTypes)
    {
        var b = new StringBuilder();
        b.Append("sdk-net vs golden-v1 reference (expected outputs: sdk-go v2.2.1)\n");
        b.Append(FormattableString.Invariant($"cases: {result.Cases}, reads: {result.ReadsRun}, differing reads: {result.Differences.Count}, cases with a difference: {result.Differences.Select(d => d.CaseId).Distinct().Count()}\n"));
        b.Append("own pin (SHA-256 of the canonical stream): ").Append(result.Sha256).Append('\n');
        var groups = result.Differences
            .GroupBy(d => $"{d.Read} | {(valueTypes.TryGetValue(d.Key, out var vt) ? vt : "(no such key)")} | expected {d.ExpectedClass} | got {d.ActualClass}")
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal);
        foreach (var g in groups)
        {
            b.Append("\n## ").Append(g.Key).Append(FormattableString.Invariant($" ({g.Count()} reads)\n"));
            foreach (var d in g.Take(3))
            {
                b.Append("  e.g. ").Append(d.CaseId).Append(" key=").Append(d.Key)
                    .Append(" got ").Append(d.Actual).Append(" expected ").Append(d.Expected).Append('\n');
            }
            b.Append("  case ids: ").Append(string.Join(" ", g.Select(d => d.CaseId).Distinct())).Append('\n');
        }
        return b.ToString();
    }
}
