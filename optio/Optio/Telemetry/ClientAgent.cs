using System.Text.RegularExpressions;

namespace Optio.Telemetry;

/// <summary>
/// The name and the version of a client from the first product of its header <c>User-Agent</c>,
/// for example <c>Custos/0.5.0</c> (spec/README.md). The metrics have them in the tags
/// <see cref="OptioMetrics.UserAgentNameTag"/> and <see cref="OptioMetrics.UserAgentVersionTag"/>.
/// The strict format keeps the number of series small.
/// </summary>
internal sealed partial record ClientAgent(string Name, string Version)
{
    /// <summary>The agent of the request, or null for a header in another format.</summary>
    public static ClientAgent? Of(HttpRequest request) =>
        Product().Match(request.Headers.UserAgent.ToString()) is { Success: true } match
            ? new ClientAgent(match.Groups["name"].Value, match.Groups["version"].Value)
            : null;

    [GeneratedRegex(
        @"^(?<name>[A-Za-z][A-Za-z0-9-]{0,31})/"
            + @"(?<version>[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}(-[0-9A-Za-z.]{1,32})?)(\s|$)"
    )]
    private static partial Regex Product();
}
