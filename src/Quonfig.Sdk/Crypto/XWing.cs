using System;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Kems;
using Org.BouncyCastle.Crypto.Parameters;

namespace Quonfig.Sdk.Crypto;

/// <summary>An ML-KEM-768 decapsulation key imported from its 64-byte seed (d || z).</summary>
internal interface IMlKem768DecapsulationKey : IDisposable
{
    /// <summary>The 1184-byte encapsulation key (pk_M).</summary>
    byte[] EncapsulationKey { get; }

    /// <summary>ML-KEM-768.Decaps on a 1088-byte ciphertext: the 32-byte shared secret.</summary>
    byte[] Decapsulate(byte[] ciphertext);
}

/// <summary>
/// The primitives X-Wing needs beyond X25519 (qf2 spec 5.2): ML-KEM-768 key import from a seed and
/// decapsulation, SHA3-256 and SHAKE256. <see cref="Missing"/> is null when this runtime has all of
/// them, else it names what is missing, and no other member may be called.
/// </summary>
internal interface IXWingPrimitives
{
    string? Missing { get; }

    byte[] Shake256(byte[] data, int outputLength);

    byte[] Sha3_256(byte[] data);

    IMlKem768DecapsulationKey ImportMlKem768Seed(byte[] seed);
}

/// <summary>
/// An expanded X-Wing private key (qf2 spec 5.2): the ML-KEM-768 decapsulation key, the X25519
/// scalar, and the 1216-byte public key pk_M || pk_X.
/// </summary>
internal sealed class XWingKey : IDisposable
{
    internal XWingKey(IMlKem768DecapsulationKey mlKem, X25519PrivateKeyParameters x25519, byte[] publicX25519, byte[] publicKey)
    {
        MlKem = mlKem;
        X25519 = x25519;
        PublicX25519 = publicX25519;
        PublicKey = publicKey;
    }

    internal IMlKem768DecapsulationKey MlKem { get; }

    internal X25519PrivateKeyParameters X25519 { get; }

    /// <summary>pk_X, the last 32 bytes of <see cref="PublicKey"/>.</summary>
    internal byte[] PublicX25519 { get; }

    /// <summary>pk_M || pk_X, 1216 bytes. Its fingerprint is the qf2 key's fingerprint (spec 4).</summary>
    internal byte[] PublicKey { get; }

    public void Dispose() => MlKem.Dispose();
}

/// <summary>
/// X-Wing as a bare KEM, decapsulation side (qf2 spec 5.2; <c>draft-connolly-cfrg-xwing-kem-11</c>
/// section 5). X25519 is the qf1 machinery (<see cref="Qf1.SharedSecret"/>, BouncyCastle). ML-KEM-768,
/// SHA3-256 and SHAKE256 come from the same BouncyCastle package (<see cref="Default"/>), as the qf2
/// spec 5.2 platform table says for .NET: no package added and no runtime floor raised (decision B).
/// </summary>
internal static class XWing
{
    internal const int PublicKeyLength = 1216;
    internal const int CiphertextLength = 1120;
    internal const int MlKemCiphertextLength = 1088;
    internal const int MlKemPublicKeyLength = 1184;
    internal const int SeedLength = 32;

    /// <summary>XWingLabel, ASCII <c>\.//^\</c> (spec 5.1).</summary>
    internal static readonly byte[] Label = { 0x5c, 0x2e, 0x2f, 0x2f, 0x5e, 0x5c };

    private static readonly Lazy<IXWingPrimitives> DefaultPrimitives = new(Probe);

    /// <summary>
    /// The SDK's primitives (BouncyCastle), probed once per process (qf2 spec 9.4): by trying them,
    /// never by comparing version numbers.
    /// </summary>
    internal static IXWingPrimitives Default => DefaultPrimitives.Value;

    /// <summary>A primitive set that has nothing: every qf2 value fails <c>unsupported_runtime</c>.</summary>
    internal static IXWingPrimitives Unavailable(string missing) => new UnavailablePrimitives(missing);

