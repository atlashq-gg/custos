using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Optio.Storage;
using Optio.Tokens;

namespace Optio.Grants;

/// <summary>The end of a grant callback.</summary>
internal enum GrantOutcome
{
    /// <summary>Optio keeps the grant.</summary>
    Granted,

    /// <summary>The link is not valid, or it expired.</summary>
    InvalidLink,

    /// <summary>The user logged in as another user than the user of the link.</summary>
    OtherUser,

    /// <summary>The user or the authorization server refused, or gave no offline
    /// token.</summary>
    Refused,
}

/// <summary>The end of a refresh of a grant.</summary>
internal enum RefreshOutcome
{
    /// <summary>The authorization server gave a new access token.</summary>
    Refreshed,

    /// <summary>The user has no grant.</summary>
    NoGrant,

    /// <summary>The authorization server refused the grant: it was revoked, or it was not used
    /// for too long. Optio deleted the grant.</summary>
    Ended,

    /// <summary>The authorization server did not answer. The grant stays.</summary>
    Unavailable,
}

/// <summary>
/// The offline grant of a user to Optio (ADR 0009). <c>/optio grant</c> gives a link to
/// <see cref="StartPath"/>, which sends the browser to the authorization server for the code flow
/// of the client optio with PKCE. <see cref="CallbackPath"/> gets the tokens, refuses a token of
/// another user than the user of the link, and keeps the offline token encrypted. The state of a
/// link is encrypted too, with the user, the PKCE verifier, and the end of the link, so no table
/// holds it. The grant requests the scopes of Custos, <c>offline_access</c>, and the read scope
/// and the write scope of each MCP service. Each run of a scheduled query refreshes the grant
/// (<see cref="RefreshAsync"/>).
/// </summary>
internal sealed partial class GrantFlow(
    HttpClient http,
    IOptions<OptioOptions> options,
    IOptionsMonitor<JwtBearerOptions> jwt,
    GrantCipher cipher,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<GrantFlow> logger
)
{
    public const string StartPath = "/grant";
    public const string CallbackPath = "/grant/callback";

    /// <summary>How long a link of <c>/optio grant</c> works.</summary>
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(10);

    private const string StateContext = "grant-state";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private sealed record LinkState(ulong User, string Verifier, long Expires);

    private sealed record TokenResponse(
        string? AccessToken,
        string? RefreshToken,
        string? Scope,
        string? Error
    );

    /// <summary>The scopes of a grant.</summary>
    public string Scopes =>
        string.Join(
            ' ',
            options
                .Value.Scopes.Append("offline_access")
                .Concat(options.Value.McpServices.Select(s => s.ReadScope))
                .Concat(options.Value.McpServices.Select(s => s.WriteScope).OfType<string>())
                .Distinct()
        );

    private string RedirectUri => OptioOptions.Combine(options.Value.PublicBaseUrl, CallbackPath);

    /// <summary>A new link of the grant for <paramref name="user"/>.</summary>
    public string Link(ulong user)
    {
        var state = new LinkState(
            user,
            Base64Url(RandomNumberGenerator.GetBytes(32)),
            (time.GetUtcNow() + LinkLifetime).ToUnixTimeSeconds()
        );
        var text = cipher.Encrypt(JsonSerializer.Serialize(state, Json), StateContext);
        return OptioOptions.Combine(options.Value.PublicBaseUrl, $"{StartPath}?s={text}");
    }

    /// <summary>The URL of the authorization server for the state of a link, or null when the
    /// link is not valid or expired.</summary>
    public async Task<string?> AuthorizationUrlAsync(
        string? state,
        CancellationToken cancellationToken
    )
    {
        if (Read(state) is not { } link)
            return null;
        var metadata = await MetadataAsync(cancellationToken);
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(link.Verifier)));
        return metadata.AuthorizationEndpoint
            + $"?response_type=code&client_id={Uri.EscapeDataString(options.Value.OptioClientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}"
            + $"&scope={Uri.EscapeDataString(Scopes)}&state={Uri.EscapeDataString(state!)}"
            + $"&code_challenge={challenge}&code_challenge_method=S256";
    }

    /// <summary>
    /// Ends the code flow: gets the tokens with the code, validates the access token, refuses a
    /// token of another user, and keeps the offline token. A grant replaces an earlier grant of
    /// the user. Optio revokes the earlier token when it has another session.
    /// </summary>
    public async Task<GrantOutcome> CallbackAsync(
        string? state,
        string? code,
        CancellationToken cancellationToken
    )
    {
        if (Read(state) is not { } link)
            return GrantOutcome.InvalidLink;
        if (string.IsNullOrEmpty(code))
            return GrantOutcome.Refused;

        var o = options.Value;
        var metadata = await MetadataAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, metadata.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["redirect_uri"] = RedirectUri,
                    ["code_verifier"] = link.Verifier,
                }
            ),
        };
        request.Headers.Authorization = TokenExchange.ClientAuthentication(o);
        using var response = await http.SendAsync(request, cancellationToken);
        var tokens = response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<TokenResponse>(Json, cancellationToken)
            : null;
        if (
            tokens is not { AccessToken: { } access, RefreshToken: { } offline }
            || !(tokens.Scope ?? "").Split(' ').Contains("offline_access")
        )
        {
            LogRefused(logger, (int)response.StatusCode);
            return GrantOutcome.Refused;
        }

        var parameters = jwt.Get(JwtBearerDefaults.AuthenticationScheme)
            .TokenValidationParameters.Clone();
        parameters.IssuerSigningKeys = metadata.SigningKeys;
        var validated = await new JsonWebTokenHandler().ValidateTokenAsync(access, parameters);
        if (!validated.IsValid)
        {
            LogRefused(logger, (int)response.StatusCode);
            return GrantOutcome.Refused;
        }
        var user = validated.ClaimsIdentity.FindFirst(TokenClaims.DiscordId)?.Value;
        // No revocation of the token of the other user: it can share the offline session of a
        // grant of that user, and a link of an attacker must not end that grant.
        if (user != link.User.ToString(CultureInfo.InvariantCulture))
            return GrantOutcome.OtherUser;

        var now = time.GetUtcNow();
        UserGrantRow? earlier;
        await using (var scope = scopes.CreateAsyncScope())
        {
            earlier = await scope
                .ServiceProvider.GetRequiredService<GrantStore>()
                .SaveAsync(
                    new UserGrantRow
                    {
                        UserId = (long)link.User,
                        Token = cipher.Encrypt(offline, Context(link.User)),
                        Scopes = tokens.Scope!,
                        Subject = validated.ClaimsIdentity.FindFirst("sub")?.Value ?? "",
                        CreatedAt = now,
                        RefreshedAt = now,
                    },
                    cancellationToken
                );
        }
        // A new grant in the same browser session can have the offline session of the earlier
        // grant. A revocation of the earlier token would then end the new grant too.
        if (
            earlier is not null
            && cipher.Decrypt(earlier.Token, Context(link.User)) is { } earlierToken
            && Session(earlierToken) != Session(offline)
        )
        {
            await RevokeTokenAsync(earlierToken, cancellationToken);
        }
        LogGranted(logger, link.User);
        return GrantOutcome.Granted;
    }

    /// <summary>The grant of the user, or null.</summary>
    public async Task<UserGrantRow?> GetAsync(ulong user, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<GrantStore>()
            .GetAsync(user, cancellationToken);
    }

    /// <summary>Deletes the grant of the user, and revokes its token at the authorization
    /// server. False when the user has no grant.</summary>
    public async Task<bool> RevokeAsync(ulong user, CancellationToken cancellationToken)
    {
        UserGrantRow? grant;
        await using (var scope = scopes.CreateAsyncScope())
        {
            grant = await scope
                .ServiceProvider.GetRequiredService<GrantStore>()
                .DeleteAsync(user, cancellationToken);
        }
        if (grant is null)
            return false;
        await RevokeAsync(grant, cancellationToken);
        LogRevoked(logger, user);
        return true;
    }

    /// <summary>
    /// Refreshes the grant of the user, and gives a new access token for the token exchange of
    /// ADR 0006. Optio keeps the new offline token and the time. A refusal with
    /// <c>invalid_grant</c> ends the grant: Optio deletes it, with no revocation, because its
    /// token can share the offline session of a new grant. A token that no key decrypts also ends
    /// the grant. Another failure leaves the grant.
    /// <para>
    /// The refresh locks the row of the grant in the database until it keeps the new token. Thus
    /// two refreshes of one grant, also in two instances, run one after the other, and each
    /// offline token goes to the authorization server one time. A new grant or a revoke waits
    /// for the refresh.
    /// </para>
    /// </summary>
    public async Task<(RefreshOutcome Outcome, string? AccessToken)> RefreshAsync(
        ulong user,
        CancellationToken cancellationToken
    )
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptioDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await RefreshLockedAsync(
            scope.ServiceProvider.GetRequiredService<GrantStore>(),
            user,
            cancellationToken
        );
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>The refresh in the transaction of <see cref="RefreshAsync"/>.</summary>
    private async Task<(RefreshOutcome Outcome, string? AccessToken)> RefreshLockedAsync(
        GrantStore store,
        ulong user,
        CancellationToken cancellationToken
    )
    {
        if (await store.LockAsync(user, cancellationToken) is not { } grant)
            return (RefreshOutcome.NoGrant, null);
        if (cipher.Decrypt(grant.Token, Context(user)) is not { } offline)
            return await EndAsync(store, user, cancellationToken);

        TokenResponse? tokens;
        try
        {
            var metadata = await MetadataAsync(cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Post, metadata.TokenEndpoint)
            {
                Content = new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["grant_type"] = "refresh_token",
                        ["refresh_token"] = offline,
                    }
                ),
            };
            request.Headers.Authorization = TokenExchange.ClientAuthentication(options.Value);
            using var response = await http.SendAsync(request, cancellationToken);
            tokens = await ReadAsync(response, cancellationToken);
            if (tokens?.Error == "invalid_grant")
                return await EndAsync(store, user, cancellationToken);
            if (!response.IsSuccessStatusCode || tokens?.AccessToken is null)
            {
                LogRefreshFailed(logger, null, (int)response.StatusCode);
                return (RefreshOutcome.Unavailable, null);
            }
        }
        catch (Exception e)
            when (e is HttpRequestException or TaskCanceledException
                && !cancellationToken.IsCancellationRequested
            )
        {
            LogRefreshFailed(logger, e, 0);
            return (RefreshOutcome.Unavailable, null);
        }

        await store.RefreshAsync(
            user,
            cipher.Encrypt(tokens.RefreshToken ?? offline, Context(user)),
            time.GetUtcNow(),
            cancellationToken
        );
        return (RefreshOutcome.Refreshed, tokens.AccessToken);
    }

    /// <summary>The token response, or null when it is not JSON.</summary>
    private static async Task<TokenResponse?> ReadAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<TokenResponse>(Json, cancellationToken);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Deletes a grant that ended.</summary>
    private async Task<(RefreshOutcome, string?)> EndAsync(
        GrantStore store,
        ulong user,
        CancellationToken cancellationToken
    )
    {
        await store.DeleteAsync(user, cancellationToken);
        LogEnded(logger, user);
        return (RefreshOutcome.Ended, null);
    }

    /// <summary>The context of the encrypted token of a user: the user ID.</summary>
    internal static string Context(ulong user) => user.ToString(CultureInfo.InvariantCulture);

    /// <summary>Revokes the token of a grant that Optio no longer keeps.</summary>
    private async Task RevokeAsync(UserGrantRow grant, CancellationToken cancellationToken)
    {
        if (cipher.Decrypt(grant.Token, Context((ulong)grant.UserId)) is { } token)
            await RevokeTokenAsync(token, cancellationToken);
    }

    /// <summary>
    /// Revokes an offline token (RFC 7009), and so ends its offline session. A failure writes a
    /// warning: the user can also end the session at the authorization server.
    /// </summary>
    private async Task RevokeTokenAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            var metadata = await MetadataAsync(cancellationToken);
            if (string.IsNullOrEmpty(metadata.RevocationEndpoint))
            {
                LogRevocationFailed(logger, null);
                return;
            }
            using var request = new HttpRequestMessage(HttpMethod.Post, metadata.RevocationEndpoint)
            {
                Content = new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["token"] = token,
                        ["token_type_hint"] = "refresh_token",
                    }
                ),
            };
            request.Headers.Authorization = TokenExchange.ClientAuthentication(options.Value);
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                LogRevocationFailed(logger, null);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogRevocationFailed(logger, e);
        }
    }

    /// <summary>The session of a token of the authorization server (<c>sid</c>), or null. The
    /// token comes from the token endpoint or from the database, so it needs no
    /// validation.</summary>
    private static string? Session(string token)
    {
        try
        {
            return new JsonWebToken(token).TryGetPayloadValue<string>("sid", out var sid)
                ? sid
                : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The state of a link, or null when it is not valid or expired.</summary>
    private LinkState? Read(string? state)
    {
        if (string.IsNullOrEmpty(state) || cipher.Decrypt(state, StateContext) is not { } json)
            return null;
        try
        {
            var link = JsonSerializer.Deserialize<LinkState>(json, Json);
            return link is not null && link.Expires > time.GetUtcNow().ToUnixTimeSeconds()
                ? link
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private Task<OpenIdConnectConfiguration> MetadataAsync(CancellationToken cancellationToken) =>
        jwt.Get(JwtBearerDefaults.AuthenticationScheme)
            .ConfigurationManager!.GetConfigurationAsync(cancellationToken);

    private static string Base64Url(byte[] bytes) =>
        System.Buffers.Text.Base64Url.EncodeToString(bytes);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The authorization server gave no offline grant, with {Status}."
    )]
    private static partial void LogRefused(ILogger logger, int status);

    [LoggerMessage(Level = LogLevel.Information, Message = "The user {UserId} gave a grant.")]
    private static partial void LogGranted(ILogger logger, ulong userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "The user {UserId} revoked the grant.")]
    private static partial void LogRevoked(ILogger logger, ulong userId);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "The grant of the user {UserId} ended at a refresh. Optio deleted it."
    )]
    private static partial void LogEnded(ILogger logger, ulong userId);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The refresh of a grant failed, with {Status}. The grant stays."
    )]
    private static partial void LogRefreshFailed(ILogger logger, Exception? exception, int status);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The revocation of an offline token at the authorization server failed."
    )]
    private static partial void LogRevocationFailed(ILogger logger, Exception? exception);
}
