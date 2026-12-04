using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Optio.Endpoints;
using Optio.Grants;
using Optio.Tests.Infrastructure;
using Optio.Tokens;

namespace Optio.Tests;

/// <summary>
/// The logins against Keycloak with the development realm. The login of
/// spec/02-authentication.md: Keycloak gets the Client ID Metadata Document of Custos from Optio,
/// and Optio exchanges the token of Custos for a token of the upload API. The offline grant of a
/// user to Optio (#141): a refresh of the offline token gives a token that Optio can exchange,
/// and the user gives and revokes the grant through the endpoints of Optio. The browser part is
/// done with plain HTTP requests. Needs Docker.
/// </summary>
[Category("Integration")]
public sealed partial class KeycloakLoginTests
{
    private const string Realm = "custos";
    private const string ContainerHost = "host.testcontainers.internal";
    private const string ServerResource = "http://server.test/mcp";
    private const string DevDiscordId = "123456789012345678";

    private int _port;
    private IContainer _keycloak = null!;
    private KestrelFactory _optio = null!;

    private string KeycloakOrigin => $"http://localhost:{_keycloak.GetMappedPublicPort(8080)}";

    private string GrantRedirect => $"http://localhost:{_port}/grant/callback";

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        _port = FreePort();
        await TestcontainersSettings.ExposeHostPortsAsync((ushort)_port);

        _keycloak = new ContainerBuilder("quay.io/keycloak/keycloak:26.8.2")
            .WithCommand("start-dev", "--features=cimd,resource-indicators", "--import-realm")
            .WithResourceMapping(
                FilePath.Of(
                    Path.Combine(AppContext.BaseDirectory, "keycloak", "custos-realm.json")
                ),
                DirectoryPath.Of("/opt/keycloak/data/import/")
            )
            .WithEnvironment("CUSTOS_CIMD_HOST", ContainerHost)
            .WithEnvironment("CUSTOS_MCP_RESOURCE", ServerResource)
            .WithEnvironment("OPTIO_CLIENT_SECRET", OptioFactory.Secret)
            .WithEnvironment("OPTIO_GRANT_REDIRECT", GrantRedirect)
            .WithEnvironment("KC_BOOTSTRAP_ADMIN_USERNAME", "admin")
            .WithEnvironment("KC_BOOTSTRAP_ADMIN_PASSWORD", "admin")
            .WithPortBinding(8080, assignRandomHostPort: true)
            .WithWaitStrategy(
                Wait.ForUnixContainer()
                    .UntilHttpRequestIsSucceeded(r => r.ForPort(8080).ForPath($"/realms/{Realm}"))
            )
            .Build();
        await _keycloak.StartAsync();
        await SetDiscordIdAsync();

