// AUTO-GENERATED from integration-test-data/tests/eval-qf2/secrets_qf2.yaml. DO NOT EDIT.
// Regenerate with:
//   cd integration-test-data/generators && npm run generate -- --target=dotnet --with=qf2
// Source: integration-test-data/generators/src/targets/dotnet.ts

using System;
using System.Threading.Tasks;
using Xunit;

namespace Quonfig.Sdk.Tests.Integration;

public sealed class SecretsQf2Tests
{
    private static string Qf1TestKeyset(params string[] labels)
    {
        var entries = new System.Collections.Generic.List<string>();
        foreach (var label in labels)
        {
            var input = System.Text.Encoding.UTF8.GetBytes("qf1 test vector private key: " + label);
#if NET8_0_OR_GREATER
            var digest = System.Security.Cryptography.SHA256.HashData(input);
#else
            using var sha256 = System.Security.Cryptography.SHA256.Create();
            var digest = sha256.ComputeHash(input);
#endif
            entries.Add("qf1-priv-" + Convert.ToBase64String(digest).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        }
        return string.Join(",", entries);
    }
    private static string Qf2TestKeyset(params string[] labels)
    {
        var entries = new System.Collections.Generic.List<string>();
        foreach (var label in labels)
        {
            bool qf2 = label.StartsWith("qf2:", StringComparison.Ordinal);
            var input = System.Text.Encoding.UTF8.GetBytes(qf2
                ? "quonfig qf2 test vector: key " + label.Remove(0, 4) + " #0"
                : "qf1 test vector private key: " + label);
#if NET8_0_OR_GREATER
            var digest = System.Security.Cryptography.SHA256.HashData(input);
#else
            using var sha256 = System.Security.Cryptography.SHA256.Create();
            var digest = sha256.ComputeHash(input);
#endif
            entries.Add((qf2 ? "qf2-priv-" : "qf1-priv-") + Convert.ToBase64String(digest).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        }
        return string.Join(",", entries);
    }

    [Fact(DisplayName = "decrypts a qf2 secret on a keyset holding a qf1 and a qf2 key")]
    public async Task DecryptsAQf2SecretOnAKeysetHoldingAQf1AndAQf2Key()
    {
        if (Qf2Runtime.XWingAvailable())
        {
            using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_MIXED", Qf2TestKeyset("QUONFIG_KEYSET_TEST/1", "qf2:QUONFIG_KEYSET_TEST_MIXED key 2"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
            await using var client = TestSetup.NewClient(new QuonfigOptions
            {
                Datadir = TestSetup.DATADIR,
                Environment = TestSetup.ENV_ID,
            });
            var actual = client.GetString("qf2.secret.mixed", defaultValue: "DEFAULT");
            Assert.Equal("sk_test_mixed_keyset_value", actual);
        }
        else
        {
            using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_MIXED", Qf2TestKeyset("QUONFIG_KEYSET_TEST/1", "qf2:QUONFIG_KEYSET_TEST_MIXED key 2"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
            await using var client = TestSetup.NewClient(new QuonfigOptions
            {
                Datadir = TestSetup.DATADIR,
                Environment = TestSetup.ENV_ID,
            });
            var actual = client.GetString("qf2.secret.mixed", defaultValue: "DEFAULT");
            Assert.Equal("DEFAULT", actual);
        }
    }

    [Fact(DisplayName = "decrypts a qf1 secret on a keyset that also holds a qf2 key, on every runtime")]
    public async Task DecryptsAQf1SecretOnAKeysetThatAlsoHoldsAQf2KeyOnEveryRuntime()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_MIXED", Qf2TestKeyset("QUONFIG_KEYSET_TEST/1", "qf2:QUONFIG_KEYSET_TEST_MIXED key 2"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetString("qf2.secret.mixed.legacy", defaultValue: "DEFAULT");
        Assert.Equal("qf1 value, mixed keyset", actual);
    }

    [Fact(DisplayName = "qf2 secret whose fingerprint names the keyset's qf1 key returns the default")]
    public async Task Qf2SecretWhoseFingerprintNamesTheKeysetSQf1KeyReturnsTheDefault()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_MIXED", Qf2TestKeyset("QUONFIG_KEYSET_TEST/1", "qf2:QUONFIG_KEYSET_TEST_MIXED key 2"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetString("qf2.secret.names.legacy", defaultValue: "DEFAULT");
        Assert.Equal("DEFAULT", actual);
    }

    [Fact(DisplayName = "qf1 secret whose fingerprint names the keyset's qf2 key returns the default")]
    public async Task Qf1SecretWhoseFingerprintNamesTheKeysetSQf2KeyReturnsTheDefault()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_MIXED", Qf2TestKeyset("QUONFIG_KEYSET_TEST/1", "qf2:QUONFIG_KEYSET_TEST_MIXED key 2"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetString("qf2.secret.legacy.names.pq", defaultValue: "DEFAULT");
        Assert.Equal("DEFAULT", actual);
    }

    [Fact(DisplayName = "qf2 secret on a keyset that holds only a qf1 key returns the default")]
    public async Task Qf2SecretOnAKeysetThatHoldsOnlyAQf1KeyReturnsTheDefault()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_MIXED", Qf2TestKeyset("QUONFIG_KEYSET_TEST/1", "qf2:QUONFIG_KEYSET_TEST_MIXED key 2"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetString("qf2.secret.keyset.legacy.only", defaultValue: "DEFAULT");
        Assert.Equal("DEFAULT", actual);
    }

    [Fact(DisplayName = "secret in a later format (qf3) returns the default")]
    public async Task SecretInALaterFormatQf3ReturnsTheDefault()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_MIXED", Qf2TestKeyset("QUONFIG_KEYSET_TEST/1", "qf2:QUONFIG_KEYSET_TEST_MIXED key 2"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetString("qf2.secret.future.version", defaultValue: "DEFAULT");
        Assert.Equal("DEFAULT", actual);
    }

    [Fact(DisplayName = "qf2 secret whose X25519 ciphertext has the top bit set is refused")]
    public async Task Qf2SecretWhoseX25519CiphertextHasTheTopBitSetIsRefused()
    {
        using var env = TestSetup.Env("QUONFIG_KEYSET", Qf1TestKeyset("QUONFIG_KEYSET/1"), "QUONFIG_KEYSETX", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST", Qf1TestKeyset("QUONFIG_KEYSET_TEST/1"), "QUONFIG_KEYSET_TEST_MIXED", Qf2TestKeyset("QUONFIG_KEYSET_TEST/1", "qf2:QUONFIG_KEYSET_TEST_MIXED key 2"), "QUONFIG_KEYSET_TEST_PROD", Qf1TestKeyset("QUONFIG_KEYSET_TEST_PROD/new", "QUONFIG_KEYSET_TEST_PROD/old"));
        await using var client = TestSetup.NewClient(new QuonfigOptions
        {
            Datadir = TestSetup.DATADIR,
            Environment = TestSetup.ENV_ID,
        });
        var actual = client.GetString("qf2.secret.kem.top.bit", defaultValue: "DEFAULT");
        Assert.Equal("DEFAULT", actual);
    }
}
