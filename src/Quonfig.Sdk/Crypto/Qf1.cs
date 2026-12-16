using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Parameters;

namespace Quonfig.Sdk.Crypto;

/// <summary>
/// A qf1 or qf2 reader failure (spec <c>project/plans/secrets-qf1-spec.md</c> section 9; qf2 spec
/// section 9 adds <c>unsupported_runtime</c>). <see cref="Class"/> is the normative class name;
/// <see cref="Message"/> is <c>&lt;version&gt; &lt;class&gt;: &lt;detail&gt;</c>, where the version is
/// the format of the value being read (<c>qf2</c> for a <c>qf2:</c> value, else <c>qf1</c>). The
/// detail names keysets and fingerprints only: never key material, env values, payload or plaintext.
/// </summary>
internal sealed class Qf1Error
{
    internal const string Malformed = "malformed";
    internal const string UnsupportedVersion = "unsupported_version";
    internal const string InvalidKeysetName = "invalid_keyset_name";
    internal const string KeysetMissing = "keyset_missing";
    internal const string KeysetInvalid = "keyset_invalid";
    internal const string KeyNotHeld = "key_not_held";
    internal const string InvalidEphemeralKey = "invalid_ephemeral_key";
    internal const string DecryptFailed = "decrypt_failed";
    internal const string InvalidKeyEntry = "invalid_key_entry";
    internal const string UnsupportedRuntime = "unsupported_runtime";

    internal Qf1Error(string errorClass, string detail, string version = "qf1")
    {
        Class = errorClass;
        Detail = detail;
        Version = version;
    }

    internal string Class { get; }

    internal string Detail { get; }

    /// <summary><c>qf1</c> or <c>qf2</c>: the format of the value whose read failed.</summary>
    internal string Version { get; }

    internal string Message => Version + " " + Class + ": " + Detail;

    /// <summary>The same failure, reported for a value of <paramref name="version"/>. Keyset errors
    /// are found before the value's format matters, so the reader stamps them.</summary>
    internal Qf1Error InVersion(string version) =>
        string.Equals(version, Version, StringComparison.Ordinal) ? this : new Qf1Error(Class, Detail, version);
}

/// <summary>A parsed qf1 value (spec 3.5). Holds only public data.</summary>
internal sealed class Qf1Ciphertext
{
    internal Qf1Ciphertext(string keyset, string fingerprint, byte[] aad, byte[] ephemeral, byte[] sealedBytes)
    {
        Keyset = keyset;
        Fingerprint = fingerprint;
        Aad = aad;
        Ephemeral = ephemeral;
        Sealed = sealedBytes;
    }

    internal string Keyset { get; }

    internal string Fingerprint { get; }

    /// <summary><c>qf1:&lt;KEYSET&gt;:&lt;FINGERPRINT&gt;:</c> as ASCII bytes (spec 5.4).</summary>
    internal byte[] Aad { get; }

    /// <summary>E, the 32 ephemeral public key bytes as transmitted.</summary>
    internal byte[] Ephemeral { get; }

    /// <summary>C || T.</summary>
    internal byte[] Sealed { get; }
}

/// <summary>
/// A keyset env var entry skipped because it is a private key of a later qf version (qf2 spec 6.2
/// step 4: <c>qf3</c> and up): its 1-based position among the non-empty entries and its version
/// prefix (<c>qf3</c>). Never its body.
/// </summary>
internal readonly struct Qf1SkippedEntry
{
    internal Qf1SkippedEntry(int position, string version)
    {
        Position = position;
        Version = version;
    }

    internal int Position { get; }

    internal string Version { get; }
}

/// <summary>One private key held in a keyset env var, with the public key derived from it.</summary>
internal sealed class Qf1HeldKey
{
    internal Qf1HeldKey(X25519PrivateKeyParameters privateKey, byte[] publicKey)
    {
        PrivateKey = privateKey;
        PublicKey = publicKey;
    }

    internal X25519PrivateKeyParameters PrivateKey { get; }

    internal byte[] PublicKey { get; }
}

/// <summary>
/// The parsed keyset env var (qf2 spec 6.2): fingerprint -> key for each format, kept apart because
/// lookup is by keyset, format and fingerprint. A <c>qf2-priv-</c> entry on a runtime without
/// X-Wing is counted in <see cref="Qf2HeldNotUsable"/> and is in neither map.
/// </summary>
internal sealed class HeldKeyset
{
    internal HeldKeyset(IReadOnlyDictionary<string, Qf1HeldKey> qf1, IReadOnlyDictionary<string, XWingKey> qf2, int qf2HeldNotUsable)
    {
        Qf1 = qf1;
        Qf2 = qf2;
        Qf2HeldNotUsable = qf2HeldNotUsable;
    }

    internal IReadOnlyDictionary<string, Qf1HeldKey> Qf1 { get; }

    internal IReadOnlyDictionary<string, XWingKey> Qf2 { get; }

    internal int Qf2HeldNotUsable { get; }

    /// <summary>The fingerprints of every usable key, both formats.</summary>
    internal IEnumerable<string> Fingerprints
    {
        get
        {
            foreach (var fp in Qf1.Keys) yield return fp;
            foreach (var fp in Qf2.Keys) yield return fp;
        }
    }
}

