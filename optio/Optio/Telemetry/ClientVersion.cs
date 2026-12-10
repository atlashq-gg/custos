using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;

namespace Optio.Telemetry;

/// <summary>
/// The version of Custos from the header <c>User-Agent</c>, for example <c>Custos/0.5.0</c>. The
/// metrics have it in the tag <see cref="OptioMetrics.UserAgentVersionTag"/>. The strict format
/// keeps the number of series small.
/// </summary>
internal static partial class ClientVersion
{
    /// <summary>The version of Custos, or null for another client.</summary>
    public static string? Of(HttpRequest request) =>
        UserAgent().Match(request.Headers.UserAgent.ToString()) is { Success: true } match
            ? match.Groups["version"].Value
            : null;

    /// <summary>Adds the version to the request metric <c>http.server.request.duration</c>. Only
    /// an authenticated request gets the tag, so an anonymous caller cannot add series. Call it
    /// after <c>UseAuthentication</c>.</summary>
    public static IApplicationBuilder UseClientVersion(this IApplicationBuilder app) =>
        app.Use(
            (context, next) =>
            {
                if (
                    context.User.Identity?.IsAuthenticated == true
                    && Of(context.Request) is { } version
                )
                {
                    context
                        .Features.Get<IHttpMetricsTagsFeature>()
                        ?.Tags.Add(new(OptioMetrics.UserAgentVersionTag, version));
                }
                return next(context);
            }
        );

    [GeneratedRegex(
        @"^Custos/(?<version>[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}(-[0-9A-Za-z.]{1,32})?)(\s|$)"
    )]
    private static partial Regex UserAgent();
}
