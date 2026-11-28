using System.Text.Json;
using Optio.Harness;

namespace Optio.Queries;

/// <summary>
/// The conversation of a client: the real messages of its earlier queries, the oldest first. Each
/// exchange holds the question, the tool calls with their results, and the answer. A tool result
/// stays a tool result, because it holds text from players. <paramref name="Context"/> is the
/// size of the conversation in tokens after its last request to the model
/// (<see cref="ModelUsage.Context"/>).
/// </summary>
internal sealed record Conversation(List<Exchange> Exchanges, long Context = 0)
{
    /// <summary>The largest conversation as JSON: below the largest message of the broker, 1 MiB
    /// by default. The context limit stops a conversation long before it.</summary>
    public const int MaxBytes = 1_000_000;

    public IEnumerable<ModelMessage> Messages() =>
        Exchanges.SelectMany(e => e.Messages.Select(m => m.ToModel()));

    /// <summary>The conversation with <paramref name="exchange"/> at the end, and the size
    /// <paramref name="context"/>. Without a size, the conversation keeps its size.</summary>
    public static Conversation Append(
        Conversation? conversation,
        Exchange exchange,
        long? context
    ) => new([.. conversation?.Exchanges ?? [], exchange], context ?? conversation?.Context ?? 0);

    /// <summary>The conversation as JSON, or null when it is larger than
    /// <see cref="MaxBytes"/>.</summary>
    public byte[]? ToJson()
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(this, QueryMessage.Json);
        return json.Length <= MaxBytes ? json : null;
    }
}

/// <summary>The messages of one query.</summary>
internal sealed record Exchange(List<StoredMessage> Messages)
{
    /// <summary>The exchange of the messages of a query. The thinking of the provider stays
    /// out.</summary>
    public static Exchange Of(IEnumerable<ModelMessage> messages) =>
        new([.. messages.Select(StoredMessage.Of)]);
}

/// <summary>A message of the conversation with no content of the provider: a question
/// (<c>user</c>), a turn of the model (<c>model</c>), or tool results (<c>results</c>).</summary>
internal sealed record StoredMessage(
    string Role,
    string? Text = null,
    List<ToolCall>? Calls = null,
    List<ToolResult>? Results = null
)
{
    public static StoredMessage Of(ModelMessage message) =>
        message switch
        {
            UserMessage user => new("user", user.Text),
            AssistantMessage model => new("model", model.Turn.Text, [.. model.Turn.ToolCalls]),
            ToolResultsMessage results => new("results", Results: [.. results.Results]),
            _ => throw new ArgumentOutOfRangeException(nameof(message)),
        };

    public ModelMessage ToModel() =>
        Role switch
        {
            "user" => new UserMessage(Text ?? ""),
            "model" => new AssistantMessage(
                new ModelTurn(
                    Text ?? "",
                    Calls ?? [],
                    Calls is { Count: > 0 } ? ModelStop.ToolCalls : ModelStop.End
                )
            ),
            _ => new ToolResultsMessage(Results ?? []),
        };
}
