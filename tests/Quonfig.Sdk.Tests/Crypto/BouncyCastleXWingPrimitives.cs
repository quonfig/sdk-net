using System;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Kems;
using Org.BouncyCastle.Crypto.Parameters;
using Quonfig.Sdk.Crypto;

namespace Quonfig.Sdk.Tests.Crypto;

/// <summary>
/// TEST ONLY. ML-KEM-768, SHA3-256 and SHAKE256 from BouncyCastle (already a test-time dependency
/// through Quonfig.Sdk), so the qf2 composition (X-Wing combiner, HKDF, lookup, error classes) is
/// checked against the vectors on every CI runner, macOS and .NET Framework included. The SDK
/// itself never uses this: it uses the BCL primitives (<see cref="XWing.Default"/>) and fails
/// <c>unsupported_runtime</c> where the runtime has none.
/// </summary>
internal sealed class BouncyCastleXWingPrimitives : IXWingPrimitives
{
    internal static readonly BouncyCastleXWingPrimitives Instance = new();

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

    private sealed class MlKemHandle : IMlKem768DecapsulationKey
    {
        private readonly MLKemPrivateKeyParameters _priv;

        internal MlKemHandle(byte[] seed)
        {
            _priv = MLKemPrivateKeyParameters.FromSeed(MLKemParameters.ml_kem_768, seed);
            EncapsulationKey = _priv.GetPublicKeyEncoded();
        }

        public byte[] EncapsulationKey { get; }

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
