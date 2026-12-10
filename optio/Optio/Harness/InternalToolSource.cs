using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Optio.Harness;

/// <summary>The output of an internal tool: a text for the model, and whether it is an
/// error.</summary>
internal sealed record ToolOutput(string Content, bool IsError = false);

/// <summary>
/// A tool of Optio itself (#141). <see cref="Tool"/> gives its name without the service, its
/// title, its description, and the JSON Schema of its arguments. A tool that is not read-only is
/// a write tool: the user accepts each call first, as for the write tools of an MCP service.
/// </summary>
internal interface IInternalTool
{
    CatalogTool Tool { get; }

    /// <summary>Calls the tool for <paramref name="user"/>. An exception of a read tool gives a
    /// tool error. An exception of a write tool means that the result of the change is not
    /// known.</summary>
    Task<ToolOutput> CallAsync(
        ToolUser user,
        IReadOnlyDictionary<string, JsonElement> arguments,
        CancellationToken cancellationToken
    );

    /// <summary>The values that the question of a call of a write tool must show, for example
    /// the names of the targets. Null: the text arguments of the call
    /// (<see cref="ToolCatalog.AsWrite"/>).</summary>
    Task<IReadOnlyList<string?>?> ShownAsync(
        ToolUser user,
        IReadOnlyDictionary<string, JsonElement> arguments,
        CancellationToken cancellationToken
    ) => Task.FromResult<IReadOnlyList<string?>?>(null);

    /// <summary>False when a call of a write tool runs with no question, for example a change of
    /// an own memory (#270). The ID rule still applies to it.</summary>
    Task<bool> AsksAsync(
        ToolUser user,
        IReadOnlyDictionary<string, JsonElement> arguments,
        CancellationToken cancellationToken
    ) => Task.FromResult(true);
}

/// <summary>
/// The internal tools as the service <see cref="Service"/>. With no tool, the source gives no
/// service, so the prompt has no section for it. <see cref="OptioOptions.HiddenTools"/> applies
/// as for an MCP service. Each call writes an audit line.
/// </summary>
internal sealed class InternalToolSource : IToolSource
{
    /// <summary>The name of the service of the internal tools. No MCP service can have
    /// it.</summary>
    public const string Service = "optio";

    public const string Title = "Optio";

    public const string Card =
        "Optio runs this conversation. Its tools work for the user directly, with no other "
        + "service.";

    private readonly Dictionary<string, IInternalTool> _tools;
    private readonly ServiceCard[] _services;
    private readonly ModelTool[] _modelTools;
    private readonly Dictionary<string, ToolRoute> _routes;
    private readonly ToolAudit _audit;

    public InternalToolSource(
        IEnumerable<IInternalTool> tools,
        IOptions<OptioOptions> options,
        ToolAudit audit
    )
    {
        _audit = audit;
        _tools = tools.ToDictionary(t => t.Tool.Name);
        var catalog = ToolCatalog
            .Tools(Service, canWrite: true, Catalog(_tools.Values), options.Value.HiddenTools)
            .ToList();
        _modelTools = [.. catalog.Select(t => t.Tool)];
        _routes = catalog.ToDictionary(t => t.Tool.Name, t => t.Route);
        _services = _modelTools.Length == 0 ? [] : [new ServiceCard(Service, Title, Card, true)];
    }

    /// <summary>The catalog of the tools, as the query and the evaluation set use
    /// it.</summary>
    public static Catalog Catalog(IEnumerable<IInternalTool> tools) =>
        new(Title, Card, [.. tools.Select(t => t.Tool)], default);

    public bool Serves(string service) => service == Service;

    public Task<IToolSession> OpenAsync(ToolUser user, CancellationToken cancellationToken) =>
        Task.FromResult<IToolSession>(new Session(this, user));

    public async Task<ToolResult> CallWriteAsync(
        ToolUser user,
        WriteCall call,
        CancellationToken cancellationToken
    )
    {
        var tool = _tools[call.Call.Name];
        ToolOutput output;
        try
        {
            output = await tool.CallAsync(user, call.Call.Arguments, cancellationToken);
        }
        catch
        {
            _audit.Call(user, Service, call.Call.Name, "failed");
            throw;
        }
        _audit.Call(user, Service, call.Call.Name, output.IsError ? "error" : "ok");
        return new ToolResult(call.Call.Id, output.Content, output.IsError);
    }

    private sealed class Session(InternalToolSource source, ToolUser user) : IToolSession
    {
        public IReadOnlyList<ServiceCard> Services => source._services;

        public IReadOnlyList<ModelTool> Tools => source._modelTools;

        public async Task<ToolResult> CallAsync(ToolCall call, CancellationToken cancellationToken)
        {
            if (Route(call) is not { Write: false } route)
                return ToolResult.Unknown(call);

            var name = route.Tool.Name;
            try
            {
                var output = await source
                    ._tools[name]
                    .CallAsync(user, call.Arguments, cancellationToken);
                source._audit.Call(user, Service, name, output.IsError ? "error" : "ok");
                return new ToolResult(call.Id, output.Content, output.IsError);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                source._audit.Call(user, Service, name, "failed");
                source._audit.Failed(e, Service, name);
                return new ToolResult(call.Id, "The tool failed. Try later.", true);
            }
        }

        /// <summary>The write call with the values of <see cref="IInternalTool.ShownAsync"/> and
        /// <see cref="IInternalTool.AsksAsync"/>. A failure of the tool gives the text arguments
        /// of the call and a question.</summary>
        public async Task<WriteCall?> AsWriteAsync(
            ToolCall call,
            CancellationToken cancellationToken
        )
        {
            if (Route(call) is not { Write: true } route)
                return null;
            var write = ToolCatalog.AsWrite(route, call, user.Guild);
            try
            {
                var tool = source._tools[route.Tool.Name];
                var shown = await tool.ShownAsync(user, write.Call.Arguments, cancellationToken);
                var asks = await tool.AsksAsync(user, write.Call.Arguments, cancellationToken);
                return write with { Shown = shown is null ? write.Shown : [.. shown], Ask = asks };
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                source._audit.Failed(e, Service, route.Tool.Name);
                return write;
            }
        }

        private ToolRoute? Route(ToolCall call) => source._routes.GetValueOrDefault(call.Name);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
