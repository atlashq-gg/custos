using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Web;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Optio.Discord;
using Optio.Endpoints;
using Optio.Events;
using Optio.Grants;
using Optio.Harness;
using Optio.Queries;
using Optio.Storage;
using Optio.Streams;
using Optio.Tokens;

namespace Optio.Tests.Infrastructure;

/// <summary>
/// Optio in the test host, with a fake authorization server for the token exchange and a fake
/// upload API of the server. The tokens of Custos are signed with a test key. With
/// <paramref name="stream"/>, the stream is on, with <see cref="Members"/> as Discord and
/// <see cref="Time"/> as the clock. With <paramref name="broker"/>, Optio reads the events from
/// that broker. Without it, Optio has no broker. The query needs the database: with
/// <paramref name="query"/>, Optio has one, and the role <see cref="FakeMembers.ReadRole"/> may
/// ask.
/// </summary>
internal sealed class OptioFactory(
    bool stream = false,
    string? broker = null,
    bool query = false,
    Dictionary<string, string>? settings = null,
    bool database = false
) : WebApplicationFactory<Program>
{
    public const string PublicBaseUrl = "http://optio.test";
    public const string Issuer = "http://idp.test/realms/custos";
    public const string TokenEndpoint = Issuer + "/protocol/openid-connect/token";
    public const string ClientId = PublicBaseUrl + "/.well-known/custos-client";
    public const string Secret = "optio-secret";
    public const string UploadApiUrl = "http://server.test/api/v1/uploads";
    public const int UploadMaxBytes = 16 * 1024;

    private static readonly SymmetricSecurityKey SigningKey = new(new byte[32]) { KeyId = "test" };

    public FakeAuthorizationServer AuthorizationServer { get; } = new();

    public FakeUploadApi UploadApi { get; } = new();

    public FakeMembers Members { get; } = new();

    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    /// <summary>The model of the queries, with <paramref name="query"/>.</summary>
    public FakeModel Model { get; } = new();

    /// <summary>The MCP services of the queries, with <paramref name="query"/>.</summary>
    public FakeTools Tools { get; } = new();

    /// <summary>The current war of the memories.</summary>
    public FakeWar War { get; } = new();

    /// <summary>Waits until Optio has made the stream on the broker.</summary>
    public async Task WaitForStreamAsync()
    {
        var events = Services.GetRequiredService<EventStream>();
        for (var i = 0; !events.IsReady; i++)
        {
            Assert.That(i, Is.LessThan(200), "The stream is not ready.");
            await Task.Delay(50);
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Optio:PublicBaseUrl", PublicBaseUrl);
        builder.UseSetting("Optio:Authority", Issuer);
        builder.UseSetting("Optio:Scopes:0", "openid");
        builder.UseSetting("Optio:Scopes:1", "custos:client");
        builder.UseSetting("Optio:OptioClientSecret", Secret);
        builder.UseSetting("Optio:UploadApiUrl", UploadApiUrl);
        builder.UseSetting("Optio:UploadMaxBytes", UploadMaxBytes.ToString());
        if (stream)
        {
            // Nothing listens on port 1.
            builder.UseSetting(
                "ConnectionStrings:events",
                broker ?? "nats://optio:optio@127.0.0.1:1"
            );
            builder.UseSetting("Optio:DiscordToken", "test");
        }
        if (query)
        {
            builder.UseSetting("Optio:ClaudeApiKey", "test");
            builder.UseSetting("Optio:SystemPrompt", "You help the players of a guild.");
            builder.UseSetting("Optio:McpServices:0:Name", "custos");
            builder.UseSetting("Optio:McpServices:0:Url", "http://server.test/mcp");
            builder.UseSetting("Optio:McpServices:0:ReadScope", "custos:read");
        }
        if (database || query)
            builder.UseSetting("ConnectionStrings:optio", Postgres.NewDatabase());
        foreach (var (key, value) in settings ?? [])
            builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            services
                .AddHttpClient<TokenExchange>()
                .ConfigurePrimaryHttpMessageHandler(() => AuthorizationServer);
            // Only a grant key registers the grant.
            if (settings?.ContainsKey("Optio:GrantKeys:0") == true)
            {
                services
                    .AddHttpClient<GrantFlow>()
                    .ConfigurePrimaryHttpMessageHandler(() => AuthorizationServer);
            }
            services
                .AddHttpClient<UploadRelay>()
                .ConfigurePrimaryHttpMessageHandler(() => UploadApi);
            services.AddSingleton<ICurrentWar>(War);
            services.ConfigureAll<HttpStandardResilienceOptions>(resilience =>
                resilience.Retry.Delay = TimeSpan.Zero
            );
            if (stream)
            {
                services.AddSingleton<IMemberDirectory>(Members);
                services.AddSingleton<TimeProvider>(Time);
                // The fake members need no start. Optio makes the stream only on a broker.
                services.RemoveAll<IHostedService>();
                if (database || query)
                    services.AddHostedService<DatabaseMigrator>();
                if (broker is not null)
                    services.AddHostedService(s => s.GetRequiredService<EventStream>());
                if (query)
                {
                    services.AddHostedService<QueryRoleSeed>();
                    services.AddSingleton<IModelClient>(Model);
                    services.AddSingleton<IToolSource>(Tools);
                    if (broker is not null)
                        services.AddHostedService(s => s.GetRequiredService<QueryService>());
                }
            }
            services.PostConfigureAll<JwtBearerOptions>(jwt =>
            {
                var metadata = new OpenIdConnectConfiguration
                {
                    Issuer = Issuer,
                    TokenEndpoint = TokenEndpoint,
                };
                metadata.SigningKeys.Add(SigningKey);
                jwt.Configuration = metadata;
                jwt.ConfigurationManager =
                    new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
            });
        });
    }

    /// <summary>
    /// A client with a token of Custos for the user <paramref name="subject"/>: the audience
    /// <paramref name="audience"/> and the client <paramref name="azp"/>.
    /// </summary>
    public HttpClient CreateCustosClient(
        string subject = "dev",
        string azp = ClientId,
        string audience = "optio",
        params Claim[] claims
    )
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            CustosToken(subject, azp, audience, claims)
        );
        return client;
    }

    /// <summary>A client of a member of <see cref="FakeMembers.Guild"/> with a token of
    /// Custos.</summary>
    public HttpClient CreateMemberClient(ulong user = FakeMembers.Reader, string? sid = null) =>
        CreateCustosClient(
            claims:
            [
                new Claim("active_guild", FakeMembers.Guild.ToString()),
                new Claim("discord_id", user.ToString()),
                .. sid is null ? Array.Empty<Claim>() : [new Claim("sid", sid)],
            ]
        );

    public static string CustosToken(
        string subject,
        string azp = ClientId,
        string aud = "optio",
        params Claim[] claims
    ) =>
        new JsonWebTokenHandler().CreateToken(
            new SecurityTokenDescriptor
            {
                Issuer = Issuer,
                Audience = aud,
                Subject = new ClaimsIdentity([
                    new Claim("sub", subject),
                    new Claim("azp", azp),
                    .. claims,
                ]),
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(
                    SigningKey,
                    SecurityAlgorithms.HmacSha256
                ),
            }
        );

    public static StringContent OctetStream(string body)
    {
        var content = new StringContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(Uploads.OctetStream);
        return content;
    }
}

