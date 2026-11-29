using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Optio.Grants;

namespace Optio.Tests;

/// <summary>The encryption of the offline grants: a compact JWE with the algorithm and the key
/// in its header.</summary>
public sealed class GrantCipherTests
{
    private static readonly string OldKey = Convert.ToBase64String(new byte[32]);
    private static readonly string NewKey = Convert.ToBase64String(
        Enumerable.Repeat((byte)7, 32).ToArray()
    );

    [Test]
    public void Value_is_a_compact_JWE_with_the_algorithm_and_the_thumbprint_of_the_key()
    {
        var cipher = Cipher(OldKey);

        var value = cipher.Encrypt("offline-token", "400000000000000001");

        var parts = value.Split('.');
        using var header = JsonDocument.Parse(Base64UrlDecode(parts[0]));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(parts, Has.Length.EqualTo(5));
            Assert.That(parts[1], Is.Empty);
            Assert.That(header.RootElement.GetProperty("alg").GetString(), Is.EqualTo("dir"));
            Assert.That(header.RootElement.GetProperty("enc").GetString(), Is.EqualTo("A256GCM"));
            Assert.That(
                header.RootElement.GetProperty("kid").GetString(),
                Is.EqualTo(GrantCipher.Key(OldKey)!.Value.Id)
            );
            Assert.That(value, Does.Not.Contain("offline-token"));
            Assert.That(cipher.Decrypt(value, "400000000000000001"), Is.EqualTo("offline-token"));
            Assert.That(
                cipher.Encrypt("offline-token", "400000000000000001"),
                Is.Not.EqualTo(value)
            );
        }
    }

    /// <summary>
    /// A fixed value of the key of 32 bytes of 7, with the context <c>400000000000000001</c>. A
    /// separate implementation of RFC 7516 and RFC 7638 decrypted it on 2026-11-29: the value is
    /// a compact JWE with that JWE AAD, and <c>kid</c> is the thumbprint of the key. The test
    /// keeps the format of the stored grants.
    /// </summary>
    private const string KnownValue =
        "eyJhbGciOiJkaXIiLCJlbmMiOiJBMjU2R0NNIiwia2lkIjoiWDdaZVhXdTNicTA5b2ZuY21xS2lWQWpP"
        + "bk9ZN1Bxb2k4MFBJc3YtZWdDSSJ9..Y0Pk8l5MXSQoKNvl.Aht_792UClI0vNnRRQ.98vUqb-NSj4mA5"
        + "3AUagE-w";

    [Test]
    public void Known_value_decrypts_and_its_key_ID_is_the_thumbprint_of_the_key()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                Cipher(NewKey).Decrypt(KnownValue, "400000000000000001"),
                Is.EqualTo("offline-token")
            );
            Assert.That(
                GrantCipher.Key(NewKey)!.Value.Id,
                Is.EqualTo("X7ZeXWu3bq09ofncmqKiVAjOnOY7Pqoi80PIsv-egCI")
            );
        }
    }

    [Test]
    public void Changed_value_another_algorithm_or_another_context_does_not_decrypt()
    {
        var cipher = Cipher(OldKey);
        var value = cipher.Encrypt("offline-token", "u");
        var parts = value.Split('.');
        var changed = (string[])parts.Clone();
        changed[3] = (parts[3][0] == 'A' ? 'B' : 'A') + parts[3][1..];
        var otherAlgorithm = (string[])parts.Clone();
        otherAlgorithm[0] = Base64UrlEncode(
            Encoding.UTF8.GetString(Base64UrlDecode(parts[0])).Replace("A256GCM", "A128GCM")
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cipher.Decrypt(value, "other"), Is.Null);
            Assert.That(cipher.Decrypt(string.Join('.', changed), "u"), Is.Null);
            Assert.That(cipher.Decrypt(string.Join('.', otherAlgorithm), "u"), Is.Null);
            Assert.That(cipher.Decrypt("not a grant", "u"), Is.Null);
        }
    }

    [TestCase("c2hvcnQ=", false)]
    [TestCase("not base64", false)]
    [TestCase("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", true)]
    public void Key_is_256_bits_in_Base64(string key, bool valid)
    {
        var options = new OptioOptions { GrantKeys = [key] };

        Assert.That(
            options.Validate(new(options)).Any(r => r.ErrorMessage!.Contains("grant key")),
            Is.EqualTo(!valid)
        );
    }

    private static byte[] Base64UrlDecode(string text) =>
        System.Buffers.Text.Base64Url.DecodeFromChars(text);

    private static string Base64UrlEncode(string text) =>
        System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));

    private static GrantCipher Cipher(params string[] keys) =>
        new(Options.Create(new OptioOptions { GrantKeys = keys }));
}
