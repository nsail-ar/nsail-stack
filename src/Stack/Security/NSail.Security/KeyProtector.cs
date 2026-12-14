// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Security.Cryptography;
using System.Text;

namespace NSail.Security;

/// <summary>
/// Reversible protection for stored secrets (tokens, keys) using AES-GCM.
/// Payload format: "v2." + base64(salt | nonce | tag | ciphertext), the key derived per payload
/// (HKDF-SHA256 over the current key and the salt). Sealed with a purpose (the field it is
/// for), the prefix is "v3." and the purpose is the cipher's associated data, so the value opens
/// under that purpose only. A payload without a prefix is the original format,
/// base64(nonce | tag | ciphertext) under SHA256 of the key, and still unseals.
/// </summary>
public class KeyProtector
{
    static readonly byte[] Info = Encoding.UTF8.GetBytes("NSail.KeyProtector");

    const string Version = "v2.";
    const string Bound = "v3.";
    const int SaltSize = 16;

    readonly IEncryptionKeySource _keys;

    public KeyProtector(string encryptionKey)
    {
        if (string.IsNullOrWhiteSpace(encryptionKey))
            throw new ArgumentException("An encryption key is required.", nameof(encryptionKey));

        _keys = new FixedKey(encryptionKey);
    }

    public KeyProtector(IEncryptionKeySource keys)
    {
        ArgumentNullException.ThrowIfNull(keys);

        _keys = keys;
    }

    byte[] Secret()
    {
        var key = _keys.Current;

        if (string.IsNullOrWhiteSpace(key))
            throw new MissingEncryptionKeyException("The current work has no encryption key, so nothing can be sealed or opened.");

        return Encoding.UTF8.GetBytes(key);
    }

    public string Protect(string value)
    {
        return Seal(Version, value, []);
    }

    /// <summary>Seals <paramref name="value"/> for <paramref name="purpose"/>, the field it is
    /// stored in: <see cref="Unprotect(string, string)"/> opens it under the same purpose only,
    /// so a sealed value moved to another field reads as tampered.</summary>
    public string Protect(string value, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        return Seal(Bound, value, Encoding.UTF8.GetBytes(purpose));
    }

    public string Unprotect(string protectedValue)
    {
        return Open(protectedValue, []);
    }

    /// <summary>Opens a value sealed for <paramref name="purpose"/>. A value sealed with no
    /// purpose opens too: it carries none to compare.</summary>
    public string Unprotect(string protectedValue, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        return Open(protectedValue, Encoding.UTF8.GetBytes(purpose));
    }

    string Seal(string version, string value, byte[] purpose)
    {
        var secret = Secret();
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        var plaintext = Encoding.UTF8.GetBytes(value);
        var ciphertext = new byte[plaintext.Length];

        using var aes = new AesGcm(Derive(secret, salt), tag.Length);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, purpose);

        var payload = new byte[salt.Length + nonce.Length + tag.Length + ciphertext.Length];
        salt.CopyTo(payload, 0);
        nonce.CopyTo(payload, salt.Length);
        tag.CopyTo(payload, salt.Length + nonce.Length);
        ciphertext.CopyTo(payload, salt.Length + nonce.Length + tag.Length);

        return version + Convert.ToBase64String(payload);
    }

    string Open(string protectedValue, byte[] purpose)
    {
        var secret = Secret();

        // A v3 payload is opened with the caller's purpose, an empty one included, so the
        // purposeless calls refuse it; the earlier formats carry none.
        if (protectedValue.StartsWith(Bound, StringComparison.Ordinal))
        {
            return OpenSalted(secret, protectedValue[Bound.Length..], purpose);
        }

        if (protectedValue.StartsWith(Version, StringComparison.Ordinal))
        {
            return OpenSalted(secret, protectedValue[Version.Length..], []);
        }

        return Open(SHA256.HashData(secret), Convert.FromBase64String(protectedValue), []);
    }

    static string OpenSalted(byte[] secret, string encoded, byte[] purpose)
    {
        var payload = Convert.FromBase64String(encoded);

        if (payload.Length < SaltSize)
            throw new CryptographicException("The protected value is malformed.");

        return Open(Derive(secret, payload[..SaltSize]), payload.AsSpan(SaltSize), purpose);
    }

    static byte[] Derive(byte[] secret, byte[] salt)
    {
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, salt, Info);
    }

    static string Open(byte[] key, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> purpose)
    {
        var nonceSize = AesGcm.NonceByteSizes.MaxSize;
        var tagSize = AesGcm.TagByteSizes.MaxSize;

        if (payload.Length < nonceSize + tagSize)
            throw new CryptographicException("The protected value is malformed.");

        var nonce = payload[..nonceSize];
        var tag = payload.Slice(nonceSize, tagSize);
        var ciphertext = payload[(nonceSize + tagSize)..];
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(key, tagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, purpose);

        return Encoding.UTF8.GetString(plaintext);
    }

    sealed class FixedKey : IEncryptionKeySource
    {
        public FixedKey(string key)
        {
            Current = key;
        }

        public string? Current { get; }
    }
}