/// <summary>
/// The token endpoint. It answers each exchange with <c>exchanged-{n}</c>, or with <see
/// cref="Status"/> when it is not 200.
/// </summary>
internal sealed class FakeAuthorizationServer : HttpMessageHandler
{
    public List<(string? Authorization, Dictionary<string, string> Form)> Requests { get; } = [];

    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    /// <summary>The answer to a refresh of a grant (<c>grant_type=refresh_token</c>): a status
    /// and a JSON body.</summary>
    public (HttpStatusCode Status, string Body) Refresh { get; set; } =
        (HttpStatusCode.OK, """{"access_token":"refreshed","refresh_token":"offline-2"}""");

    /// <summary>With true, each refresh token works one time, as in Keycloak with "Revoke
    /// Refresh Token" on. A refresh gives the new token <c>offline-r1</c>, <c>offline-r2</c>, and
    /// so on, and a second use of a token gets <c>invalid_grant</c>. A refresh waits for
    /// <see cref="RefreshDelay"/>, so that two refreshes can meet.</summary>
    public bool OneUseRefresh { get; set; }

    public TimeSpan RefreshDelay { get; set; }

    private readonly HashSet<string> _usedRefreshTokens = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        var form = HttpUtility.ParseQueryString(
            await request.Content!.ReadAsStringAsync(cancellationToken)
        );
        lock (Requests)
            Requests.Add(
                (
                    request.Headers.Authorization?.ToString(),
                    form.AllKeys.ToDictionary(k => k!, k => form[k]!)
                )
            );
        if (form["grant_type"] == "refresh_token")
        {
            var (status, body) = Refresh;
            if (OneUseRefresh)
            {
                await Task.Delay(RefreshDelay, cancellationToken);
                lock (_usedRefreshTokens)
                {
                    (status, body) = _usedRefreshTokens.Add(form["refresh_token"]!)
                        ? (
                            HttpStatusCode.OK,
                            System.Text.Json.JsonSerializer.Serialize(
                                new
                                {
                                    access_token = "refreshed",
                                    refresh_token = $"offline-r{_usedRefreshTokens.Count}",
                                }
                            )
                        )
                        : (HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
                }
            }
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
        return Status != HttpStatusCode.OK
            ? new HttpResponseMessage(Status)
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $"{{\"access_token\":\"exchanged-{Requests.Count}\",\"expires_in\":300}}",
                    Encoding.UTF8,
                    "application/json"
                ),
            };
    }
}

/// <summary>
/// The upload API of the server. It keeps each request and answers with <see cref="Respond"/>.
/// </summary>
internal sealed class FakeUploadApi : HttpMessageHandler
{
    public List<(string? Authorization, string? ContentType, byte[] Body)> Requests { get; } = [];

    public Func<HttpResponseMessage> Respond { get; set; } =
        () =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"status\":\"accepted\"}",
                    Encoding.UTF8,
                    "application/json"
                ),
            };

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
        Requests.Add(
            (
                request.Headers.Authorization?.ToString(),
                request.Content.Headers.ContentType?.ToString(),
                body
            )
        );
        return Respond();
    }
}

/// <summary>Gives the role <see cref="FakeMembers.ReadRole"/> the query, after the
/// migration.</summary>
internal sealed class QueryRoleSeed(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<GuildSettingsStore>()
            .UpdateAsync(
                FakeMembers.Guild,
                s => s with { Access = new() { QueryRoleIds = [FakeMembers.ReadRole] } },
                FakeMembers.Owner,
                cancellationToken
            );
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The current war of the tests: a new war for each factory, or null for no known
/// war.</summary>
internal sealed class FakeWar : ICurrentWar
{
    public Guid? Id { get; set; } = Guid.NewGuid();

    public Task<Guid?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(Id);
}
