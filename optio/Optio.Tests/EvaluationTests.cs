using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Optio.Discord;
using Optio.Harness;
using Optio.Queries;
using Optio.Schedules;
using Optio.Storage;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>
/// The evaluation set: does the model select the correct service and tool for a question? Each
/// case is one call of the real model with the system prompt, the tools, and the opening of a
/// query, and the test examines the tool calls of the first turn. The set of the Custos server is
/// <c>optio/evaluation/custos.json</c>, and the set of the internal tools is
/// <c>optio/evaluation/optio.json</c>. A case with <c>approved</c> is a run of a scheduled query:
/// the scheduled system prompt, and only the write tools of a scheduled run. A test of the
/// scheduled queries runs whole parts with fake tools. <c>Optio__EvaluationSet</c> adds the path
/// of a set of the operator. The tests need <c>Optio__ClaudeApiKey</c>, and skip without it. The
/// other variables <c>Optio__*</c> change the options, for example <c>Optio__ModelId</c>. CI does
/// not run them: each run costs money, and the answer of the model can change from run to run.
/// </summary>
[Category("Evaluation")]
public sealed class EvaluationTests
{
    private const ulong Guild = 300000000000000001;

    private static readonly IConfigurationSection Settings = new ConfigurationBuilder()
        .AddEnvironmentVariables()
        .Build()
        .GetSection("Optio");

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly ConcurrentDictionary<string, EvaluationSet> Sets = new();

    /// <summary>The internal tools of Optio. The model gets them in each case, as in a
    /// query.</summary>
    // The cases read only the catalog of the Discord, schedule, and memory tools, and never call
    // them.
    private static readonly IInternalTool[] InternalTools =
    [
        new CurrentTime(TimeProvider.System),
        new CurrentUser(null!),
        new DiscordTools.ListChannels(null!),
        new DiscordTools.ListRoles(null!),
        new DiscordTools.FindMember(null!, null!),
        new DiscordTools.DirectMe(null!),
        new DiscordTools.SendMessage(null!, null!),
        new StreamNotify(null!, null!, null!),
        new ScheduleTools.Create(null!, null!, null!, null!, null!),
        new ScheduleTools.List(null!, null!),
        new ScheduleTools.Cancel(null!),
        new MemoryTools.Read(null!, null!),
        new MemoryTools.Save(null!, null!),
        new MemoryTools.Update(null!, null!),
        new MemoryTools.Delete(null!, null!),
    ];

    public static IEnumerable<TestCaseData> Cases()
    {
        List<string> files =
        [
            Path.Combine(AppContext.BaseDirectory, "evaluation", "custos.json"),
            Path.Combine(AppContext.BaseDirectory, "evaluation", "optio.json"),
        ];
        if (Settings["EvaluationSet"] is { Length: > 0 } operatorSet)
            files.Add(Path.GetFullPath(operatorSet));
        foreach (var file in files)
        {
            var set = Set(file);
            for (var i = 0; i < set.Cases.Count; i++)
            {
                yield return new TestCaseData(file, i).SetArgDisplayNames(
                    Path.GetFileNameWithoutExtension(file),
                    set.Cases[i].Question
                );
            }
        }
    }

    [OneTimeSetUp]
    public void SetUp()
    {
        if (string.IsNullOrEmpty(Settings["ClaudeApiKey"]))
            Assert.Ignore("The environment variable Optio__ClaudeApiKey is not set.");
    }

