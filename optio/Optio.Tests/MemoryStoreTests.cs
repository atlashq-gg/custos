using Microsoft.Extensions.DependencyInjection;
using Optio.Discord;
using Optio.Queries;
using Optio.Storage;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The memories in the database (#270). Needs Docker for PostgreSQL.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class MemoryStoreTests : IDisposable
{
    private const ulong Guild = FakeMembers.Guild;
    private const ulong User = FakeMembers.Reader;
    private const ulong Other = FakeMembers.Owner;
    private const ulong Role = FakeMembers.ReadRole;
    private const ulong MemoryRole = 500000000000000009;

    // The stream gives the factory its fake clock and no hosted service but the migrator.
    private readonly OptioFactory _factory = new(
        stream: true,
        database: true,
        settings: new()
        {
            ["Optio:MaxMemoriesPerUser"] = "2",
            ["Optio:MaxSharedMemories"] = "3",
            ["Optio:MemorySlidingSeconds"] = "600",
            ["Optio:MaxMemorySlidingSeconds"] = "1200",
            ["Optio:MaxMemorySeconds"] = "6000",
        }
    );

    // The fake clock cannot go back, so the start is after the real time.
    private readonly DateTimeOffset _now = new(
        DateTime.UtcNow.Date.AddDays(2).AddHours(8),
        TimeSpan.Zero
    );

    public MemoryStoreTests() => _factory.Time.SetUtcNow(_now);

    public void Dispose() => _factory.Dispose();

    [TestCase("", "Text", null, false, "The title of a memory is one line of 1 to 80")]
    [TestCase("Two\nlines", "Text", null, false, "The title of a memory is one line")]
    [TestCase("Title", " ", null, false, "The text of a memory has 1 to 500 characters.")]
    [TestCase("Title", "Text", 59, false, "A memory lasts at least 60 seconds.")]
    [TestCase("Title", "Text", 59, true, "A memory lasts at least 60 seconds.")]
    [TestCase("Title", "Text", 6001, true, "A fixed memory lasts at most 6000 seconds.")]
    [TestCase("Title", "Text", 1201, false, "The window of a sliding memory is at most 1200")]
    public async Task Memory_that_is_not_valid_is_refused(
        string title,
        string text,
        int? seconds,
        bool isFixed,
        string error
    )
    {
        var lifetime = seconds is { } s ? new MemoryLifetime(s, isFixed) : null;

        var (row, refusal) = await SaveAsync(MemoryScope.User, null, title, text, lifetime);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(row, Is.Null);
            Assert.That(refusal, Does.StartWith(error));
        }
    }

    [Test]
    public async Task Role_is_needed_only_for_a_memory_of_a_role()
    {
        var (_, noRole) = await SaveAsync(MemoryScope.Role, null, "Crew");
        var (_, guildRole) = await SaveAsync(MemoryScope.Guild, Role, "Crew");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                noRole,
                Is.EqualTo("A memory of a role needs the role, and only it has one.")
            );
            Assert.That(guildRole, Is.EqualTo(noRole));
        }
    }

    [Test]
    public async Task Own_and_shared_memories_have_separate_limits()
    {
        await SaveAsync(MemoryScope.User, null, "One");
        await SaveAsync(MemoryScope.User, null, "Two");
        var (_, own) = await SaveAsync(MemoryScope.User, null, "Three");
        var (_, otherUser) = await SaveAsync(MemoryScope.User, null, "Other", user: Other);
        await SaveAsync(MemoryScope.Guild, null, "Guild");
        await SaveAsync(MemoryScope.Role, Role, "Role");
        await SaveAsync(MemoryScope.Role, Role, "Role two");
        var (_, shared) = await SaveAsync(MemoryScope.Guild, null, "Third");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(own, Does.StartWith("The member has 2 memories in this guild"));
            Assert.That(otherUser, Is.Null);
            Assert.That(shared, Does.StartWith("The guild has 3 shared memories"));
        }
    }

    [Test]
    public async Task Reader_sees_the_guild_the_own_roles_and_the_own_memories()
    {
        await SaveAsync(MemoryScope.User, null, "Mine");
        await SaveAsync(MemoryScope.User, null, "Not mine", user: Other);
        await SaveAsync(MemoryScope.Role, Role, "My role");
        await SaveAsync(MemoryScope.Role, FakeMembers.OtherRole, "Other role");
        await SaveAsync(MemoryScope.Guild, null, "Guild");
        await SaveAsync(MemoryScope.Guild, null, "Other guild", guild: FakeMembers.OtherGuild);

        var visible = await Store().VisibleAsync(new(Guild, User, [Role]), default);

        Assert.That(visible.Select(m => m.Title), Is.EqualTo(new[] { "Guild", "My role", "Mine" }));
    }

    [Test]
    public async Task Read_moves_the_end_of_a_sliding_memory_but_not_of_a_fixed_one()
    {
        var (sliding, _) = await SaveAsync(MemoryScope.User, null, "Sliding");
        var (fixedEnd, _) = await SaveAsync(
            MemoryScope.Guild,
            null,
            "Fixed",
            lifetime: new(720, Fixed: true),
            user: Other
        );
        _factory.Time.Advance(TimeSpan.FromMinutes(9));

        var read = await Store()
            .ReadAsync(new(Guild, User, []), [sliding!.Id, fixedEnd!.Id, "nothing0"], default);
        _factory.Time.Advance(TimeSpan.FromMinutes(9));
        var visible = await Store().VisibleAsync(new(Guild, User, []), default);
        _factory.Time.Advance(TimeSpan.FromMinutes(9));
        var late = await Store().VisibleAsync(new(Guild, User, []), default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(sliding.ExpiresAt, Is.EqualTo(_now.AddMinutes(10)));
            Assert.That(sliding.SlidingSeconds, Is.EqualTo(600));
            Assert.That(fixedEnd.SlidingSeconds, Is.Null);
            Assert.That(read.Select(m => m.Title), Is.EquivalentTo(new[] { "Sliding", "Fixed" }));
            Assert.That(read.Select(m => m.UpdatedAt), Is.All.EqualTo(_now));
            Assert.That(read.Single(m => m.Title == "Fixed").UpdatedBy, Is.EqualTo((long)Other));
            Assert.That(visible.Select(m => m.Title), Is.EqualTo(new[] { "Sliding" }));
            Assert.That(late, Is.Empty);
        }
    }

    [Test]
    public async Task Reader_reads_no_memory_that_the_reader_does_not_see()
    {
        var (mine, _) = await SaveAsync(MemoryScope.User, null, "Mine", user: Other);
        var (role, _) = await SaveAsync(MemoryScope.Role, Role, "Role");

        var read = await Store().ReadAsync(new(Guild, User, []), [mine!.Id, role!.Id], default);

        Assert.That(read, Is.Empty);
    }

    [Test]
    public async Task Change_and_delete_apply_to_a_memory_before_its_end()
    {
        var (row, _) = await SaveAsync(MemoryScope.Guild, null, "Old");
        var store = Store();

        var (changed, _) = await store.UpdateAsync(
            Guild,
            row!.Id,
            new(Title: "New", Lifetime: new(180), AllWars: true),
            Other,
            default
        );
        var (_, refused) = await store.UpdateAsync(Guild, row.Id, new(Text: ""), Other, default);
        var (_, otherGuild) = await store.UpdateAsync(
            FakeMembers.OtherGuild,
            row.Id,
            new(Title: "X"),
            Other,
            default
        );
        var deleted = await store.DeleteAsync(Guild, row.Id, Other, default);
        var again = await store.DeleteAsync(Guild, row.Id, Other, default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(row.Id, Does.Match("^[a-z0-9]{8}$"));
            Assert.That(changed!.Title, Is.EqualTo("New"));
            Assert.That(changed.Text, Is.EqualTo("Text"));
            Assert.That(changed.SlidingSeconds, Is.EqualTo(180));
            Assert.That(changed.ExpiresAt, Is.EqualTo(_now.AddSeconds(180)));
            Assert.That(row.WarId, Is.EqualTo(_factory.War.Id));
            Assert.That(changed.WarId, Is.Null);
            Assert.That(changed.CreatedBy, Is.EqualTo((long)User));
            Assert.That(changed.UpdatedBy, Is.EqualTo((long)Other));
            Assert.That(refused, Is.EqualTo("The text of a memory has 1 to 500 characters."));
            Assert.That(otherGuild, Is.EqualTo($"The guild has no memory with the ID {row.Id}."));
            Assert.That(deleted, Is.True);
            Assert.That(again, Is.False);
        }
    }

    [Test]
    public async Task Memory_after_its_end_cannot_change_and_the_purge_deletes_it()
    {
        var (row, _) = await SaveAsync(MemoryScope.User, null, "Short", lifetime: new(60));
        await SaveAsync(MemoryScope.User, null, "Long");
        _factory.Time.Advance(TimeSpan.FromMinutes(2));

        var gone = await Store().GetAsync(Guild, row!.Id, default);
        var deleted = await Store().DeleteAsync(Guild, row.Id, User, default);
        var (_, memories) = await _factory
            .Services.GetRequiredService<StoragePurge>()
            .PurgeAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(gone, Is.Null);
            Assert.That(deleted, Is.False);
            Assert.That(memories, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Memory_of_an_earlier_war_is_not_visible_and_the_purge_deletes_it()
    {
        var (war, _) = await SaveAsync(MemoryScope.User, null, "War");
        await SaveAsync(MemoryScope.User, null, "Always", allWars: true);
        _factory.War.Id = Guid.NewGuid();

        var visible = await Store().VisibleAsync(new(Guild, User, []), default);
        var gone = await Store().GetAsync(Guild, war!.Id, default);
        var (added, _) = await SaveAsync(MemoryScope.User, null, "New war");
        var (_, memories) = await _factory
            .Services.GetRequiredService<StoragePurge>()
            .PurgeAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(visible.Select(m => m.Title), Is.EqualTo(new[] { "Always" }));
            Assert.That(gone, Is.Null);
            Assert.That(added!.WarId, Is.EqualTo(_factory.War.Id));
            Assert.That(memories, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Without_a_known_war_a_memory_of_this_war_is_refused_and_war_memories_stay()
    {
        await SaveAsync(MemoryScope.User, null, "War");
        _factory.War.Id = null;

        var (_, refused) = await SaveAsync(MemoryScope.User, null, "This war");
        var (always, _) = await SaveAsync(MemoryScope.User, null, "Always", allWars: true);
        var visible = await Store().VisibleAsync(new(Guild, User, []), default);
        var (_, memories) = await _factory
            .Services.GetRequiredService<StoragePurge>()
            .PurgeAsync(CancellationToken.None);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(refused, Does.StartWith("Optio does not know the current war."));
            Assert.That(always!.WarId, Is.Null);
            Assert.That(visible.Select(m => m.Title), Is.EqualTo(new[] { "Always", "War" }));
            Assert.That(memories, Is.Zero);
        }
    }

    [TestCase(true, false, "Guild", null, true)]
    [TestCase(true, false, "Role", 7UL, true)]
    [TestCase(false, true, "Guild", null, true)]
    [TestCase(false, true, "Role", Role, true)]
    [TestCase(false, true, "Role", 7UL, false)]
    [TestCase(false, false, "Guild", null, false)]
    [TestCase(false, false, "Role", Role, false)]
    public void Shared_memory_changes_by_an_administrator_or_a_memory_role(
        bool administrator,
        bool memoryRole,
        string scope,
        ulong? role,
        bool can
    )
    {
        var settings = new GuildSettings { Access = new() { MemoryRoleIds = [MemoryRole] } };
        ulong[] roles = [Role, .. memoryRole ? new[] { MemoryRole } : []];

        Assert.That(
            MemberLimit.CanChangeShared(
                settings,
                new(MemberState.Member, roles, administrator),
                Enum.Parse<MemoryScope>(scope),
                role
            ),
            Is.EqualTo(can)
        );
    }

    private MemoryStore Store() =>
        _factory.Services.CreateScope().ServiceProvider.GetRequiredService<MemoryStore>();

    private Task<(MemoryRow? Row, string? Error)> SaveAsync(
        MemoryScope scope,
        ulong? role,
        string title,
        string text = "Text",
        MemoryLifetime? lifetime = null,
        ulong user = User,
        ulong guild = Guild,
        bool allWars = false
    ) => Store().SaveAsync(new(guild, user, scope, role, title, text, lifetime, allWars), default);
}
