using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Optio.Discord;
using Optio.Storage;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The memory commands of a member (<c>/optio memories</c>) and of a moderator
/// (<c>/optiomod memories</c>). Needs Docker for PostgreSQL.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class MemoryCommandsTests : IDisposable
{
    private const ulong Guild = FakeMembers.Guild;
    private const ulong Reader = FakeMembers.Reader;
    private const ulong Owner = FakeMembers.Owner;
    private const ulong Role = FakeMembers.ReadRole;
    private const ulong Moderator = 400000000000000009;

    private static readonly MemberAccess ReaderAccess = new(MemberState.Member, [Role], false);

    private readonly OptioFactory _factory = new(stream: true, database: true);
    private readonly FakeMessenger _discord = new();
    private readonly MemoryReplies _replies;

    public MemoryCommandsTests() =>
        _replies = new(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            _discord,
            NullLogger<MemoryReplies>.Instance
        );

    public void Dispose() => _factory.Dispose();

    [Test]
    public async Task Member_lists_views_and_deletes_the_memories_that_the_member_sees()
    {
        await QueryRoleAsync();
        var own = await SaveAsync(Reader, MemoryScope.User, null, "Shirt quota");
        var theirs = await SaveAsync(Owner, MemoryScope.User, null, "Owner notes");
        var guild = await SaveAsync(Owner, MemoryScope.Guild, null, "War plan");
        await SaveAsync(Owner, MemoryScope.Role, Role, "Crew order");
        await SaveAsync(Owner, MemoryScope.Role, FakeMembers.OtherRole, "Front order");

        var list = await _replies.OwnerListAsync(Guild, Reader, ReaderAccess, default);
        var view = await _replies.OwnerViewAsync(Guild, Reader, ReaderAccess, $" {own} ", default);
        var other = await _replies.OwnerViewAsync(Guild, Reader, ReaderAccess, theirs, default);
        var shared = await _replies.OwnerDeleteAsync(Guild, Reader, ReaderAccess, guild, default);
        var deleted = await _replies.OwnerDeleteAsync(Guild, Reader, ReaderAccess, own, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                list,
                Does.StartWith($"Memories: 3.\n- `{guild}` guild, this war, ends <t:")
            );
            Assert.That(list, Does.Contain($"role <@&{Role}>, this war, ends"));
            Assert.That(list, Does.EndWith(": Shirt quota"));
            Assert.That(list, Does.Not.Contain("Owner notes").And.Not.Contain("Front order"));
            Assert.That(
                view,
                Does.StartWith($"Memory `{own}`: own, this war.\nTitle: Shirt quota\nText: ")
            );
            Assert.That(view, Does.Contain("(6 hours after the last read)"));
            Assert.That(view, Does.Contain($"Made by <@{Reader}> on <t:"));
            Assert.That(other, Is.EqualTo("You have no memory with this ID in this guild."));
            Assert.That(shared, Is.EqualTo("You cannot change this memory."));
            Assert.That(deleted, Is.EqualTo($"Optio deleted the memory `{own}`."));
        }
    }

    [Test]
    public async Task Member_who_cannot_ask_sees_only_the_own_memories()
    {
        await SaveAsync(Reader, MemoryScope.User, null, "Shirt quota");
        await SaveAsync(Owner, MemoryScope.Guild, null, "War plan");

        var list = await _replies.OwnerListAsync(Guild, Reader, ReaderAccess, default);

        Assert.That(list, Does.StartWith("Memories: 1.").And.EndWith(": Shirt quota"));
    }

    [Test]
    public async Task Moderator_lists_searches_and_deletes_with_a_notice_to_the_creator()
    {
        var own = await SaveAsync(Reader, MemoryScope.User, null, "Shirt quota");
        await SaveAsync(Owner, MemoryScope.Guild, null, "War plan", "Bring shirts north.");

        var all = await _replies.ModeratorListAsync(Guild, null, default);
        var mine = await _replies.ModeratorListAsync(Guild, Reader, default);
        var search = await _replies.SearchAsync(Guild, "SHIRT", default);
        var view = await _replies.ModeratorViewAsync(Guild, own, default);
        var deleted = await _replies.ModeratorDeleteAsync(
            Guild,
            "Atlas",
            own,
            " Spam ",
            Moderator,
            default
        );
        var again = await _replies.ModeratorDeleteAsync(
            Guild,
            "Atlas",
            own,
            "Spam",
            Moderator,
            default
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(all, Does.StartWith("Memories: 2."));
            Assert.That(mine, Does.StartWith("Memories: 1.").And.Contain($", <@{Reader}>: "));
            Assert.That(search, Does.StartWith("Memories: 2."));
            Assert.That(view, Does.StartWith($"Memory `{own}`: own, this war."));
            Assert.That(deleted, Is.EqualTo($"Optio deleted the memory `{own}` of <@{Reader}>."));
            Assert.That(again, Is.EqualTo("This guild has no memory with this ID."));
            Assert.That(
                _discord.Direct,
                Is.EqualTo(
                    new[]
                    {
                        (
                            Reader,
                            $"A moderator deleted your memory {own} in the guild Atlas: Shirt "
                                + "quota\nReason: Spam"
                        ),
                    }
                )
            );
        }
    }

    [TestCase(60, "1 minute")]
    [TestCase(21_600, "6 hours")]
    [TestCase(93_784, "1 day, 2 hours, 3 minutes, 4 seconds")]
    public void Window_reads_as_a_duration(int seconds, string text) =>
        Assert.That(MemoryReplies.Duration(seconds), Is.EqualTo(text));

    private async Task<string> SaveAsync(
        ulong user,
        MemoryScope scope,
        ulong? role,
        string title,
        string text = "Text"
    )
    {
        await using var services = _factory.Services.CreateAsyncScope();
        var (row, error) = await services
            .ServiceProvider.GetRequiredService<MemoryStore>()
            .SaveAsync(new(Guild, user, scope, role, title, text), default);
        Assert.That(row, Is.Not.Null, error);
        return row!.Id;
    }

    private async Task QueryRoleAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<GuildSettingsStore>()
            .UpdateAsync(
                Guild,
                s => s with { Access = s.Access with { QueryRoleIds = [Role] } },
                Owner,
                default
            );
    }
}
