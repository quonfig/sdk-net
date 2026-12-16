using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Quonfig.Sdk.Crypto;

/// <summary>A parsed qf2 value (qf2 spec 3.5). Holds only public data.</summary>
internal sealed class Qf2Ciphertext
{
    internal Qf2Ciphertext(string keyset, string fingerprint, byte[] aad, byte[] kemCiphertext, byte[] sealedBytes)
    {
        Keyset = keyset;
        Fingerprint = fingerprint;
        Aad = aad;
        KemCiphertext = kemCiphertext;
        Sealed = sealedBytes;
    }

    internal string Keyset { get; }

    internal string Fingerprint { get; }

    /// <summary><c>qf2:&lt;KEYSET&gt;:&lt;FINGERPRINT&gt;:</c> as ASCII bytes (spec 5.4).</summary>
    internal byte[] Aad { get; }

    /// <summary>CT, the 1120-byte X-Wing ciphertext as transmitted (ct_M || ct_X).</summary>
    internal byte[] KemCiphertext { get; }

    /// <summary>C || T.</summary>
    internal byte[] Sealed { get; }
}

/// <summary>
/// The qf2 secret format, read side (<c>project/plans/secrets-qf2-spec.md</c>, a delta on the qf1
/// spec): the X25519 key agreement of qf1 replaced by the X-Wing KEM (<see cref="XWing"/>), then
/// the same HKDF-SHA256, AES-256-GCM, header AAD and strict UTF-8 as qf1, shared with
/// <see cref="Qf1"/>. Keys are looked up by keyset, format and fingerprint; never trial decryption,
/// and never a key of the other format.
/// </summary>
internal static class Qf2
{
    internal const string Version = "qf2";
    internal const string PrivateKeyPrefix = "qf2-priv-";
    internal const int MinPayloadLength = XWing.CiphertextLength + Aes256Gcm.TagBytes;

    // ASCII "quonfig.com/qf2/X-Wing" (spec 5.1).
    internal static readonly byte[] HkdfInfo = Encoding.ASCII.GetBytes("quonfig.com/qf2/X-Wing");

    /// <summary>
    /// qf2 spec 3.5: steps 1 to 4 are qf1's with <c>qf2:</c>; then the payload is at least 1136
    /// bytes and ct_X (payload byte 1119) has its top bit clear. ct_M is not inspected.
    /// </summary>
    internal static Qf2Ciphertext? Parse(string value, out Qf1Error? error)
    {
        if (!Qf1.TryParseHeader(value, Version, out var keyset, out var fp, out var payload, out error)) return null;
        if (payload.Length < MinPayloadLength)
        {
            error = new Qf1Error(Qf1Error.Malformed,
                string.Format(CultureInfo.InvariantCulture, "payload is {0} bytes, want at least {1}", payload.Length, MinPayloadLength), Version);
            return null;
        }
        if ((payload[XWing.CiphertextLength - 1] & 0x80) != 0)
        {
            error = new Qf1Error(Qf1Error.Malformed, "X25519 part of the KEM ciphertext has its top bit set", Version);
            return null;
        }

        var kem = new byte[XWing.CiphertextLength];
        Buffer.BlockCopy(payload, 0, kem, 0, kem.Length);
        var sealedBytes = new byte[payload.Length - kem.Length];
        Buffer.BlockCopy(payload, kem.Length, sealedBytes, 0, sealedBytes.Length);
        byte[] aad = Encoding.ASCII.GetBytes(Version + ":" + keyset + ":" + fp + ":");
        return new Qf2Ciphertext(keyset, fp, aad, kem, sealedBytes);
    }

    /// <summary>
    /// <c>qf2-priv-</c> + 43 canonical base64url characters -> the 32-byte X-Wing seed (spec 6.1).
    /// Null when the entry is invalid (<c>invalid_key_entry</c>). Any 32 bytes are a valid seed.
    /// Checks form only, so it runs on every runtime.
    /// </summary>
    internal static byte[]? ParsePrivateKeyEntry(string entry) =>
        Qf1.ParseSeedEntry(entry, PrivateKeyPrefix);

    /// <summary>salt = CT || pub (2336 bytes), PRK = Extract(salt, ss), OKM = Expand(PRK, INFO, 44) (spec 5.3).</summary>
    internal static byte[] DeriveOkm(byte[] shared, byte[] kemCiphertext, byte[] recipientPublic) =>
        Qf1.DeriveOkm(shared, kemCiphertext, recipientPublic, HkdfInfo);

    /// <summary>The <c>unsupported_runtime</c> failure for a qf2 value (spec 9.2): names the keyset and
    /// fingerprint, what is missing, the version that has it, and the running version.</summary>
    internal static Qf1Error UnsupportedRuntime(string keyset, string fingerprint, string missing) =>
        new(Qf1Error.UnsupportedRuntime,
            "value is encrypted to " + Qf1.ShowName(keyset) + " fingerprint " + fingerprint +
            " with a post-quantum key; this needs " + XWing.Requirement + " (running " +
            RuntimeInformation.FrameworkDescription + "; missing: " + missing + ")",
            Version);

    /// <summary>
    /// qf2 spec 8 steps 4 to 7 for a parsed value and its keyset: look up the fingerprint among the
    /// keyset's qf2 keys only, decapsulate, HKDF, AES-256-GCM, strict UTF-8.
    /// </summary>
    internal static string? Open(Qf2Ciphertext ct, HeldKeyset keyset, IXWingPrimitives xwing, out Qf1Error? error)
    {
        error = null;
        string shown = Qf1.ShowName(ct.Keyset);
        if (!keyset.Qf2.TryGetValue(ct.Fingerprint, out var held))
        {
            error = Qf1.KeyNotHeld(Version, ct.Keyset, ct.Fingerprint, keyset);
            return null;
        }

        byte[]? shared = XWing.Decapsulate(xwing, held, ct.KemCiphertext, out var ssM, out var ssX);
        Array.Clear(ssM, 0, ssM.Length);
        if (ssX is not null) Array.Clear(ssX, 0, ssX.Length);
        if (shared is null)
        {
            error = new Qf1Error(Qf1Error.InvalidEphemeralKey,
                "X25519 shared secret for " + shown + " fingerprint " + ct.Fingerprint + " is all zero", Version);
            return null;
        }

        byte[] okm = DeriveOkm(shared, ct.KemCiphertext, held.PublicKey);
        Array.Clear(shared, 0, shared.Length);
        return Qf1.OpenSealed(Version, okm, ct.Aad, ct.Sealed, ct.Keyset, ct.Fingerprint, out error);
    }
}
