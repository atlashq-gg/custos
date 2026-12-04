using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

public sealed partial class DiscoveryTests
{
    private OptioFactory _factory = null!;

    [SetUp]
    public void SetUp() => _factory = new OptioFactory();

    [TearDown]
    public void TearDown() => _factory.Dispose();

    [Test]
    public async Task Discovery_document_conforms_to_the_spec()
    {
        var document = await GetJsonAsync("/.well-known/custos-configuration");

        SpecSchemas.AssertDiscoveryDocument(document);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                document.GetProperty("custos_versions_supported")[0].GetString(),
                Is.EqualTo("0")
            );
            Assert.That(
                document.GetProperty("upload_endpoint").GetString(),
                Is.EqualTo(OptioFactory.PublicBaseUrl + "/api/v1/uploads")
            );
            Assert.That(
                document.GetProperty("client_id").GetString(),
                Is.EqualTo(OptioFactory.ClientId)
            );
            Assert.That(
                document.GetProperty("redirect_uri").GetString(),
                Is.EqualTo(OptioFactory.PublicBaseUrl + "/oauth2callback")
            );
            Assert.That(
                document.GetProperty("openid_configuration").GetString(),
                Is.EqualTo(OptioFactory.Issuer + "/.well-known/openid-configuration")
            );
            Assert.That(
                document.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()),
                Is.EqualTo(["openid", "custos:client"])
            );
            Assert.That(Features(document), Is.EqualTo(["upload"]));
            Assert.That(document.TryGetProperty("service_documentation", out _), Is.False);
            Assert.That(
                document.TryGetProperty("authorization_endpoint", out _),
                Is.False,
                "The endpoints are in the OpenID configuration."
            );
        }
    }

    /// <summary>The member <c>features_supported</c> of a discovery document.</summary>
    internal static string?[] Features(JsonElement document) =>
        [.. document.GetProperty("features_supported").EnumerateArray().Select(f => f.GetString())];

    [Test]
    public async Task Client_metadata_document_names_itself_and_the_redirect_uris()
    {
        var document = await GetJsonAsync("/.well-known/custos-client");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                document.GetProperty("client_id").GetString(),
                Is.EqualTo(OptioFactory.ClientId)
            );
            Assert.That(
                document.GetProperty("redirect_uris").EnumerateArray().Select(u => u.GetString()),
                Is.EqualTo([
                    "custos://oauth2callback",
                    OptioFactory.PublicBaseUrl + "/oauth2callback",
                ])
            );
            Assert.That(
                document.GetProperty("token_endpoint_auth_method").GetString(),
                Is.EqualTo("none")
            );
        }
    }

    [Test]
    public async Task Redirect_page_sends_the_browser_on_to_custos_with_the_query()
    {
        const string query = "?state=s%3E1&session_state=x&code=a%22%3Cb";
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/oauth2callback" + query);
        var html = await response.Content.ReadAsStringAsync();

        var forward = "custos://oauth2callback" + query;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            Assert.That(response.Headers.GetValues("Referrer-Policy"), Is.EqualTo(["no-referrer"]));
            Assert.That(html, Does.Contain("Custos completes the login. You can close this page."));
            Assert.That(Decoded(RefreshUrl().Match(html)), Is.EqualTo(forward));
            Assert.That(Decoded(Link().Match(html)), Is.EqualTo(forward));
            Assert.That(html, Does.Contain("s%3E1&amp;session_state"), "The URL is HTML-encoded.");
        }
    }

    [Test]
    public async Task Redirect_page_without_a_query_is_a_bad_request()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/oauth2callback");
        var html = await response.Content.ReadAsStringAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(html, Does.Not.Contain("custos://"));
        }
    }

    private static string Decoded(Match match) =>
        WebUtility.HtmlDecode(match.Success ? match.Groups[1].Value : "");

    [GeneratedRegex("content=\"0;url=([^\"]*)\"")]
    private static partial Regex RefreshUrl();

    [GeneratedRegex("<a href=\"([^\"]*)\">")]
    private static partial Regex Link();

    private async Task<JsonElement> GetJsonAsync(string path)
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync(path);
        Assert.That(response.IsSuccessStatusCode, Is.True, path);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }
}
