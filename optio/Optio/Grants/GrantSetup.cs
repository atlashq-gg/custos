using Optio.Storage;

namespace Optio.Grants;

internal static class GrantSetup
{
    /// <summary>
    /// Registers the grant when the configuration has the database, a grant key, and one MCP
    /// service or more. Without them, Optio maps no grant endpoint, and <c>/optio grant</c>
    /// replies that the grant is not available.
    /// </summary>
    public static IHostApplicationBuilder AddOptioGrant(this IHostApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(OptioOptions.SectionName).Get<OptioOptions>()
            ?? new OptioOptions();
        if (
            !StorageSetup.IsEnabled(builder.Configuration)
            || options.GrantKeys.Length == 0
            || options.McpServices.Count == 0
        )
        {
            return builder;
        }

        builder.Services.AddSingleton<GrantCipher>();
        builder.Services.AddScoped<GrantStore>();
        // No retries: a code works one time.
        builder.Services.AddHttpClient<GrantFlow>();
        return builder;
    }

    /// <summary>The start of the grant, and its callback. Each answer is a page for the browser
    /// of the user.</summary>
    public static IEndpointRouteBuilder MapGrant(this IEndpointRouteBuilder app)
    {
        if (app.ServiceProvider.GetService<GrantCipher>() is null)
            return app;

        app.MapGet(
                GrantFlow.StartPath,
                async (string? s, GrantFlow grants, CancellationToken cancellationToken) =>
                    await grants.AuthorizationUrlAsync(s, cancellationToken) is { } url
                        ? Results.Redirect(url)
                        : Page(GrantOutcome.InvalidLink)
            )
            .AllowAnonymous();
        app.MapGet(
                GrantFlow.CallbackPath,
                async (
                    string? state,
                    string? code,
                    GrantFlow grants,
                    CancellationToken cancellationToken
                ) => Page(await grants.CallbackAsync(state, code, cancellationToken))
            )
            .AllowAnonymous();
        return app;
    }

    private static IResult Page(GrantOutcome outcome)
    {
        var text = outcome switch
        {
            GrantOutcome.Granted =>
                "Optio has your grant for scheduled queries. You can close this page. To revoke "
                    + "the grant, use /optio revoke in Discord.",
            GrantOutcome.InvalidLink =>
                "This link is not valid, or it expired. Get a new link with /optio grant in "
                    + "Discord.",
            GrantOutcome.OtherUser =>
                "You logged in as a different user than the user of this link. Optio did not "
                    + "keep a grant.",
            _ => "Optio did not get a grant. Try again with /optio grant in Discord.",
        };
        return Results.Content(
            $"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Optio</title>"
                + $"</head><body><p>{text}</p></body></html>",
            "text/html; charset=utf-8",
            statusCode: outcome == GrantOutcome.Granted ? 200 : 400
        );
    }
}
