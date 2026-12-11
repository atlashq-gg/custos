using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Optio.Discord;
using Optio.Harness;
using Optio.Queries;
using Optio.Schedules;
using Optio.Storage;
using Optio.Telemetry;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The loop of one part of a query, with a fake model and fake tools.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class QueryHarnessTests
{
    private static readonly OptioOptions Options = new()
    {
        SystemPrompt = "You help the players of a guild.",
        OperatorText = "A label in Custos names a structure.",
        MaxToolCallsPerPart = 2,
    };

    private readonly FakeModel _model = new();
    private readonly FakeTools _tools = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly List<string> _status = [];

    [Test]
    public async Task Each_tool_call_gives_a_status_and_the_answer_ends_the_part()
    {
        _model.Turns.Enqueue(FakeModel.Call(FakeTools.FindItems));
        _model.Turns.Enqueue(FakeModel.Answer("  40 rifles.  "));

        var result = await RunAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(((PartAnswer)result).Answer, Is.EqualTo("40 rifles."));
            Assert.That(_status, Is.EqualTo(new[] { "Custos: Find items" }));
            Assert.That(result.Messages, Has.Count.EqualTo(4));
            Assert.That(_model.Requests.All(r => !r.Answer), Is.True);
            Assert.That(_model.Requests.First().System.Shared, Does.Not.Contain("times"));
        }
    }

    [Test]
    public async Task Query_opens_with_a_call_of_the_current_time_after_the_question()
    {
        // The tool has its own clock: the clock of the part cannot go back.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 14, 3, 5, TimeSpan.Zero));
        _model.Turns.Enqueue(FakeModel.Answer("It is 15:03."));

        var result = await RunAsync(Internal(new CurrentTime(clock)), "Europe/Oslo");

        var messages = _model.Requests.Single().Messages;
        var call = ((AssistantMessage)messages[1]).Turn.ToolCalls.Single();
        var output = ((ToolResultsMessage)messages[2]).Results.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(messages[0], Is.EqualTo(new UserMessage("How many rifles?")));
            Assert.That(call.Id, Is.EqualTo("optio-time-query-0001"));
            Assert.That(call.Name, Is.EqualTo("optio_current_time"));
            Assert.That(call.Arguments, Is.Empty);
            Assert.That(output.CallId, Is.EqualTo(call.Id));
            Assert.That(output.Content, Does.Contain("\"local\":\"2026-11-29T15:03:05+01:00\""));
            Assert.That(
                _model.Requests.Single().System.Shared,
                Does.EndWith("write the text of its call at the start of the question.")
            );
            Assert.That(_status, Is.Empty);
            Assert.That(result.Messages, Has.Count.EqualTo(4));
        }
    }

    [Test]
    public async Task Query_opens_with_the_calls_of_the_time_and_of_the_user()
    {
        _model.Turns.Enqueue(FakeModel.Answer("Hello, Rita."));
        var targets = new MessageTargets(new FakeMessenger(), NullLogger<MessageTargets>.Instance);

        await RunAsync(Internal(new CurrentTime(TimeProvider.System), new CurrentUser(targets)));

        var messages = _model.Requests.Single().Messages;
        var calls = ((AssistantMessage)messages[1]).Turn.ToolCalls;
        var results = ((ToolResultsMessage)messages[2]).Results;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                calls.Select(c => c.Name),
                Is.EqualTo(new[] { "optio_current_time", "optio_current_user" })
            );
            Assert.That(calls[1].Id, Is.EqualTo("optio-user-query-0001"));
            Assert.That(results.Select(r => r.CallId), Is.EqualTo(calls.Select(c => c.Id)));
            Assert.That(results[1].Content, Does.Contain("\"display_name\":\"Rita\""));
            Assert.That(_status, Is.Empty);
        }
    }

    [Test]
    public async Task Opening_calls_run_at_the_same_time()
    {
        var session = new GateSession();

        // In turn, the call of the time waits for the call of the user, and never ends.
        var opening = await QueryHarness
            .OpeningAsync(session, "query-0001", default)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(
            ((ToolResultsMessage)opening[1]).Results.Select(r => r.Content),
            Is.EqualTo(new[] { "optio_current_time", "optio_current_user" })
        );
    }

    /// <summary>A session whose call of the time ends only after the call of the user
    /// starts.</summary>
    private sealed class GateSession : IToolSession
    {
        private readonly TaskCompletionSource _user = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public IReadOnlyList<ServiceCard> Services => [];

        public IReadOnlyList<ModelTool> Tools { get; } =
        [new(CurrentTime.ModelName, "", "", default), new(CurrentUser.ModelName, "", "", default)];

        public async Task<ToolResult> CallAsync(ToolCall call, CancellationToken cancellationToken)
        {
            if (call.Name == CurrentUser.ModelName)
                _user.SetResult();
            else
                await _user.Task;
            return new ToolResult(call.Id, call.Name, false);
        }

        public Task<WriteCall?> AsWriteAsync(ToolCall call, CancellationToken cancellationToken) =>
            Task.FromResult<WriteCall?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Test]
    public void Opening_call_of_a_scheduled_query_has_an_ID_that_the_model_API_accepts()
    {
        var reference = ScheduledQuery.Reference("naxm38nu", DateTimeOffset.UtcNow);

        Assert.That(CurrentTime.OpeningCall(reference).Id, Does.Match("^[a-zA-Z0-9_-]+$"));
        Assert.That(CurrentUser.OpeningCall(reference).Id, Does.Match("^[a-zA-Z0-9_-]+$"));
    }

    [Test]
    public async Task At_the_end_of_the_tool_calls_the_model_gets_a_last_step_with_no_tool()
    {
        for (var i = 0; i < 5; i++)
            _model.Turns.Enqueue(FakeModel.Call(FakeTools.FindItems));

        var result = await RunAsync();
        var requests = _model.Requests.ToArray();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(_tools.Calls, Has.Count.EqualTo(2));
            Assert.That(requests, Has.Length.EqualTo(3));
            Assert.That(requests[^1].Answer, Is.True);
            Assert.That(requests[^1].Tools, Is.Not.Empty);
            // The last step gave a call and no text.
            Assert.That(((PartAnswer)result).Answer, Is.EqualTo("The model gave no answer."));
        }
    }

    [Test]
    public async Task At_the_end_of_the_budget_of_time_the_model_gets_a_last_step()
    {
        _model.Gate = new();
        var run = RunAsync();
        await _model.Called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _model.Reset();

        _time.Advance(TimeSpan.FromSeconds(61));
        await _model.Called.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _model.Gate.SetResult();
        await run;

        Assert.That(_model.Requests.Last().Answer, Is.True);
    }

    [Test]
    public void Part_that_passes_its_last_step_fails_with_a_text_for_the_user()
    {
        _model.Gate = new();
        var run = RunAsync();
        _time.Advance(TimeSpan.FromSeconds(61) + QueryHarness.LastStep);

        Assert.That(
            async () => await run,
            Throws.InstanceOf<QueryFailedException>().With.Message.Contains("took too long")
        );
    }

    [Test]
    public async Task Write_call_ends_the_part_with_the_question_and_runs_no_call_of_its_step()
    {
        _model.Turns.Enqueue(FakeModel.Call(FakeTools.FindItems));
        _model.Turns.Enqueue(
            FakeModel.Call(
                FakeTools.SetLabel,
                """{"structure_id":"s-1","label":"Main Depot","""
                    + "\"confirm_text\":\"Set label? \\\"main depot\\\"\"}"
            )
        );

        var result = await RunAsync();

        var question = (PartQuestion)result;
        using (Assert.EnterMultipleScope())
        {
            // Code puts the case of the value in the question.
            Assert.That(question.Question, Is.EqualTo("Set label? \"Main Depot\""));
            Assert.That(question.Step.Writes.Single().Call.Name, Is.EqualTo("set_structure_label"));
            Assert.That(
                question.Step.Writes.Single().Call.Arguments.ContainsKey(Questions.TextArgument),
                Is.False
            );
            Assert.That(question.Step.Messages, Has.Count.EqualTo(4));
            Assert.That(_tools.Calls, Has.Count.EqualTo(1));
            Assert.That(_tools.Writes, Is.Empty);
        }
    }

    [Test]
    public async Task Question_shows_the_values_that_an_internal_tool_gives()
    {
        _model.Turns.Enqueue(FakeModel.Call("optio_note", """{"text":"Bring shirts"}"""));

        var result = await RunAsync(Internal(new InternalToolSourceTests.Note(["#logi"])));

        Assert.That(((PartQuestion)result).Question, Is.EqualTo("Note? \"#logi\""));
    }

    [Test]
    public async Task Write_call_with_a_nested_id_from_no_tool_result_goes_back_to_the_model()
    {
        var note = new InternalToolSourceTests.Note();
        _model.Turns.Enqueue(
            FakeModel.Call("optio_note", """{"text":"x","targets":[{"channel_id":"c-9"}]}""")
        );
        _model.Turns.Enqueue(FakeModel.Answer("I need to find the channel first."));

        var result = await RunAsync(Internal(note));
        var results = (ToolResultsMessage)_model.Requests.Last().Messages[^1];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result, Is.InstanceOf<PartAnswer>());
            Assert.That(results.Results.Single().Content, Does.StartWith("The ID c-9 does not"));
            Assert.That(note.Calls, Is.Zero);
        }
    }

    [Test]
    public async Task Write_call_with_an_id_from_no_tool_result_goes_back_to_the_model()
    {
        _model.Turns.Enqueue(
            FakeModel.Call(FakeTools.SetLabel, """{"structure_id":"s-9","label":"Main Depot"}""")
        );
        _model.Turns.Enqueue(FakeModel.Answer("I need to find the structure first."));

        var result = await RunAsync();
        var results = (ToolResultsMessage)_model.Requests.Last().Messages[^1];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result, Is.TypeOf<PartAnswer>());
            Assert.That(results.Results.Single().IsError, Is.True);
            Assert.That(results.Results.Single().Content, Does.Contain("s-9"));
        }
    }

    [Test]
    public async Task Apply_runs_the_write_call_with_the_status_of_the_tool()
    {
        _model.Turns.Enqueue(FakeModel.Call(FakeTools.FindItems));
        _model.Turns.Enqueue(
            FakeModel.Call(FakeTools.SetLabel, """{"structure_id":"s-1","label":"Main Depot"}""")
        );
        var question = (PartQuestion)await RunAsync();
        _status.Clear();

        var results = await Harness()
            .ApplyAsync(
                question.Step,
                new ToolUser("decision", FakeMembers.Guild, FakeMembers.Reader),
                text =>
                {
                    _status.Add(text);
                    return Task.CompletedTask;
                },
                CancellationToken.None
            );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(results.Single().Content, Is.EqualTo(_tools.WriteResult));
            Assert.That(_tools.Writes.Single().User.AccessToken, Is.EqualTo("decision"));
            Assert.That(_status, Is.EqualTo(new[] { "Custos: Set the label of a structure" }));
        }
    }

    [Test]
    public void Refusal_of_the_model_fails_the_query()
    {
        _model.Turns.Enqueue(new ModelTurn("", [], ModelStop.Refusal));

        Assert.That(async () => await RunAsync(), Throws.InstanceOf<QueryFailedException>());
    }

    [Test]
    public async Task Scheduled_run_can_send_the_user_a_direct_message_with_no_approval()
    {
        var discord = new FakeMessenger();
        _model.Turns.Enqueue(
            FakeModel.Call(DiscordTools.DirectMe.ModelName, """{"text":"Low."}""")
        );
        _model.Turns.Enqueue(FakeModel.Answer("Sent."));

        await RunAsync(Internal(new DiscordTools.DirectMe(discord)), approved: []);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                _model.Requests.First().Tools.Select(t => t.Name),
                Is.EqualTo(new[] { FakeTools.FindItems, DiscordTools.DirectMe.ModelName })
            );
            Assert.That(
                _model.Requests.First().System.Member,
                Does.Contain("sends the answer to nobody")
            );
            Assert.That(discord.Direct.Single(), Is.EqualTo((FakeMembers.Reader, "Low.")));
        }
    }

    [Test]
    public void System_prompt_shares_the_cards_and_ends_with_the_guild_and_the_roles()
    {
        var prompt = QueryHarness.SystemPrompt(
            Options,
            [
                new ServiceCard("custos", "Custos", "Custos holds the stockpiles.", true),
                new ServiceCard("second", "Second", null, false),
            ],
            Record().Guild,
            new MemberPrompts(
                "  Be brief.  ",
                new Dictionary<ulong, string>
                {
                    [FakeMembers.OtherRole] = "Answer about the front.",
                    [FakeMembers.ReadRole] = " Answer about logistics. ",
                    [7] = "  ",
                },
                []
            )
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                prompt.Shared,
                Is.EqualTo(
                    "You help the players of a guild.\n\n<services>\n"
                        + "<service name=\"custos\" title=\"Custos\">\nCustos holds the "
                        + "stockpiles.\n</service>\n<service name=\"second\" title=\"Second\">\n"
                        + "This service is not available now. Its tools are not in the list.\n"
                        + "</service>\n</services>\n\nA label in Custos names a structure.\n\n"
                        + "Write the answer as plain text with no markup."
                )
            );
            Assert.That(
                prompt.Member,
                Is.EqualTo(
                    "The guild of the user has the ID 300000000000000001. Each tool reads this "
                        + "guild.\n\nThe administrators of the guild give these instructions:\n"
                        + "<guild_instructions>\nBe brief.\n</guild_instructions>\n\nThe "
                        + "administrators of the guild give these instructions for the roles of "
                        + "the user:\n<role_instructions role_id=\"500000000000000001\">\nAnswer "
                        + "about logistics.\n</role_instructions>\n<role_instructions "
                        + "role_id=\"500000000000000002\">\nAnswer about the front.\n"
                        + "</role_instructions>"
                )
            );
        }
    }

    [Test]
    public void System_prompt_ends_with_the_index_of_the_memories()
    {
        var prompt = QueryHarness.SystemPrompt(
            Options,
            [],
            Record().Guild,
            MemberPrompts.None with
            {
                Memories =
                [
                    Memory("g1234567", MemoryScope.Guild, null, "War <plan>"),
                    Memory(
                        "r1234567",
                        MemoryScope.Role,
                        FakeMembers.ReadRole,
                        "Crew",
                        Guid.NewGuid()
                    ),
                ],
            }
        );

        Assert.That(
            prompt.Member,
            Does.EndWith(
                "read the memory with optio_memory_read.\n<memories>\n"
                    + "<memory id=\"g1234567\" scope=\"guild\" expires=\"2026-12-31T00:00:00Z\" "
                    + "war=\"all\">War &lt;plan&gt;</memory>\n<memory id=\"r1234567\" "
                    + "scope=\"role\" role_id=\"500000000000000001\" "
                    + "expires=\"2026-12-31T00:00:00Z\" war=\"this\">"
                    + "Crew</memory>\n</memories>"
            )
        );
    }

    [Test]
    public async Task Write_call_with_no_question_runs_at_once_with_its_status()
    {
        var note = new InternalToolSourceTests.Note(asks: false);
        _model.Turns.Enqueue(FakeModel.Call("optio_note", """{"text":"Bring shirts"}"""));
        _model.Turns.Enqueue(FakeModel.Answer("Noted."));

        var result = await RunAsync(Internal(note));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result, Is.TypeOf<PartAnswer>());
            Assert.That(note.Calls, Is.EqualTo(1));
            Assert.That(_status, Is.EqualTo(new[] { "Optio: Note" }));
        }
    }

    [Test]
    public async Task Step_with_a_write_call_that_asks_runs_no_call_with_no_question()
    {
        var note = new InternalToolSourceTests.Note(asks: false);
        _model.Turns.Enqueue(FakeModel.Call(FakeTools.FindItems));
        _model.Turns.Enqueue(
            new ModelTurn(
                "",
                [
                    new ToolCall("c-1", "optio_note", Json("""{"text":"Bring shirts"}""")),
                    new ToolCall(
                        "c-2",
                        FakeTools.SetLabel,
                        Json("""{"structure_id":"s-1","label":"Main Depot"}""")
                    ),
                ],
                ModelStop.ToolCalls
            )
        );

        var result = await RunAsync(Internal(note));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result, Is.TypeOf<PartQuestion>());
            Assert.That(note.Calls, Is.Zero);
        }
    }

    [Test]
    public async Task Write_call_can_name_a_memory_of_the_prompt()
    {
        var note = new InternalToolSourceTests.Note(asks: false);
        _model.Turns.Enqueue(
            FakeModel.Call("optio_note", """{"target_id":"m1234567","text":"x"}""")
        );
        _model.Turns.Enqueue(FakeModel.Answer("Done."));

        await RunAsync(
            Internal(note),
            prompts: MemberPrompts.None with
            {
                Memories = [Memory("m1234567", MemoryScope.User, null, "Shirts")],
            }
        );

        Assert.That(note.Calls, Is.EqualTo(1));
    }

    private static MemoryRow Memory(
        string id,
        MemoryScope scope,
        ulong? role,
        string title,
        Guid? war = null
    ) =>
        new()
        {
            Id = id,
            GuildId = (long)FakeMembers.Guild,
            Scope = scope,
            RoleId = (long?)role,
            Title = title,
            Text = "Text",
            CreatedBy = (long)FakeMembers.Reader,
            CreatedAt = DateTimeOffset.UnixEpoch,
            UpdatedBy = (long)FakeMembers.Reader,
            UpdatedAt = DateTimeOffset.UnixEpoch,
            ExpiresAt = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero),
            WarId = war,
        };

    private static Dictionary<string, System.Text.Json.JsonElement> Json(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<
            Dictionary<string, System.Text.Json.JsonElement>
        >(json)!;

    [Test]
    public void Long_answer_is_cut_to_the_limit_of_the_message()
    {
        var text = QueryHarness.Fit(new string('a', 3000));

        Assert.That(text, Has.Length.EqualTo(QueryHarness.MaxText));
    }

    private QueryHarness Harness(IToolSource? tools = null) =>
        new(
            _model,
            tools ?? _tools,
            Microsoft.Extensions.Options.Options.Create(Options),
            _time,
            Recorder()
        );

    /// <summary>A recorder with no database: it counts the tokens, and each row gives an error in
    /// the log.</summary>
    internal static UsageRecorder Recorder() =>
        new ServiceCollection()
            .AddMetrics()
            .AddLogging()
            .AddSingleton(TimeProvider.System)
            .AddSingleton<OptioMetrics>()
            .AddSingleton<UsageRecorder>()
            .BuildServiceProvider()
            .GetRequiredService<UsageRecorder>();

    /// <summary>The fake MCP tools and the internal tools.</summary>
    private ToolSources Internal(params IInternalTool[] tools) => Sources(_tools, Options, tools);

    /// <summary>The MCP tools <paramref name="service"/> and the internal tools.</summary>
    internal static ToolSources Sources(
        IToolSource service,
        OptioOptions options,
        params IInternalTool[] tools
    ) =>
        new([
            service,
            new InternalToolSource(
                tools,
                Microsoft.Extensions.Options.Options.Create(options),
                new ToolAudit(
                    new OptioMetrics(
                        new ServiceCollection()
                            .AddMetrics()
                            .BuildServiceProvider()
                            .GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()
                    ),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<ToolAudit>.Instance
                )
            ),
        ]);

    private Task<PartResult> RunAsync(
        IToolSource? tools = null,
        string? timeZone = null,
        string[]? approved = null,
        MemberPrompts? prompts = null
    ) =>
        Harness(tools)
            .RunAsync(
                Record(),
                new ToolUser("token", FakeMembers.Guild, FakeMembers.Reader, timeZone),
                [],
                prompts ?? MemberPrompts.None,
                _time.GetUtcNow() + TimeSpan.FromSeconds(60),
                text =>
                {
                    _status.Add(text);
                    return Task.CompletedTask;
                },
                CancellationToken.None,
                approved: approved
            );

    private QueryRecord Record() =>
        new(
            "query-0001",
            "client",
            FakeMembers.Guild,
            FakeMembers.Reader,
            "How many rifles?",
            false,
            QueryStates.Working,
            null,
            null,
            null,
            "owner",
            _time.GetUtcNow()
        );
}
