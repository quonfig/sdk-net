#if NET8_0_OR_GREATER
using System;
using System.Reflection;
using System.Security.Cryptography;
using Quonfig.Sdk.Crypto;

namespace Quonfig.Sdk.Tests.Crypto;

/// <summary>
/// TEST ONLY. An independent second implementation of ML-KEM-768, SHA3-256 and SHAKE256, from the
/// BCL: SHA3/SHAKE from net8.0 (the platform decides <c>IsSupported</c>) and
/// <c>System.Security.Cryptography.MLKem</c>, which arrives in .NET 10 and is reached here by
/// reflection because the tests build for net8.0. The SDK uses BouncyCastle (<see cref="XWing.Default"/>);
/// this set cross-checks the vectors where the runtime has a platform ML-KEM (the CI xwing job:
/// .NET 10 on OpenSSL 3.5). <see cref="Probe"/> returns null when this runtime lacks it.
/// </summary>
internal sealed class BclXWingPrimitives : IXWingPrimitives
{
    private readonly object _algorithm;
    private readonly MethodInfo _importPrivateSeed;
    private readonly MethodInfo _decapsulate;
    private readonly MethodInfo _exportEncapsulationKey;

    private BclXWingPrimitives(object algorithm, MethodInfo importPrivateSeed, MethodInfo decapsulate, MethodInfo exportEncapsulationKey)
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

    /// <summary>This runtime's BCL primitives, or null with <paramref name="missing"/> set.</summary>
    internal static IXWingPrimitives? Probe(out string? missing)
    {
        var p = ProbeCore();
        missing = p.Missing;
        return missing is null ? p : null;
    }

    private static IXWingPrimitives ProbeCore()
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
        if (missing is not null) return XWing.Unavailable(missing);

        // Try every primitive once: a seed import, an export, a decapsulation, both hashes.
        var candidate = new BclXWingPrimitives(alg!, import!, decaps!, export!);
        try
        {
            if (candidate.Sha3_256(new byte[1]).Length != 32 || candidate.Shake256(new byte[1], 96).Length != 96)
            {
                return XWing.Unavailable("SHA3-256 or SHAKE256 (self-test returned the wrong length)");
            }
            using var key = candidate.ImportMlKem768Seed(new byte[64]);
            if (key.EncapsulationKey.Length != XWing.MlKemPublicKeyLength || key.Decapsulate(new byte[XWing.MlKemCiphertextLength]).Length != 32)
            {
                return XWing.Unavailable("ML-KEM-768 (self-test returned the wrong length)");
            }
        }
        catch (Exception ex) when (ex is CryptographicException || ex is PlatformNotSupportedException || ex is NotSupportedException
            || ex is InvalidOperationException || ex is ArgumentException || ex is MemberAccessException)
        {
            return XWing.Unavailable("ML-KEM-768, SHA3-256 or SHAKE256 (self-test failed: " + ex.GetType().Name + ")");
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
        private readonly BclXWingPrimitives _owner;
        private readonly IDisposable _key;

        internal MlKemHandle(BclXWingPrimitives owner, IDisposable key, byte[] encapsulationKey)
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
