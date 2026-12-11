using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using Optio.Harness;
using Optio.Storage;

namespace Optio.Queries;

/// <summary>
/// A step that waits for the decision of the user: the messages of the query up to the turn with
/// the calls, the calls of that turn, its write calls, and the texts of the tool results of the
/// query. It is in the record of the query, so that the decision works after a restart.
/// </summary>
internal sealed record PendingStep(
    List<StoredMessage> Messages,
    List<ToolCall> Calls,
    List<WriteCall> Writes,
    List<string> Results,
    long? Context = null
);

/// <summary>The end of a part, with the messages of the query, and the size of the conversation
/// after the last request to the model (<see cref="ModelUsage.Context"/>), when the model gave
/// it.</summary>
internal abstract record PartResult(IReadOnlyList<ModelMessage> Messages, long? Context);

/// <summary>The answer. The query ends.</summary>
internal sealed record PartAnswer(
    string Answer,
    IReadOnlyList<ModelMessage> Messages,
    long? Context
) : PartResult(Messages, Context);

/// <summary>A question before a change. The query waits for the decision.</summary>
internal sealed record PartQuestion(
    string Question,
    PendingStep Step,
    IReadOnlyList<ModelMessage> Messages
) : PartResult(Messages, Step.Context);

/// <summary>The texts of the guild and of the roles of the member, for the system
/// prompt.</summary>
internal sealed record MemberPrompts(
    string? Guild,
    IReadOnlyDictionary<ulong, string> Roles,
    IReadOnlyList<MemoryRow> Memories
)
{
    public static readonly MemberPrompts None = new(null, new Dictionary<ulong, string>(), []);
}

/// <summary>The continuation of a query after a decision: its messages with the results of the
/// step, and the texts of all its tool results.</summary>
internal sealed record QueryResume(IReadOnlyList<ModelMessage> Messages, List<string> Results);

/// <summary>A failure of a query with a text for the user.</summary>
internal sealed class QueryFailedException(string message) : Exception(message);

/// <summary>A failure of a service during a write call of a scheduled query: the result of the
/// change is not known.</summary>
internal sealed class ChangeUnknownException(Exception inner)
    : Exception("A write call failed. Its result is not known.", inner);

