using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Quonfig.Sdk.Extensions.Logging;
using Quonfig.Sdk.Telemetry;
using Xunit;
using Xunit.Abstractions;
using MelLogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Quonfig.Sdk.Companions.Tests;

/// <summary>
/// Allocation guard for the Microsoft.Extensions.Logging filter (bead qfg-hcu43.6): every
/// <c>ILogger.IsEnabled</c> / <c>Log</c> call asks Quonfig for the category's level. Counts the
/// bytes the calling thread allocates per <c>IsEnabled</c> with
/// <see cref="GC.GetAllocatedBytesForCurrentThread"/> and fails above the ceiling, with telemetry
/// off and on. The ceilings sit just above what the code needed when the guard was added; lower
/// them when a change lowers the numbers. <c>QUONFIG_ALLOC_GUARD_REPORT=1</c> prints every number.
/// </summary>
public sealed class LoggerAllocationGuardTests
{
    private const int Warmup = 20_000;
    private const int Iterations = 20_000;

    private readonly ITestOutputHelper _output;

    public LoggerAllocationGuardTests(ITestOutputHelper output) => _output = output;

    // category -> (telemetry off ceiling, telemetry on ceiling), bytes per IsEnabled call. Measured
    // when the guard was added (net8.0, 64-bit): 72/72, 72/72 and 0/0. Before the qfg-hcu43.6
    // changes: 1,440/1,936, 3,025/3,521 and 4,752/4,752.
    private static readonly Dictionary<string, (int Off, int On)> Ceilings = new(StringComparer.Ordinal)
    {
        ["MyApp"] = (120, 120),
        ["MyApp.Sub.Deep"] = (120, 120),
        ["Microsoft.AspNetCore.Hosting.Diagnostics"] = (16, 16),
    };

    private sealed class NoopSender : ITelemetrySender
    {
        public Task SendAsync(IDictionary<string, object?> payload, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NullProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Inner();

        public void Dispose()
        {
        }

        private sealed class Inner : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(MelLogLevel logLevel) => true;

            public void Log<TState>(
                MelLogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter)
            {
            }
        }
    }

    [Fact]
    public async Task IsEnabledStaysUnderAllocationCeilings()
    {
        var failures = new List<string>();
        foreach (var telemetry in new[] { false, true })
        {
            using var ws = new TestWorkspace();
            ws.WriteManifest("production");
            ws.WriteLogLevel("loglevel.config.json", "MyApp", "WARN");
            var options = ws.Options();
            options.DatadirAutoReload = false;
            options.EnableQuonfigUserContext = false;
            if (telemetry)
            {
                options.TelemetrySender = new NoopSender();
            }
            else
            {
                options.CollectEvaluationSummaries = false;
                options.ContextUploadMode = ContextUploadMode.None;
            }
            await using var quonfig = new Sdk.Quonfig(options);
            await quonfig.InitAsync();

            var services = new ServiceCollection();
            services.AddLogging(builder =>
            {
                builder.SetMinimumLevel(MelLogLevel.Trace);
                builder.AddProvider(new NullProvider());
                builder.AddQuonfigFilter(quonfig);
            });
            using var sp = services.BuildServiceProvider();
            var factory = sp.GetRequiredService<ILoggerFactory>();

            foreach (var (category, expectEnabled) in new[]
            {
                ("MyApp", false),
                ("MyApp.Sub.Deep", false),
                ("Microsoft.AspNetCore.Hosting.Diagnostics", true),
            })
            {
                // The Quonfig filter is the provider's logger; the factory's logger wraps it.
                var quonfigLogger = new QuonfigLoggerProvider(quonfig, new ILoggerProvider[] { new NullProvider() })
                    .CreateLogger(category);
                Assert.Equal(expectEnabled, quonfigLogger.IsEnabled(MelLogLevel.Information));
                Assert.Equal(expectEnabled, factory.CreateLogger(category).IsEnabled(MelLogLevel.Information));

                double bytes = BytesPerCall(() => quonfigLogger.IsEnabled(MelLogLevel.Information));
                var (off, on) = Ceilings[category];
                int ceiling = telemetry ? on : off;
                string line = $"IsEnabled {category}, telemetry {(telemetry ? "on" : "off")}: {bytes:F1} B/call (ceiling {ceiling})";
                if (Environment.GetEnvironmentVariable("QUONFIG_ALLOC_GUARD_REPORT") == "1") Console.WriteLine("ALLOC " + line);
                _output.WriteLine(line);
                if (bytes > ceiling) failures.Add(line);
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static bool _sink;

    private static double BytesPerCall(Func<bool> call)
    {
        for (int i = 0; i < Warmup; i++) _sink = call();
        Thread.Sleep(50);
        for (int i = 0; i < Warmup; i++) _sink = call();
        double best = double.MaxValue;
        for (int round = 0; round < 3; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < Iterations; i++) _sink = call();
            long after = GC.GetAllocatedBytesForCurrentThread();
            best = Math.Min(best, (double)(after - before) / Iterations);
        }
        return best;
    }
}
