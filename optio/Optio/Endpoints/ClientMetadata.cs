using System.Text.Encodings.Web;
using Microsoft.Extensions.Options;

namespace Optio.Endpoints;

/// <summary>
/// The OAuth Client ID Metadata Document of Custos. Its URL is the client ID, and the authorization
/// server gets the registration of the public client from it.
/// </summary>
public sealed record ClientMetadataDocument(
    string ClientId,
    string ClientName,
    string[] RedirectUris,
    string[] GrantTypes,
    string[] ResponseTypes,
    string TokenEndpointAuthMethod
);

/// <summary>
/// The registration of Custos: its Client ID Metadata Document, and the page that is its redirect
/// URI (spec/02-authentication.md).
/// </summary>
internal static class ClientMetadata
{
    public const string Path = "/.well-known/custos-client";

    /// <summary>The redirect URI of Custos (spec/02-authentication.md).</summary>
    public const string RedirectUri = "custos://oauth2callback";

    /// <summary>
    /// The page that is the redirect URI in the discovery document. It sends the browser on to
    /// <see cref="RedirectUri"/>, and tells the user that the login is complete.
    /// </summary>
    public const string RelayPath = "/oauth2callback";

    public static IEndpointRouteBuilder MapClientMetadata(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, (IOptions<OptioOptions> options) =>
                new ClientMetadataDocument(
                    ClientId: options.Value.ResolvedCustosClientId,
                    ClientName: "Custos",
                    // An older Custos does not read the redirect URI of the discovery document.
                    RedirectUris: [RedirectUri, options.Value.ResolvedRelayUri],
                    GrantTypes: ["authorization_code", "refresh_token"],
                    ResponseTypes: ["code"],
                    TokenEndpointAuthMethod: "none"
                )
            )
            .AllowAnonymous();

        app.MapGet(RelayPath, Relay).AllowAnonymous();

        return app;
    }

    /// <summary>
    /// Sends the browser on to Custos with the query of the authorization server unchanged: the
    /// code and the state, or the error. The page keeps nothing. PKCE protects the code.
    /// </summary>
    private static IResult Relay(HttpContext http)
    {
        var query = http.Request.QueryString;
        if (!query.HasValue)
            return Page(
                "This page is the end of a login of Custos. Start the login in Custos.",
                forward: null,
                StatusCodes.Status400BadRequest
            );

        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        return Page(
            "Custos completes the login. You can close this page.",
            forward: RedirectUri + query.Value,
            StatusCodes.Status200OK
        );
    }

    private static IResult Page(string text, string? forward, int status)
    {
        var url = forward is null ? null : HtmlEncoder.Default.Encode(forward);
        var refresh = url is null ? "" : $"<meta http-equiv=\"refresh\" content=\"0;url={url}\">";
        var link = url is null
            ? ""
            : $"<p>If Custos did not open, <a href=\"{url}\">open Custos</a>.</p>";
        return Results.Content(
            $"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Custos</title>"
                + $"{refresh}</head><body><p>{text}</p>{link}</body></html>",
            "text/html; charset=utf-8",
            statusCode: status
        );
    }
}
