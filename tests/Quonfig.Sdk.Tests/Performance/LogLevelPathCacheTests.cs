#pragma warning disable CA1849 // File.WriteAllTextAsync does not exist on net48
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Quonfig.Sdk.Tests.Performance;

/// <summary>
/// The log-level lookup remembers which ancestor keys of a logger path exist (bead qfg-hcu43.6).
/// An install must make it see keys that were added and stop seeing keys that were removed, and
/// a level change must show at once (only existence is cached, never a level).
/// </summary>
public sealed class LogLevelPathCacheTests : IDisposable
{
    private readonly string _root;

    public LogLevelPathCacheTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "quonfig-loglevel-cache-" + Path.GetRandomFileName());
        Directory.CreateDirectory(Path.Combine(_root, "configs"));
        File.WriteAllText(Path.Combine(_root, "quonfig.json"), "{\"environments\":[\"production\"]}");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private void WriteLevel(string file, string key, string level) =>
        File.WriteAllText(Path.Combine(_root, "configs", file), $$"""
        {
          "key": "{{key}}", "type": "log_level", "valueType": "log_level",
          "default": { "rules": [ { "criteria": [], "value": { "type": "log_level", "value": "{{level}}" } } ] }
        }
        """);

    [Fact]
    public async Task InstallsAddRemoveAndChangeLevelsSeenByTheWalk()
    {
        WriteLevel("other.json", "other", "ERROR");
        await using var client = new Quonfig(new QuonfigOptions
        {
            Datadir = _root,
            Environment = "production",
            EnableQuonfigUserContext = false,
            DatadirAutoReload = true,
            DatadirAutoReloadDebounce = TimeSpan.FromMilliseconds(50),
        });
        await client.InitAsync();

        // No key on the path: nothing to evaluate.
        Assert.Null(client.GetLogLevel("app.web.request"));
        Assert.True(client.ShouldLog("app.web.request", LogLevel.Debug));

        // A parent appears: the walk must find it.
        WriteLevel("app.json", "app", "WARN");
        await Eventually(() => client.GetLogLevel("app.web.request") == LogLevel.Warn);
        Assert.False(client.ShouldLog("app.web.request", LogLevel.Info));

        // A more specific key appears and wins.
        WriteLevel("app-web.json", "app.web", "DEBUG");
        await Eventually(() => client.GetLogLevel("app.web.request") == LogLevel.Debug);

        // A level changes without a key being added or removed.
        WriteLevel("app-web.json", "app.web", "ERROR");
        await Eventually(() => client.GetLogLevel("app.web.request") == LogLevel.Error);

        // The specific key goes away: back to the parent.
        File.Delete(Path.Combine(_root, "configs", "app-web.json"));
        await Eventually(() => client.GetLogLevel("app.web.request") == LogLevel.Warn);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the client never saw the installed change");
            await Task.Delay(25);
        }
    }
}