    /// <summary>What a runtime needs for qf2, for the <c>unsupported_runtime</c> text (spec 9.2).</summary>
    internal const string Requirement =
        "BouncyCastle.Cryptography with ML-KEM-768, SHA3-256 and SHAKE256 " +
        "(this package is built against 2.7.0; an app that binds an older BouncyCastle may lack them)";

    /// <summary>
    /// Key expansion from the 32-byte seed: SHAKE256(seed, 96) = d || z || sk_X, the ML-KEM-768 key
    /// from d || z, pk_X = X25519(sk_X, 9).
    /// </summary>
    internal static XWingKey Expand(IXWingPrimitives p, byte[] seed)
    {
        byte[] expanded = p.Shake256(seed, 96);
        var dz = new byte[64];
        var skX = new byte[32];
        try
        {
            Buffer.BlockCopy(expanded, 0, dz, 0, 64);
            Buffer.BlockCopy(expanded, 64, skX, 0, 32);
            var mlKem = p.ImportMlKem768Seed(dz);
            byte[] pkM = mlKem.EncapsulationKey;
            if (pkM.Length != MlKemPublicKeyLength)
            {
                mlKem.Dispose();
                throw new CryptographicException("ML-KEM-768 encapsulation key has the wrong length");
            }
            // BouncyCastle keeps the scalar unclamped and clamps at use, as qf1 does.
            var x = new X25519PrivateKeyParameters(skX);
            byte[] pkX = x.GeneratePublicKey().GetEncoded();
            var pub = new byte[PublicKeyLength];
            Buffer.BlockCopy(pkM, 0, pub, 0, MlKemPublicKeyLength);
            Buffer.BlockCopy(pkX, 0, pub, MlKemPublicKeyLength, 32);
            return new XWingKey(mlKem, x, pkX, pub);
        }
        finally
        {
            Array.Clear(expanded, 0, expanded.Length);
            Array.Clear(dz, 0, dz.Length);
            Array.Clear(skX, 0, skX.Length);
        }
    }

    /// <summary>
    /// Decapsulate the 1120-byte X-Wing ciphertext <paramref name="ct"/> (ct_M || ct_X). Returns the
    /// 32-byte shared secret, or null when X25519 with ct_X is all zero (<c>invalid_ephemeral_key</c>).
    /// The component secrets are returned for the vector tests.
    /// </summary>
    internal static byte[]? Decapsulate(IXWingPrimitives p, XWingKey key, byte[] ct, out byte[] ssM, out byte[]? ssX)
    {
        var ctM = new byte[MlKemCiphertextLength];
        var ctX = new byte[32];
        Buffer.BlockCopy(ct, 0, ctM, 0, MlKemCiphertextLength);
        Buffer.BlockCopy(ct, MlKemCiphertextLength, ctX, 0, 32);

        // ML-KEM never fails on 1088 bytes: a ciphertext not made for this key yields a
        // pseudorandom secret (implicit rejection) and the GCM tag fails later.
        ssM = key.MlKem.Decapsulate(ctM);
        ssX = Qf1.SharedSecret(key.X25519, ctX);
        if (ssX is null) return null;

        // ss = SHA3-256(ss_M || ss_X || ct_X || pk_X || XWingLabel), ct_X as transmitted.
        var input = new byte[32 + 32 + 32 + 32 + Label.Length];
        Buffer.BlockCopy(ssM, 0, input, 0, 32);
        Buffer.BlockCopy(ssX, 0, input, 32, 32);
        Buffer.BlockCopy(ctX, 0, input, 64, 32);
        Buffer.BlockCopy(key.PublicX25519, 0, input, 96, 32);
        Buffer.BlockCopy(Label, 0, input, 128, Label.Length);
        byte[] ss = p.Sha3_256(input);
        Array.Clear(input, 0, input.Length);
        return ss;
    }

    private static IXWingPrimitives Probe() => BouncyCastlePrimitives.Probe();

