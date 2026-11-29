using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Optio.Grants;

/// <summary>
/// The encryption of the offline grants and of the state of a grant link (ADR 0009): AES-GCM
/// with a 256-bit key of <see cref="OptioOptions.GrantKeys"/>. The text holds the metadata of the
/// encryption inline: <c>v1.{key id}.{nonce}.{ciphertext and tag}</c>, each part in Base64url.
/// The first key encrypts, and each key decrypts, so a new key needs no migration. The key ID is
/// the start of the SHA-256 of the key. The context is additional data: a text of one context
/// does not decrypt in another, for example the grant of one user in the row of another user.
/// </summary>
internal sealed class GrantCipher
{
    private const string Version = "v1";
    private const int KeyBytes = 32;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private readonly (string Id, byte[] Key)[] _keys;

    public GrantCipher(IOptions<OptioOptions> options) =>
        _keys = [.. options.Value.GrantKeys.Select(k => Key(k)!.Value)];

    /// <summary>The ID and the bytes of a key in Base64, or null when the text is not a key of
    /// 256 bits.</summary>
    internal static (string Id, byte[] Key)? Key(string text)
    {
        var bytes = new byte[KeyBytes];
        if (
            !Convert.TryFromBase64String(text, bytes, out var length)
            || length != KeyBytes
            || text.Length != 44
        )
        {
            return null;
        }
        return (Convert.ToHexStringLower(SHA256.HashData(bytes))[..8], bytes);
    }

    public string Encrypt(string plain, string context)
    {
        var (id, key) = _keys[0];
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var data = Encoding.UTF8.GetBytes(plain);
        var sealedData = new byte[data.Length + TagBytes];
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(
            nonce,
            data,
            sealedData.AsSpan(0, data.Length),
            sealedData.AsSpan(data.Length),
            Encoding.UTF8.GetBytes(context)
        );
        return string.Join(
            '.',
            Version,
            id,
            Base64Url.EncodeToString(nonce),
            Base64Url.EncodeToString(sealedData)
        );
    }

    /// <summary>The text, or null when the version or the key is not known, or when the text
    /// or its context changed.</summary>
    public string? Decrypt(string text, string context)
    {
        var parts = text.Split('.');
        if (
            parts is not [Version, var id, var nonceText, var sealedText]
            || _keys.FirstOrDefault(k => k.Id == id).Key is not { } key
            || FromBase64Url(nonceText) is not { Length: NonceBytes } nonce
            || FromBase64Url(sealedText) is not { Length: >= TagBytes } sealedData
        )
        {
            return null;
        }
        var data = new byte[sealedData.Length - TagBytes];
        using var aes = new AesGcm(key, TagBytes);
        try
        {
            aes.Decrypt(
                nonce,
                sealedData.AsSpan(0, data.Length),
                sealedData.AsSpan(data.Length),
                data,
                Encoding.UTF8.GetBytes(context)
            );
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
        return Encoding.UTF8.GetString(data);
    }

    private static byte[]? FromBase64Url(string text)
    {
        try
        {
            return Base64Url.DecodeFromChars(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