/// <summary>
/// The loop of one part of a query: the model, the tools, the model, until the answer or a
/// question. A part has a budget of time and of tool calls. At the end of a budget, the model gets
/// one last step in which it cannot call a tool. Each read call gives a status text. A failure of
/// a tool goes to the model as a tool error. When a step holds a write call, no call of the step
/// runs: the part ends with the question, and <see cref="ApplyAsync"/> runs the step after the
/// user accepts. Each ID of a write call must come from a tool result of the query.
/// <para>
/// A scheduled query has no question (#141). The model gets the read tools, the approved write
/// tools, and <see cref="DiscordTools.DirectMe"/> (<see cref="ScheduledTools"/>). A step runs its
/// calls in their order, and an approved write call runs with no question. A write call that the
/// schedule does not hold gets a tool error. Optio sends no answer of a scheduled query (#212):
/// only a call of a message tool sends a message.
/// </para>
/// </summary>
internal sealed class QueryHarness(
    IModelClient model,
    IToolSource tools,
    IOptions<OptioOptions> options,
    TimeProvider time,
    UsageRecorder usage
)
{
    /// <summary>The time of the last step after the budget.</summary>
    public static readonly TimeSpan LastStep = TimeSpan.FromSeconds(20);

    /// <summary>The longest text of a stream message of a query (spec/06-query.md).</summary>
    public const int MaxText = 2000;

    /// <summary>
    /// Runs one part. <paramref name="end"/> is the end of the budget of time. The work stops at
    /// <paramref name="end"/> plus <see cref="LastStep"/> at the latest. With
    /// <paramref name="resume"/>, the part continues the query after a decision. With
    /// <paramref name="approved"/>, the part is a scheduled query with these approved write tools,
    /// and it gives only an answer.
    /// </summary>
    public async Task<PartResult> RunAsync(
        QueryRecord query,
        ToolUser user,
        IReadOnlyList<ModelMessage> history,
        MemberPrompts prompts,
        DateTimeOffset end,
        Func<string, Task> status,
        CancellationToken cancellationToken,
        QueryResume? resume = null,
        IReadOnlyCollection<string>? approved = null
    )
    {
        var o = options.Value;
        using var limitTimer = new CancellationTokenSource(
            Clamp(end + LastStep - time.GetUtcNow()),
            time
        );
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            limitTimer.Token
        );
        try
        {
            await using var session = await tools.OpenAsync(user, limit.Token);
            var system = SystemPrompt(
                o,
                session.Services,
                query.Guild,
                prompts,
                scheduled: approved is not null,
                times: session.Tools.Any(t => t.Name == CurrentTime.ModelName)
            );
            var offered = approved is null
                ? session.Tools
                : ScheduledTools(session.Tools, approved);
            List<ModelMessage> messages = resume is null
                ?
                [
                    .. history,
                    new UserMessage(query.Question),
                    .. await OpeningAsync(session, query.Reference, limit.Token),
                ]
                : [.. history, .. resume.Messages];
            // The memory IDs and titles of the prompt count as a tool result (#270).
            List<string> results = [.. resume?.Results ?? MemoryTools.Known(prompts.Memories)];
            var first = history.Count;
            var calls = 0;
            long? context = null;
            using var budgetTimer = new CancellationTokenSource(
                Clamp(end - time.GetUtcNow()),
                time
            );
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(
                limit.Token,
                budgetTimer.Token
            );

            while (true)
            {
                var last = calls >= o.MaxToolCallsPerPart || budget.IsCancellationRequested;
                ModelTurn turn;
                try
                {
                    turn = await model.NextAsync(
                        new ModelRequest(system, offered, messages, Answer: last),
                        last ? limit.Token : budget.Token
                    );
                }
                catch (OperationCanceledException)
                    when (budget.IsCancellationRequested && !limit.IsCancellationRequested)
                {
                    continue;
                }
                if (turn.Usage is { } used)
                {
                    await usage.RecordAsync(query, used);
                    context = used.Context;
                }

                switch (turn.Stop)
                {
                    case ModelStop.Refusal:
                        throw new QueryFailedException("The model did not answer this query.");
                    case ModelStop.Limit:
                        throw new QueryFailedException(
                            "The answer was too long. Ask a smaller question."
                        );
                }
                if (last || turn.ToolCalls.Count == 0)
                {
                    // A call in the last step does not run, so the conversation keeps no call
                    // without its result.
                    messages.Add(new AssistantMessage(turn with { ToolCalls = [] }));
                    return new PartAnswer(Fit(turn.Text), messages[first..], context);
                }
                messages.Add(new AssistantMessage(turn));
                calls += turn.ToolCalls.Count;

                List<WriteCall> writes = [];
                foreach (var call in turn.ToolCalls)
                {
                    if (await session.AsWriteAsync(call, limit.Token) is { } write)
                        writes.Add(write);
                }
                if (writes.Count > 0)
                {
                    var known = Questions.Strings(results);
                    if (
                        writes.SelectMany(w => w.Ids).FirstOrDefault(id => !known.Contains(id)) is
                        { } unknown
                    )
                    {
                        messages.Add(NotRun(turn.ToolCalls, writes, unknown));
                        continue;
                    }
                    if (approved is null && writes.Any(w => w.Ask))
                    {
                        var question = Questions.Text(ModelQuestion(turn), writes, known);
                        var own = messages[first..];
                        return new PartQuestion(
                            question,
                            new PendingStep(
                                [.. own.Select(StoredMessage.Of)],
                                [.. turn.ToolCalls],
                                writes,
                                results,
                                context
                            ),
                            own
                        );
                    }
                }

                // Here a write call is a call of a scheduled query, or a call with no question.
                List<ToolResult> step = [];
                foreach (var call in turn.ToolCalls)
                {
                    var tool = session.Tools.FirstOrDefault(t => t.Name == call.Name);
                    await status(tool?.Status ?? call.Name);
                    var write = writes.FirstOrDefault(w => w.Call.Id == call.Id);
                    step.Add(
                        write is null ? await session.CallAsync(call, limit.Token)
                        : approved is null ? await QuietWriteAsync(write, user, limit.Token)
                        : await ScheduledWriteAsync(
                            call,
                            write,
                            user,
                            approved,
                            limit.Token,
                            cancellationToken
                        )
                    );
                }
                messages.Add(new ToolResultsMessage(step));
                results.AddRange(step.Where(r => !r.IsError).Select(r => r.Content));
            }
        }
        catch (OperationCanceledException)
            when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new QueryFailedException("The query took too long. Ask a smaller question.");
        }
    }

    /// <summary>
    /// Runs the calls of a step that the user accepted, in their order: each write call with a
    /// token of the write scope, and each read call as in a part. A failure of a service during a
    /// write call throws, because the result of the change is then not known.
    /// </summary>
    public async Task<List<ToolResult>> ApplyAsync(
        PendingStep step,
        ToolUser user,
        Func<string, Task> status,
        CancellationToken cancellationToken
    )
    {
        await using var session = await tools.OpenAsync(user, cancellationToken);
        List<ToolResult> results = [];
        foreach (var call in step.Calls)
        {
            if (step.Writes.FirstOrDefault(w => w.Call.Id == call.Id) is { } write)
            {
                await status(write.Status);
                results.Add(await tools.CallWriteAsync(user, write, cancellationToken));
            }
            else
            {
                results.Add(await session.CallAsync(call, cancellationToken));
            }
        }
        return results;
    }

    /// <summary>
    /// A write call of a scheduled query: an approved call runs with no question, and another
    /// call gets a tool error. A failure of the service, or the end of the time during the call,
    /// throws <see cref="ChangeUnknownException"/>: the result of the change is then not known.
    /// Only a stop of Optio (<paramref name="stop"/>) cancels the call with no such exception.
    /// </summary>
    private async Task<ToolResult> ScheduledWriteAsync(
        ToolCall call,
        WriteCall write,
        ToolUser user,
        IReadOnlyCollection<string> approved,
        CancellationToken cancellationToken,
        CancellationToken stop
    )
    {
        if (!IsApproved(call.Name, approved))
        {
            return new ToolResult(
                call.Id,
                "The schedule does not hold this tool. Optio did not call it.",
                true
            );
        }
        try
        {
            return await tools.CallWriteAsync(user, write, cancellationToken);
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            throw new ChangeUnknownException(e);
        }
    }

    /// <summary>A write call with no question (<see cref="WriteCall.Ask"/>). A failure gives a
    /// tool error that tells the model that the result is not known.</summary>
    private async Task<ToolResult> QuietWriteAsync(
        WriteCall write,
        ToolUser user,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await tools.CallWriteAsync(user, write, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new ToolResult(
                write.Call.Id,
                "The tool failed. The result of the change is not known.",
                true
            );
        }
    }

    /// <summary>The tools of a scheduled query: the read tools, the
    /// <paramref name="approved"/> write tools, and <see cref="DiscordTools.DirectMe"/>, so that
    /// a run can always tell its owner of a problem (#212).</summary>
    internal static IReadOnlyList<ModelTool> ScheduledTools(
        IReadOnlyList<ModelTool> tools,
        IReadOnlyCollection<string> approved
    ) => [.. tools.Where(t => !t.Write || IsApproved(t.Name, approved))];

    private static bool IsApproved(string tool, IReadOnlyCollection<string> approved) =>
        tool == DiscordTools.DirectMe.ModelName || approved.Contains(tool);

    /// <summary>
    /// The opening of a query after its question: the calls of <see cref="CurrentTime"/> and of
    /// <see cref="CurrentUser"/> with their results, so that the model knows the time and the
    /// user with no request (#141, #337). The calls run at the same time. They have no status and
    /// do not count in the budget of tool calls. A hidden tool has no call, and with both hidden,
    /// nothing.
    /// </summary>
    internal static async Task<ModelMessage[]> OpeningAsync(
        IToolSession session,
        string reference,
        CancellationToken cancellationToken
    )
    {
        ToolCall[] calls =
        [
            .. new[]
            {
                CurrentTime.OpeningCall(reference),
                CurrentUser.OpeningCall(reference),
            }.Where(c => session.Tools.Any(t => t.Name == c.Name)),
        ];
        if (calls.Length == 0)
            return [];
        var results = await Task.WhenAll(
            calls.Select(c => session.CallAsync(c, cancellationToken))
        );
        return Opening(calls, results);
    }

    /// <summary>The messages of the opening of a query: the turn with the calls, and the
    /// results.</summary>
    internal static ModelMessage[] Opening(
        IReadOnlyList<ToolCall> calls,
        IReadOnlyList<ToolResult> results
    ) =>
        [
            new AssistantMessage(new ModelTurn("", calls, ModelStop.ToolCalls)),
            new ToolResultsMessage(results),
        ];

    /// <summary>The results of a step whose calls did not run, for the
    /// <paramref name="reason"/>.</summary>
    internal static ToolResultsMessage NotDone(IEnumerable<ToolCall> calls, string reason) =>
        new([.. calls.Select(c => new ToolResult(c.Id, reason, true))]);

    /// <summary>The question of the model: the argument <see cref="Questions.TextArgument"/> of
    /// the first write call of the turn that has it.</summary>
    private static string? ModelQuestion(ModelTurn turn) =>
        turn
            .ToolCalls.Select(c =>
                c.Arguments.TryGetValue(Questions.TextArgument, out var text)
                && text.ValueKind == System.Text.Json.JsonValueKind.String
                    ? text.GetString()
                    : null
            )
            .FirstOrDefault(t => t is not null);

    /// <summary>The results of a step with an ID that no tool result gave: no call runs, and the
    /// model learns why.</summary>
    private static ToolResultsMessage NotRun(
        IReadOnlyList<ToolCall> calls,
        List<WriteCall> writes,
        string unknown
    ) =>
        new([
            .. calls.Select(c => new ToolResult(
                c.Id,
                writes.Any(w => w.Call.Id == c.Id && w.Ids.Contains(unknown))
                    ? $"The ID {unknown} does not come from a tool result of this query. "
                        + "Find the record with a read tool first."
                    : "Not run: a write call of this step has an ID that no tool result gave.",
                true
            )),
        ]);

    /// <summary>
    /// The system prompt. The shared part: the prompt of the configuration, one section for each
    /// service with its card, the text of the operator, and the form of the answer. The part of
    /// the member: the guild, the text of the guild, and the text of each role of the member in
    /// the order of the role IDs. These texts come last and in their own blocks, so that the
    /// system prompt can state that its rules come first. A <paramref name="scheduled"/> query
    /// also tells the model that the user is not present, and that only a message tool sends a
    /// message. With <paramref name="times"/>, the shared part tells the model to write each time
    /// as the text of <see cref="CurrentTime"/> (#249).
    /// </summary>
    internal static SystemPrompt SystemPrompt(
        OptioOptions options,
        IReadOnlyList<ServiceCard> services,
        ulong guild,
        MemberPrompts prompts,
        bool scheduled = false,
        bool times = false
    )
    {
        var shared = new StringBuilder(options.SystemPrompt?.Trim());
        shared.Append("\n\n<services>");
        foreach (var service in services)
        {
            shared.Append(
                CultureInfo.InvariantCulture,
                $"\n<service name=\"{service.Name}\" title=\"{service.Title}\">\n"
            );
            shared.Append(
                service.Available
                    ? service.Card?.Trim() ?? "This service gives no description."
                    : "This service is not available now. Its tools are not in the list."
            );
            shared.Append("\n</service>");
        }
        shared.Append("\n</services>");
        if (!string.IsNullOrWhiteSpace(options.OperatorText))
            shared.Append("\n\n").Append(options.OperatorText.Trim());
        shared.Append("\n\nWrite the answer as plain text with no markup.");
        if (times)
        {
            shared.Append(
                " The tools give times in UTC. Do not convert or format a time yourself: give "
                    + $"each time of the answer to {CurrentTime.ModelName} in times, and write "
                    + "its text. For the time now, write the text of its call at the start of the "
                    + "question."
            );
        }

        var member = new StringBuilder(
            string.Create(
                CultureInfo.InvariantCulture,
                $"The guild of the user has the ID {guild}. Each tool reads this guild."
            )
        );
        if (scheduled)
        {
            member.Append(
                " This is a scheduled query of the user. The user is not present and cannot "
                    + "answer a question. Optio sends the answer to nobody: only a call of a "
                    + "message tool sends a message. Send a message only when the question asks "
                    + "for one and each condition of the question is true. When the user must "
                    + "know of a problem, for example a failed tool, send a direct message to "
                    + $"the user with {DiscordTools.DirectMe.ModelName}. With nothing to send, "
                    + "call no message tool."
            );
        }
        if (!string.IsNullOrWhiteSpace(prompts.Guild))
        {
            member
                .Append("\n\nThe administrators of the guild give these instructions:\n")
                .Append("<guild_instructions>\n")
                .Append(prompts.Guild.Trim())
                .Append("\n</guild_instructions>");
        }
        var roles = prompts
            .Roles.Where(r => !string.IsNullOrWhiteSpace(r.Value))
            .OrderBy(r => r.Key)
            .ToList();
        if (roles.Count > 0)
        {
            member.Append(
                "\n\nThe administrators of the guild give these instructions for the roles of "
                    + "the user:"
            );
            foreach (var (role, text) in roles)
            {
                member
                    .Append(
                        CultureInfo.InvariantCulture,
                        $"\n<role_instructions role_id=\"{role}\">\n"
                    )
                    .Append(text.Trim())
                    .Append("\n</role_instructions>");
            }
        }
        member.Append(MemoryTools.Index(prompts.Memories));
        return new SystemPrompt(shared.ToString(), member.ToString());
    }

    /// <summary>The answer for the stream message: not empty, and at most
    /// <see cref="MaxText"/> characters.</summary>
    internal static string Fit(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return "The model gave no answer.";
        return text.Length <= MaxText ? text : text[..(MaxText - 1)] + "…";
    }

    private static TimeSpan Clamp(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;
}
