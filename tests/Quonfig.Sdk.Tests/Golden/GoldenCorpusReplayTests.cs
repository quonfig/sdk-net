#pragma warning disable CA1303 // assertion messages are diagnostic-only, not user-facing
#pragma warning disable CA1849 // File.WriteAllTextAsync does not exist on net48
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using Xunit;
using Xunit.Abstractions;

namespace Quonfig.Sdk.Tests.Golden;

/// <summary>
/// Golden evaluation corpus replay (integration-test-data <c>corpus/golden-v1/</c>, bead
/// qfg-hcu43.6). Every one of the 20,000 cases runs all eight reads through the public client, with
/// telemetry at default settings posting to a local sink, and the SHA-256 of this SDK's canonical
/// output stream must equal <see cref="OwnPin"/>.
///
/// <para><see cref="OwnPin"/> was produced by this test on unmodified sdk-net 2.3.0 (main c80bf82),
/// before any performance change. A change that alters any output of any read changes the hash and
/// fails here. To see what changed, run with <c>GOLDEN_V1_DUMP=/path/out.tsv</c> before and after
/// and diff the two files.</para>
///
/// <para>Where this SDK's output differs from the corpus's expected output (sdk-go v2.2.1), the
/// read is only reported: the report is written to <c>GOLDEN_V1_REPORT</c> (default
/// <c>golden-v1-reference-report.txt</c> next to the test binary) and summarized in the test
/// output. It never fails the test; no case is skipped or special-cased. Differences are triaged on
/// bead qfg-gqdob, not here.</para>
///
/// <para>A missing corpus fails the test (it does not skip): CI checks integration-test-data out
/// next to sdk-net at the pinned tag.</para>
/// </summary>
public sealed class GoldenCorpusReplayTests
{
    /// <summary>SHA-256 of sdk-net's canonical golden-v1 output stream, pinned on unmodified code.</summary>
    internal const string OwnPin = "249016f71ac6599406403c2a0b7e78f6aa9799b25e21a3095e616c6ff03feb03";

    private readonly ITestOutputHelper _output;

    public GoldenCorpusReplayTests(ITestOutputHelper output) => _output = output;

    [Fact(DisplayName = "golden-v1 corpus: sdk-net's outputs match its own pin")]
    public async Task ReplayMatchesOwnPin()
    {
        var dir = GoldenCorpus.Locate();
        var corpus = GoldenCorpus.Open(dir, out var caseLines);
        Assert.Equal(corpus.HeaderCases, caseLines.Count);

        using var sink = WireMockServer.Start();
        sink.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(200));

        var started = DateTime.UtcNow;
        var result = await corpus.RunAsync(caseLines, sink.Url!);
        var elapsed = DateTime.UtcNow - started;

        int posts = sink.LogEntries.Count(e => string.Equals(e.RequestMessage?.Method, "POST", StringComparison.OrdinalIgnoreCase));

        var dump = Environment.GetEnvironmentVariable("GOLDEN_V1_DUMP");
        if (!string.IsNullOrEmpty(dump))
        {
            File.WriteAllText(dump, result.Stream);
            _output.WriteLine($"canonical stream written to {dump}");
        }

        var report = GoldenCorpus.Report(result, corpus.ValueTypes());
        var reportPath = Environment.GetEnvironmentVariable("GOLDEN_V1_REPORT");
        if (string.IsNullOrEmpty(reportPath)) reportPath = Path.Combine(AppContext.BaseDirectory, "golden-v1-reference-report.txt");
        File.WriteAllText(reportPath, report);

        _output.WriteLine($"golden-v1: {result.Cases} cases, {result.ReadsRun} reads in {elapsed.TotalSeconds:F1}s; telemetry sink received {posts} POSTs");
        _output.WriteLine($"stream SHA-256 {result.Sha256} (pin {OwnPin})");
        _output.WriteLine($"reference report ({result.Differences.Count} differing reads, report only) written to {reportPath}");
        foreach (var line in report.Split('\n').Where(l => l.StartsWith("## ", StringComparison.Ordinal)))
        {
            _output.WriteLine(line);
        }

        Assert.Equal(corpus.HeaderCases, result.Cases);
        Assert.Equal(corpus.HeaderCases * corpus.Reads.Count, result.ReadsRun);
        Assert.True(posts > 0, "the telemetry sink received no POST: the replay did not run with telemetry on");
        Assert.True(
            result.Sha256 == OwnPin,
            $"golden-v1 output stream changed: SHA-256 {result.Sha256}, pinned {OwnPin}. "
            + "An evaluation output of sdk-net differs from the pinned run. Set GOLDEN_V1_DUMP=<file> on the "
            + "pinned commit and on this one and diff the two streams.");
    }
}
