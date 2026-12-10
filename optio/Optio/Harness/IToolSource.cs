namespace Optio.Harness;

/// <summary>The user of the tools: the access token of Custos, the guild, the user, and the time
/// zone and the locale of the query request when it has them. A scheduled query has no
/// locale.</summary>
internal sealed record ToolUser(
    string AccessToken,
    ulong Guild,
    ulong User,
    string? TimeZone = null,
    string? Locale = null
);

/// <summary>A service for the prompt: its name, its title for the user, its card, and whether
/// its tools are available now.</summary>
internal sealed record ServiceCard(string Name, string Title, string? Card, bool Available);

/// <summary>
/// A call of a write tool, as the service gets it after the user accepts. <paramref name="Call"/>
/// has the name of the tool at the service and the arguments for the service: the guild, and
/// <c>confirm</c> true. <paramref name="Shown"/> holds the text values that the question must
/// show, and <paramref name="Ids"/> the IDs of the arguments. A call with
/// <paramref name="Ask"/> false runs with no question.
/// </summary>
internal sealed record WriteCall(
    string Service,
    string Title,
    string Status,
    ToolCall Call,
    List<string?> Shown,
    List<string> Ids,
    bool Ask = true
);

/// <summary>The services and the tools of one part of a query.</summary>
internal interface IToolSession : IAsyncDisposable
{
    IReadOnlyList<ServiceCard> Services { get; }

    IReadOnlyList<ModelTool> Tools { get; }

    /// <summary>Calls a read tool. A failure of the tool or of its service gives a tool
    /// error.</summary>
    Task<ToolResult> CallAsync(ToolCall call, CancellationToken cancellationToken);

    /// <summary>The write call of a call of the model, or null for a read tool.</summary>
    Task<WriteCall?> AsWriteAsync(ToolCall call, CancellationToken cancellationToken);
}

/// <summary>The tools that a query can call for a user.</summary>
internal interface IToolSource
{
    /// <summary>True when the service <paramref name="service"/> belongs to this
    /// source.</summary>
    bool Serves(string service);

    Task<IToolSession> OpenAsync(ToolUser user, CancellationToken cancellationToken);

    /// <summary>
    /// Calls a write tool after the user accepted it. A refusal of the access or an error of the
    /// tool gives a tool error. A failure of the service throws: the result of the change is then
    /// not known.
    /// </summary>
    Task<ToolResult> CallWriteAsync(
        ToolUser user,
        WriteCall call,
        CancellationToken cancellationToken
    );
}
