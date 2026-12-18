using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Pms.Application.Features.Guests;

namespace Pms.Infrastructure.Security;

/// <summary>
/// Keys for identity-document protection. Supply them through user-secrets or environment variables, never appsettings:
/// <c>Encryption:Keys:&lt;id&gt;</c> (base64, 32 bytes), <c>Encryption:ActiveKeyId</c>, <c>Encryption:HmacKey</c> (base64, 32+ bytes).
/// Old key ids stay readable after rotation; new values use the active key.
/// </summary>
public sealed class EncryptionOptions
{
    public const string Section = "Encryption";

    public Dictionary<string, string> Keys { get; set; } = new(StringComparer.Ordinal);
    public string ActiveKeyId { get; set; } = string.Empty;
    public string HmacKey { get; set; } = string.Empty;

    /// <summary>Development only: fixed, publicly known keys so a fresh clone runs. Never used in any other environment.</summary>
    public static EncryptionOptions DevelopmentDefaults() => new()
    {
        Keys = new(StringComparer.Ordinal) { ["dev1"] = Convert.ToBase64String(SHA256.HashData("pms-dev-only-encryption-key"u8)) },
        ActiveKeyId = "dev1",
        HmacKey = Convert.ToBase64String(SHA256.HashData("pms-dev-only-hmac-key"u8)),
    };

    public IEnumerable<string> Problems()
    {
        if (Keys.Count == 0) yield return "Encryption:Keys has no keys.";
        foreach (var (id, value) in Keys)
        {
            if (id.Length is 0 or > 32 || !id.All(char.IsAsciiLetterOrDigit)) yield return $"Encryption key id '{id}' must be 1–32 letters or digits.";
            if (Decode(value)?.Length != 32) yield return $"Encryption:Keys:{id} must be 32 bytes, base64-encoded.";
        }
        if (!Keys.ContainsKey(ActiveKeyId)) yield return "Encryption:ActiveKeyId must name one of Encryption:Keys.";
        if ((Decode(HmacKey)?.Length ?? 0) < 32) yield return "Encryption:HmacKey must be at least 32 bytes, base64-encoded.";
    }

    internal static byte[]? Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try { return Convert.FromBase64String(value); } catch (FormatException) { return null; }
    }
}

/// <summary>
/// AES-256-GCM field and file encryption plus HMAC-SHA256 hashing.
/// Field format: version(1) | keyIdLength(1) | keyId | nonce(12) | ciphertext | tag(16), with the record id as associated data.
/// Files are encrypted with a random 32-byte data key (nonce | ciphertext | tag); that key is wrapped with the master key
/// in the field format, so rotating the master key never requires re-encrypting the files themselves.
/// </summary>
public sealed class AesGcmSensitiveDataProtector : ISensitiveDataProtector
{
    private const byte FormatVersion = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly Dictionary<string, byte[]> _keys;
    private readonly string _activeKeyId;
    private readonly byte[] _hmacKey;

    public AesGcmSensitiveDataProtector(IOptions<EncryptionOptions> options)
    {
        var o = options.Value;
        var problems = o.Problems().ToList();
        if (problems.Count > 0) throw new InvalidOperationException("Encryption is not configured: " + string.Join(" ", problems));
        _keys = o.Keys.ToDictionary(k => k.Key, k => EncryptionOptions.Decode(k.Value)!, StringComparer.Ordinal);
        _activeKeyId = o.ActiveKeyId;
        _hmacKey = EncryptionOptions.Decode(o.HmacKey)!;
    }

    public byte[] Encrypt(string plaintext, Guid associatedId) => Seal(Encoding.UTF8.GetBytes(plaintext), associatedId);

    public string Decrypt(byte[] ciphertext, Guid associatedId) => Encoding.UTF8.GetString(Open(ciphertext, associatedId));

    public string Hash(string normalisedValue) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(_hmacKey, Encoding.UTF8.GetBytes(normalisedValue)));

    public (byte[] Ciphertext, byte[] WrappedKey) EncryptFile(ReadOnlySpan<byte> content, Guid associatedId)
    {
        var dataKey = RandomNumberGenerator.GetBytes(32);
        try
        {
            var output = new byte[NonceSize + content.Length + TagSize];
            var nonce = output.AsSpan(0, NonceSize);
            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(dataKey, TagSize);
            aes.Encrypt(nonce, content, output.AsSpan(NonceSize, content.Length), output.AsSpan(NonceSize + content.Length), associatedId.ToByteArray());
            return (output, Seal(dataKey, associatedId));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    public byte[] DecryptFile(byte[] ciphertext, byte[] wrappedKey, Guid associatedId)
    {
        var dataKey = Open(wrappedKey, associatedId);
        try
        {
            if (ciphertext.Length < NonceSize + TagSize) throw new CryptographicException("The stored file is too short.");
            var length = ciphertext.Length - NonceSize - TagSize;
            var plain = new byte[length];
            using var aes = new AesGcm(dataKey, TagSize);
            aes.Decrypt(ciphertext.AsSpan(0, NonceSize), ciphertext.AsSpan(NonceSize, length), ciphertext.AsSpan(NonceSize + length), plain,
                associatedId.ToByteArray());
            return plain;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    private byte[] Seal(ReadOnlySpan<byte> plaintext, Guid associatedId)
    {
        var keyId = Encoding.ASCII.GetBytes(_activeKeyId);
        var header = 2 + keyId.Length;
        var output = new byte[header + NonceSize + plaintext.Length + TagSize];
        output[0] = FormatVersion;
        output[1] = (byte)keyId.Length;
        keyId.CopyTo(output, 2);
        var nonce = output.AsSpan(header, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_keys[_activeKeyId], TagSize);
        aes.Encrypt(nonce, plaintext, output.AsSpan(header + NonceSize, plaintext.Length), output.AsSpan(header + NonceSize + plaintext.Length),
            associatedId.ToByteArray());
        return output;
    }

    private byte[] Open(byte[] data, Guid associatedId)
    {
        if (data.Length < 2 || data[0] != FormatVersion) throw new CryptographicException("Unknown ciphertext format.");
        var keyIdLength = data[1];
        var header = 2 + keyIdLength;
        if (data.Length < header + NonceSize + TagSize) throw new CryptographicException("The ciphertext is too short.");
        var keyId = Encoding.ASCII.GetString(data, 2, keyIdLength);
        if (!_keys.TryGetValue(keyId, out var key)) throw new CryptographicException($"Encryption key '{keyId}' is not configured.");
        var length = data.Length - header - NonceSize - TagSize;
        var plain = new byte[length];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(data.AsSpan(header, NonceSize), data.AsSpan(header + NonceSize, length), data.AsSpan(header + NonceSize + length), plain,
            associatedId.ToByteArray());
        return plain;
    }
}