        _optio = new KestrelFactory(_port, $"{KeycloakOrigin}/realms/{Realm}");
        _optio.UseKestrel(_port);
        _optio.StartServer();
    }

    [OneTimeTearDown]
    public async Task StopAsync()
    {
        await _optio.DisposeAsync();
        await _keycloak.DisposeAsync();
    }

    [Test]
    public async Task Custos_logs_in_through_optio_and_the_upload_has_a_token_of_the_server()
    {
        using var http = new HttpClient(new CookieJar());
        var discovery = await http.GetFromJsonAsync<JsonElement>(
            $"http://localhost:{_port}/.well-known/custos-configuration"
        );
        var openid = await http.GetFromJsonAsync<JsonElement>(
            discovery.GetProperty("openid_configuration").GetString()!
        );
        var scopes = string.Join(
            ' ',
            discovery.GetProperty("scopes").EnumerateArray().Select(s => s.GetString())
        );

        var token = (
            await LoginAsync(
                http,
                openid,
                discovery.GetProperty("client_id").GetString()!,
                scopes,
                discovery.GetProperty("redirect_uri").GetString()!
            )
        )
            .GetProperty("access_token")
            .GetString()!;
        Assert.That(Payload(token).GetProperty("aud").ToString(), Does.Contain("optio"));

        var body = new ByteArrayContent([.. "GVAS"u8]);
        body.Headers.ContentType = new MediaTypeHeaderValue(Uploads.OctetStream);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            discovery.GetProperty("upload_endpoint").GetString()
        )
        {
            Content = body,
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request);

        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.OK),
            await response.Content.ReadAsStringAsync()
        );
        var relayed = _optio.UploadApi.Requests.Single().Authorization!;
        var claims = Payload(relayed["Bearer ".Length..]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(claims.GetProperty("aud").GetString(), Is.EqualTo(ServerResource));
            Assert.That(claims.GetProperty("azp").GetString(), Is.EqualTo("optio"));
            Assert.That(claims.GetProperty("scope").GetString(), Is.EqualTo("custos:write"));
            Assert.That(claims.GetProperty("discord_id").GetString(), Is.EqualTo(DevDiscordId));
        }
    }

    [Test]
    public async Task Older_custos_logs_in_with_the_redirect_uri_of_its_scheme()
    {
        using var http = new HttpClient(new CookieJar());
        var discovery = await http.GetFromJsonAsync<JsonElement>(
            $"http://localhost:{_port}/.well-known/custos-configuration"
        );
        var openid = await http.GetFromJsonAsync<JsonElement>(
            discovery.GetProperty("openid_configuration").GetString()!
        );

        var token = await LoginAsync(
            http,
            openid,
            discovery.GetProperty("client_id").GetString()!,
            "openid custos:client",
            ClientMetadata.RedirectUri
        );

        Assert.That(token.TryGetProperty("access_token", out _), Is.True);
    }

    [Test]
    public async Task Refresh_of_the_offline_grant_gives_a_token_that_optio_can_exchange()
    {
        using var http = new HttpClient(new CookieJar());
        var openid = await http.GetFromJsonAsync<JsonElement>(
            $"{KeycloakOrigin}/realms/{Realm}/.well-known/openid-configuration"
        );

        var grant = await LoginAsync(
            http,
            openid,
            "optio",
            "openid offline_access custos:client custos:read custos:write",
            GrantRedirect,
            OptioFactory.Secret
        );
        var offline = grant.GetProperty("refresh_token").GetString()!;
        var refreshed = await OptioTokenAsync(
            http,
            openid,
            new() { ["grant_type"] = "refresh_token", ["refresh_token"] = offline }
        );
        var access = refreshed.GetProperty("access_token").GetString()!;
        var exchange = _optio.Services.GetRequiredService<TokenExchange>();
        var read = await exchange.ExchangeAsync(access, "custos:read", default);
        var write = await exchange.ExchangeAsync(access, "custos:write", default);

        // The revocation of the offline token ends the offline session.
        using var revocation = await http.PostAsync(
            openid.GetProperty("revocation_endpoint").GetString(),
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["client_id"] = "optio",
                    ["client_secret"] = OptioFactory.Secret,
                    ["token"] = refreshed.GetProperty("refresh_token").GetString()!,
                    ["token_type_hint"] = "refresh_token",
                }
            )
        );
        using var after = await http.PostAsync(
            openid.GetProperty("token_endpoint").GetString(),
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["client_id"] = "optio",
                    ["client_secret"] = OptioFactory.Secret,
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = offline,
                }
            )
        );

        Assert.That(read, Is.Not.Null, "Keycloak refused the exchange for custos:read.");
        Assert.That(write, Is.Not.Null, "Keycloak refused the exchange for custos:write.");
        var accessClaims = Payload(access);
        var readClaims = Payload(read!);
        var writeClaims = Payload(write!);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Payload(offline).GetProperty("typ").GetString(), Is.EqualTo("Offline"));
            Assert.That(accessClaims.GetProperty("aud").ToString(), Does.Contain("optio"));
            Assert.That(accessClaims.GetProperty("azp").GetString(), Is.EqualTo("optio"));
            Assert.That(
                accessClaims.GetProperty("discord_id").GetString(),
                Is.EqualTo(DevDiscordId)
            );
            Assert.That(readClaims.GetProperty("aud").GetString(), Is.EqualTo(ServerResource));
            Assert.That(readClaims.GetProperty("azp").GetString(), Is.EqualTo("optio"));
            Assert.That(readClaims.GetProperty("scope").GetString(), Is.EqualTo("custos:read"));
            Assert.That(readClaims.GetProperty("discord_id").GetString(), Is.EqualTo(DevDiscordId));
            Assert.That(writeClaims.GetProperty("scope").GetString(), Is.EqualTo("custos:write"));
            Assert.That(revocation.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }
    }

    [Test]
    public async Task User_gives_and_revokes_the_grant_through_optio()
    {
        using var http = new HttpClient(new CookieJar());
        var grants = _optio.Services.GetRequiredService<GrantFlow>();
        var user = ulong.Parse(DevDiscordId, CultureInfo.InvariantCulture);

        var first = await GrantAsync(http, grants.Link(user));
        var firstToken = await StoredTokenAsync(user);
        // A second grant in the same browser session replaces the first, and still works.
        var second = await GrantAsync(http, grants.Link(user));
        var secondToken = await StoredTokenAsync(user);
        var other = await GrantAsync(http, grants.Link(user + 1));
        var otherToken = await StoredTokenAsync(user + 1);
        // The login of the user on the link of another user does not end the own grant.
        var refreshed = await RefreshAsync(http, secondToken!);
        using var broken = await http.GetAsync($"http://localhost:{_port}/grant?s=v1.x.y.z");
        var revoked = await grants.RevokeAsync(user, default);
        var afterRevoke = await RefreshAsync(http, secondToken!);
        var again = await grants.RevokeAsync(user, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first, Does.Contain("Optio has your grant"));
            Assert.That(Payload(firstToken!).GetProperty("typ").GetString(), Is.EqualTo("Offline"));
            Assert.That(second, Does.Contain("Optio has your grant"));
            Assert.That(secondToken, Is.Not.EqualTo(firstToken));
            Assert.That(refreshed, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(other, Does.Contain("a different user"));
            Assert.That(otherToken, Is.Null);
            Assert.That(broken.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await broken.Content.ReadAsStringAsync(), Does.Contain("not valid"));
            Assert.That(revoked, Is.True);
            Assert.That(afterRevoke, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(again, Is.False);
        }
    }

    [Test]
    public async Task Refresh_through_optio_gives_a_token_for_the_exchange_until_a_revocation()
    {
        using var http = new HttpClient(new CookieJar());
        var grants = _optio.Services.GetRequiredService<GrantFlow>();
        var user = ulong.Parse(DevDiscordId, CultureInfo.InvariantCulture);
        await GrantAsync(http, grants.Link(user));

        var (refreshed, access) = await grants.RefreshAsync(user, default);
        var read = await _optio
            .Services.GetRequiredService<TokenExchange>()
            .ExchangeAsync(access!, "custos:read", default);
        // The user ends the offline session at Keycloak, with no change in Optio.
        var openid = await http.GetFromJsonAsync<JsonElement>(
            $"{KeycloakOrigin}/realms/{Realm}/.well-known/openid-configuration"
        );
        using var revocation = await http.PostAsync(
            openid.GetProperty("revocation_endpoint").GetString(),
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["client_id"] = "optio",
                    ["client_secret"] = OptioFactory.Secret,
                    ["token"] = (await StoredTokenAsync(user))!,
                    ["token_type_hint"] = "refresh_token",
                }
            )
        );
        var (ended, _) = await grants.RefreshAsync(user, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(refreshed, Is.EqualTo(RefreshOutcome.Refreshed));
            Assert.That(Payload(access!).GetProperty("aud").ToString(), Does.Contain("optio"));
            Assert.That(read, Is.Not.Null);
            Assert.That(revocation.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(ended, Is.EqualTo(RefreshOutcome.Ended));
            Assert.That(await StoredTokenAsync(user), Is.Null);
        }
    }

    /// <summary>The way of a browser from a grant link to the page of the callback. Keycloak
    /// shows the login form only when the browser has no session.</summary>
    private async Task<string> GrantAsync(HttpClient http, string link)
    {
        using var start = await http.GetAsync(link);
        Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        using var authorize = await http.GetAsync(start.Headers.Location);
        var callback =
            authorize.StatusCode == HttpStatusCode.Found
                ? authorize.Headers.Location!.ToString()
                : await PostFormAsync(
                    http,
                    FormAction(await authorize.Content.ReadAsStringAsync()),
                    new() { ["username"] = "dev", ["password"] = "dev" }
                );
        Assert.That(callback, Does.StartWith(GrantRedirect));
        using var page = await http.GetAsync(callback);
        return await page.Content.ReadAsStringAsync();
    }

    /// <summary>The offline token that Optio keeps for the user, decrypted, or null.</summary>
    private async Task<string?> StoredTokenAsync(ulong user)
    {
        await using var scope = _optio.Services.CreateAsyncScope();
        var grant = await scope
            .ServiceProvider.GetRequiredService<GrantStore>()
            .GetAsync(user, default);
        return grant is null
            ? null
            : _optio
                .Services.GetRequiredService<GrantCipher>()
                .Decrypt(grant.Token, GrantFlow.Context(user));
    }

    /// <summary>The status of a refresh of an offline token by the client optio.</summary>
    private async Task<HttpStatusCode> RefreshAsync(HttpClient http, string token)
    {
        var openid = await http.GetFromJsonAsync<JsonElement>(
            $"{KeycloakOrigin}/realms/{Realm}/.well-known/openid-configuration"
        );
        using var response = await http.PostAsync(
            openid.GetProperty("token_endpoint").GetString(),
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["client_id"] = "optio",
                    ["client_secret"] = OptioFactory.Secret,
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = token,
                }
            )
        );
        return response.StatusCode;
    }

    /// <summary>A request of the client optio to the token endpoint. Gives the
    /// response.</summary>
    private static async Task<JsonElement> OptioTokenAsync(
        HttpClient http,
        JsonElement openid,
        Dictionary<string, string> form
    )
    {
        form["client_id"] = "optio";
        form["client_secret"] = OptioFactory.Secret;
        using var response = await http.PostAsync(
            openid.GetProperty("token_endpoint").GetString(),
            new FormUrlEncodedContent(form)
        );
        var token = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(token.TryGetProperty("access_token", out _), Is.True, $"{token}");
        return token;
    }

    /// <summary>
    /// The login of a browser and the code exchange, with PKCE, and the secret of a confidential
    /// client. Gives the response of the token endpoint.
    /// </summary>
    private async Task<JsonElement> LoginAsync(
        HttpClient http,
        JsonElement openid,
        string clientId,
        string scope,
        string redirectUri,
        string? secret = null
    )
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        var login = await http.GetStringAsync(
            $"{openid.GetProperty("authorization_endpoint").GetString()}?response_type=code"
                + $"&client_id={Uri.EscapeDataString(clientId)}"
                + $"&redirect_uri={Uri.EscapeDataString(redirectUri)}"
                + $"&scope={Uri.EscapeDataString(scope)}&state=s1"
                + $"&code_challenge={challenge}&code_challenge_method=S256"
        );
        var location = await PostFormAsync(
            http,
            FormAction(login),
            new() { ["username"] = "dev", ["password"] = "dev" }
        );
        if (!location.StartsWith(redirectUri, StringComparison.Ordinal))
        {
            var consent = await http.GetStringAsync(location);
            location = await PostFormAsync(
                http,
                FormAction(consent),
                new() { ["accept"] = "Yes", ["code"] = HiddenCode().Match(consent).Groups[1].Value }
            );
        }
        Assert.That(location, Does.StartWith(redirectUri));

        var code = System.Web.HttpUtility.ParseQueryString(new Uri(location).Query)["code"]!;
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["code"] = code,
            ["code_verifier"] = verifier,
        };
        if (secret is not null)
            form["client_secret"] = secret;
        using var response = await http.PostAsync(
            openid.GetProperty("token_endpoint").GetString(),
            new FormUrlEncodedContent(form)
        );
        var token = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(token.TryGetProperty("access_token", out _), Is.True, $"{token}");
        return token;
    }

    /// <summary>Sets the user attribute <c>discord_id</c> of the user dev.</summary>
    private async Task SetDiscordIdAsync()
    {
        using var http = new HttpClient();
        using var login = await http.PostAsync(
            $"{KeycloakOrigin}/realms/master/protocol/openid-connect/token",
            new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "password",
                    ["client_id"] = "admin-cli",
                    ["username"] = "admin",
                    ["password"] = "admin",
                }
            )
        );
        var admin = await login.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            admin.GetProperty("access_token").GetString()
        );
        var users = $"{KeycloakOrigin}/admin/realms/{Realm}/users";
        var user = (
            await http.GetFromJsonAsync<JsonElement[]>($"{users}?username=dev&exact=true")
        )!.Single();
        var changed = System.Text.Json.Nodes.JsonNode.Parse(user.GetRawText())!;
        changed["attributes"] = new System.Text.Json.Nodes.JsonObject
        {
            ["discord_id"] = new System.Text.Json.Nodes.JsonArray(DevDiscordId),
        };
        using var update = await http.PutAsJsonAsync(
            $"{users}/{user.GetProperty("id").GetString()}",
            changed
        );
        Assert.That(update.IsSuccessStatusCode, Is.True);
    }

    private static JsonElement Payload(string jwt)
    {
        var part = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        return JsonDocument
            .Parse(Convert.FromBase64String(part.PadRight((part.Length + 3) / 4 * 4, '=')))
            .RootElement;
    }

    private static async Task<string> PostFormAsync(
        HttpClient http,
        string action,
        Dictionary<string, string> form
    )
    {
        using var response = await http.PostAsync(action, new FormUrlEncodedContent(form));
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Found),
            await response.Content.ReadAsStringAsync()
        );
        return response.Headers.Location!.ToString();
    }

    private string FormAction(string html)
    {
        var action = WebUtility.HtmlDecode(FormActionPattern().Match(html).Groups[1].Value);
        return action.StartsWith('/') ? $"{KeycloakOrigin}{action}" : action;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [GeneratedRegex("<form[^>]*action=\"([^\"]+)\"")]
    private static partial Regex FormActionPattern();

    [GeneratedRegex("name=\"code\" value=\"([^\"]+)\"")]
    private static partial Regex HiddenCode();

    /// <summary>
    /// Keeps cookies as a browser does on localhost. Keycloak marks its cookies Secure, and a
    /// browser sends them to http://localhost, but <see cref="CookieContainer"/> does not.
    /// </summary>
    private sealed class CookieJar()
        : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        private readonly Dictionary<string, string> _cookies = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            if (_cookies.Count > 0)
                request.Headers.Add(
                    "Cookie",
                    string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}"))
                );
            var response = await base.SendAsync(request, cancellationToken);
            foreach (
                var header in response.Headers.TryGetValues("Set-Cookie", out var values)
                    ? values
                    : []
            )
            {
                var pair = header.Split(';', 2)[0].Split('=', 2);
                _cookies[pair[0]] = pair[1];
            }
            return response;
        }
    }

    /// <summary>Optio on Kestrel with the real realm, and a fake upload API.</summary>
    private sealed class KestrelFactory(int port, string authority) : WebApplicationFactory<Program>
    {
        public FakeUploadApi UploadApi { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Optio:PublicBaseUrl", $"http://localhost:{port}");
            builder.UseSetting(
                "Optio:CustosClientId",
                $"http://{ContainerHost}:{port}/.well-known/custos-client"
            );
            builder.UseSetting("Optio:Authority", authority);
            builder.UseSetting("Optio:Scopes:0", "openid");
            builder.UseSetting("Optio:Scopes:1", "custos:client");
            builder.UseSetting("Optio:OptioClientSecret", OptioFactory.Secret);
            builder.UseSetting("Optio:UploadApiUrl", "http://server.test/api/v1/uploads");
            builder.UseSetting("ConnectionStrings:optio", Postgres.NewDatabase());
            builder.UseSetting("Optio:GrantKeys:0", Convert.ToBase64String(new byte[32]));
            builder.UseSetting("Optio:McpServices:0:Name", "custos");
            builder.UseSetting("Optio:McpServices:0:Url", ServerResource);
            builder.UseSetting("Optio:McpServices:0:ReadScope", "custos:read");
            builder.UseSetting("Optio:McpServices:0:WriteScope", "custos:write");
            builder.ConfigureTestServices(services =>
                services
                    .AddHttpClient<UploadRelay>()
                    .ConfigurePrimaryHttpMessageHandler(() => UploadApi)
            );
        }
    }
}
