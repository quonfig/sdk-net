using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Org.BouncyCastle.Crypto.Parameters;
using Quonfig.Sdk.Crypto;
using Quonfig.Sdk.Eval;
using Quonfig.Sdk.Exceptions;
using Quonfig.Sdk.Tests.Crypto;
using Quonfig.Sdk.Tests.Telemetry.Helpers;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using Xunit;

namespace Quonfig.Sdk.Tests;

/// <summary>
/// qf1 rule handling and error-text hardening (qfg-8seuf.13 fix round): any non-empty
/// <c>decryptWith</c> shape fails (R1) before the secret path; invalid keyset names are never
/// echoed; valid names are truncated; failing paths leak no plaintext or derived secret; the keyset
/// cache follows env changes; version prefixes; huge inputs.
/// </summary>
public sealed class Qf1HardeningTests : IDisposable
{
    private const string Key = "db.password";

    private static readonly JsonElement Bare = Qf1Vectors.Case("positive", "bare-default-keyset");
    private static readonly string BareCiphertext = Bare.GetProperty("ciphertext").GetString()!;
    private static readonly string BarePlaintext = Bare.GetProperty("plaintext").GetString()!;
    private static readonly JsonElement Short = Qf1Vectors.Case("positive", "short-ascii");
    private static readonly string ShortCiphertext = Short.GetProperty("ciphertext").GetString()!;
    private static readonly Dictionary<string, string> PositiveEnv =
        Qf1Vectors.Env(Qf1Vectors.Root.GetProperty("positiveEnv"));

    // A private-key-shaped string built at run time (never a literal in the repo).
    private static readonly string PastedEntry = Qf1.PrivateKeyPrefix + new string('Q', 43);

    private readonly string _root;

