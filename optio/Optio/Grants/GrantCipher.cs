using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Optio.Grants;

/// <summary>
/// The encryption of the offline grants and of the state of a grant link (ADR 0009): a JWE in
/// the compact serialization (RFC 7516) with direct encryption by a 256-bit key of
/// <see cref="OptioOptions.GrantKeys"/>. The protected header holds the algorithm
/// (<c>"alg":"dir"</c>, <c>"enc":"A256GCM"</c>) and the key ID: the JWK thumbprint of the key
/// (RFC 7638). The first key encrypts, and each key decrypts, so a new key needs no migration.
/// The context is the JWE additional authenticated data (RFC 7516 section 5.1): a value of one
/// context does not decrypt in another, for example the grant of one user in the row of another
/// user. The compact serialization does not hold the context.
/// </summary>
internal sealed class GrantCipher
{
    private const string Algorithm = "dir";
    private const string Encryption = "A256GCM";
    private const int KeyBytes = 32;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly (string Id, byte[] Key)[] _keys;

    public GrantCipher(IOptions<OptioOptions> options) =>
        _keys = [.. options.Value.GrantKeys.Select(k => Key(k)!.Value)];

    private sealed record Header(string Alg, string Enc, string Kid);

    /// <summary>The ID and the bytes of a key in Base64, or null when the text is not a key of
    /// 256 bits. The ID is the JWK thumbprint of the key (RFC 7638).</summary>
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
        var jwk = $$"""{"k":"{{Base64Url.EncodeToString(bytes)}}","kty":"oct"}""";
        return (Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(jwk))), bytes);
    }

    public string Encrypt(string plain, string context)
    {
        var (id, key) = _keys[0];
        var header = Base64Url.EncodeToString(
            JsonSerializer.SerializeToUtf8Bytes(new Header(Algorithm, Encryption, id), Json)
        );
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var data = Encoding.UTF8.GetBytes(plain);
        var ciphertext = new byte[data.Length];
        var tag = new byte[TagBytes];
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(nonce, data, ciphertext, tag, AdditionalData(header, context));
        return string.Join(
            '.',
            header,
            "",
            Base64Url.EncodeToString(nonce),
            Base64Url.EncodeToString(ciphertext),
            Base64Url.EncodeToString(tag)
        );
    }

    /// <summary>The text, or null when the algorithm or the key is not known, or when the value
    /// or its context changed.</summary>
    public string? Decrypt(string value, string context)
    {
        var parts = value.Split('.');
        if (
            parts is not [var header, "", var nonceText, var ciphertextText, var tagText]
            || ReadHeader(header) is not { Alg: Algorithm, Enc: Encryption } read
            || _keys.FirstOrDefault(k => k.Id == read.Kid).Key is not { } key
            || FromBase64Url(nonceText) is not { Length: NonceBytes } nonce
            || FromBase64Url(ciphertextText) is not { } ciphertext
            || FromBase64Url(tagText) is not { Length: TagBytes } tag
        )
        {
            return null;
        }
        var data = new byte[ciphertext.Length];
        using var aes = new AesGcm(key, TagBytes);
        try
        {
            aes.Decrypt(nonce, ciphertext, tag, data, AdditionalData(header, context));
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
        return Encoding.UTF8.GetString(data);
    }

    /// <summary>The additional authenticated data of a JWE with the JWE AAD
    /// <paramref name="context"/>: the encoded header, a dot, and the encoded context. With no
    /// context, only the encoded header, as a JWE with no JWE AAD.</summary>
    private static byte[] AdditionalData(string header, string context) =>
        Encoding.ASCII.GetBytes(
            context.Length == 0
                ? header
                : $"{header}.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(context))}"
        );

    /// <summary>The protected header, or null when it is not a header of this cipher. A header
    /// with another member, such as <c>crit</c> or <c>zip</c>, is not.</summary>
    private static Header? ReadHeader(string text)
    {
        if (FromBase64Url(text) is not { } bytes)
            return null;
        try
        {
            using var document = JsonDocument.Parse(bytes);
            return
                document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.EnumerateObject().Count() == 3
                ? document.Deserialize<Header>(Json)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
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
