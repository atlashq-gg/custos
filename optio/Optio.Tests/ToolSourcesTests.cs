using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Optio.Harness;
using Optio.Telemetry;
using Optio.Tests.Infrastructure;
using static Optio.Tests.InternalToolSourceTests;

namespace Optio.Tests;

public sealed class ToolSourcesTests
{
    private static readonly ToolUser User = new("token", 300000000000000001, 400000000000000001);

    private readonly FakeTools _mcp = new();
    private readonly Note _note = new();
    private readonly ToolSources _sources;

    public ToolSourcesTests()
    {
        var metrics = new OptioMetrics(
            new ServiceCollection()
                .AddMetrics()
                .BuildServiceProvider()
                .GetRequiredService<IMeterFactory>()
        );
        var internalTools = new InternalToolSource(
            [new Echo(), _note],
            Options.Create(new OptioOptions()),
            new ToolAudit(metrics, NullLogger<ToolAudit>.Instance)
        );
        _sources = new ToolSources([_mcp, internalTools]);
    }

    [Test]
    public async Task Session_has_the_services_and_the_tools_of_each_source_in_order()
    {
        await using var session = await _sources.OpenAsync(User, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                session.Services.Select(s => s.Name),
                Is.EqualTo(new[] { "custos", "optio" })
            );
            Assert.That(
                session.Tools.Select(t => t.Name),
                Is.EqualTo(
                    new[] { FakeTools.FindItems, FakeTools.SetLabel, "optio_echo", "optio_note" }
                )
            );
        }
    }

    [Test]
    public async Task Each_call_goes_to_the_source_of_its_tool()
    {
        await using var session = await _sources.OpenAsync(User, default);

        var mcp = await session.CallAsync(Call(FakeTools.FindItems, "{}"), default);
        var echo = await session.CallAsync(Call("optio_echo", """{"text":"hi"}"""), default);
        var unknown = await session.CallAsync(Call("other_tool", "{}"), default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(mcp.Content, Is.EqualTo(_mcp.Result));
            Assert.That(_mcp.Calls.Select(c => c.Name), Is.EqualTo(new[] { FakeTools.FindItems }));
            Assert.That(echo.Content, Is.EqualTo("hi 400000000000000001"));
            Assert.That(
                unknown,
                Is.EqualTo(new ToolResult("c1", "The tool other_tool does not exist.", true))
            );
        }
    }

    [Test]
    public async Task Each_write_call_goes_to_the_source_of_its_service()
    {
        await using var session = await _sources.OpenAsync(User, default);
        var label = (
            await session.AsWriteAsync(
                Call(FakeTools.SetLabel, """{"structure_id":"s-1","label":"Main Depot"}"""),
                default
            )
        )!;
        var note = (
            await session.AsWriteAsync(
                Call("optio_note", """{"target_id":"t-1","text":"x"}"""),
                default
            )
        )!;

        await _sources.CallWriteAsync(User, label, default);
        await _sources.CallWriteAsync(User, note, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await session.AsWriteAsync(Call("other_tool", "{}"), default), Is.Null);
            Assert.That(_mcp.Writes.Select(w => w.Call.Service), Is.EqualTo(new[] { "custos" }));
            Assert.That(_note.Calls, Is.EqualTo(1));
            Assert.That(_sources.Serves("optio") && _sources.Serves("custos"), Is.True);
            Assert.That(_sources.Serves("other"), Is.False);
        }
    }
}
