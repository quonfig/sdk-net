using System;
using System.Reflection;
using System.Security.Cryptography;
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
/// SHA3-256 and SHAKE256 come from the BCL where the runtime has them (<see cref="Default"/>); this
/// SDK adds no package for them and raises no runtime floor (qf2 spec 9.4, decision B).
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
    /// The BCL primitives, probed once per process (qf2 spec 9.4): by trying them, never by
    /// comparing version numbers.
    /// </summary>
    internal static IXWingPrimitives Default => DefaultPrimitives.Value;

    /// <summary>A primitive set that has nothing: every qf2 value fails <c>unsupported_runtime</c>.</summary>
    internal static IXWingPrimitives Unavailable(string missing) => new UnavailablePrimitives(missing);

    /// <summary>What a runtime needs for qf2, for the <c>unsupported_runtime</c> text (spec 9.2).</summary>
    internal const string Requirement =
        ".NET 10 or later on a platform whose crypto library has ML-KEM-768, SHA3-256 and SHAKE256 " +
        "(Linux with OpenSSL 3.5 or later, or Windows with ML-KEM in CNG)";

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

    private static IXWingPrimitives Probe()
    {
#if NET8_0_OR_GREATER
        return BclPrimitives.Probe();
#else
        return new UnavailablePrimitives("ML-KEM-768, SHA3-256 and SHAKE256 (this is the netstandard2.0 build)");
#endif
    }

    private sealed class UnavailablePrimitives : IXWingPrimitives
    {
        internal UnavailablePrimitives(string missing) => Missing = missing;

        public string? Missing { get; }

        public byte[] Shake256(byte[] data, int outputLength) => throw new PlatformNotSupportedException(Missing);

        public byte[] Sha3_256(byte[] data) => throw new PlatformNotSupportedException(Missing);

        public IMlKem768DecapsulationKey ImportMlKem768Seed(byte[] seed) => throw new PlatformNotSupportedException(Missing);
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// SHA3-256 and SHAKE256 from the BCL (net8.0 has the types; the platform decides
    /// <c>IsSupported</c>), and <c>System.Security.Cryptography.MLKem</c>, which arrives in .NET 10.
    /// This assembly targets net8.0, so ML-KEM is reached by reflection on the running framework:
    /// an app on .NET 10 gets it, an app on .NET 8 or 9 gets <c>unsupported_runtime</c>. Only the
    /// <c>byte[]</c> overloads are used, so nothing span-typed crosses the reflection boundary.
    /// </summary>
    private sealed class BclPrimitives : IXWingPrimitives
    {
        private readonly object _algorithm;
        private readonly MethodInfo _importPrivateSeed;
        private readonly MethodInfo _decapsulate;
        private readonly MethodInfo _exportEncapsulationKey;

        private BclPrimitives(object algorithm, MethodInfo importPrivateSeed, MethodInfo decapsulate, MethodInfo exportEncapsulationKey)
        {
            _algorithm = algorithm;
            _importPrivateSeed = importPrivateSeed;
            _decapsulate = decapsulate;
            _exportEncapsulationKey = exportEncapsulationKey;
        }

        public string? Missing => null;

        public byte[] Shake256(byte[] data, int outputLength) => System.Security.Cryptography.Shake256.HashData(data, outputLength);

        public byte[] Sha3_256(byte[] data) => SHA3_256.HashData(data);

        public IMlKem768DecapsulationKey ImportMlKem768Seed(byte[] seed)
        {
            var key = (IDisposable)Invoke(_importPrivateSeed, null, _algorithm, seed)!;
            try
            {
                var ek = (byte[])Invoke(_exportEncapsulationKey, key)!;
                return new MlKemHandle(this, key, ek);
            }
            catch
            {
                key.Dispose();
                throw;
            }
        }

        // Keep MLKem's public members in a trimmed app, since they are reached only by reflection.
        [System.Diagnostics.CodeAnalysis.DynamicDependency(
            System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties,
            "System.Security.Cryptography.MLKem", "System.Security.Cryptography")]
        [System.Diagnostics.CodeAnalysis.DynamicDependency(
            System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties,
            "System.Security.Cryptography.MLKemAlgorithm", "System.Security.Cryptography")]
        internal static IXWingPrimitives Probe()
        {
            string? missing = null;
            void Need(string what) => missing = missing is null ? what : missing + ", " + what;

            if (!SHA3_256.IsSupported) Need("SHA3-256");
            if (!System.Security.Cryptography.Shake256.IsSupported) Need("SHAKE256");

            Type? mlKem = typeof(SHA3_256).Assembly.GetType("System.Security.Cryptography.MLKem", throwOnError: false);
            Type? algType = typeof(SHA3_256).Assembly.GetType("System.Security.Cryptography.MLKemAlgorithm", throwOnError: false);
            MethodInfo? import = null, decaps = null, export = null;
            object? alg = null;
            if (mlKem is null || algType is null)
            {
                Need("System.Security.Cryptography.MLKem (.NET 10)");
            }
            else
            {
                import = mlKem.GetMethod("ImportPrivateSeed", BindingFlags.Public | BindingFlags.Static, null, new[] { algType, typeof(byte[]) }, null);
                decaps = mlKem.GetMethod("Decapsulate", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(byte[]) }, null);
                export = mlKem.GetMethod("ExportEncapsulationKey", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                alg = algType.GetProperty("MLKem768", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                var isSupported = mlKem.GetProperty("IsSupported", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as bool?;
                if (import is null || decaps is null || export is null || alg is null || isSupported is null)
                {
                    Need("ML-KEM-768 (System.Security.Cryptography.MLKem lacks the .NET 10 members)");
                }
                else if (isSupported != true)
                {
                    Need("ML-KEM-768 in the platform crypto library (MLKem.IsSupported is false)");
                }
            }
            if (missing is not null) return new UnavailablePrimitives(missing);

            // Try every primitive once: a seed import, an export, a decapsulation, both hashes.
            var candidate = new BclPrimitives(alg!, import!, decaps!, export!);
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
                || ex is InvalidOperationException || ex is ArgumentException || ex is MemberAccessException)
            {
                return new UnavailablePrimitives("ML-KEM-768, SHA3-256 or SHAKE256 (self-test failed: " + ex.GetType().Name + ")");
            }
            return candidate;
        }

        private static object? Invoke(MethodInfo method, object? target, params object?[] args)
        {
            try
            {
                return method.Invoke(target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        private sealed class MlKemHandle : IMlKem768DecapsulationKey
        {
            private readonly BclPrimitives _owner;
            private readonly IDisposable _key;

            internal MlKemHandle(BclPrimitives owner, IDisposable key, byte[] encapsulationKey)
            {
                _owner = owner;
                _key = key;
                EncapsulationKey = encapsulationKey;
            }

            public byte[] EncapsulationKey { get; }

            // A held key is shared by every read of its keyset; the BCL does not promise that one
            // MLKem instance is safe for concurrent use, so serialize (decapsulation takes microseconds).
            public byte[] Decapsulate(byte[] ciphertext)
            {
                lock (_key)
                {
                    return (byte[])Invoke(_owner._decapsulate, _key, ciphertext)!;
                }
            }

            public void Dispose()
            {
                lock (_key)
                {
                    _key.Dispose();
                }
            }
        }
    }
#endif
}
