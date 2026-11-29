namespace Optio.Harness;

/// <summary>
/// The tools of a query from more than one source: the MCP services and the internal tools of
/// Optio. The services and the tools follow the order of the sources. Each call goes to the
/// session that has its tool, and each write call to the source of its service.
/// </summary>
internal sealed class ToolSources(IReadOnlyList<IToolSource> sources) : IToolSource
{
    public bool Serves(string service) => sources.Any(s => s.Serves(service));

    public async Task<IToolSession> OpenAsync(ToolUser user, CancellationToken cancellationToken)
    {
        List<IToolSession> sessions = [];
        try
        {
            foreach (var source in sources)
                sessions.Add(await source.OpenAsync(user, cancellationToken));
            return new Session(sessions);
        }
        catch
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
            throw;
        }
    }

    public Task<ToolResult> CallWriteAsync(
        ToolUser user,
        WriteCall call,
        CancellationToken cancellationToken
    ) => sources.First(s => s.Serves(call.Service)).CallWriteAsync(user, call, cancellationToken);

    private sealed class Session(List<IToolSession> sessions) : IToolSession
    {
        public IReadOnlyList<ServiceCard> Services { get; } =
        [.. sessions.SelectMany(s => s.Services)];

        public IReadOnlyList<ModelTool> Tools { get; } = [.. sessions.SelectMany(s => s.Tools)];

        public Task<ToolResult> CallAsync(ToolCall call, CancellationToken cancellationToken) =>
            Owner(call)?.CallAsync(call, cancellationToken)
            ?? Task.FromResult(ToolResult.Unknown(call));

        public Task<WriteCall?> AsWriteAsync(ToolCall call, CancellationToken cancellationToken) =>
            Owner(call)?.AsWriteAsync(call, cancellationToken) ?? Task.FromResult<WriteCall?>(null);

        /// <summary>The session with the tool of the call, or null for an unknown
        /// tool.</summary>
        private IToolSession? Owner(ToolCall call) =>
            sessions.FirstOrDefault(s => s.Tools.Any(t => t.Name == call.Name));

        public async ValueTask DisposeAsync()
        {
            foreach (var session in sessions)
                await session.DisposeAsync();
        }
    }
}
