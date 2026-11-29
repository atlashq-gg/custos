using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Optio.Tokens;

namespace Optio.Harness;

/// <summary>
/// The tools of the MCP services of the configuration. Optio keeps the card and the tool list of
/// each service for <see cref="OptioOptions.CatalogMinutes"/>. It gets them again with the token
/// of a query, because Optio has no account of its own at a service. A new catalog with a tool that
/// the earlier catalog did not have writes a warning. <see cref="ToolCatalog"/> makes the tools for
/// the model. Code sets the argument <c>guild_id</c> to the guild of the query, and
/// <c>confirm</c> of a write tool to true. Each call writes an audit line.
/// </summary>
internal sealed partial class McpToolSource(
    TokenExchange tokens,
    IHttpClientFactory http,
    IOptions<OptioOptions> options,
    ToolAudit audit,
    TimeProvider time,
    ILogger<McpToolSource> logger
) : IToolSource
{
    public const string HttpClientName = "mcp";

    private readonly ConcurrentDictionary<string, Catalog> _catalogs = new();
    private readonly ToolAudit _audit = audit;

    public bool Serves(string service) => options.Value.McpServices.Any(s => s.Name == service);

    public async Task<IToolSession> OpenAsync(ToolUser user, CancellationToken cancellationToken)
    {
        var o = options.Value;
        var session = new Session(this, user);
        try
        {
            foreach (var service in o.McpServices)
            {
                var catalog = await CatalogAsync(service, user, session, cancellationToken);
                session.Add(service, catalog, o.HiddenTools);
            }
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    /// <summary>The kept catalog of a service, or a new one when it is old. Null when the service
    /// is not available. A new catalog leaves its client in the session.</summary>
    private async Task<Catalog?> CatalogAsync(
        McpServiceOptions service,
        ToolUser user,
        Session session,
        CancellationToken cancellationToken
    )
    {
        var now = time.GetUtcNow();
        if (
            _catalogs.TryGetValue(service.Name, out var kept)
            && now - kept.Made < TimeSpan.FromMinutes(options.Value.CatalogMinutes)
        )
        {
            return kept;
        }

        try
        {
            var client = await ConnectAsync(service, user, service.ReadScope, cancellationToken);
            session.Clients[service.Name] = client;
            var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
            var catalog = new Catalog(
                service.Title ?? client.ServerInfo?.Title ?? service.Name,
                string.IsNullOrWhiteSpace(service.Card) ? client.ServerInstructions : service.Card,
                [
                    .. tools.Select(t => new CatalogTool(
                        t.Name,
                        t.Title ?? t.ProtocolTool.Annotations?.Title ?? t.Name,
                        t.Description,
                        t.JsonSchema,
                        t.ProtocolTool.Annotations?.ReadOnlyHint == true
                    )),
                ],
                now
            );
            if (kept is not null)
            {
                foreach (var tool in ToolCatalog.NewTools(kept, catalog))
                    LogNewTool(logger, service.Name, tool);
            }
            _catalogs[service.Name] = catalog;
            return catalog;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogServiceUnavailable(logger, e, service.Name);
            return null;
        }
    }

    public async Task<ToolResult> CallWriteAsync(
        ToolUser user,
        WriteCall call,
        CancellationToken cancellationToken
    )
    {
        var service = Options(call.Service);
        McpClient client;
        try
        {
            client = await ConnectAsync(service, user, service.WriteScope!, cancellationToken);
        }
        catch (TokenRefusedException)
        {
            // No change: the service got no call.
            _audit.Call(user, service.Name, call.Call.Name, "refused");
            return new ToolResult(
                call.Call.Id,
                "The service refused the access for this change. The user can lack the access.",
                true
            );
        }
        await using (client)
        {
            CallToolResult result;
            try
            {
                result = await client.CallToolAsync(
                    call.Call.Name,
                    call.Call.Arguments.ToDictionary(a => a.Key, a => (object?)a.Value),
                    cancellationToken: cancellationToken
                );
            }
            catch
            {
                _audit.Call(user, service.Name, call.Call.Name, "failed");
                throw;
            }
            _audit.Call(
                user,
                service.Name,
                call.Call.Name,
                result.IsError == true ? "error" : "ok"
            );
            return new ToolResult(call.Call.Id, Text(result), result.IsError == true);
        }
    }

    private McpServiceOptions Options(string service) =>
        options.Value.McpServices.Single(s => s.Name == service);

    /// <summary>A client of a service with a token of the user for the scope.</summary>
    private async Task<McpClient> ConnectAsync(
        McpServiceOptions service,
        ToolUser user,
        string scope,
        CancellationToken cancellationToken
    )
    {
        var token = await tokens.ExchangeAsync(user.AccessToken, scope, cancellationToken)
            ?? throw new TokenRefusedException();
        return await McpClient.CreateAsync(
            new HttpClientTransport(
                new HttpClientTransportOptions
                {
                    Endpoint = new Uri(service.Url),
                    TransportMode = HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = new Dictionary<string, string>
                    {
                        ["Authorization"] = $"Bearer {token}",
                    },
                },
                http.CreateClient(HttpClientName),
                ownsHttpClient: true
            ),
            cancellationToken: cancellationToken
        );
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private sealed class TokenRefusedException()
        : Exception("The authorization server refused the token.");

    private sealed class Session(McpToolSource source, ToolUser user) : IToolSession
    {
        private readonly Dictionary<string, ToolRoute> _routes = [];
        private readonly List<ModelTool> _tools = [];
        private readonly List<ServiceCard> _services = [];

        public Dictionary<string, McpClient> Clients { get; } = [];

        public IReadOnlyList<ServiceCard> Services => _services;

        public IReadOnlyList<ModelTool> Tools => _tools;

        public void Add(McpServiceOptions service, Catalog? catalog, string[] hidden)
        {
            _services.Add(
                new ServiceCard(
                    service.Name,
                    catalog?.Title ?? service.Title ?? service.Name,
                    catalog?.Card,
                    catalog is not null
                )
            );
            if (catalog is null)
                return;
            var canWrite = !string.IsNullOrEmpty(service.WriteScope);
            foreach (
                var (tool, route) in ToolCatalog.Tools(service.Name, canWrite, catalog, hidden)
            )
            {
                _routes[tool.Name] = route;
                _tools.Add(tool);
            }
        }

        public async Task<ToolResult> CallAsync(ToolCall call, CancellationToken cancellationToken)
        {
            if (!_routes.TryGetValue(call.Name, out var route) || route.Write)
                return ToolResult.Unknown(call);

            var service = route.Service;
            var arguments = call.Arguments.ToDictionary(a => a.Key, a => (object?)a.Value);
            if (route.HasGuild)
                arguments[ToolCatalog.GuildArgument] = user.Guild.ToString(
                    CultureInfo.InvariantCulture
                );
            try
            {
                if (!Clients.TryGetValue(service, out var client))
                {
                    var options = source.Options(service);
                    client = await source.ConnectAsync(
                        options,
                        user,
                        options.ReadScope,
                        cancellationToken
                    );
                    Clients[service] = client;
                }
                var result = await client.CallToolAsync(
                    route.Tool.Name,
                    arguments,
                    cancellationToken: cancellationToken
                );
                source._audit.Call(
                    user,
                    service,
                    route.Tool.Name,
                    result.IsError == true ? "error" : "ok"
                );
                return new ToolResult(call.Id, Text(result), result.IsError == true);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                source._audit.Call(user, service, route.Tool.Name, "failed");
                source._audit.Failed(e, service, route.Tool.Name);
                return new ToolResult(call.Id, "The service did not answer. Try later.", true);
            }
        }

        public Task<WriteCall?> AsWriteAsync(ToolCall call, CancellationToken cancellationToken) =>
            Task.FromResult(
                _routes.TryGetValue(call.Name, out var route) && route.Write
                    ? ToolCatalog.AsWrite(route, call, user.Guild)
                    : null
            );

        public async ValueTask DisposeAsync()
        {
            foreach (var client in Clients.Values)
                await client.DisposeAsync();
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The MCP service {Service} is not available. The query goes on without it"
    )]
    private static partial void LogServiceUnavailable(
        ILogger logger,
        Exception exception,
        string service
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The MCP service {Service} has the new tool {Tool}. The query uses it, but the "
            + "evaluation set did not run with it"
    )]
    private static partial void LogNewTool(ILogger logger, string service, string tool);
}
