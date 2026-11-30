using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Quonfig.Sdk.Crypto;
using Quonfig.Sdk.Exceptions;
using Xunit;

namespace Quonfig.Sdk.Tests.Crypto;

/// <summary>
/// qf1 reader internals (qfg-8seuf.13 fix round): the keyset cache hits, holds no raw env value,
/// drops unset/empty names and is capped; a runtime that refuses X25519 fails the value with a
/// message naming the restriction and is not cached; AES-GCM tells a tag failure from any other
/// failure; AesGcmCompat keeps main's behaviour.
/// </summary>
public sealed class Qf1ReaderInternalsTests
{
    private static readonly JsonElement Bare = Qf1Vectors.Case("positive", "bare-default-keyset");
    private static readonly string BareCiphertext = Bare.GetProperty("ciphertext").GetString()!;
    private static readonly string BarePlaintext = Bare.GetProperty("plaintext").GetString()!;
    private static readonly Dictionary<string, string> PositiveEnv =
        Qf1Vectors.Env(Qf1Vectors.Root.GetProperty("positiveEnv"));

    private static Func<string, string?> EnvOf(Dictionary<string, string> env) =>
        name => env.TryGetValue(name, out var v) ? v : null;

    [Fact]
    public void KeysetCache_Hits_ParsingOncePerValue()
    {
        var env = new Dictionary<string, string>(PositiveEnv);
        var reader = new Qf1Reader(EnvOf(env));
        for (int i = 0; i < 5; i++) reader.Decrypt(BareCiphertext, out _).Should().Be(BarePlaintext);
        reader.KeysetParses.Should().Be(1);

        env["QUONFIG_KEYSET"] = env["QUONFIG_KEYSET"] + ",";
        reader.Decrypt(BareCiphertext, out _).Should().Be(BarePlaintext);
        reader.Decrypt(BareCiphertext, out _).Should().Be(BarePlaintext);
        reader.KeysetParses.Should().Be(2);
    }

    [Fact]
    public void KeysetCache_DropsUnsetAndEmptyNames_AndNeverCachesThem()
    {
        var env = new Dictionary<string, string>(PositiveEnv);
        var reader = new Qf1Reader(EnvOf(env));
        reader.Decrypt(BareCiphertext, out _).Should().Be(BarePlaintext);
        reader.CachedNames.Should().Be(1);

        env.Remove("QUONFIG_KEYSET");
        reader.Decrypt(BareCiphertext, out _).Should().BeNull();
        reader.CachedNames.Should().Be(0);

        env["QUONFIG_KEYSET"] = PositiveEnv["QUONFIG_KEYSET"];
        reader.Decrypt(BareCiphertext, out _).Should().Be(BarePlaintext);
        env["QUONFIG_KEYSET"] = " ,, ";
        reader.Decrypt(BareCiphertext, out _).Should().BeNull();
        reader.CachedNames.Should().Be(0);
    }

    [Fact]
    public void KeysetCache_IsCappedAt64Names()
    {
        var value = PositiveEnv["QUONFIG_KEYSET"];
        var reader = new Qf1Reader(_ => value);
        var parts = BareCiphertext.Split(':');
        for (int i = 0; i < 100; i++)
        {
            reader.Decrypt("qf1:QUONFIG_KEYSET_N" + i + ":" + parts[2] + ":" + parts[3], out _);
        }
        reader.CachedNames.Should().Be(64);
    }

    [Fact]
    public void KeysetCache_HoldsNoStringField_SoNoRawEnvValue()
    {
        var cachedType = typeof(Qf1Reader).GetNestedTypes(BindingFlags.NonPublic).Single(t => t.Name == "CachedKeyset");
        cachedType.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Should().NotContain(f => f.FieldType == typeof(string));
    }

    [Fact]
    public void RuntimeRefusingX25519_FailsThatValue_NamesTheRestriction_AndIsNotCached()
    {
        int calls = 0;
        Qf1HeldKey Derive(byte[] raw)
        {
            if (calls++ == 0) throw new PlatformNotSupportedException("X25519 is not supported on this platform");
            return Qf1.DeriveHeldKey(raw);
        }

        var reader = new Qf1Reader(EnvOf(PositiveEnv), Derive);
        reader.Decrypt(BareCiphertext, out var error).Should().BeNull();
        error!.Class.Should().Be(Qf1Error.DecryptFailed);
        error.Message.Should().Contain("this runtime").And.Contain("PlatformNotSupportedException");
        error.Class.Should().NotBe(Qf1Error.KeysetInvalid);

        // Not remembered as a bad keyset: the next read derives again and succeeds.
        reader.Decrypt(BareCiphertext, out var again).Should().Be(BarePlaintext);
        again.Should().BeNull();
    }

    [Theory]
    [InlineData(typeof(NotSupportedException))]
    [InlineData(typeof(System.IO.FileNotFoundException))]
    [InlineData(typeof(PlatformNotSupportedException))]
    public void ThrowingEnvLookup_Propagates_NotReportedAsACryptoRefusal(Type exceptionType)
    {
        // The runtime-refusal mapping covers the crypto primitives only; a failure of the caller's
        // own env lookup is the caller's exception, unchanged.
        var reader = new Qf1Reader(_ => throw (Exception)Activator.CreateInstance(exceptionType, "lookup failed")!);
        var act = () => reader.Decrypt(BareCiphertext, out _);
        act.Should().Throw<Exception>().Which.Should().BeOfType(exceptionType);
    }

    [Fact]
    public void AesGcm_TellsATagFailureFromAnyOtherFailure()
    {
        var key = new byte[32];
        var nonce = new byte[12];
        Aes256Gcm.Open(key, nonce, Array.Empty<byte>(), new byte[4], new byte[16], out var p1).Should().Be(Aes256Gcm.Result.TagMismatch);
        p1.Should().BeEmpty();
        Aes256Gcm.Open(new byte[15], nonce, Array.Empty<byte>(), new byte[4], new byte[16], out var p2).Should().Be(Aes256Gcm.Result.Failed);
        p2.Should().BeEmpty();
    }

    [Fact]
    public void AesGcmCompat_InvalidKeyLength_BehavesAsOnMain()
    {
        // main: the provider's exception is wrapped as "AES-GCM decryption failed: <message>" with
        // the provider exception as the inner exception, on both targets.
        var act = () => AesGcmCompat.Decrypt(new string('a', 30), "00--00--00000000000000000000000000000000");
        var ex = act.Should().Throw<QuonfigDecryptionException>().Which;
        ex.Message.Should().StartWith("AES-GCM decryption failed: ");
        ex.InnerException.Should().NotBeNull();
    }

    [Fact]
    public void AesGcmCompat_BadTag_BehavesAsOnMain()
    {
        var act = () => AesGcmCompat.Decrypt(new string('a', 64), "00--00--00000000000000000000000000000000");
        var ex = act.Should().Throw<QuonfigDecryptionException>().Which;
        ex.Message.Should().StartWith("AES-GCM decryption failed: ");
        ex.InnerException.Should().NotBeNull();
    }

    [Fact]
    public void ShowName_TruncatesTo64PlusEllipsis()
    {
        Qf1.ShowName("QUONFIG_KEYSET").Should().Be("QUONFIG_KEYSET");
        var exact = "QUONFIG_KEYSET_" + new string('A', 49);
        Qf1.ShowName(exact).Should().Be(exact);
        Qf1.ShowName(exact + "B").Should().Be(exact + "...");
    }
}
