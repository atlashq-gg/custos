using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using NetCord;
using NetCord.Services.ApplicationCommands;
using Optio.Discord;
using Optio.Queries;
using Optio.Storage;
using Optio.Tests.Infrastructure;
using static Optio.Tests.Infrastructure.FakeMembers;

namespace Optio.Tests;

/// <summary>The texts of the usage commands, with the usage rows in PostgreSQL. Needs
/// Docker.</summary>
public sealed class UsageReportTests
{
    private const ulong Asker = 400000000000000003;

    private static readonly MemberAccess ReaderAccess = new(MemberState.Member, [ReadRole], false);

    [Test]
    public async Task Member_without_a_query_role_gets_only_that()
    {
        using var factory = Factory();

        var text = await MemberAsync(
            factory,
            Asker,
            new MemberAccess(MemberState.Member, [OtherRole], false)
        );

        Assert.That(text, Is.EqualTo("You have no role that may ask Optio in this guild."));
    }

    [Test]
    public async Task Member_sees_percents_and_the_reset_at_the_notice_level()
    {
        using var factory = Factory(new() { ["Optio:GuildTokensPerHour"] = "1000" });
        await RoleLimitAsync(factory, 100);
        var now = factory.Time.GetUtcNow();

        await RowsAsync(factory, Row(now.AddMinutes(-50), Reader, Guild, 40));
        var below = await MemberAsync(factory, Reader, ReaderAccess);
        await RowsAsync(
            factory,
            Row(now.AddMinutes(-20), Reader, Guild, 40),
            Row(now, Owner, Guild, 560)
        );
        var atNotice = await MemberAsync(factory, Reader, ReaderAccess);
        await RowsAsync(factory, Row(now, Reader, Guild, 20));
        var atLimit = await MemberAsync(factory, Reader, ReaderAccess);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(below, Is.EqualTo("Your use in the last hour: 40%.\nGuild pool: 4%."));
            Assert.That(
                atNotice,
                Is.EqualTo("Your use in the last hour: 80%. Resets in 10 min.\nGuild pool: 64%.")
            );
            Assert.That(
                atLimit,
                Is.EqualTo("Your hourly quota is used. Try again in 10 min.\nGuild pool: 66%.")
            );
        }
    }

    [Test]
    public async Task Member_sees_the_highest_of_the_member_limit_and_the_cap()
    {
        using var factory = Factory(new() { ["Optio:UserTokensPerHour"] = "200" });
        await RoleLimitAsync(factory, 1000);
        var now = factory.Time.GetUtcNow();
        await RowsAsync(factory, Row(now, Reader, Guild, 100), Row(now, Reader, OtherGuild, 60));

        var text = await MemberAsync(factory, Reader, ReaderAccess);

        Assert.That(text, Is.EqualTo("Your use in the last hour: 80%. Resets in 60 min."));
    }

    [Test]
    public async Task Administrator_has_no_limit_of_its_own()
    {
        using var factory = Factory();

        var text = await MemberAsync(
            factory,
            Owner,
            new MemberAccess(MemberState.Member, [], true)
        );

        Assert.That(text, Is.EqualTo("You have no limit of your own."));
    }

    [Test]
    public async Task Admin_sees_the_guild_and_one_member_in_this_guild_only()
    {
        using var factory = Factory(new() { ["Optio:UserTokensPerHour"] = "100" });
        await RoleLimitAsync(factory, 100);
        var now = factory.Time.GetUtcNow();
        await RowsAsync(
            factory,
            Row(now, Reader, Guild, 40),
            Row(now, Reader, OtherGuild, 50),
            Row(now, Owner, Guild, 1200)
        );

        var guild = await AdminAsync(factory, null);
        var reader = await AdminAsync(factory, Reader);
        var owner = await AdminAsync(factory, Owner);
        var stranger = await AdminAsync(factory, Asker);
        await OperatorLimitAsync(factory, OperatorScope.Guild, Guild, 2000);
        var withPool = await AdminAsync(factory, null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(guild, Is.EqualTo("Guild use in the last hour: 1,240 tokens. No pool."));
            Assert.That(
                reader,
                Is.EqualTo(
                    "Guild use in the last hour: 1,240 tokens. No pool.\n"
                        + $"<@{Reader}> in this guild: 40 tokens of 100 (40%). "
                        + $"Limit of role <@&{ReadRole}>."
                )
            );
            Assert.That(
                owner,
                Does.EndWith($"<@{Owner}> in this guild: 1,200 tokens. Administrator: no limit.")
            );
            Assert.That(stranger, Does.EndWith($"<@{Asker}> is not a member of this guild."));
            Assert.That(
                withPool,
                Is.EqualTo("Guild use in the last hour: 1,240 tokens of 2,000 (62%).")
            );
        }
    }

    [Test]
    public async Task Operator_sees_the_total_and_the_guilds_with_the_most_use()
    {
        using var factory = Factory();
        var now = factory.Time.GetUtcNow();
        await RowsAsync(
            factory,
            [.. Enumerable.Range(1, 6).Select(i => Row(now, Reader, Guild + (ulong)i, i * 100))]
        );
        await OperatorLimitAsync(factory, OperatorScope.Guild, Guild + 6, 1000);

        var text = await OperatorAsync(factory, null, null);

        Assert.That(
            text,
            Is.EqualTo(
                "All guilds in the last hour: 2,100 tokens.\n"
                    + $"Guild {Guild + 6}: 600 tokens of 1,000 (60%).\n"
                    + $"Guild {Guild + 5}: 500 tokens. No pool.\n"
                    + $"Guild {Guild + 4}: 400 tokens. No pool.\n"
                    + $"Guild {Guild + 3}: 300 tokens. No pool.\n"
                    + $"Guild {Guild + 2}: 200 tokens. No pool."
            )
        );
    }

    [Test]
    public async Task Operator_sees_one_guild_and_one_user_in_all_guilds()
    {
        using var factory = Factory(new() { ["Optio:GuildTokensPerHour"] = "1000" });
        var now = factory.Time.GetUtcNow();
        await RowsAsync(factory, Row(now, Reader, Guild, 300), Row(now, Reader, OtherGuild, 100));

        var both = await OperatorAsync(factory, Guild, Reader);
        await OperatorLimitAsync(factory, OperatorScope.User, Reader, 500);
        var user = await OperatorAsync(factory, null, Reader);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                both,
                Is.EqualTo(
                    $"Guild {Guild}: 300 tokens of 1,000 (30%).\n"
                        + $"<@{Reader}> in all guilds: 400 tokens. No cap."
                )
            );
            Assert.That(user, Is.EqualTo($"<@{Reader}> in all guilds: 400 tokens of 500 (80%)."));
        }
    }

    [Test]
    public void Member_command_is_for_each_member_of_a_guild()
    {
        var command = typeof(MemberCommands).GetCustomAttribute<SlashCommandAttribute>()!;
        var names = typeof(MemberCommands)
            .GetMethods()
            .Select(m => m.GetCustomAttribute<SubSlashCommandAttribute>())
            .OfType<SubSlashCommandAttribute>()
            .Select(c => c.Name);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(command.Name, Is.EqualTo("optio"));
            Assert.That(command.DefaultGuildPermissions, Is.EqualTo(default(Permissions)));
            Assert.That(command.Contexts, Is.EqualTo(new[] { InteractionContextType.Guild }));
            Assert.That(names, Is.EquivalentTo(new[] { "usage", "grant", "revoke" }));
        }
    }

    private static OptioFactory Factory(Dictionary<string, string>? settings = null) =>
        new(stream: true, query: true, settings: settings);

    private static async Task<string> MemberAsync(
        OptioFactory factory,
        ulong user,
        MemberAccess access
    )
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<UsageReport>()
            .MemberAsync(Guild, user, access, default);
    }

    private static async Task<string> AdminAsync(OptioFactory factory, ulong? user)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<UsageReport>()
            .AdminAsync(Guild, user, default);
    }

    private static async Task<string> OperatorAsync(OptioFactory factory, ulong? guild, ulong? user)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<UsageReport>()
            .OperatorAsync(guild, user, default);
    }

    private static async Task RoleLimitAsync(OptioFactory factory, long tokens)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<GuildSettingsStore>()
            .UpdateAsync(
                Guild,
                s =>
                    s with
                    {
                        Limits = new()
                        {
                            Roles = new Dictionary<ulong, long> { [ReadRole] = tokens },
                        },
                    },
                Owner,
                default
            );
    }

    private static async Task OperatorLimitAsync(
        OptioFactory factory,
        OperatorScope scope,
        ulong id,
        long tokens
    )
    {
        await using var services = factory.Services.CreateAsyncScope();
        await services
            .ServiceProvider.GetRequiredService<OperatorLimitStore>()
            .SetAsync(scope, id, tokens, Owner, default);
    }

    private static async Task RowsAsync(OptioFactory factory, params QueryUsageRow[] rows)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptioDbContext>();
        db.QueryUsage.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private static QueryUsageRow Row(DateTimeOffset at, ulong user, ulong guild, long input) =>
        new()
        {
            At = at,
            GuildId = (long)guild,
            UserId = (long)user,
            ClientKey = "0123456789abcdef0123456789abcdef",
            QueryReference = "query-0001",
            Model = "model-1",
            InputTokens = input,
            OutputTokens = 0,
            CacheReadTokens = 0,
            CacheWriteTokens = 0,
        };
}
