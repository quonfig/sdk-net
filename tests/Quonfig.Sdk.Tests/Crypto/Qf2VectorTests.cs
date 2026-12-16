using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Quonfig.Sdk.Crypto;
using Xunit;

namespace Quonfig.Sdk.Tests.Crypto;

/// <summary>
/// The qf2 reader against every reader-relevant vector of
/// <c>integration-test-data/tests/secrets/qf2-vectors.json</c> (qf2 spec section 14): the X-Wing
/// draft's own vectors, every positive case with every intermediate a reader can reach, decryptOnly,
/// every negative case with its exact class, and the private-entry and env-value key entry cases.
///
/// <para>Each case runs once per X-Wing primitive set: <c>bcl</c> is what the SDK uses
/// (<see cref="XWing.Default"/>, ML-KEM from <c>System.Security.Cryptography.MLKem</c>), and runs
/// only where this runtime's probe says it can (.NET 10 on a platform with ML-KEM);
/// <c>bouncycastle</c> is a test-only set that checks the composition on every runner. Set
/// <c>QUONFIG_TEST_REQUIRE_XWING=1</c> to make a runtime without the BCL primitives a failure
/// instead of a skip (the CI X-Wing job does).</para>
/// </summary>
public sealed class Qf2VectorTests
{
    private static readonly Dictionary<string, IXWingPrimitives> Runtimes = BuildRuntimes();

    private static Dictionary<string, IXWingPrimitives> BuildRuntimes()
    {
        var d = new Dictionary<string, IXWingPrimitives>(StringComparer.Ordinal)
        {
            ["bouncycastle"] = BouncyCastleXWingPrimitives.Instance,
        };
        if (XWing.Default.Missing is null) d["bcl"] = XWing.Default;
        return d;
    }

    private static IEnumerable<object[]> Cross(IEnumerable<string> names)
    {
        var list = names.ToList();
        foreach (var rt in Runtimes.Keys)
        {
            foreach (var n in list) yield return new object[] { rt, n };
        }
    }

    public static IEnumerable<object[]> RuntimeNames => Runtimes.Keys.Select(k => new object[] { k });