    public Qf1HardeningTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "quonfig-qf1-hardening-" + Path.GetRandomFileName());
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "quonfig.json"), "{\"environments\":[\"production\"]}");
        Write("configs", "plain", Doc("plain", "config", "{ \"type\": \"string\", \"value\": \"hi\" }"));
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

    private static string Doc(string key, string type, string valueJson) =>
        "{ \"id\": \"id-" + key + "\", \"key\": \"" + key + "\", \"type\": \"" + type + "\", \"valueType\": \"string\", " +
        "\"default\": { \"rules\": [ { \"criteria\": [ { \"operator\": \"ALWAYS_TRUE\" } ], \"value\": " + valueJson + " } ] } }";

    private static string Value(string stored, string? decryptWithJson) =>
        "{ \"type\": \"string\", \"value\": " + JsonSerializer.Serialize(stored) + ", \"confidential\": true" +
        (decryptWithJson is null ? "" : ", \"decryptWith\": " + decryptWithJson) + " }";

    private async Task<Quonfig> DatadirClientAsync(Func<string, string?> env, CaptureLogger? logger = null)
    {
        var client = new Quonfig(new QuonfigOptions
        {
            Datadir = _root,
            Environment = "production",
            EnvLookup = env,
            OnNoDefault = OnNoDefault.Throw,
            Logger = logger,
            EnableQuonfigUserContext = false,
            DatadirAutoReload = false,
            CollectEvaluationSummaries = false,
            ContextUploadMode = ContextUploadMode.None,
        });
        await client.InitAsync();
        return client;
    }

    private static Func<string, string?> EnvOf(Dictionary<string, string> env) =>
        name => env.TryGetValue(name, out var v) ? v : null;

    // ----- D1: every non-empty decryptWith shape fails, before the secret path -----

    public static IEnumerable<object[]> DecryptWithShapes => new[]
    {
        new object[] { "1" }, new object[] { "0" }, new object[] { "true" }, new object[] { "false" },
        new object[] { "{}" }, new object[] { "{\"a\":1}" }, new object[] { "[]" }, new object[] { "[\"k\"]" },
        new object[] { "\"k\"" },
    };

    [Theory]
    [MemberData(nameof(DecryptWithShapes))]
    public async Task Datadir_ConfigsValue_WithAnyDecryptWithShape_Fails(string shape)
    {
        Write("configs", Key, Doc(Key, "config", Value("stored-old-ciphertext", shape)));
        await using var client = await DatadirClientAsync(EnvOf(PositiveEnv));
        client.GetString(Key, defaultValue: "d").Should().Be("d");
        ((Action)(() => client.GetString(Key))).Should().Throw<QuonfigDecryptionException>().WithMessage("*decryptWith*");
    }

    [Theory]
    [MemberData(nameof(DecryptWithShapes))]
    public async Task Datadir_SecretsValue_WithAnyDecryptWithShape_FailsEvenThoughItWouldDecrypt(string shape)
    {
        // R1 beats the secret path: the qf1 value is genuine and its key is held.
        Write("secrets", Key, Doc(Key, "secret", Value(BareCiphertext, shape)));
        await using var client = await DatadirClientAsync(EnvOf(PositiveEnv));
        client.GetString(Key, defaultValue: "d").Should().Be("d");
        ((Action)(() => client.GetString(Key))).Should().Throw<QuonfigDecryptionException>().WithMessage("*decryptWith*");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    public async Task Datadir_SecretsValue_WithNullOrEmptyDecryptWith_Decrypts(string shape)
    {
        Write("secrets", Key, Doc(Key, "secret", Value(BareCiphertext, shape)));
        await using var client = await DatadirClientAsync(EnvOf(PositiveEnv));
        client.GetString(Key).Should().Be(BarePlaintext);
    }

    [Theory]
    [MemberData(nameof(DecryptWithShapes))]
    public async Task Wire_SecretEntry_WithAnyDecryptWithShape_Fails(string shape)
    {
        var envelope = "{\"meta\":{\"version\":\"v1\",\"environment\":\"production\",\"generation\":5},\"configs\":[" +
            Doc(Key, "secret", Value(BareCiphertext, shape)) + "," + Doc("cfg", "config", Value("old", shape)) + "]}";
        using var server = WireMockServer.Start();
        server
            .Given(Request.Create().WithPath("/api/v2/configs").UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithHeader("ETag", "\"v1\"")
                .WithBody(envelope));
        await using var client = new Quonfig(new QuonfigOptions
        {
            SdkKey = "qf1-wire-key",
            ApiUrls = new[] { server.Urls[0] },
            StreamUrls = Array.Empty<string>(),
            FallbackPollEnabled = false,
            InitTimeout = TimeSpan.FromSeconds(5),
            CollectEvaluationSummaries = false,
            ContextUploadMode = ContextUploadMode.None,
            OnNoDefault = OnNoDefault.Throw,
            EnvLookup = EnvOf(PositiveEnv),
            EnableQuonfigUserContext = false,
        });
        await client.InitAsync();
        ((Action)(() => client.GetString(Key))).Should().Throw<QuonfigDecryptionException>().WithMessage("*decryptWith*");
        ((Action)(() => client.GetString("cfg"))).Should().Throw<QuonfigDecryptionException>().WithMessage("*decryptWith*");
    }

    [Theory]
    [MemberData(nameof(DecryptWithShapes))]
    public void Parser_RecordsAnyNonEmptyDecryptWith(string shape)
    {
        using var doc = JsonDocument.Parse(Value("x", shape));
        ConfigRowParser.ParseValue(doc.RootElement).DecryptWith.Should().NotBeNullOrEmpty();
    }

    // ----- D2: an invalid keyset name is never echoed -----

    public static IEnumerable<object[]> InvalidNames => new[]
    {
        new object[] { PastedEntry }, new object[] { "HOME" },
    };

    [Theory]
    [MemberData(nameof(InvalidNames))]
    public async Task InvalidKeysetName_IsNeverEchoed_InMessagesOrLogs(string name)
    {
        var parts = ShortCiphertext.Split(':');
        var ciphertext = "qf1:" + name + ":" + parts[2] + ":" + parts[3];
        var reader = new Qf1Reader(EnvOf(new Dictionary<string, string>(PositiveEnv) { [name] = PositiveEnv["QUONFIG_KEYSET_TEST"] }));
        reader.Decrypt(ciphertext, out var error).Should().BeNull();
        error!.Class.Should().Be(Qf1Error.InvalidKeysetName);
        error.Message.Should().NotContain(name);

        Write("secrets", Key, Doc(Key, "secret", Value(ciphertext, null)));
        var logger = new CaptureLogger();
        var texts = new List<string>();
        await using (var client = await DatadirClientAsync(EnvOf(PositiveEnv), logger))
        {
            texts.Add(client.GetStringDetails(Key).ErrorMessage ?? "");
            client.GetString(Key, defaultValue: "d").Should().Be("d");
            var ex = ((Action)(() => client.GetString(Key))).Should().Throw<QuonfigDecryptionException>().Which;
            texts.Add(ex.ToString());
        }
        texts.AddRange(logger.Lines.Select(l => l.Message));
        logger.Lines.Should().NotBeEmpty();
        foreach (var t in texts) t.Should().NotContain(name);
    }

    // ----- D3: valid keyset names are truncated in every message -----

    [Fact]
    public void HugeValidKeysetName_IsTruncatedInEveryMessage()
    {
        var name = "QUONFIG_KEYSET_" + new string('A', 2_000_000);
        var parts = ShortCiphertext.Split(':');
        var ciphertext = "qf1:" + name + ":" + parts[2] + ":" + parts[3];
        string shown = new string(name.Take(64).ToArray()) + "...";

        // keyset_missing
        new Qf1Reader(_ => null).Decrypt(ciphertext, out var missing).Should().BeNull();
        missing!.Class.Should().Be(Qf1Error.KeysetMissing);
        missing.Message.Should().Contain(shown);
        missing.Message.Length.Should().BeLessThan(400);

        // keyset_missing (set but empty), keyset_invalid, key_not_held
        foreach (var value in new[] { " , ", "nope", PositiveEnv["QUONFIG_KEYSET"] })
        {
            new Qf1Reader(n => n == name ? value : null).Decrypt(ciphertext, out var e).Should().BeNull();
            e!.Message.Should().Contain(shown);
            e.Message.Length.Should().BeLessThan(400);
        }

        Qf1.ParseKeyset(name, "a,b", out var invalid).Should().BeNull();
        invalid!.Message.Length.Should().BeLessThan(400);
    }

    [Fact]
    public void ShortValidKeysetName_IsShownInFull()
    {
        new Qf1Reader(_ => null).Decrypt(ShortCiphertext, out var e).Should().BeNull();
        e!.Message.Should().Contain("QUONFIG_KEYSET_TEST fingerprint").And.NotContain("...");
    }

    // ----- N2: huge inputs never throw -----

    [Fact]
    public void HugeInvalidKeysetName_IsInvalidKeysetName_WithoutThrowing()
    {
        var parts = ShortCiphertext.Split(':');
        var ciphertext = "qf1:QUONFIG_KEYSET_" + new string('a', 20_000_000) + ":" + parts[2] + ":" + parts[3];
        new Qf1Reader(_ => null).Decrypt(ciphertext, out var e).Should().BeNull();
        e!.Class.Should().Be(Qf1Error.InvalidKeysetName);
        e.Message.Length.Should().BeLessThan(400);
    }

    [Fact]
    public void HugeValidKeysetName_ParsesWithoutThrowing()
    {
        var parts = ShortCiphertext.Split(':');
        var ciphertext = "qf1:QUONFIG_KEYSET_" + new string('A', 20_000_000) + ":" + parts[2] + ":" + parts[3];
        new Qf1Reader(_ => null).Decrypt(ciphertext, out var e).Should().BeNull();
        e!.Class.Should().Be(Qf1Error.KeysetMissing);
    }

    // ----- D6: version prefixes -----

    [Theory]
    [InlineData("qf0:", Qf1Error.Malformed)]
    [InlineData("qf01:", Qf1Error.Malformed)]
    [InlineData("qf00:", Qf1Error.Malformed)]
    [InlineData("qf:", Qf1Error.Malformed)]
    [InlineData("QF2:", Qf1Error.Malformed)]
    [InlineData("qf2:", Qf1Error.UnsupportedVersion)]
    [InlineData("qf10:", Qf1Error.UnsupportedVersion)]
    public void VersionPrefix_Classes(string prefix, string expected)
    {
        Qf1.Parse(prefix + "QUONFIG_KEYSET:00000000:AAAA", out var e).Should().BeNull();
        e!.Class.Should().Be(expected);
    }

    // ----- D6: the keyset cache follows env changes -----

    [Fact]
    public void KeysetCache_FollowsChange_Empty_Unset_AndRestore()
    {
        var env = new Dictionary<string, string>(PositiveEnv);
        var reader = new Qf1Reader(EnvOf(env));
        string? Read(out Qf1Error? e) => reader.Decrypt(BareCiphertext, out e);

        Read(out var e0).Should().Be(BarePlaintext);
        e0.Should().BeNull();

        env["QUONFIG_KEYSET"] = PositiveEnv["QUONFIG_KEYSET_TEST"];
        Read(out var e1).Should().BeNull();
        e1!.Class.Should().Be(Qf1Error.KeyNotHeld);

        env["QUONFIG_KEYSET"] = "";
        Read(out var e2).Should().BeNull();
        e2!.Class.Should().Be(Qf1Error.KeysetMissing);

        env.Remove("QUONFIG_KEYSET");
        Read(out var e3).Should().BeNull();
        e3!.Class.Should().Be(Qf1Error.KeysetMissing);

        env["QUONFIG_KEYSET"] = "bad";
        Read(out var e4).Should().BeNull();
        e4!.Class.Should().Be(Qf1Error.KeysetInvalid);

        env["QUONFIG_KEYSET"] = PositiveEnv["QUONFIG_KEYSET"];
        Read(out var e5).Should().Be(BarePlaintext);
        e5.Should().BeNull();
    }

    // ----- D5: no plaintext or derived secret on the non-UTF-8 and tag-failure paths -----

    private static readonly string Sentinel = "SENTINEL-" + new string('z', 4) + "-plaintext-must-not-leak";

    private static IEnumerable<string> Forms(byte[] bytes)
    {
        var b64 = Convert.ToBase64String(bytes);
        yield return Qf1Vectors.ToHex(bytes);
        yield return Qf1Vectors.ToHex(bytes).ToUpperInvariant();
        yield return b64;
        yield return b64.TrimEnd('=');
        yield return b64.TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    [Fact]
    public async Task NonUtf8Plaintext_LeaksNoPartOfThePlaintext()
    {
        var plain = Encoding.UTF8.GetBytes(Sentinel).Concat(new byte[] { 0xff, 0xfe }).ToArray();
        var ciphertext = Qf1TestSeal.Seal("QUONFIG_KEYSET", PositiveEnv["QUONFIG_KEYSET"], plain);

        var reader = new Qf1Reader(EnvOf(PositiveEnv));
        reader.Decrypt(ciphertext, out var error).Should().BeNull();
        error!.Class.Should().Be(Qf1Error.DecryptFailed);

        var forbidden = new List<string> { Sentinel, "SENTINEL", "plaintext-must-not-leak" };
        forbidden.AddRange(Forms(plain).Where(f => f.Length >= 12));
        forbidden.AddRange(Forms(Encoding.UTF8.GetBytes(Sentinel)).Where(f => f.Length >= 12));
        await AssertClientLeaksNone(ciphertext, PositiveEnv, forbidden, error.Message);
    }

    [Fact]
    public async Task TamperedTag_LeaksNoDerivedSecret()
    {
        var v = Qf1Vectors.Case("negative", "tampered-tag-byte");
        var ciphertext = v.GetProperty("ciphertext").GetString()!;
        var env = Qf1Vectors.Env(v.GetProperty("env"));
        var ct = Qf1.Parse(ciphertext, out _)!;
        var keys = Qf1.ParseKeyset(ct.Keyset, env[ct.Keyset], out _)!;
        var held = keys[ct.Fingerprint];
        var shared = Qf1.SharedSecret(held.PrivateKey, ct.Ephemeral)!;
        var salt = ct.Ephemeral.Concat(held.PublicKey).ToArray();
        var prk = Qf1.HkdfExtract(salt, shared);
        var okm = Qf1.DeriveOkm(shared, ct.Ephemeral, held.PublicKey);
        var aesKey = okm.Take(32).ToArray();
        var nonce = okm.Skip(32).ToArray();

        new Qf1Reader(EnvOf(env)).Decrypt(ciphertext, out var error).Should().BeNull();
        error!.Class.Should().Be(Qf1Error.DecryptFailed);

        var forbidden = new List<string>();
        foreach (var secret in new[] { shared, prk, okm, aesKey, nonce, held.PrivateKey.GetEncoded() })
        {
            forbidden.AddRange(Forms(secret));
        }
        await AssertClientLeaksNone(ciphertext, env, forbidden, error.Message);
    }

    private async Task AssertClientLeaksNone(string ciphertext, Dictionary<string, string> env, List<string> forbidden, string readerMessage)
    {
        Write("secrets", Key, Doc(Key, "secret", Value(ciphertext, null)));
        var logger = new CaptureLogger();
        var texts = new List<string> { readerMessage };
        await using (var client = await DatadirClientAsync(EnvOf(env), logger))
        {
            texts.Add(client.GetStringDetails(Key).ErrorMessage ?? "");
            client.GetString(Key, defaultValue: "d").Should().Be("d");
            var ex = ((Action)(() => client.GetString(Key))).Should().Throw<QuonfigDecryptionException>().Which;
            ex.InnerException.Should().BeNull();
            ex.Data.Count.Should().Be(0);
            texts.Add(ex.Message);
            texts.Add(ex.ToString());
        }
        texts.AddRange(logger.Lines.Select(l => l.Message));
        texts.AddRange(logger.Exceptions.Select(e => e.ToString()));
        foreach (var t in texts)
        {
            foreach (var f in forbidden) t.Should().NotContain(f);
        }
    }
}

/// <summary>
/// Test-only qf1 writer (spec 7) built from the reader's own primitives plus AES-GCM encrypt, so a
/// test can seal plaintext bytes an honest writer would refuse (invalid UTF-8). The ephemeral key
/// is derived from the plaintext so the output is deterministic.
/// </summary>
internal static class Qf1TestSeal
{
    internal static string Seal(string keyset, string envValue, byte[] plaintext)
    {
        var keys = Qf1.ParseKeyset(keyset, envValue, out _)!;
        var recipient = keys.Values.First();
        var ephemeralRaw = new byte[32];
        for (int i = 0; i < 32; i++) ephemeralRaw[i] = (byte)(i * 7 + 3);
        var ephemeral = new X25519PrivateKeyParameters(ephemeralRaw);
        var e = ephemeral.GeneratePublicKey().GetEncoded();
        var shared = Qf1.SharedSecret(ephemeral, recipient.PublicKey)!;
        var okm = Qf1.DeriveOkm(shared, e, recipient.PublicKey);
        var key = okm.Take(32).ToArray();
        var nonce = okm.Skip(32).ToArray();
        var fp = Qf1.Fingerprint(recipient.PublicKey);
        var header = "qf1:" + keyset + ":" + fp + ":";
        var aad = Encoding.ASCII.GetBytes(header);
        var sealedBytes = Encrypt(key, nonce, aad, plaintext);
        return header + Qf1.EncodeBase64Url(e.Concat(sealedBytes).ToArray());
    }

    private static byte[] Encrypt(byte[] key, byte[] nonce, byte[] aad, byte[] plaintext)
    {
        var cipher = new Org.BouncyCastle.Crypto.Modes.GcmBlockCipher(new Org.BouncyCastle.Crypto.Engines.AesEngine());
        cipher.Init(true, new AeadParameters(new KeyParameter(key), 128, nonce, aad));
        var output = new byte[cipher.GetOutputSize(plaintext.Length)];
        int len = cipher.ProcessBytes(plaintext, 0, plaintext.Length, output, 0);
        cipher.DoFinal(output, len);
        return output;
    }
}