    private sealed class UnavailablePrimitives : IXWingPrimitives
    {
        internal UnavailablePrimitives(string missing) => Missing = missing;

        public string? Missing { get; }

        public byte[] Shake256(byte[] data, int outputLength) => throw new PlatformNotSupportedException(Missing);

        public byte[] Sha3_256(byte[] data) => throw new PlatformNotSupportedException(Missing);

        public IMlKem768DecapsulationKey ImportMlKem768Seed(byte[] seed) => throw new PlatformNotSupportedException(Missing);
    }

    /// <summary>
    /// ML-KEM-768, SHA3-256 and SHAKE256 from BouncyCastle.Cryptography, already a dependency of this
    /// package on every target for qf1's X25519 (qf2 spec 5.2, .NET row: no package added, no floor
    /// raised). The same code runs on net8.0, netstandard2.0 and any OS.
    /// </summary>
    private sealed class BouncyCastlePrimitives : IXWingPrimitives
    {
        public string? Missing => null;

        public byte[] Shake256(byte[] data, int outputLength)
        {
            var d = new ShakeDigest(256);
            d.BlockUpdate(data, 0, data.Length);
            var output = new byte[outputLength];
            d.OutputFinal(output, 0, outputLength);
            return output;
        }

        public byte[] Sha3_256(byte[] data)
        {
            var d = new Sha3Digest(256);
            d.BlockUpdate(data, 0, data.Length);
            var output = new byte[32];
            d.DoFinal(output, 0);
            return output;
        }

        public IMlKem768DecapsulationKey ImportMlKem768Seed(byte[] seed) => new MlKemHandle(seed);

        // Probe by trying (qf2 spec 9.4): a seed import, an export, a decapsulation, both hashes.
        internal static IXWingPrimitives Probe()
        {
            var candidate = new BouncyCastlePrimitives();
            try
            {
                if (candidate.Sha3_256(new byte[1]).Length != 32 || candidate.Shake256(new byte[1], 96).Length != 96)
                {
                    return new UnavailablePrimitives("SHA3-256 or SHAKE256 (self-test returned the wrong length)");
                }
                using var key = candidate.ImportMlKem768Seed(new byte[64]);
                if (key.EncapsulationKey.Length != MlKemPublicKeyLength || key.Decapsulate(new byte[MlKemCiphertextLength]).Length != 32)
                {
                    return new UnavailablePrimitives("ML-KEM-768 (self-test returned the wrong length)");
                }
            }
            catch (Exception ex) when (ex is CryptographicException || ex is PlatformNotSupportedException || ex is NotSupportedException
                || ex is InvalidOperationException || ex is ArgumentException || ex is MissingMemberException || ex is TypeLoadException)
            {
                return new UnavailablePrimitives("ML-KEM-768, SHA3-256 or SHAKE256 from BouncyCastle.Cryptography (self-test failed: " + ex.GetType().Name + ")");
            }
            return candidate;
        }

        private sealed class MlKemHandle : IMlKem768DecapsulationKey
        {
            private readonly MLKemPrivateKeyParameters _priv;

            internal MlKemHandle(byte[] seed)
            {
                _priv = MLKemPrivateKeyParameters.FromSeed(MLKemParameters.ml_kem_768, seed);
                EncapsulationKey = _priv.GetPublicKeyEncoded();
            }

            public byte[] EncapsulationKey { get; }

            // A held key is shared by every read of its keyset. Each call gets its own decapsulator,
            // and the key parameters are only read, so concurrent reads need no lock.
            public byte[] Decapsulate(byte[] ciphertext)
            {
                var kem = new MLKemDecapsulator(MLKemParameters.ml_kem_768);
                kem.Init(_priv);
                var ss = new byte[32];
                kem.Decapsulate(ciphertext, 0, ciphertext.Length, ss, 0, ss.Length);
                return ss;
            }

            public void Dispose()
            {
            }
        }
    }
}
