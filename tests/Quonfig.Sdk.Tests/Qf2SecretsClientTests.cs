using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Quonfig.Sdk.Crypto;
using Quonfig.Sdk.Exceptions;
using Quonfig.Sdk.Tests.Crypto;
using Quonfig.Sdk.Tests.Telemetry.Helpers;
using Xunit;

namespace Quonfig.Sdk.Tests;

/// <summary>
/// qf2 secrets through the public client, with the SDK's own X-Wing primitives
/// (<see cref="XWing.Default"/>, BouncyCastle): a qf2 secret and a qf1 secret on the same mixed
/// keyset both decrypt on every runtime, startup never fails, and nothing secret leaks
/// (qf2 spec 8, 9.3). <c>unsupported_runtime</c> is covered with the primitives forced off in
/// <see cref="Crypto.Qf2UnsupportedRuntimeTests"/>.
/// </summary>
public sealed class Qf2SecretsClientTests : IDisposable
{
    private const string Qf2Key = "qf2.secret";
    private const string Qf1Key = "qf1.secret";
    private const string PlainKey = "plain.greeting";

    private static readonly JsonElement Mixed = Qf2Vectors.Case("decryptOnly", "env-mixed-qf1-and-qf2");
    private static readonly JsonElement Legacy = Qf2Vectors.Case("decryptOnly", "qf1-value-in-mixed-keyset");

    private readonly string _root;

    public Qf2SecretsClientTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "quonfig-qf2-client-" + Path.GetRandomFileName());
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "quonfig.json"), "{\"environments\":[\"production\"]}");
        Write("configs", PlainKey, Doc(PlainKey, "config", "{ \"type\": \"string\", \"value\": \"hi\" }"));
        Write("secrets", Qf2Key, Doc(Qf2Key, "secret", Secret(Mixed.GetProperty("ciphertext").GetString()!)));
        Write("secrets", Qf1Key, Doc(Qf1Key, "secret", Secret(Legacy.GetProperty("ciphertext").GetString()!)));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void Write(string dir, string key, string json)
    {
        var path = Path.Combine(_root, dir);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, key + ".json"), json);
    }

    private static string Secret(string value) =>
        "{ \"type\": \"string\", \"value\": " + JsonSerializer.Serialize(value) + ", \"confidential\": true }";

    private static string Doc(string key, string type, string valueJson) =>
        "{ \"id\": \"id-" + key + "\", \"key\": \"" + key + "\", \"type\": \"" + type + "\", \"valueType\": \"string\", " +
        "\"default\": { \"rules\": [ { \"criteria\": [ { \"operator\": \"ALWAYS_TRUE\" } ], \"value\": " + valueJson + " } ] } }";

    [Fact]
    public async Task MixedKeyset_Qf2AndQf1SecretsBothDecrypt()
    {
        // One env var holds the mixed keyset's qf1 key and qf2 key (qf2 spec 6.2).
        var env = Qf1Vectors.Env(Qf2Vectors.Root.GetProperty("positiveEnv"));
        var logger = new CaptureLogger();
        await using var client = new Quonfig(new QuonfigOptions
        {
            Datadir = _root,
            Environment = "production",
            EnvLookup = name => env.TryGetValue(name, out var v) ? v : null,
            Logger = logger,
            EnableQuonfigUserContext = false,
            DatadirAutoReload = false,
            CollectEvaluationSummaries = false,
            ContextUploadMode = ContextUploadMode.None,
        });
        await client.InitAsync();

        client.GetString(PlainKey).Should().Be("hi");
        client.GetString(Qf1Key).Should().Be(Legacy.GetProperty("plaintext").GetString());

        // qf2 decrypts on every runtime (BouncyCastle ML-KEM, qf2 spec 5.2).
        client.GetString(Qf2Key).Should().Be(Mixed.GetProperty("plaintext").GetString());
        client.GetString(Qf1Key).Should().Be(Legacy.GetProperty("plaintext").GetString());

        // No key material, env value or payload in anything the client said.
        var texts = logger.Lines.Select(l => l.Message).Concat(logger.Exceptions.Select(e => e.ToString())).ToList();
        foreach (var text in texts)
        {
            foreach (var piece in env.Values.SelectMany(v => v.Split(',')))
            {
                text.Should().NotContain(piece.Trim());
            }
            text.Should().NotContain("qf2-priv-").And.NotContain("qf1-priv-");
        }
        // A qf2 entry in the env var is not warned about on any runtime (6.2).
        logger.Lines.Where(l => l.Level == Microsoft.Extensions.Logging.LogLevel.Warning)
            .Should().NotContain(l => l.Message.StartsWith("quonfig: QUONFIG_KEYSET_TEST_MIXED ", StringComparison.Ordinal));
    }
}