    public static IEnumerable<object[]> XWingChecks =>
        Cross(Enumerable.Range(0, Qf2Vectors.Section("xwingChecks").Count()).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    public static IEnumerable<object[]> Positive => Cross(Qf2Vectors.Names("positive"));

    public static IEnumerable<object[]> DecryptOnly => Cross(Qf2Vectors.Names("decryptOnly"));

    public static IEnumerable<object[]> Negative => Cross(Qf2Vectors.Names("negative"));

    public static IEnumerable<object[]> PrivateEntries =>
        Qf2Vectors.Names("keyEntryCases", e => e.GetProperty("kind").GetString() == "privateKeyEntry").Select(n => new object[] { n });

    public static IEnumerable<object[]> EnvValues =>
        Cross(Qf2Vectors.Names("keyEntryCases", e => e.GetProperty("kind").GetString() == "envValue"));

    // An env lookup over exactly the case's env, recording every name read.
    private sealed class RecordingEnv
    {
        private readonly Dictionary<string, string> _env;

        public RecordingEnv(Dictionary<string, string> env) => _env = env;

        public List<string> Reads { get; } = new();

        public string? Lookup(string name)
        {
            lock (Reads) Reads.Add(name);
            return _env.TryGetValue(name, out var v) ? v : null;
        }
    }

    private static string Sha256Hex(byte[] data)
    {
#if NET8_0_OR_GREATER
        return Qf1Vectors.ToHex(SHA256.HashData(data));
#else
        using var sha = SHA256.Create();
        return Qf1Vectors.ToHex(sha.ComputeHash(data));
#endif
    }

    [Fact]
    public void BclProbe_IsAvailableWhenRequired()
    {
        // The probe runs once per process; it names what is missing when it says no.
        var missing = XWing.Default.Missing;
        if (Environment.GetEnvironmentVariable("QUONFIG_TEST_REQUIRE_XWING") == "1")
        {
            missing.Should().BeNull("QUONFIG_TEST_REQUIRE_XWING=1 says this runtime has ML-KEM-768, SHA3-256 and SHAKE256");
        }
        if (missing is not null) missing.Should().NotBeEmpty();
        ReferenceEquals(XWing.Default, XWing.Default).Should().BeTrue();
    }

    [Fact]
    public void Constants_MatchTheVectorsFile()
    {
        var c = Qf2Vectors.Root.GetProperty("constants");
        Qf1Vectors.ToHex(Qf2.HkdfInfo).Should().Be(c.GetProperty("hkdfInfoHex").GetString());
        Qf1.OkmLength.Should().Be(c.GetProperty("okmLength").GetInt32());
        Qf2.PrivateKeyPrefix.Should().Be(c.GetProperty("privateKeyPrefix").GetString());
        Qf1.KeysetNamePattern.Should().Be(c.GetProperty("keysetNamePattern").GetString());
        Qf1Vectors.ToHex(XWing.Label).Should().Be(c.GetProperty("xwingLabelHex").GetString());
        XWing.PublicKeyLength.Should().Be(c.GetProperty("publicKeyLength").GetInt32());
        XWing.CiphertextLength.Should().Be(c.GetProperty("kemCiphertextLength").GetInt32());
        Qf2.MinPayloadLength.Should().Be(c.GetProperty("minPayloadLength").GetInt32());
    }

    [Theory]
    [MemberData(nameof(XWingChecks))]
    public void XWingDraft11_KeyGenAndDecapsulate(string runtime, string index)
    {
        var p = Runtimes[runtime];
        var v = Qf2Vectors.Section("xwingChecks").ElementAt(int.Parse(index, System.Globalization.CultureInfo.InvariantCulture));
        using var key = XWing.Expand(p, Qf1Vectors.Hex(v.GetProperty("seedHex").GetString()!));
        Qf1Vectors.ToHex(key.PublicKey).Should().Be(v.GetProperty("publicKeyHex").GetString());
        var ss = XWing.Decapsulate(p, key, Qf1Vectors.Hex(v.GetProperty("ciphertextHex").GetString()!), out _, out _);
        Qf1Vectors.ToHex(ss!).Should().Be(v.GetProperty("sharedSecretHex").GetString());
    }

    [Theory]
    [MemberData(nameof(Positive))]
    public void Positive_ReproducesEveryIntermediateAndDecrypts(string runtime, string name)
    {
        var p = Runtimes[runtime];
        var v = Qf2Vectors.Case("positive", name);
        string S(string field) => v.GetProperty(field).GetString()!;

        var seed = Qf2.ParsePrivateKeyEntry(S("recipientPrivateKeyEntry"));
        seed.Should().NotBeNull();
        var held = Qf2Vectors.Section("keysets").SelectMany(k => k.GetProperty("keys").EnumerateArray())
            .Single(k => k.GetProperty("privateKeyEntry").GetString() == S("recipientPrivateKeyEntry"));
        Qf1Vectors.ToHex(seed!).Should().Be(held.GetProperty("privateKeyHex").GetString());
        Qf1Vectors.ToHex(p.Shake256(seed!, 96)).Should().Be(held.GetProperty("expandedSeedHex").GetString());

        using var key = XWing.Expand(p, seed!);
        Qf1Vectors.ToHex(key.PublicKey).Should().Be(S("recipientPublicKeyHex"));
        Qf1.Fingerprint(key.PublicKey).Should().Be(S("fingerprint"));

        var ct = Qf2.Parse(S("ciphertext"), out var parseError);
        parseError.Should().BeNull();
        ct!.Keyset.Should().Be(S("keyset"));
        ct.Fingerprint.Should().Be(S("fingerprint"));
        Encoding.ASCII.GetString(ct.Aad).Should().Be(S("aadAscii"));
        Qf1Vectors.ToHex(ct.Aad).Should().Be(S("aadHex"));
        Qf1Vectors.ToHex(ct.KemCiphertext).Should().Be(S("kemCiphertextHex"));
        Qf1Vectors.ToHex(ct.Sealed).Should().Be(S("ciphertextAndTagHex"));
        Sha256Hex(ct.KemCiphertext.Concat(ct.Sealed).ToArray()).Should().Be(S("payloadSha256Hex"));

        var ss = XWing.Decapsulate(p, key, ct.KemCiphertext, out var ssM, out var ssX);
        Qf1Vectors.ToHex(ssM).Should().Be(S("mlkemSharedSecretHex"));
        Qf1Vectors.ToHex(ssX!).Should().Be(S("x25519SharedSecretHex"));
        Qf1Vectors.ToHex(ss!).Should().Be(S("sharedSecretHex"));

        var salt = ct.KemCiphertext.Concat(key.PublicKey).ToArray();
        salt.Length.Should().Be(2336);
        Sha256Hex(salt).Should().Be(S("hkdfSaltSha256Hex"));
        Qf1Vectors.ToHex(Qf2.HkdfInfo).Should().Be(S("hkdfInfoHex"));
        Qf1Vectors.ToHex(Qf1.HkdfExtract(salt, ss!)).Should().Be(S("prkHex"));
        var okm = Qf2.DeriveOkm(ss!, ct.KemCiphertext, key.PublicKey);
        Qf1Vectors.ToHex(okm).Should().Be(S("okmHex"));
        Qf1Vectors.ToHex(okm.Take(32).ToArray()).Should().Be(S("aesKeyHex"));
        Qf1Vectors.ToHex(okm.Skip(32).ToArray()).Should().Be(S("nonceHex"));

        var env = new RecordingEnv(Qf1Vectors.Env(Qf2Vectors.Root.GetProperty("positiveEnv")));
        var plaintext = new Qf1Reader(env.Lookup, null, p).Decrypt(S("ciphertext"), out var error);
        error.Should().BeNull();
        plaintext.Should().Be(S("plaintext"));
        Qf1Vectors.ToHex(Encoding.UTF8.GetBytes(plaintext!)).Should().Be(S("plaintextHex"));
        var keysetName = S("keyset");
        env.Reads.Should().OnlyContain(n => n == keysetName);
    }

    [Theory]
    [MemberData(nameof(DecryptOnly))]
    public void DecryptOnly_Decrypts(string runtime, string name)
    {
        // Two of these are qf1 strings: the reader dispatches on the prefix (qf2 spec 8).
        var v = Qf2Vectors.Case("decryptOnly", name);
        var env = new RecordingEnv(Qf1Vectors.Env(v.GetProperty("env")));
        var plaintext = new Qf1Reader(env.Lookup, null, Runtimes[runtime]).Decrypt(v.GetProperty("ciphertext").GetString()!, out var error);
        error.Should().BeNull();
        plaintext.Should().Be(v.GetProperty("plaintext").GetString());
        Qf1Vectors.ToHex(Encoding.UTF8.GetBytes(plaintext!)).Should().Be(v.GetProperty("plaintextHex").GetString());
    }

    [Theory]
    [MemberData(nameof(Negative))]
    public void Negative_FailsWithItsClass(string runtime, string name)
    {
        var v = Qf2Vectors.Case("negative", name);
        var expected = v.GetProperty("expectedError").GetString()!;
        var envValues = Qf1Vectors.Env(v.GetProperty("env"));
        var env = new RecordingEnv(envValues);
        var ciphertext = v.GetProperty("ciphertext").GetString()!;

        var plaintext = new Qf1Reader(env.Lookup, null, Runtimes[runtime]).Decrypt(ciphertext, out var error);

        plaintext.Should().BeNull();
        error.Should().NotBeNull();
        error!.Class.Should().Be(expected, v.GetProperty("note").GetString());
        // The message names the format of the value's own path.
        string version = ciphertext.StartsWith("qf2:", StringComparison.Ordinal) ? "qf2" : "qf1";
        error.Message.Should().StartWith(version + " " + expected + ": ");

        if (expected is Qf1Error.Malformed or Qf1Error.UnsupportedVersion or Qf1Error.InvalidKeysetName)
        {
            env.Reads.Should().BeEmpty();
        }
        else
        {
            var named = ciphertext.Split(':')[1];
            env.Reads.Should().OnlyContain(n => n == named);
        }

        AssertNoSecretsIn(error.Message, envValues, ciphertext);
        var parts = ciphertext.Split(':');
        if (expected == Qf1Error.KeyNotHeld || expected == Qf1Error.KeysetMissing || expected == Qf1Error.KeysetInvalid)
        {
            error.Message.Should().Contain(parts[1]);
        }
        if (expected == Qf1Error.KeyNotHeld)
        {
            error.Message.Should().Contain(parts[2]);
        }
    }

    [Fact]
    public void Negative_EveryMustRejectCaseIsCovered()
    {
        Qf2Vectors.Section("negative").Count(e => e.GetProperty("mustReject").GetBoolean()).Should().Be(11);
    }

    [Theory]
    [MemberData(nameof(PrivateEntries))]
    public void PrivateKeyEntry_Cases(string name)
    {
        var v = Qf2Vectors.Case("keyEntryCases", name);
        var raw = Qf2.ParsePrivateKeyEntry(v.GetProperty("input").GetString()!);
        if (v.TryGetProperty("expectedHex", out var hex))
        {
            raw.Should().NotBeNull();
            Qf1Vectors.ToHex(raw!).Should().Be(hex.GetString());
        }
        else
        {
            v.GetProperty("expectedError").GetString().Should().Be(Qf1Error.InvalidKeyEntry);
            raw.Should().BeNull();
        }
    }

    [Theory]
    [MemberData(nameof(EnvValues))]
    public void EnvValue_Cases(string runtime, string name)
    {
        var v = Qf2Vectors.Case("keyEntryCases", name);
        var keyset = v.GetProperty("keyset").GetString()!;
        var keys = Qf1.ParseKeyset(keyset, v.GetProperty("input").GetString(), out var error, out var skipped, null, Runtimes[runtime]);
        if (v.TryGetProperty("expectedFingerprints", out var fps))
        {
            error.Should().BeNull();
            keys!.Fingerprints.Should().BeEquivalentTo(fps.EnumerateArray().Select(f => f.GetString()));
            keys.Qf2HeldNotUsable.Should().Be(0);
            var expectedSkipped = v.TryGetProperty("expectedSkipped", out var es)
                ? es.EnumerateArray().Select(e => (e.GetProperty("position").GetInt32(), e.GetProperty("version").GetString()!)).ToList()
                : new List<(int, string)>();
            skipped.Select(e => (e.Position, e.Version)).Should().Equal(expectedSkipped);
        }
        else
        {
            keys.Should().BeNull();
            error!.Class.Should().Be(v.GetProperty("expectedError").GetString());
            error.Message.Should().Contain(keyset);
            error.Message.Should().NotContain("qf2-priv-").And.NotContain("qf1-priv-");
        }
    }

    [Fact]
    public void EnvMixed_FormatsAreKeptApart()
    {
        // Lookup is by keyset, format and fingerprint (qf2 spec 8 step 4).
        var v = Qf2Vectors.Case("keyEntryCases", "env-mixed");
        var keys = Qf1.ParseKeyset("QUONFIG_KEYSET_TEST_MIXED", v.GetProperty("input").GetString(), out var error, out _, null,
            BouncyCastleXWingPrimitives.Instance);
        error.Should().BeNull();
        keys!.Qf1.Keys.Should().Equal("b3f48931");
        keys.Qf2.Keys.Should().Equal("b0e76c9b");
    }

    internal static void AssertNoSecretsIn(string message, Dictionary<string, string> envValues, string ciphertext)
    {
        foreach (var value in envValues.Values)
        {
            foreach (var piece in value.Split(','))
            {
                var p = piece.Trim(' ', '\t', '\r', '\n');
                if (p.Length >= 8) message.Should().NotContain(p);
            }
        }
        message.Should().NotContain("qf1-priv-").And.NotContain("qf2-priv-");
        var parts = ciphertext.Split(':');
        if (parts.Length == 4 && parts[3].Length >= 16) message.Should().NotContain(parts[3]);
    }
}
