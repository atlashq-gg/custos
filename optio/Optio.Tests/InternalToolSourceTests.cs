using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Optio.Harness;
using Optio.Telemetry;

namespace Optio.Tests;

public sealed class InternalToolSourceTests
{
    private static readonly ToolUser User = new("token", 300000000000000001, 400000000000000001);

    private readonly OptioMetrics _metrics = new(
        new ServiceCollection()
            .AddMetrics()
            .BuildServiceProvider()
            .GetRequiredService<IMeterFactory>()
    );

    [Test]
    public async Task Internal_tools_are_the_service_optio_with_its_card()
    {
        await using var session = await Source(new Echo(), new Note()).OpenAsync(User, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                session.Services,
                Is.EqualTo(
                    new[]
                    {
                        new ServiceCard("optio", "Optio", InternalToolSource.Card, Available: true),
                    }
                )
            );
            Assert.That(
                session.Tools.Select(t => (t.Name, t.Status, t.Write)),
                Is.EqualTo(
                    new[]
                    {
                        ("optio_echo", "Optio: Echo", false),
                        ("optio_note", "Optio: Note", true),
                    }
                )
            );
            Assert.That(
                session
                    .Tools[1]
                    .Schema.GetProperty("properties")
                    .TryGetProperty(Questions.TextArgument, out _),
                Is.True
            );
        }
    }

    [Test]
    public async Task Source_with_no_tool_or_only_hidden_tools_gives_no_service()
    {
        await using var none = await Source().OpenAsync(User, default);
        await using var hidden = await Source(["optio_echo"], new Echo()).OpenAsync(User, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(none.Services, Is.Empty);
            Assert.That(hidden.Services, Is.Empty);
            Assert.That(hidden.Tools, Is.Empty);
        }
    }

    [Test]
    public async Task Read_call_gives_the_output_and_is_counted()
    {
        using var calls = new MetricCollector<long>(_metrics.Meter, OptioMetrics.ToolCalls);
        await using var session = await Source(new Echo()).OpenAsync(User, default);

        var result = await session.CallAsync(Call("optio_echo", """{"text":"hello"}"""), default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                result,
                Is.EqualTo(new ToolResult("c1", "hello 400000000000000001", false))
            );
            Assert.That(calls.GetMeasurementSnapshot().Single().Tags["outcome"], Is.EqualTo("ok"));
        }
    }

    [Test]
    public async Task Failure_of_a_read_tool_is_a_tool_error()
    {
        using var calls = new MetricCollector<long>(_metrics.Meter, OptioMetrics.ToolCalls);
        await using var session = await Source(new Echo(fails: true)).OpenAsync(User, default);

        var result = await session.CallAsync(Call("optio_echo", """{"text":"hello"}"""), default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                result,
                Is.EqualTo(new ToolResult("c1", "The tool failed. Try later.", true))
            );
            Assert.That(
                calls.GetMeasurementSnapshot().Single().Tags["outcome"],
                Is.EqualTo("failed")
            );
        }
    }

    [Test]
    public async Task Write_tool_waits_for_the_user_and_then_runs()
    {
        var note = new Note();
        var source = Source(new Echo(), note);
        await using var session = await source.OpenAsync(User, default);
        var call = Call(
            "optio_note",
            """{"target_id":"t-1","text":"Bring shirts","confirm_text":"Note? \"Bring shirts\""}"""
        );

        var direct = await session.CallAsync(call, default);
        var write = (await session.AsWriteAsync(call, default))!;
        var result = await source.CallWriteAsync(User, write, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(direct.IsError, Is.True);
            Assert.That(await session.AsWriteAsync(Call("optio_echo", "{}"), default), Is.Null);
            Assert.That(write.Service, Is.EqualTo("optio"));
            Assert.That(write.Call.Name, Is.EqualTo("note"));
            Assert.That(write.Call.Arguments.Keys, Is.EquivalentTo(new[] { "target_id", "text" }));
            Assert.That(write.Shown, Is.EqualTo(new[] { "Bring shirts" }));
            Assert.That(write.Ids, Is.EqualTo(new[] { "t-1" }));
            Assert.That(result, Is.EqualTo(new ToolResult("c1", "Noted.", false)));
            Assert.That(note.Calls, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Write_tool_can_give_the_values_of_the_question()
    {
        var call = Call("optio_note", """{"target_id":"t-1","text":"Bring shirts"}""");
        await using var shown = await Source(new Note(["#logi", "daily"])).OpenAsync(User, default);
        await using var broken = await Source(new Note(fails: true)).OpenAsync(User, default);

        var write = (await shown.AsWriteAsync(call, default))!;
        var fallback = (await broken.AsWriteAsync(call, default))!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(write.Shown, Is.EqualTo(new[] { "#logi", "daily" }));
            Assert.That(write.Ids, Is.EqualTo(new[] { "t-1" }));
            Assert.That(fallback.Shown, Is.EqualTo(new[] { "Bring shirts" }));
        }
    }

    [Test]
    public void No_MCP_service_can_have_the_name_of_the_internal_tools()
    {
        var options = new OptioOptions
        {
            McpServices =
            [
                new McpServiceOptions
                {
                    Name = "optio",
                    Url = "http://optio/mcp",
                    ReadScope = "r",
                },
            ],
        };

        Assert.That(
            options.Validate(new(options)).Select(r => r.ErrorMessage),
            Does.Contain("The name optio is for the internal tools.")
        );
    }

    private InternalToolSource Source(params IInternalTool[] tools) => Source([], tools);

    private InternalToolSource Source(string[] hidden, params IInternalTool[] tools) =>
        new(
            tools,
            Options.Create(new OptioOptions { HiddenTools = hidden }),
            new ToolAudit(_metrics, NullLogger<ToolAudit>.Instance)
        );

    internal static ToolCall Call(string name, string arguments) =>
        new("c1", name, JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments)!);

    private static JsonElement Schema(string properties) =>
        JsonDocument.Parse($$"""{"type":"object","properties":{{properties}}}""").RootElement;

    /// <summary>A read tool that gives its text and the user back.</summary>
    internal sealed class Echo(bool fails = false) : IInternalTool
    {
        public CatalogTool Tool { get; } =
            new(
                "echo",
                "Echo",
                "Gives the text back.",
                Schema("""{"text":{"type":"string"}}"""),
                true
            );

        public Task<ToolOutput> CallAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        ) =>
            fails
                ? throw new InvalidOperationException("The tool broke.")
                : Task.FromResult(new ToolOutput($"{arguments["text"].GetString()} {user.User}"));
    }

    /// <summary>A write tool that counts its calls. With <paramref name="shown"/>, it gives the
    /// values of the question.</summary>
    internal sealed class Note(string[]? shown = null, bool fails = false, bool asks = true)
        : IInternalTool
    {
        public int Calls { get; private set; }

        public CatalogTool Tool { get; } =
            new(
                "note",
                "Note",
                "Writes a note.",
                Schema("""{"target_id":{"type":"string"},"text":{"type":"string"}}"""),
                false
            );

        public Task<ToolOutput> CallAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        )
        {
            Calls++;
            return Task.FromResult(new ToolOutput("Noted."));
        }

        public Task<IReadOnlyList<string?>?> ShownAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        ) =>
            fails
                ? throw new InvalidOperationException("The names broke.")
                : Task.FromResult<IReadOnlyList<string?>?>(shown);

        public Task<bool> AsksAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        ) => Task.FromResult(asks);
    }
}
