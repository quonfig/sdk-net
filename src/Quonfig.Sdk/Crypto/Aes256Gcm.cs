using System;

#if NET8_0_OR_GREATER
using System.Security.Cryptography;
#else
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
#endif

namespace Quonfig.Sdk.Crypto;

/// <summary>
/// AES-GCM open with a 128-bit tag for qf1: <c>System.Security.Cryptography.AesGcm</c> on net8.0,
/// and BouncyCastle on netstandard2.0, where the BCL type does not exist. Both check the tag in
/// constant time and release no plaintext before it verifies.
/// </summary>
internal static class Aes256Gcm
{
    internal const int TagBytes = 16;

    /// <summary>Outcome of <see cref="Open"/>.</summary>
    internal enum Result
    {
        /// <summary>The tag verified; the plaintext is returned.</summary>
        Ok,

        /// <summary>The tag did not verify (tampering or the wrong key).</summary>
        TagMismatch,

        /// <summary>
        /// Any other failure: the runtime has no usable AES-GCM, or the inputs were rejected. The
        /// platform's exception text is dropped.
        /// </summary>
        Failed,
    }

    /// <summary>
    /// Decrypts <paramref name="ciphertext"/> and checks <paramref name="tag"/> over it and
    /// <paramref name="aad"/>. Returns no plaintext unless the result is <see cref="Result.Ok"/>.
    /// </summary>
    internal static Result Open(byte[] key, byte[] nonce, byte[] aad, byte[] ciphertext, byte[] tag, out byte[] plaintext)
    {
        plaintext = Array.Empty<byte>();
#if NET8_0_OR_GREATER
        var output = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, ciphertext, tag, output, aad);
        }
        catch (AuthenticationTagMismatchException)
        {
            Array.Clear(output, 0, output.Length);
            return Result.TagMismatch;
        }
        catch (Exception ex) when (ex is CryptographicException || ex is PlatformNotSupportedException || ex is ArgumentException)
        {
            // Not a tag failure: an unsupported runtime or rejected inputs.
            Array.Clear(output, 0, output.Length);
            return Result.Failed;
        }
        plaintext = output;
        return Result.Ok;
#else
        // BouncyCastle takes the tag appended to the ciphertext.
        var input = new byte[ciphertext.Length + tag.Length];
        Buffer.BlockCopy(ciphertext, 0, input, 0, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, input, ciphertext.Length, tag.Length);
        byte[] output = Array.Empty<byte>();
        int len;
        try
        {
            var cipher = new GcmBlockCipher(new AesEngine());
            cipher.Init(false, new AeadParameters(new KeyParameter(key), TagBytes * 8, nonce, aad));
            output = new byte[cipher.GetOutputSize(input.Length)];
            len = cipher.ProcessBytes(input, 0, input.Length, output, 0);
            len += cipher.DoFinal(output, len);
        }
        catch (InvalidCipherTextException)
        {
            Array.Clear(output, 0, output.Length);
            return Result.TagMismatch;
        }
        catch (ArgumentException)
        {
            Array.Clear(output, 0, output.Length);
            return Result.Failed;
        }
        if (len == output.Length)
        {
            plaintext = output;
            return Result.Ok;
        }
        plaintext = new byte[len];
        Buffer.BlockCopy(output, 0, plaintext, 0, len);
        Array.Clear(output, 0, output.Length);
        return Result.Ok;
#endif
    }
}
