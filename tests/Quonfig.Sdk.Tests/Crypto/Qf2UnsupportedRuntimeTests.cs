using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Quonfig.Sdk.Crypto;
using Xunit;

namespace Quonfig.Sdk.Tests.Crypto;

/// <summary>
/// qf2 on a runtime that cannot perform X-Wing (qf2 spec 6.2 and 9.4), with the capability probe
/// forced to say no: a qf2 value fails <c>unsupported_runtime</c> before any env var is read; a
/// <c>qf2-priv-</c> entry is checked for form only and held, not usable; qf1 values on the same
/// keyset decrypt normally; nothing is warned about.
/// </summary>
public sealed class Qf2UnsupportedRuntimeTests
{
    private static readonly IXWingPrimitives NoXWing = XWing.Unavailable("System.Security.Cryptography.MLKem (forced off by the test)");

    public static IEnumerable<object[]> Qf2Values =>
        Qf2Vectors.Section("positive").Concat(Qf2Vectors.Section("decryptOnly")).Concat(Qf2Vectors.Section("negative"))
            .Where(e => e.GetProperty("ciphertext").GetString()!.StartsWith("qf2:", StringComparison.Ordinal))
            // A qf2 value that fails parsing (3.5) fails with that class first, on any runtime.
            .Where(e => !e.TryGetProperty("expectedError", out var x) || x.GetString() is not (Qf1Error.Malformed or Qf1Error.InvalidKeysetName))
            .Select(e => new object[] { e.GetProperty("name").GetString()! });

    private static Dictionary<string, string> PositiveEnv => Qf1Vectors.Env(Qf2Vectors.Root.GetProperty("positiveEnv"));

    private static string CiphertextOf(string name) =>
        Qf2Vectors.Section("positive").Concat(Qf2Vectors.Section("decryptOnly")).Concat(Qf2Vectors.Section("negative"))
            .Single(e => e.GetProperty("name").GetString() == name).GetProperty("ciphertext").GetString()!;

    [Theory]
    [MemberData(nameof(Qf2Values))]
    public void Qf2Value_FailsUnsupportedRuntime_WithoutReadingTheEnv(string name)
    {
        var ciphertext = CiphertextOf(name);
        var reads = new List<string>();
        var reader = new Qf1Reader(n => { reads.Add(n); return PositiveEnv.TryGetValue(n, out var v) ? v : null; }, null, NoXWing);

        reader.Decrypt(ciphertext, out var error).Should().BeNull();

        error!.Class.Should().Be(Qf1Error.UnsupportedRuntime);
        reads.Should().BeEmpty();
        var parts = ciphertext.Split(':');
        // Names the keyset and fingerprint, what is missing, and the version that has it (9.2).
        error.Message.Should().StartWith("qf2 unsupported_runtime: value is encrypted to " + parts[1] + " fingerprint " + parts[2]);
        error.Message.Should().Contain(".NET 10").And.Contain("forced off by the test").And.Contain("running");
        error.Message.Should().NotContain(parts[3]);
    }

    [Fact]
    public void Qf1ValueOnAMixedKeyset_StillDecrypts_AndTheQf2EntryIsHeldNotUsable()
    {
        var v = Qf2Vectors.Case("decryptOnly", "qf1-value-in-mixed-keyset");
        var env = Qf1Vectors.Env(v.GetProperty("env"));
        var warnings = new List<string>();
        var reader = new Qf1Reader(n => env.TryGetValue(n, out var x) ? x : null, null, NoXWing) { OnWarning = warnings.Add };

        reader.Decrypt(v.GetProperty("ciphertext").GetString()!, out var error).Should().Be(v.GetProperty("plaintext").GetString());
        error.Should().BeNull();
        warnings.Should().BeEmpty();
    }

    [Fact]
    public void MixedEnv_KeepsTheQf2EntryAsHeldNotUsable_OutOfTheCollisionCheck()
    {
        var mixed = Qf2Vectors.Case("keyEntryCases", "env-mixed").GetProperty("input").GetString()!;
        var keys = Qf1.ParseKeyset("QUONFIG_KEYSET_TEST_MIXED", mixed, out var error, out var skipped, null, NoXWing);
        error.Should().BeNull();
        skipped.Should().BeEmpty();
        keys!.Fingerprints.Should().Equal("b3f48931");
        keys.Qf2.Should().BeEmpty();
        keys.Qf2HeldNotUsable.Should().Be(1);

        // The cross-format collision cannot be seen without deriving the qf2 key: the qf1 key is usable.
        var collision = Qf2Vectors.Case("keyEntryCases", "env-cross-format-collision").GetProperty("input").GetString()!;
        Qf1.ParseKeyset("QUONFIG_KEYSET_TEST", collision, out var e2, out _, null, NoXWing)!.Fingerprints.Should().Equal("c169acfd");
        e2.Should().BeNull();
    }

    [Theory]
    [InlineData("env-qf2-short-body")]
    [InlineData("env-qf2-non-canonical-body")]
    [InlineData("env-qf2-pub")]
    public void MalformedQf2Entry_StillFailsTheKeyset(string name)
    {
        // The FORM of a qf2-priv- entry is checked on every runtime (6.2).
        var v = Qf2Vectors.Case("keyEntryCases", name);
        Qf1.ParseKeyset("QUONFIG_KEYSET_TEST", v.GetProperty("input").GetString(), out var error, out _, null, NoXWing).Should().BeNull();
        error!.Class.Should().Be(Qf1Error.KeysetInvalid);
    }

    [Fact]
    public void KeyNotHeld_OnTheQf1Path_ListsTheHeldNotUsableEntry()
    {
        var v = Qf2Vectors.Case("negative", "qf1-value-fingerprint-names-a-qf2-key");
        var env = Qf1Vectors.Env(v.GetProperty("env"));
        var reader = new Qf1Reader(n => env.TryGetValue(n, out var x) ? x : null, null, NoXWing);
        reader.Decrypt(v.GetProperty("ciphertext").GetString()!, out var error).Should().BeNull();
        error!.Class.Should().Be(Qf1Error.KeyNotHeld);
        error.Message.Should().StartWith("qf1 key_not_held: ");
        error.Message.Should().Contain("b3f48931 (qf1)").And.Contain("not usable on this runtime");
    }
}