    [TestCaseSource(nameof(Cases))]
    public async Task Model_calls_an_accepted_tool_first_or_answers(string file, int index)
    {
        var set = Set(file);
        var question = set.Cases[index];

        var turn = await FirstTurnAsync(
            set,
            question.Question,
            question.Approved,
            question.Memories
        );

        // The model can call one tool more than one time in a turn.
        var calls = turn.ToolCalls.Select(c => c.Name).Distinct().ToList();
        TestContext.Out.WriteLine($"Calls: {string.Join(", ", calls)}\nText: {turn.Text}");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(turn.Stop, Is.AnyOf(ModelStop.End, ModelStop.ToolCalls));
            Assert.That(
                calls,
                question.Tools.Length == 0 ? Is.Empty : Is.Not.Empty.And.SubsetOf(question.Tools)
            );
        }
    }

    /// <summary>The model API accepts the request of a run of a scheduled query, with the
    /// opening call of its reference (#182).</summary>
    [Test]
    public async Task Model_API_accepts_the_first_request_of_a_scheduled_query()
    {
        var set = Set(Path.Combine(AppContext.BaseDirectory, "evaluation", "optio.json"));

        var turn = await FirstTurnAsync(set, "What time is it?", approved: []);

        Assert.That(turn.Stop, Is.AnyOf(ModelStop.End, ModelStop.ToolCalls));
    }

    /// <summary>
    /// A whole run of a scheduled query with the real model, the fake tools of Custos (40 rifles),
    /// and no approved tool (#212). Optio sends no answer, so the user gets a direct message only
    /// when the question asks for one and its condition is true.
    /// </summary>
    [TestCase("Send me a direct message if a stockpile holds fewer than 100 rifles.", true)]
    [TestCase("Send me a direct message if a stockpile holds fewer than 10 rifles.", false)]
    [TestCase("How many rifles do we have?", false)]
    public async Task Scheduled_query_sends_a_message_only_when_the_question_asks_for_it(
        string question,
        bool sends
    )
    {
        var discord = new FakeMessenger();
        var custos = new FakeTools();

        var answer = await LiveAsync(
            question,
            custos,
            discord,
            new ToolUser("", Guild, FakeMembers.Reader),
            scheduled: true,
            new DiscordTools.DirectMe(discord)
        );

        TestContext.Out.WriteLine(
            $"Calls: {string.Join(", ", custos.Calls.Select(c => c.Name))}\n"
                + $"Direct: {string.Join(" | ", discord.Direct.Select(d => d.Content))}\n"
                + $"Answer: {answer}"
        );
        using (Assert.EnterMultipleScope())
        {
            Assert.That(custos.Calls, Is.Not.Empty);
            Assert.That(discord.Direct, sends ? Has.Count.EqualTo(1) : Is.Empty);
        }
    }

    /// <summary>
    /// A whole live query with the real model, a time in UTC in the result of Custos, and the zone
    /// and the locale of a player in New York (#249). The answer has the local time in the format
    /// of the locale, as <see cref="CurrentTime"/> gives it.
    /// </summary>
    [Test]
    public async Task Answer_gives_a_time_of_a_tool_in_the_zone_and_the_format_of_the_user()
    {
        var custos = new FakeTools
        {
            Result = """{"name":"Red River Refinery","last_upload":"2026-12-02T19:45:00Z"}""",
        };

        var answer = await LiveAsync(
            "When was the last upload of Red River Refinery?",
            custos,
            new FakeMessenger(),
            new ToolUser("", Guild, FakeMembers.Reader, "America/New_York", "en-US")
        );
        TestContext.Out.WriteLine($"Answer: {answer}");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(answer, Does.Contain("2:45 PM"));
            Assert.That(answer, Does.Not.Contain("UTC").And.Not.Contain("19:45"));
        }
    }

    /// <summary>
    /// A whole live query of the reader with the real model and the opening calls (#337): the
    /// answer has the display name and a role of the user, as <see cref="CurrentUser"/> gives
    /// them.
    /// </summary>
    [Test]
    public async Task Answer_knows_the_name_and_the_roles_of_the_user()
    {
        var custos = new FakeTools();

        var answer = await LiveAsync(
            "What is my name here, and which roles do I have?",
            custos,
            new FakeMessenger(),
            new ToolUser("", Guild, FakeMembers.Reader)
        );

        TestContext.Out.WriteLine($"Answer: {answer}");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(answer, Does.Contain("Rita"));
            Assert.That(answer, Does.Contain("Readers"));
            Assert.That(custos.Calls, Is.Empty);
        }
    }

    /// <summary>A whole live query of the reader with the real model, the fake tools of Custos,
    /// <see cref="CurrentTime"/>, <see cref="CurrentUser"/> with <paramref name="discord"/>, and
    /// <paramref name="tools"/>. A scheduled query has no approved tool. Gives the
    /// answer.</summary>
    private static async Task<string> LiveAsync(
        string question,
        FakeTools custos,
        FakeMessenger discord,
        ToolUser user,
        bool scheduled = false,
        params IInternalTool[] tools
    )
    {
        var options = await OptionsAsync(null);
        var harness = new QueryHarness(
            new AnthropicModelClient(Options.Create(options)),
            QueryHarnessTests.Sources(
                custos,
                options,
                [
                    new CurrentTime(TimeProvider.System),
                    new CurrentUser(
                        new MessageTargets(discord, NullLogger<MessageTargets>.Instance)
                    ),
                    .. tools,
                ]
            ),
            Options.Create(options),
            TimeProvider.System,
            QueryHarnessTests.Recorder()
        );
        var now = DateTimeOffset.UtcNow;
        var result = await harness.RunAsync(
            new QueryRecord(
                scheduled ? ScheduledQuery.Reference("evaluation", now) : "evaluation",
                "client",
                Guild,
                FakeMembers.Reader,
                question,
                NewConversation: true,
                QueryStates.Working,
                null,
                null,
                null,
                scheduled ? "scheduler" : "owner",
                now
            ),
            user,
            [],
            MemberPrompts.None,
            now + options.PartBudget,
            _ => Task.CompletedTask,
            default,
            approved: scheduled ? [] : null
        );
        return ((PartAnswer)result).Answer;
    }

    /// <summary>The options of the environment, with the example system prompt when the
    /// environment gives none, and the text of the operator of a set.</summary>
    private static async Task<OptioOptions> OptionsAsync(string? operatorText)
    {
        var options = new OptioOptions();
        Settings.Bind(options);
        options.SystemPrompt ??= await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "docs", "system-prompt.example.txt")
        );
        options.OperatorText = operatorText ?? options.OperatorText;
        return options;
    }

    /// <summary>The first turn of the real model for the <paramref name="question"/>, with the
    /// tools of the <paramref name="set"/> and the opening of a query. With
    /// <paramref name="approved"/>, the request is the first request of a run of a scheduled
    /// query: its prompt, its reference, and only the write tools of a scheduled run. The
    /// <paramref name="memories"/> go to the index of the prompt.</summary>
    private static async Task<ModelTurn> FirstTurnAsync(
        EvaluationSet set,
        string question,
        string[]? approved,
        EvaluationMemory[]? memories = null
    )
    {
        var options = await OptionsAsync(set.OperatorText);
        var (services, tools) = set.Catalog();
        var system = QueryHarness.SystemPrompt(
            options,
            services,
            Guild,
            MemberPrompts.None with
            {
                Memories = [.. (memories ?? []).Select(m => m.Row())],
            },
            scheduled: approved is not null,
            times: tools.Any(t => t.Name == CurrentTime.ModelName)
        );
        IReadOnlyList<ModelTool> offered = approved is null
            ? tools
            : QueryHarness.ScheduledTools(tools, approved);

        // The opening of a query: the calls of the current time and of the user after the
        // question. The evaluation has no Discord, so the user is a fixed member.
        var reference = approved is null
            ? "evaluation"
            : ScheduledQuery.Reference("evaluation", DateTimeOffset.UtcNow);
        var timeCall = CurrentTime.OpeningCall(reference);
        var userCall = CurrentUser.OpeningCall(reference);
        var time = await InternalTools[0]
            .CallAsync(new ToolUser("", Guild, 0), timeCall.Arguments, default);
        return await new AnthropicModelClient(Options.Create(options)).NextAsync(
            new ModelRequest(
                system,
                offered,
                [
                    new UserMessage(question),
                    .. QueryHarness.Opening(
                        [timeCall, userCall],
                        [
                            new ToolResult(timeCall.Id, time.Content, time.IsError),
                            new ToolResult(userCall.Id, EvaluationUser, false),
                        ]
                    ),
                ]
            ),
            default
        );
    }

    /// <summary>The output of <see cref="CurrentUser"/> for the evaluation.</summary>
    private const string EvaluationUser = """
        {"user_id":"400000000000000002","display_name":"Rita","username":"rita",
        "roles":[{"role_id":"500000000000000001","name":"Logi"}],"administrator":false,
        "guild_name":"Evaluation"}
        """;

    private static EvaluationSet Set(string file) =>
        Sets.GetOrAdd(file, f =>
            JsonSerializer.Deserialize<EvaluationSet>(File.ReadAllText(f), Json)!
        );

    /// <summary>A set: the catalog of each service as the service gives it, the hidden tools,
    /// the text of the operator, and the cases.</summary>
    private sealed record EvaluationSet(
        List<EvaluationService> Services,
        string[]? HiddenTools,
        string? OperatorText,
        List<EvaluationCase> Cases
    )
    {
        /// <summary>The services and the tools as a query gives them to the model.</summary>
        public (List<ServiceCard>, List<ModelTool>) Catalog()
        {
            List<ServiceCard> services = [];
            List<ModelTool> tools = [];
            foreach (var service in Services)
            {
                services.Add(new ServiceCard(service.Name, service.Title, service.Card, true));
                var catalog = new Catalog(
                    service.Title,
                    service.Card,
                    [
                        .. service.Tools.Select(t => new CatalogTool(
                            t.Name,
                            t.Title,
                            t.Description,
                            t.InputSchema,
                            t.ReadOnly
                        )),
                    ],
                    default
                );
                tools.AddRange(
                    ToolCatalog
                        .Tools(service.Name, service.Write, catalog, HiddenTools ?? [])
                        .Select(t => t.Tool)
                );
            }
            var internalTools = ToolCatalog
                .Tools(
                    InternalToolSource.Service,
                    canWrite: true,
                    InternalToolSource.Catalog(InternalTools),
                    HiddenTools ?? []
                )
                .Select(t => t.Tool)
                .ToList();
            if (internalTools.Count > 0)
            {
                services.Add(
                    new ServiceCard(
                        InternalToolSource.Service,
                        InternalToolSource.Title,
                        InternalToolSource.Card,
                        true
                    )
                );
                tools.AddRange(internalTools);
            }
            return (services, tools);
        }
    }

    /// <summary>A service. <paramref name="Write"/> is true when the configuration of Optio
    /// gives the service a write scope.</summary>
    private sealed record EvaluationService(
        string Name,
        string Title,
        string? Card,
        bool Write,
        List<EvaluationTool> Tools
    );

    private sealed record EvaluationTool(
        string Name,
        string Title,
        string Description,
        bool ReadOnly,
        JsonElement InputSchema
    );

    /// <summary>A question, and the tools that the model can call first, as
    /// <c>{service}_{tool}</c>. With no tool, the model must answer with no tool call. With
    /// <paramref name="Approved"/>, the case is a run of a scheduled query with these approved
    /// write tools. <paramref name="Memories"/> are in the index of the prompt.</summary>
    private sealed record EvaluationCase(
        string Question,
        string[] Tools,
        string[]? Approved = null,
        EvaluationMemory[]? Memories = null
    );

    /// <summary>A memory in the index of the prompt of a case: <c>memory_id</c>,
    /// <c>scope</c>, <c>title</c>, and the <c>role_id</c> of a role memory.</summary>
    private sealed record EvaluationMemory(
        string MemoryId,
        string Scope,
        string Title,
        string? RoleId = null
    )
    {
        public MemoryRow Row() =>
            new()
            {
                Id = MemoryId,
                GuildId = (long)Guild,
                Scope = Enum.Parse<MemoryScope>(Scope, ignoreCase: true),
                RoleId = RoleId is null ? null : long.Parse(RoleId, CultureInfo.InvariantCulture),
                Title = Title,
                Text = "",
                CreatedBy = (long)FakeMembers.Reader,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedBy = (long)FakeMembers.Reader,
                UpdatedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(6),
                SlidingSeconds = 21_600,
                WarId = Guid.NewGuid(),
            };
    }
}
