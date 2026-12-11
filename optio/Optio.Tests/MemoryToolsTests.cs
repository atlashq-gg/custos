using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Optio.Harness;
using Optio.Storage;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The tools that read and change the memories (#270). Needs Docker for
/// PostgreSQL.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class MemoryToolsTests : IDisposable
{
    private const ulong Guild = FakeMembers.Guild;
    private const ulong Reader = FakeMembers.Reader;
    private const ulong Owner = FakeMembers.Owner;
    private const ulong Role = FakeMembers.ReadRole;

    // The stream gives the factory its fake clock and no hosted service but the migrator.
    private readonly OptioFactory _factory = new(stream: true, database: true);

    // The fake clock cannot go back, so the start is after the real time.
    private readonly DateTimeOffset _now = new(
        DateTime.UtcNow.Date.AddDays(2).AddHours(8),
        TimeSpan.Zero
    );

    private readonly MemoryTools.Read _read;
    private readonly MemoryTools.Save _save;
    private readonly MemoryTools.Update _update;
    private readonly MemoryTools.Delete _delete;

    public MemoryToolsTests()
    {
        _factory.Time.SetUtcNow(_now);
        var scopes = _factory.Services.GetRequiredService<IServiceScopeFactory>();
        _read = new(scopes, _factory.Members);
        _save = new(scopes, _factory.Members);
        _update = new(scopes, _factory.Members);
        _delete = new(scopes, _factory.Members);
    }

    public void Dispose() => _factory.Dispose();

    [Test]
    public async Task Own_memory_saves_with_no_question_and_reads_back()
    {
        var arguments = Args("""{"title":"Shirts","text":"Bring 40 shirts to Main Depot."}""");

        var asks = await _save.AsksAsync(User(), arguments, default);
        var saved = await _save.CallAsync(User(), arguments, default);
        var id = Id(saved);
        var read = await _read.CallAsync(User(), Args($$"""{"memory_ids":["{{id}}"]}"""), default);
        var stranger = await _read.CallAsync(
            User(Owner),
            Args($$"""{"memory_ids":["{{id}}"]}"""),
            default
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(asks, Is.False);
            Assert.That(saved.IsError, Is.False);
            Assert.That(read.Content, Does.Contain("Bring 40 shirts to Main Depot."));
            Assert.That(read.Content, Does.Contain("\"created_by\":\"400000000000000002\""));
            Assert.That(read.Content, Does.Contain("\"sliding_seconds\":21600"));
            Assert.That(read.Content, Does.Contain("\"all_wars\":false"));
            Assert.That(stranger.Content, Is.EqualTo("[]"));
        }
    }

    [Test]
    public async Task Shared_memory_asks_and_needs_a_memory_role()
    {
        var guild = Args("""{"scope":"guild","title":"War","text":"Hold the north."}""");
        var other = Args(
            $$"""{"scope":"role","role_id":"{{FakeMembers.OtherRole}}","title":"X","text":"Y"}"""
        );
        var own = Args($$"""{"scope":"role","role_id":"{{Role}}","title":"Crew","text":"Y"}""");

        var asks = await _save.AsksAsync(User(), guild, default);
        var shown = await _save.ShownAsync(User(), guild, default);
        var before = await _save.CallAsync(User(), guild, default);
        await MemoryRolesAsync(Role);
        var after = await _save.CallAsync(User(), guild, default);
        var notHeld = await _save.CallAsync(User(), other, default);
        var held = await _save.CallAsync(User(), own, default);
        var administrator = await _save.CallAsync(User(Owner), other, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(asks, Is.True);
            Assert.That(shown, Is.EqualTo(new[] { "War" }));
            Assert.That(
                before.Content,
                Is.EqualTo("The user cannot change the memories of the guild.")
            );
            Assert.That(after.IsError, Is.False);
            Assert.That(
                notHeld.Content,
                Is.EqualTo("The user cannot change the memories of this role.")
            );
            Assert.That(held.IsError, Is.False);
            Assert.That(administrator.IsError, Is.False);
        }
    }

    [Test]
    public async Task Update_and_delete_apply_only_to_a_memory_that_the_user_sees()
    {
        var mine = Id(
            await _save.CallAsync(User(), Args("""{"title":"Mine","text":"x"}"""), default)
        );
        var theirs = Id(
            await _save.CallAsync(User(Owner), Args("""{"title":"Theirs","text":"x"}"""), default)
        );

        var asksMine = await _update.AsksAsync(User(), IdArgs(mine), default);
        var changed = await _update.CallAsync(
            User(),
            Args($$"""{"memory_id":"{{mine}}","title":"New"}"""),
            default
        );
        var stranger = await _update.CallAsync(
            User(),
            Args($$"""{"memory_id":"{{theirs}}","title":"New"}"""),
            default
        );
        var deleteTheirs = await _delete.CallAsync(User(), IdArgs(theirs), default);
        var deleteMine = await _delete.CallAsync(User(), IdArgs(mine), default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(asksMine, Is.False);
            Assert.That(changed.Content, Does.Contain("\"title\":\"New\""));
            Assert.That(
                stranger.Content,
                Is.EqualTo("The user has no memory with this ID in this guild.")
            );
            Assert.That(deleteTheirs.IsError, Is.True);
            Assert.That(deleteMine.Content, Is.EqualTo("Deleted."));
        }
    }

    [Test]
    public async Task Change_of_a_shared_memory_asks_and_shows_its_title()
    {
        var id = Id(
            await _save.CallAsync(
                User(Owner),
                Args("""{"scope":"guild","title":"War","text":"Hold the north."}"""),
                default
            )
        );

        var asks = await _delete.AsksAsync(User(), IdArgs(id), default);
        var shown = await _delete.ShownAsync(User(), IdArgs(id), default);
        var denied = await _delete.CallAsync(User(), IdArgs(id), default);
        var deleted = await _delete.CallAsync(User(Owner), IdArgs(id), default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(asks, Is.True);
            Assert.That(shown, Is.EqualTo(new[] { "War" }));
            Assert.That(
                denied.Content,
                Is.EqualTo("The user cannot change the memories of the guild.")
            );
            Assert.That(deleted.Content, Is.EqualTo("Deleted."));
        }
    }

    [Test]
    public async Task Lifetime_and_war_scope_come_from_the_arguments()
    {
        var saved = await _save.CallAsync(
            User(),
            Args(
                """
                {"title":"Op","text":"x","lifetime_seconds":10800,"fixed":true,"all_wars":true}
                """
            ),
            default
        );
        var id = Id(saved);
        var shorter = await _update.CallAsync(
            User(),
            Args($$"""{"memory_id":"{{id}}","lifetime_seconds":3600}"""),
            default
        );
        var thisWar = await _update.CallAsync(
            User(),
            Args($$"""{"memory_id":"{{id}}","all_wars":false}"""),
            default
        );
        var noSeconds = await _save.CallAsync(
            User(),
            Args("""{"title":"Op","text":"x","fixed":true}"""),
            default
        );
        var text = await _save.CallAsync(
            User(),
            Args("""{"title":"Op","text":"x","lifetime_seconds":"3600"}"""),
            default
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved.Content, Does.Contain($"\"expires_at\":\"{Utc(_now.AddHours(3))}\""));
            Assert.That(saved.Content, Does.Contain("\"sliding_seconds\":null"));
            Assert.That(saved.Content, Does.Contain("\"all_wars\":true"));
            Assert.That(
                shorter.Content,
                Does.Contain($"\"expires_at\":\"{Utc(_now.AddHours(1))}\"")
            );
            Assert.That(shorter.Content, Does.Contain("\"sliding_seconds\":null"));
            Assert.That(shorter.Content, Does.Contain("\"all_wars\":true"));
            Assert.That(thisWar.Content, Does.Contain("\"all_wars\":false"));
            Assert.That(noSeconds.Content, Is.EqualTo("Give lifetime_seconds with fixed."));
            Assert.That(
                text.Content,
                Is.EqualTo("Give lifetime_seconds as a whole number of seconds.")
            );
        }
    }

    [Test]
    public void Scheduled_query_cannot_approve_a_memory_tool()
    {
        Assert.That(ScheduleTools.ApprovableInternal, Has.None.StartsWith("optio_memory_"));
    }

    private static ToolUser User(ulong user = Reader) => new("token", Guild, user, null);

    private static string Utc(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static Dictionary<string, JsonElement> Args(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static Dictionary<string, JsonElement> IdArgs(string id) =>
        Args($$"""{"memory_id":"{{id}}"}""");

    private static string Id(ToolOutput output)
    {
        Assert.That(output.IsError, Is.False, output.Content);
        using var document = JsonDocument.Parse(output.Content);
        return document.RootElement.GetProperty("memory_id").GetString()!;
    }

    private async Task MemoryRolesAsync(params ulong[] roles)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<GuildSettingsStore>()
            .UpdateAsync(
                Guild,
                s => s with { Access = s.Access with { MemoryRoleIds = roles } },
                Owner,
                default
            );
    }
}
