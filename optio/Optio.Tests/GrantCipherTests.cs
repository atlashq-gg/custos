using Microsoft.Extensions.Options;
using Optio.Grants;

namespace Optio.Tests;

/// <summary>The encryption of the offline grants, with the metadata inline.</summary>
public sealed class GrantCipherTests
{
    private static readonly string OldKey = Convert.ToBase64String(new byte[32]);
    private static readonly string NewKey = Convert.ToBase64String(
        Enumerable.Repeat((byte)7, 32).ToArray()
    );

    [Test]
    public void Text_holds_the_version_and_the_key_and_decrypts_in_its_context()
    {
        var cipher = Cipher(OldKey);

        var text = cipher.Encrypt("offline-token", "400000000000000001");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                text,
                Does.Match($"^v1\\.{GrantCipher.Key(OldKey)!.Value.Id}\\.[A-Za-z0-9_-]+\\.")
            );
            Assert.That(text, Does.Not.Contain("offline-token"));
            Assert.That(cipher.Decrypt(text, "400000000000000001"), Is.EqualTo("offline-token"));
            Assert.That(
                cipher.Encrypt("offline-token", "400000000000000001"),
                Is.Not.EqualTo(text)
            );
        }
    }

    [Test]
    public void New_first_key_encrypts_and_the_old_key_still_decrypts()
    {
        var old = Cipher(OldKey).Encrypt("offline-token", "u");
        var rotated = Cipher(NewKey, OldKey);

        var text = rotated.Encrypt("offline-token", "u");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rotated.Decrypt(old, "u"), Is.EqualTo("offline-token"));
            Assert.That(text.Split('.')[1], Is.EqualTo(GrantCipher.Key(NewKey)!.Value.Id));
            Assert.That(Cipher(OldKey).Decrypt(text, "u"), Is.Null);
        }
    }

    [Test]
    public void Changed_text_or_another_context_does_not_decrypt()
    {
        var cipher = Cipher(OldKey);
        var text = cipher.Encrypt("offline-token", "u");
        var parts = text.Split('.');
        var last = parts[3];
        parts[3] = (last[0] == 'A' ? 'B' : 'A') + last[1..];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cipher.Decrypt(text, "other"), Is.Null);
            Assert.That(cipher.Decrypt(string.Join('.', parts), "u"), Is.Null);
            Assert.That(cipher.Decrypt("v2" + text[2..], "u"), Is.Null);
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

    private static GrantCipher Cipher(params string[] keys) =>
        new(Options.Create(new OptioOptions { GrantKeys = keys }));
}
