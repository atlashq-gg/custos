using System.Text.RegularExpressions;
using Custos.Server.Telemetry;
using NetCord.Rest;

namespace Custos.Server.Discord;

/// <summary>
/// Measures each request of the bot to the REST API of Discord: the duration, the outcome, with
/// the <c>429</c> and the <c>5xx</c> answers, and the route. NetCord handles a <c>429</c> itself.
/// A request that the cache answers does not come here.
/// </summary>
internal sealed partial class MeteredRestRequestHandler(
    IRestRequestHandler inner,
    ServerMetrics metrics
) : IRestRequestHandler
{
    /// <summary>
    /// The method and the path of a request, with <c>{id}</c> for each segment that is not a word
    /// in lower case, for example <c>GET /guilds/{id}/members/{id}</c>. Thus the route holds no
    /// ID and no token of an interaction.
    /// </summary>
    internal static string Route(HttpRequestMessage request)
    {
        var segments = (request.RequestUri?.AbsolutePath ?? "")
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .SkipWhile(s => s == "api" || Version().IsMatch(s))
            .Select(s => Word().IsMatch(s) ? s : "{id}");
        return $"{request.Method.Method} /{string.Join('/', segments)}";
    }

    [GeneratedRegex("^v[0-9]+$")]
    private static partial Regex Version();

    [GeneratedRegex("^[a-z@_-]+$")]
    private static partial Regex Word();

    public async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken = default
    )
    {
        var started = TimeProvider.System.GetTimestamp();
        try
        {
            var response = await inner.SendAsync(request, cancellationToken);
            metrics.DiscordRequest(
                TimeProvider.System.GetElapsedTime(started),
                (int)response.StatusCode,
                Route(request)
            );
            return response;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            metrics.DiscordRequest(
                TimeProvider.System.GetElapsedTime(started),
                null,
                Route(request)
            );
            throw;
        }
    }

    public void AddDefaultHeader(string name, IEnumerable<string> values) =>
        inner.AddDefaultHeader(name, values);

    public void Dispose() => inner.Dispose();
}