/// <summary>
/// The qf1 secret format, read side (spec <c>project/plans/secrets-qf1-spec.md</c>): X25519
/// (BouncyCastle on every target, since the BCL has none), HKDF-SHA256 written out from HMAC per
/// RFC 5869, AES-256-GCM with the header as AAD. Keys are looked up by (keyset name, fingerprint);
/// there is no trial decryption. The keyset env var parse, base64url, HKDF, AES-GCM open, UTF-8
/// decode and error text here are shared with <see cref="Qf2"/>.
/// </summary>
internal static class Qf1
{
    internal const string PrivateKeyPrefix = "qf1-priv-";
    internal const int KeyLength = 32;
    internal const int MinPayloadLength = KeyLength + Aes256Gcm.TagBytes;
    internal const int OkmLength = 44;
    internal const string KeysetNamePattern = "^QUONFIG_KEYSET(_[A-Z0-9]+)*$";

    // ASCII "quonfig.com/qf1/X25519" (spec 5.1).
    internal static readonly byte[] HkdfInfo = Encoding.ASCII.GetBytes("quonfig.com/qf1/X25519");

    // Keyset names longer than this are shown truncated with "..." in error text (spec 9.2).
    internal const int MaxShownNameLength = 64;

    private const string KeysetNamePrefix = "QUONFIG_KEYSET";

    // Only these four are stripped around an env entry (spec 6.2). Never String.Trim() with no
    // arguments: it also strips VT, FF, NBSP, U+2028 and the rest of Unicode whitespace.
    private static readonly char[] EnvStripChars = { ' ', '\t', '\r', '\n' };

    // Strict UTF-8: throws on any invalid sequence (overlong forms, encoded surrogates) instead of
    // substituting U+FFFD. GetString never strips a leading BOM, so U+FEFF survives (spec 3.3).
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private const string Base64UrlAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

    /// <summary>
    /// Full-string match of <c>^QUONFIG_KEYSET(_[A-Z0-9]+)*$</c> (spec 2), as plain character
    /// checks: linear in the input, ASCII only, and no line-anchor or regex-timeout pitfalls.
    /// </summary>
    internal static bool IsValidKeysetName(string name)
    {
        if (!name.StartsWith(KeysetNamePrefix, StringComparison.Ordinal)) return false;
        int i = KeysetNamePrefix.Length;
        while (i < name.Length)
        {
            if (name[i] != '_') return false;
            int start = ++i;
            while (i < name.Length && IsUpperOrDigit(name[i])) i++;
            if (i == start) return false;
        }
        return true;
    }

