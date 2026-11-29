using System.Text.Json;

namespace Optio.Harness;

/// <summary>
/// The model of the query harness. The query uses only these types, so that another provider
/// needs only one more implementation (decision on #48 of 2026-11-24).
/// </summary>
internal interface IModelClient
{
    /// <summary>The next turn of the model for the conversation of the request.</summary>
    Task<ModelTurn> NextAsync(ModelRequest request, CancellationToken cancellationToken);
}

/// <summary>A request to the model. With <paramref name="Answer"/>, the model gets the tools but
/// cannot call one: it must answer.</summary>
internal sealed record ModelRequest(
    SystemPrompt System,
    IReadOnlyList<ModelTool> Tools,
    IReadOnlyList<ModelMessage> Messages,
    bool Answer = false
);

/// <summary>The system prompt in two parts. <paramref name="Shared"/> is the same for each guild
/// and each member, so that the provider can keep it in its cache. <paramref name="Member"/>
/// follows it: the guild and the texts of the guild and of the roles of the member.</summary>
internal sealed record SystemPrompt(string Shared, string Member);

/// <summary>A tool for the model: its name, its description, and the JSON Schema of its
/// arguments. <paramref name="Status"/> is the text of the status line while the tool runs, for
/// example <c>Custos: Find items</c>. A call of a tool with <paramref name="Write"/> waits for the
/// decision of the user. The model client ignores it.</summary>
internal sealed record ModelTool(
    string Name,
    string Status,
    string Description,
    JsonElement Schema,
    bool Write = false
);

internal sealed record ToolCall(
    string Id,
    string Name,
    IReadOnlyDictionary<string, JsonElement> Arguments
);

internal sealed record ToolResult(string CallId, string Content, bool IsError)
{
    /// <summary>The tool error of a call of a tool that does not exist, or that the call cannot
    /// use.</summary>
    public static ToolResult Unknown(ToolCall call) =>
        new(call.Id, $"The tool {call.Name} does not exist.", true);
}

internal enum ModelStop
{
    /// <summary>The model gave its answer.</summary>
    End,

    /// <summary>The model asks for the tool calls of the turn.</summary>
    ToolCalls,

    /// <summary>The model refused the request.</summary>
    Refusal,

    /// <summary>The turn reached a limit of the provider, for example the output tokens.</summary>
    Limit,
}

/// <summary>
/// One turn of the model. <paramref name="ProviderContent"/> is the content of the provider. The
/// harness gives it back with no change in the next request of the same query, because the
/// provider can need it (for example the thinking blocks of Claude). A turn of an earlier query of
/// the conversation has none: the client then makes the content from the text and the calls.
/// <paramref name="Usage"/> is the token use of the request of the turn.
/// </summary>
internal sealed record ModelTurn(
    string Text,
    IReadOnlyList<ToolCall> ToolCalls,
    ModelStop Stop,
    object? ProviderContent = null,
    ModelUsage? Usage = null
);

/// <summary>The tokens of one request to <paramref name="Model"/>: the input that the cache did
/// not hold, the output, the input that the cache gave, and the input that went into the cache.
/// <paramref name="MessageId"/> is the ID of the response message at the provider.</summary>
internal sealed record ModelUsage(
    string Model,
    string? MessageId,
    long Input,
    long Output,
    long CacheRead,
    long CacheWrite
)
{
    /// <summary>The size of the conversation after the turn: the whole input and the output. The
    /// next request of the conversation sends it again.</summary>
    public long Context => Input + CacheRead + CacheWrite + Output;
}

internal abstract record ModelMessage;

internal sealed record UserMessage(string Text) : ModelMessage;

internal sealed record AssistantMessage(ModelTurn Turn) : ModelMessage;

internal sealed record ToolResultsMessage(IReadOnlyList<ToolResult> Results) : ModelMessage;