    // ^[0-9a-f]{8}$, full string.
    private static bool IsFingerprint(string s)
    {
        if (s.Length != 8) return false;
        foreach (char c in s)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
        }
        return true;
    }

    // ^qf[1-9][0-9]*: at the start of the value (spec 3.5 step 1).
    private static bool StartsWithOtherVersion(string s)
    {
        if (s.Length < 4 || s[0] != 'q' || s[1] != 'f' || s[2] < '1' || s[2] > '9') return false;
        int i = 3;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
        return i < s.Length && s[i] == ':';
    }

    private static bool IsUpperOrDigit(char c) => (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');

    /// <summary>
    /// Full-string match of <c>^(qf([3-9]|[1-9][0-9]+))-priv-[A-Za-z0-9_-]+$</c> (qf2 spec 6.2 step
    /// 4): a private key of a later qf version. Returns the version prefix (<c>qf3</c>) or null.
    /// Plain character checks, linear in the input. qf0, qf1, qf2 (both read here), a leading zero,
    /// upper case, a public entry, an empty body or any other character is not a future entry.
    /// </summary>
    internal static string? FutureVersionOf(string entry)
    {
        if (entry.Length < 3 || entry[0] != 'q' || entry[1] != 'f' || entry[2] < '1' || entry[2] > '9') return null;
        int i = 3;
        while (i < entry.Length && entry[i] >= '0' && entry[i] <= '9') i++;
        if (i == 3 && (entry[2] == '1' || entry[2] == '2')) return null; // qf1 and qf2 are read, not skipped
        const string PrivMarker = "-priv-";
        if (string.CompareOrdinal(entry, i, PrivMarker, 0, PrivMarker.Length) != 0) return null;
        int body = i + PrivMarker.Length;
        if (body >= entry.Length) return null;
        for (int j = body; j < entry.Length; j++)
        {
            char c = entry[j];
            bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
            if (!ok) return null;
        }
        return entry.Substring(0, i);
    }

    /// <summary>
    /// The one warning for a keyset parse that skipped future-version entries. Names the keyset
    /// (shown per spec 9.2), the positions and the versions only.
    /// </summary>
    internal static string SkippedEntriesWarning(string name, IReadOnlyList<Qf1SkippedEntry> skipped)
    {
        var where = new StringBuilder();
        for (int i = 0; i < skipped.Count; i++)
        {
            if (i > 0) where.Append(", ");
            where.Append("entry ").Append(skipped[i].Position.ToString(CultureInfo.InvariantCulture))
                .Append(" (").Append(skipped[i].Version).Append(')');
        }
        bool one = skipped.Count == 1;
        return "quonfig: " + ShowName(name) + " " + where + (one ? " is a private key" : " are private keys") +
            " of a newer secret format than this SDK version reads; " + (one ? "it is" : "they are") + " ignored";
    }

    /// <summary>
    /// A VALID keyset name as error text shows it: at most 64 characters, then <c>...</c>
    /// (spec 9.2). Every message that names a keyset goes through this. An invalid name is never
    /// shown at all.
    /// </summary>
    internal static string ShowName(string name)
    {
        if (name.Length <= MaxShownNameLength) return name;
#if NET8_0_OR_GREATER
        return string.Concat(name.AsSpan(0, MaxShownNameLength), "...");
#else
        return name.Substring(0, MaxShownNameLength) + "...";
#endif
    }

    /// <summary>
    /// Spec 3.5 steps 1 to 4, shared by qf1 and qf2 (<paramref name="version"/>): the version
    /// prefix, four fields, the keyset name, the fingerprint and canonical base64url. A value of any
    /// other qf version is <c>unsupported_version</c>; the first failing step decides the class.
    /// </summary>
    internal static bool TryParseHeader(string value, string version, out string keyset, out string fingerprint, out byte[] payload, out Qf1Error? error)
    {
        keyset = fingerprint = string.Empty;
        payload = Array.Empty<byte>();
        error = null;
        if (!value.StartsWith(version + ":", StringComparison.Ordinal))
        {
            error = StartsWithOtherVersion(value)
                ? new Qf1Error(Qf1Error.UnsupportedVersion, "value uses an unsupported qf version; this SDK reads qf1 and qf2", version)
                : new Qf1Error(Qf1Error.Malformed, "value is not a " + version + " string", version);
            return false;
        }

        // string.Split(char) keeps empty fields, trailing ones included.
        string[] fields = value.Split(':');
        if (fields.Length != 4)
        {
            error = new Qf1Error(Qf1Error.Malformed,
                string.Format(CultureInfo.InvariantCulture, "value has {0} colon-separated fields, want 4", fields.Length), version);
            return false;
        }

        if (!IsValidKeysetName(fields[1]))
        {
            // Never echo the field: a writer may have pasted anything there, a private key
            // entry included, and this text reaches logs.
            error = new Qf1Error(Qf1Error.InvalidKeysetName,
                string.Format(CultureInfo.InvariantCulture,
                    "the keyset field ({0} characters) is not a valid keyset name; it must match {1}",
                    fields[1].Length, KeysetNamePattern), version);
            return false;
        }
        if (!IsFingerprint(fields[2]))
        {
            error = new Qf1Error(Qf1Error.Malformed, "fingerprint field is not 8 lowercase hex characters", version);
            return false;
        }
        if (!TryDecodeBase64Url(fields[3], out payload))
        {
            error = new Qf1Error(Qf1Error.Malformed, "payload is not canonical unpadded base64url", version);
            return false;
        }
        keyset = fields[1];
        fingerprint = fields[2];
        return true;
    }

    /// <summary>Spec 3.5, in order; the first failing step decides the class. Reads no environment.</summary>
    internal static Qf1Ciphertext? Parse(string value, out Qf1Error? error)
    {
        if (!TryParseHeader(value, "qf1", out var keyset, out var fp, out var payload, out error)) return null;
        if (payload.Length < MinPayloadLength)
        {
            error = new Qf1Error(Qf1Error.Malformed,
                string.Format(CultureInfo.InvariantCulture, "payload is {0} bytes, want at least {1}", payload.Length, MinPayloadLength));
            return null;
        }
        if ((payload[KeyLength - 1] & 0x80) != 0)
        {
            error = new Qf1Error(Qf1Error.Malformed, "ephemeral key has its top bit set");
            return null;
        }

        var ephemeral = new byte[KeyLength];
        Buffer.BlockCopy(payload, 0, ephemeral, 0, KeyLength);
        var sealedBytes = new byte[payload.Length - KeyLength];
        Buffer.BlockCopy(payload, KeyLength, sealedBytes, 0, sealedBytes.Length);
        byte[] aad = Encoding.ASCII.GetBytes("qf1:" + keyset + ":" + fp + ":");
        return new Qf1Ciphertext(keyset, fp, aad, ephemeral, sealedBytes);
    }

    /// <summary>
    /// <c>qf1-priv-</c> + 43 canonical base64url characters -> the raw, unclamped 32-byte X25519
    /// scalar (spec 6.1). Null when the entry is invalid (<c>invalid_key_entry</c>).
    /// </summary>
    internal static byte[]? ParsePrivateKeyEntry(string entry) => ParseSeedEntry(entry, PrivateKeyPrefix);

    /// <summary><paramref name="prefix"/> + exactly 43 canonical base64url characters -> 32 bytes, else
    /// null. The private entry form of both qf1 and qf2 (spec 6.1).</summary>
    internal static byte[]? ParseSeedEntry(string entry, string prefix)
    {
        if (!entry.StartsWith(prefix, StringComparison.Ordinal)) return null;
        string body = entry.Substring(prefix.Length);
        if (body.Length != 43) return null;
        if (!TryDecodeBase64Url(body, out var raw) || raw.Length != KeyLength) return null;
        return raw;
    }

    /// <summary>
    /// Parses the value of the keyset env var <paramref name="name"/> (qf1 spec 6.2, step 4 as
    /// replaced by qf2 spec 6.2). A null <paramref name="value"/> means unset. Returns the held keys
    /// of both formats, or null with <paramref name="error"/> set (<c>keyset_missing</c> or
    /// <c>keyset_invalid</c>).
    /// </summary>
    /// <remarks>
    /// <paramref name="deriveKey"/> turns a raw qf1 private scalar into a held key; null uses
    /// <see cref="DeriveHeldKey"/> (BouncyCastle X25519). Tests substitute it to simulate a runtime
    /// that refuses X25519. qf2 seeds are expanded with <see cref="XWing.Default"/>; the overload
    /// below takes the primitives. When they cannot perform X-Wing, a well-formed <c>qf2-priv-</c>
    /// entry is held, not usable: counted, left out of the collision check, and not warned about.
    /// </remarks>
    internal static HeldKeyset? ParseKeyset(
        string name, string? value, out Qf1Error? error, Func<byte[], Qf1HeldKey>? deriveKey = null) =>
        ParseKeyset(name, value, out error, out _, deriveKey);

    /// <summary>
    /// As <see cref="ParseKeyset(string, string?, out Qf1Error?, Func{byte[], Qf1HeldKey}?)"/>, and
    /// also reports the future-version private entries it skipped (spec 6.2 step 4). A keyset of
    /// only future entries parses to zero keys with no error, so a value on it is
    /// <c>key_not_held</c>. <paramref name="xwing"/> expands qf2 seeds; null uses
    /// <see cref="XWing.Default"/>.
    /// </summary>
    internal static HeldKeyset? ParseKeyset(
        string name, string? value, out Qf1Error? error, out IReadOnlyList<Qf1SkippedEntry> skipped,
        Func<byte[], Qf1HeldKey>? deriveKey = null, IXWingPrimitives? xwing = null)
    {
        error = null;
        skipped = Array.Empty<Qf1SkippedEntry>();
        string shown = ShowName(name);
        if (value is null)
        {
            error = new Qf1Error(Qf1Error.KeysetMissing, "this runtime has no " + shown);
            return null;
        }

        var entries = new List<string>();
        foreach (var piece in value.Split(','))
        {
            string stripped = piece.Trim(EnvStripChars);
            if (stripped.Length > 0) entries.Add(stripped);
        }
        if (entries.Count == 0)
        {
            error = new Qf1Error(Qf1Error.KeysetMissing, shown + " is set but holds no keys");
            return null;
        }

        xwing ??= XWing.Default;
        var qf1Keys = new Dictionary<string, Qf1HeldKey>(StringComparer.Ordinal);
        var qf2Keys = new Dictionary<string, XWingKey>(StringComparer.Ordinal);
        int heldNotUsable = 0;
        List<Qf1SkippedEntry>? skippedList = null;
        for (int i = 0; i < entries.Count; i++)
        {
            string entry = entries[i];
            string? future = FutureVersionOf(entry);
            if (future is not null)
            {
                // A later version's private key: skipped, not parsed, not counted (spec 6.2 step 4).
                (skippedList ??= new List<Qf1SkippedEntry>()).Add(new Qf1SkippedEntry(i + 1, future));
                continue;
            }

            bool isQf2 = entry.StartsWith(Qf2.PrivateKeyPrefix, StringComparison.Ordinal);
            byte[]? raw = isQf2 ? Qf2.ParsePrivateKeyEntry(entry) : ParsePrivateKeyEntry(entry);
            if (raw is null)
            {
                // Position only (1-based, over the non-empty pieces), never content (spec 9.2).
                error = new Qf1Error(Qf1Error.KeysetInvalid,
                    string.Format(CultureInfo.InvariantCulture,
                        isQf2 ? "{0} entry {1} is not a valid qf2 private key" : "{0} entry {1} is not a qf1 or qf2 private key",
                        shown, i + 1));
                return null;
            }

            byte[] pub;
            string fp;
            if (isQf2)
            {
                if (xwing.Missing is not null)
                {
                    // Held, not usable (qf2 spec 6.2): its public key cannot be derived here.
                    Array.Clear(raw, 0, raw.Length);
                    heldNotUsable++;
                    continue;
                }
                XWingKey key;
                try
                {
                    key = XWing.Expand(xwing, raw);
                }
                finally
                {
                    Array.Clear(raw, 0, raw.Length);
                }
                pub = key.PublicKey;
                fp = Fingerprint(pub);
                if (qf2Keys.TryGetValue(fp, out var existing2) && BytesEqual(existing2.PublicKey, pub))
                {
                    key.Dispose(); // the same seed listed twice collapses (spec 4)
                    continue;
                }
                if (qf2Keys.ContainsKey(fp) || qf1Keys.ContainsKey(fp))
                {
                    key.Dispose();
                    error = Collision(shown, fp);
                    return null;
                }
                qf2Keys[fp] = key;
                continue;
            }

            Qf1HeldKey derived;
            try
            {
                derived = (deriveKey ?? DeriveHeldKey)(raw);
            }
            finally
            {
                Array.Clear(raw, 0, raw.Length);
            }
            pub = derived.PublicKey;
            fp = Fingerprint(pub);
            if (qf1Keys.TryGetValue(fp, out var existing))
            {
                // The same public key (identical or clamp-equivalent entries) collapses; two
                // different keys with one fingerprint make the whole keyset invalid (spec 4).
                if (BytesEqual(existing.PublicKey, pub)) continue;
                error = Collision(shown, fp);
                return null;
            }
            if (qf2Keys.ContainsKey(fp))
            {
                // A qf1 and a qf2 key with one fingerprint are a collision too (qf2 spec 4).
                error = Collision(shown, fp);
                return null;
            }
            qf1Keys[fp] = derived;
        }
        if (skippedList is not null) skipped = skippedList;
        return new HeldKeyset(qf1Keys, qf2Keys, heldNotUsable);
    }

    private static Qf1Error Collision(string shown, string fp) =>
        new(Qf1Error.KeysetInvalid, shown + " holds two different keys with fingerprint " + fp);

    /// <summary>The private scalar as a BouncyCastle X25519 key, with its derived public key.</summary>
    internal static Qf1HeldKey DeriveHeldKey(byte[] raw)
    {
        var priv = new X25519PrivateKeyParameters(raw);
        return new Qf1HeldKey(priv, priv.GeneratePublicKey().GetEncoded());
    }

    /// <summary>lowercase-hex(SHA-256(pub)[0:4]) (spec 4).</summary>
    internal static string Fingerprint(byte[] publicKey)
    {
#if NET8_0_OR_GREATER
        byte[] sum = SHA256.HashData(publicKey);
#else
        byte[] sum;
        using (var sha = SHA256.Create())
        {
            sum = sha.ComputeHash(publicKey);
        }
#endif
        var sb = new StringBuilder(8);
        for (int i = 0; i < 4; i++) sb.Append(sum[i].ToString("x2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    /// <summary>
    /// X25519(priv, u) (RFC 7748, spec 5.2). Null when the result is all zero: BouncyCastle refuses
    /// a small-order input with <c>InvalidOperationException: X25519 agreement failed</c>, which IS
    /// the all-zero failure; the output is also checked for libraries that return zeros. Any other
    /// library error propagates as the bug it is.
    /// </summary>
    internal static byte[]? SharedSecret(X25519PrivateKeyParameters privateKey, byte[] u)
    {
        var agreement = new X25519Agreement();
        agreement.Init(privateKey);
        var shared = new byte[agreement.AgreementSize];
        try
        {
            agreement.CalculateAgreement(new X25519PublicKeyParameters(u), shared, 0);
        }
        catch (InvalidOperationException ex) when (string.Equals(ex.Message, "X25519 agreement failed", StringComparison.Ordinal))
        {
            return null;
        }
        return IsAllZero(shared) ? null : shared;
    }

    /// <summary>RFC 5869 Extract: HMAC-SHA256(key = salt, msg = ikm).</summary>
    internal static byte[] HkdfExtract(byte[] salt, byte[] ikm) => HmacSha256(salt, ikm);

    /// <summary>RFC 5869 Expand: T(i) = HMAC(PRK, T(i-1) || info || i), OKM = first L bytes.</summary>
    internal static byte[] HkdfExpand(byte[] prk, byte[] info, int length)
    {
        var okm = new byte[length];
        var t = Array.Empty<byte>();
        int written = 0;
        for (int i = 1; written < length; i++)
        {
            var msg = new byte[t.Length + info.Length + 1];
            Buffer.BlockCopy(t, 0, msg, 0, t.Length);
            Buffer.BlockCopy(info, 0, msg, t.Length, info.Length);
            msg[msg.Length - 1] = (byte)i;
            t = HmacSha256(prk, msg);
            int n = Math.Min(t.Length, length - written);
            Buffer.BlockCopy(t, 0, okm, written, n);
            written += n;
        }
        return okm;
    }

    /// <summary>salt = E || pub_r, PRK = Extract(salt, S), OKM = Expand(PRK, INFO, 44) (spec 5.3).</summary>
    internal static byte[] DeriveOkm(byte[] shared, byte[] ephemeral, byte[] recipientPublic) =>
        DeriveOkm(shared, ephemeral, recipientPublic, HkdfInfo);

    /// <summary>salt = <paramref name="ephemeral"/> || pub_r, PRK = Extract(salt, shared), OKM =
    /// Expand(PRK, <paramref name="info"/>, 44): qf1 5.3, and qf2 5.3 with the X-Wing ciphertext.</summary>
    internal static byte[] DeriveOkm(byte[] shared, byte[] ephemeral, byte[] recipientPublic, byte[] info)
    {
        var salt = new byte[ephemeral.Length + recipientPublic.Length];
        Buffer.BlockCopy(ephemeral, 0, salt, 0, ephemeral.Length);
        Buffer.BlockCopy(recipientPublic, 0, salt, ephemeral.Length, recipientPublic.Length);
        byte[] prk = HkdfExtract(salt, shared);
        byte[] okm = HkdfExpand(prk, info, OkmLength);
        Array.Clear(prk, 0, prk.Length);
        return okm;
    }

    /// <summary>
    /// Spec 8 steps 3 to 7 for a parsed value and its keyset: look up the fingerprint among the
    /// qf1 keys only, X25519, HKDF, AES-256-GCM, strict UTF-8.
    /// </summary>
    internal static string? Open(Qf1Ciphertext ct, HeldKeyset keyset, out Qf1Error? error)
    {
        error = null;
        string shown = ShowName(ct.Keyset);
        if (!keyset.Qf1.TryGetValue(ct.Fingerprint, out var held))
        {
            // A fingerprint naming a qf2 key is not tried either (qf2 spec 8 step 4).
            error = KeyNotHeld("qf1", ct.Keyset, ct.Fingerprint, keyset);
            return null;
        }

        byte[]? shared = SharedSecret(held.PrivateKey, ct.Ephemeral);
        if (shared is null)
        {
            error = new Qf1Error(Qf1Error.InvalidEphemeralKey,
                "X25519 shared secret for " + shown + " fingerprint " + ct.Fingerprint + " is all zero");
            return null;
        }

        byte[] okm = DeriveOkm(shared, ct.Ephemeral, held.PublicKey);
        Array.Clear(shared, 0, shared.Length);
        return OpenSealed("qf1", okm, ct.Aad, ct.Sealed, ct.Keyset, ct.Fingerprint, out error);
    }

    /// <summary>
    /// <c>key_not_held</c>: lists the fingerprints held under the keyset (spec 9.2). When the keyset
    /// holds any qf2 entry each fingerprint is marked with its format, and a held-not-usable qf2
    /// entry is counted.
    /// </summary>
    internal static Qf1Error KeyNotHeld(string version, string keysetName, string fingerprint, HeldKeyset keyset)
    {
        string shown = ShowName(keysetName);
        bool mark = keyset.Qf2.Count > 0 || keyset.Qf2HeldNotUsable > 0;
        var held = new List<string>();
        foreach (var fp in keyset.Qf1.Keys) held.Add(mark ? fp + " (qf1)" : fp);
        foreach (var fp in keyset.Qf2.Keys) held.Add(fp + " (qf2)");
        held.Sort(StringComparer.Ordinal);
        string detail = "value is encrypted to " + shown + " fingerprint " + fingerprint +
            "; this runtime holds " + shown + " fingerprints [" + string.Join(" ", held) + "]";
        if (keyset.Qf2HeldNotUsable > 0)
        {
            detail += string.Format(CultureInfo.InvariantCulture,
                " and {0} qf2 key(s) not usable on this runtime", keyset.Qf2HeldNotUsable);
        }
        return new Qf1Error(Qf1Error.KeyNotHeld, detail, version);
    }

    /// <summary>
    /// Spec 8 steps 6 and 7, shared by qf1 and qf2: split the OKM into K and N, AES-256-GCM open
    /// C || T with the header as AAD, strict UTF-8. Clears <paramref name="okm"/>.
    /// </summary>
    internal static string? OpenSealed(string version, byte[] okm, byte[] aad, byte[] sealedBytes, string keysetName, string fingerprint, out Qf1Error? error)
    {
        error = null;
        string shown = ShowName(keysetName);
        var key = new byte[32];
        var nonce = new byte[12];
        Buffer.BlockCopy(okm, 0, key, 0, 32);
        Buffer.BlockCopy(okm, 32, nonce, 0, 12);
        Array.Clear(okm, 0, okm.Length);

        int cLen = sealedBytes.Length - Aes256Gcm.TagBytes;
        var c = new byte[cLen];
        var tag = new byte[Aes256Gcm.TagBytes];
        Buffer.BlockCopy(sealedBytes, 0, c, 0, cLen);
        Buffer.BlockCopy(sealedBytes, cLen, tag, 0, Aes256Gcm.TagBytes);

        var result = Aes256Gcm.Open(key, nonce, aad, c, tag, out var plain);
        Array.Clear(key, 0, key.Length);
        Array.Clear(nonce, 0, nonce.Length);
        if (result == Aes256Gcm.Result.TagMismatch)
        {
            error = new Qf1Error(Qf1Error.DecryptFailed,
                "authentication failed for " + shown + " fingerprint " + fingerprint, version);
            return null;
        }
        if (result != Aes256Gcm.Result.Ok)
        {
            error = new Qf1Error(Qf1Error.DecryptFailed,
                "this runtime could not run AES-256-GCM for " + shown + " fingerprint " + fingerprint, version);
            return null;
        }

        try
        {
            return StrictUtf8.GetString(plain);
        }
        catch (DecoderFallbackException)
        {
            // The exception text would quote the offending bytes: drop it.
            error = new Qf1Error(Qf1Error.DecryptFailed,
                "plaintext for " + shown + " fingerprint " + fingerprint + " is not valid UTF-8", version);
            return null;
        }
        finally
        {
            Array.Clear(plain, 0, plain.Length);
        }
    }

    /// <summary>
    /// Strict RFC 4648 section 5 base64url without padding (spec 3.4): rejects the empty string,
    /// any character outside the alphabet, a length with L mod 4 == 1, and a non-canonical
    /// encoding (checked by re-encoding and comparing). Implemented here because netstandard2.0
    /// has no strict unpadded base64url decoder.
    /// </summary>
    internal static bool TryDecodeBase64Url(string text, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        int len = text.Length;
        if (len == 0 || len % 4 == 1) return false;
        var output = new byte[len * 3 / 4];
        int acc = 0;
        int bits = 0;
        int o = 0;
        foreach (char ch in text)
        {
            int v = Base64UrlValue(ch);
            if (v < 0) return false;
            acc = (acc << 6) | v;
            bits += 6;
            if (bits >= 8)
            {
                bits -= 8;
                output[o++] = (byte)(acc >> bits);
                acc &= (1 << bits) - 1;
            }
        }
        if (!string.Equals(EncodeBase64Url(output), text, StringComparison.Ordinal)) return false;
        bytes = output;
        return true;
    }

    /// <summary>Unpadded base64url encoding.</summary>
    internal static string EncodeBase64Url(byte[] data)
    {
        var sb = new StringBuilder(((data.Length * 4) + 2) / 3);
        int i = 0;
        for (; i + 2 < data.Length; i += 3)
        {
            int n = (data[i] << 16) | (data[i + 1] << 8) | data[i + 2];
            sb.Append(Base64UrlAlphabet[(n >> 18) & 63]).Append(Base64UrlAlphabet[(n >> 12) & 63])
              .Append(Base64UrlAlphabet[(n >> 6) & 63]).Append(Base64UrlAlphabet[n & 63]);
        }
        int rest = data.Length - i;
        if (rest == 1)
        {
            int n = data[i] << 16;
            sb.Append(Base64UrlAlphabet[(n >> 18) & 63]).Append(Base64UrlAlphabet[(n >> 12) & 63]);
        }
        else if (rest == 2)
        {
            int n = (data[i] << 16) | (data[i + 1] << 8);
            sb.Append(Base64UrlAlphabet[(n >> 18) & 63]).Append(Base64UrlAlphabet[(n >> 12) & 63])
              .Append(Base64UrlAlphabet[(n >> 6) & 63]);
        }
        return sb.ToString();
    }

    private static int Base64UrlValue(char c)
    {
        if (c >= 'A' && c <= 'Z') return c - 'A';
        if (c >= 'a' && c <= 'z') return c - 'a' + 26;
        if (c >= '0' && c <= '9') return c - '0' + 52;
        if (c == '-') return 62;
        if (c == '_') return 63;
        return -1;
    }

    private static byte[] HmacSha256(byte[] key, byte[] message)
    {
#if NET8_0_OR_GREATER
        return HMACSHA256.HashData(key, message);
#else
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(message);
#endif
    }

    private static bool IsAllZero(byte[] b)
    {
        int acc = 0;
        foreach (var x in b) acc |= x;
        return acc == 0;
    }

    private static bool BytesEqual(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        int diff = 0;
        for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }
}

/// <summary>
/// Decrypts qf1 and qf2 values (dispatching on the value's prefix, qf2 spec 8) with keysets read lazily through the SDK's injected env lookup (never
/// <see cref="Environment.GetEnvironmentVariable(string)"/> directly). Only the env var named by a
/// value's keyset field is read, and only after that name passes spec section 2.
///
/// <para>A parsed keyset is cached per env var name and reused only while a SHA-256 of the
/// variable's value is unchanged, so an env change takes effect on the next read and the raw value
/// (private key entries) is never kept. An unset or empty variable (or one holding only separators)
/// is never cached and drops any entry for that name. At most <see cref="MaxCachedNames"/> names are kept, oldest out. A runtime
/// that refuses X25519 or AES-GCM fails the value being read and caches nothing. Both formats share
/// one parse of the env var and one cache entry. A qf2 value on a runtime without X-Wing fails
/// <c>unsupported_runtime</c> before any env var is read. Safe for concurrent use.</para>
/// </summary>
internal sealed class Qf1Reader
{
    internal const int MaxCachedNames = 64;

    private readonly Func<string, string?> _lookup;
    private readonly Func<byte[], Qf1HeldKey>? _deriveKey;
    private readonly IXWingPrimitives? _xwing;
    private readonly object _gate = new();
    private readonly Dictionary<string, CachedKeyset> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _order = new();
    private int _keysetParses;

    internal Qf1Reader(Func<string, string?> lookup)
        : this(lookup, null)
    {
    }

    // deriveKey: test seam for a runtime that refuses X25519 (see Qf1.ParseKeyset). xwing: the
    // X-Wing primitives, null for XWing.Default (the once-per-process probe); tests force it.
    internal Qf1Reader(Func<string, string?> lookup, Func<byte[], Qf1HeldKey>? deriveKey, IXWingPrimitives? xwing = null)
    {
        _lookup = lookup;
        _deriveKey = deriveKey;
        _xwing = xwing;
    }

    private IXWingPrimitives XWingPrimitives => _xwing ?? XWing.Default;

    /// <summary>
    /// Receives the one warning for a keyset parse that skipped future-version entries (spec 6.2
    /// step 4). Called on a parse (a cache miss), so once per keyset value, never per read. Null
    /// drops it.
    /// </summary>
    internal Action<string>? OnWarning { get; set; }

    /// <summary>How many times a keyset env value has been parsed (cache misses).</summary>
    internal int KeysetParses => Volatile.Read(ref _keysetParses);

    /// <summary>How many keyset names are cached.</summary>
    internal int CachedNames
    {
        get { lock (_gate) return _cache.Count; }
    }

    /// <summary>
    /// Spec 8 of qf1 and of qf2: a <c>qf2:</c> value takes the qf2 path, anything else the qf1 path.
    /// Returns the plaintext, or null with <paramref name="error"/> set.
    /// </summary>
    internal string? Decrypt(string value, out Qf1Error? error)
    {
        if (value.StartsWith(Qf2.Version + ":", StringComparison.Ordinal)) return DecryptQf2(value, out error);

        var ct = Qf1.Parse(value, out error);
        if (ct is null) return null;
        return WithKeyset("qf1", ct.Keyset, ct.Fingerprint, out error,
            (HeldKeyset keys, out Qf1Error? e) => Qf1.Open(ct, keys, out e));
    }

    private string? DecryptQf2(string value, out Qf1Error? error)
    {
        var ct = Qf2.Parse(value, out error);
        if (ct is null) return null;

        // qf2 spec 8 step 2: no X-Wing here fails this value, before any env var is read.
        var xwing = XWingPrimitives;
        if (xwing.Missing is not null)
        {
            error = Qf2.UnsupportedRuntime(ct.Keyset, ct.Fingerprint, xwing.Missing);
            return null;
        }
        return WithKeyset(Qf2.Version, ct.Keyset, ct.Fingerprint, out error,
            (HeldKeyset keys, out Qf1Error? e) => Qf2.Open(ct, keys, xwing, out e));
    }

    private delegate string? OpenWith(HeldKeyset keyset, out Qf1Error? error);

    // Spec 8 steps 3 onward, shared: read and parse the keyset env var, then open.
    private string? WithKeyset(string version, string keysetName, string fingerprint, out Qf1Error? error, OpenWith open)
    {
        // The env lookup is the caller's code: it runs outside the runtime-refusal mapping below,
        // so an exception it throws propagates unchanged instead of reading as a crypto refusal.
        string? envValue = _lookup(keysetName);
        try
        {
            var keyset = Keyset(keysetName, envValue, out error);
            if (keyset is null)
            {
                error = error!.Class == Qf1Error.KeysetMissing
                    ? new Qf1Error(Qf1Error.KeysetMissing,
                        "value is encrypted to " + Qf1.ShowName(keysetName) + " fingerprint " + fingerprint + "; " + error.Detail, version)
                    : error.InVersion(version);
                return null;
            }
            return open(keyset, out error);
        }
        catch (Exception ex) when (IsRuntimeRefusal(ex))
        {
            // The runtime cannot run the primitives (no X25519, missing or blocked crypto
            // assembly). Name the restriction by exception type only; nothing is cached.
            error = new Qf1Error(Qf1Error.DecryptFailed,
                "this runtime cannot run " + version + " cryptography (" + (version == Qf2.Version ? "X-Wing, X25519" : "X25519") +
                " or AES-256-GCM refused: " + ex.GetType().Name + ") for " + Qf1.ShowName(keysetName) + " fingerprint " + fingerprint,
                version);
            return null;
        }
    }

    private static bool IsRuntimeRefusal(Exception ex) =>
        ex is PlatformNotSupportedException
        || ex is NotSupportedException
        || ex is TypeLoadException
        || ex is TypeInitializationException
        || ex is MissingMethodException
        || ex is System.IO.FileNotFoundException
        || ex is System.IO.FileLoadException
        || ex is CryptographicException;

    private HeldKeyset? Keyset(string name, string? value, out Qf1Error? error)
    {
        if (string.IsNullOrEmpty(value))
        {
            Forget(name);
            return Qf1.ParseKeyset(name, value, out error, out _, _deriveKey, XWingPrimitives);
        }

        byte[] digest = Digest(value!);
        lock (_gate)
        {
            if (_cache.TryGetValue(name, out var cached) && cached.Matches(digest))
            {
                error = cached.Error;
                return cached.Keys;
            }
        }

        Interlocked.Increment(ref _keysetParses);
        var keys = Qf1.ParseKeyset(name, value, out error, out var skipped, _deriveKey, XWingPrimitives);
        if (keys is not null && skipped.Count > 0)
        {
            OnWarning?.Invoke(Qf1.SkippedEntriesWarning(name, skipped));
        }
        if (keys is null && error!.Class == Qf1Error.KeysetMissing)
        {
            // Only separators: as good as unset, so never cached.
            Forget(name);
            return null;
        }
        lock (_gate)
        {
            if (_cache.Remove(name)) _order.Remove(name);
            _cache[name] = new CachedKeyset(digest, keys, error);
            _order.AddLast(name);
            while (_cache.Count > MaxCachedNames)
            {
                var oldest = _order.First!.Value;
                _order.RemoveFirst();
                _cache.Remove(oldest);
            }
        }
        return keys;
    }

    private void Forget(string name)
    {
        lock (_gate)
        {
            if (_cache.Remove(name)) _order.Remove(name);
        }
    }

    private static byte[] Digest(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
#if NET8_0_OR_GREATER
        byte[] d = SHA256.HashData(bytes);
#else
        byte[] d;
        using (var sha = SHA256.Create())
        {
            d = sha.ComputeHash(bytes);
        }
#endif
        Array.Clear(bytes, 0, bytes.Length);
        return d;
    }

    private sealed class CachedKeyset
    {
        private readonly byte[] _digest;

        internal CachedKeyset(byte[] digest, HeldKeyset? keys, Qf1Error? error)
        {
            _digest = digest;
            Keys = keys;
            Error = error;
        }

        internal HeldKeyset? Keys { get; }

        internal Qf1Error? Error { get; }

        internal bool Matches(byte[] digest)
        {
            if (digest.Length != _digest.Length) return false;
            int diff = 0;
            for (int i = 0; i < digest.Length; i++) diff |= digest[i] ^ _digest[i];
            return diff == 0;
        }
    }
}
