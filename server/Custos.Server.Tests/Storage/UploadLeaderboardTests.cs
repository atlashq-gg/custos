using System.Net;
using System.Net.Http.Headers;
using Custos.Server.Discord;
using Custos.Server.Storage;
using Custos.Server.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Custos.Server.Tests.Storage;

/// <summary>The points of the uploads and the leaderboard (issue #152).</summary>
public sealed class UploadLeaderboardTests
{
    private const long Guild = CustosFactory.GuildId;
    private const long A = 400000000000000001;
    private const long B = 400000000000000002;
    private const long C = 400000000000000003;
    private const long D = 400000000000000004;

    private static readonly DateTimeOffset T1 = FakeWarApi.War142.StartedAt!.Value.AddDays(1);
    private static readonly DateTimeOffset T2 = T1.AddHours(1);

    private CustosFactory _factory = null!;

    [SetUp]
    public void SetUp() => _factory = new CustosFactory();

    [TearDown]
    public void TearDown() => _factory.Dispose();

    /// <summary>A depot with two stockpiles: the public one and "ATLAS REC".</summary>
    private static byte[] Depot(DateTimeOffset lastUpdated, short rifles = 20) =>
        MapDataWriter.File(
            new Pinned(
                "OriginHex",
                0.25f,
                0.75f,
                "StorageFacility",
                lastUpdated,
                [("ItemCrates", "RifleC", rifles)],
                [("ATLAS REC", [("Vehicles", "TruckC", 2)])]
            )
        );

    [Test]
    public async Task Upload_gets_a_point_for_each_stockpile_that_it_made_newer()
    {
        await UploadAsync(Depot(T1), A); // two new stockpiles
        await UploadAsync(Depot(T2), A); // two stockpiles seen again
        await UploadAsync(Depot(T1), A); // stale data
        await UploadAsync(Depot(T2.AddHours(1), rifles: 5), B); // one changed, one seen again

        await using var db = _factory.CreateDb();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                await db
                    .Uploads.OrderBy(u => u.UploadId)
                    .Select(u => u.StockpilesRefreshed)
                    .ToListAsync(),
                Is.EqualTo(new[] { 2, 2, 0, 2 })
            );
            Assert.That(
                await db
                    .UploaderPoints.OrderBy(p => p.DiscordUserId)
                    .Select(p => new
                    {
                        p.GuildId,
                        p.DiscordUserId,
                        p.Points,
                    })
                    .ToListAsync(),
                Is.EqualTo(
                    new[]
                    {
                        new
                        {
                            GuildId = Guild,
                            DiscordUserId = A,
                            Points = 4L,
                        },
                        new
                        {
                            GuildId = Guild,
                            DiscordUserId = B,
                            Points = 2L,
                        },
                    }
                )
            );
        }
    }

    [Test]
    public async Task Upload_without_a_Discord_user_gives_no_points()
    {
        await UploadAsync(Depot(T1), null);

        await using var db = _factory.CreateDb();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                await db.Uploads.Select(u => u.StockpilesRefreshed).SingleAsync(),
                Is.EqualTo(2)
            );
            Assert.That(await db.UploaderPoints.AnyAsync(), Is.False);
        }
    }

    [Test]
    public async Task Board_of_the_war_ranks_the_points_of_the_war_with_the_all_time_points()
    {
        await RecordWarAsync();
        var now = DateTimeOffset.UtcNow;
        await AddAsync(A, 5, now.AddHours(-3), total: 9);
        await AddAsync(B, 5, now.AddHours(-1));
        await AddAsync(C, 3, now.AddHours(-2));
        await AddTotalAsync(D, 7);

        var war = await GetAsync(LeaderboardPeriod.War);
        var all = await GetAsync(LeaderboardPeriod.All);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(war.WarNumber, Is.EqualTo(142));
            Assert.That(
                war.Rows,
                Is.EqualTo(
                    new LeaderboardRow[] { new(1, A, 5, 9), new(1, B, 5, 5), new(3, C, 3, 3) }
                )
            );
            Assert.That(war.Members, Is.EqualTo(3));
            Assert.That(all.WarNumber, Is.Null);
            Assert.That(
                all.Rows,
                Is.EqualTo(
                    new LeaderboardRow[]
                    {
                        new(1, A, 9, 9),
                        new(2, D, 7, 7),
                        new(3, B, 5, 5),
                        new(4, C, 3, 3),
                    }
                )
            );
        }
    }

    [Test]
    public async Task Board_of_the_week_ignores_older_uploads()
    {
        await RecordWarAsync();
        var now = DateTimeOffset.UtcNow;
        await AddAsync(A, 5, now.AddDays(-8));
        await AddAsync(A, 1, now.AddDays(-1));
        await AddAsync(B, 3, now.AddDays(-8));

        var week = await GetAsync(LeaderboardPeriod.Week);

        Assert.That(week.Rows, Is.EqualTo(new LeaderboardRow[] { new(1, A, 1, 6) }));
    }

    [Test]
    public async Task Caller_outside_the_top_rows_gets_its_own_row()
    {
        await RecordWarAsync();
        var now = DateTimeOffset.UtcNow;
        for (var i = 1; i <= UploadLeaderboard.Size + 2; i++)
            await AddAsync(A + i, 100 - i, now);

        var last = A + UploadLeaderboard.Size + 2;
        var outside = await GetAsync(LeaderboardPeriod.War, (ulong)last);
        var inside = await GetAsync(LeaderboardPeriod.War, (ulong)A + 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outside.Rows, Has.Count.EqualTo(UploadLeaderboard.Size));
            Assert.That(outside.Members, Is.EqualTo(UploadLeaderboard.Size + 2));
            Assert.That(
                outside.Caller,
                Is.EqualTo(
                    new LeaderboardRow(
                        UploadLeaderboard.Size + 2,
                        (ulong)last,
                        100 - UploadLeaderboard.Size - 2,
                        100 - UploadLeaderboard.Size - 2
                    )
                )
            );
            Assert.That(inside.Caller, Is.Null);
        }
    }

    [Test]
    public async Task Board_is_refused_when_the_guild_turns_it_off()
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await scope
                .ServiceProvider.GetRequiredService<GuildSettingsStore>()
                .SaveAsync(
                    Guild,
                    GuildSettings.Default with
                    {
                        Leaderboard = new() { Enabled = false },
                    },
                    (ulong)A,
                    "test",
                    default
                );
        }

        var result = await LeaderboardAsync(LeaderboardPeriod.All, null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Board, Is.Null);
            Assert.That(result.Refusal, Does.Contain("The leaderboard is off"));
        }
    }

    private async Task<Leaderboard> GetAsync(LeaderboardPeriod period, ulong? caller = null)
    {
        var result = await LeaderboardAsync(period, caller);
        Assert.That(result.Refusal, Is.Null);
        return result.Board!;
    }

    private async Task<LeaderboardResult> LeaderboardAsync(LeaderboardPeriod period, ulong? caller)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<UploadLeaderboard>()
            .GetAsync((ulong)Guild, period, caller, default);
    }

    /// <summary>An upload without a Discord user, so that the server records the war.</summary>
    private Task RecordWarAsync() => UploadAsync(Depot(T1), null);

    /// <summary>Adds an upload of the current war with <paramref name="points"/>, and adds the
    /// points, or <paramref name="total"/>, to the all-time points.</summary>
    private async Task AddAsync(
        long user,
        int points,
        DateTimeOffset receivedAt,
        long? total = null
    )
    {
        await using (var db = _factory.CreateDb())
        {
            db.Uploads.Add(
                new Upload
                {
                    GuildId = Guild,
                    WarId = FakeWarApi.War142.WarId,
                    UploadId = Guid.CreateVersion7(receivedAt),
                    UserId = "dev",
                    DiscordUserId = user,
                    ReceivedAt = receivedAt,
                    Sha256 = new byte[32],
                    SizeBytes = 1,
                    StockpilesRefreshed = points,
                }
            );
            await db.SaveChangesAsync();
        }
        await AddTotalAsync(user, total ?? points);
    }

    /// <summary>Adds to the all-time points, as an upload of an earlier war.</summary>
    private async Task AddTotalAsync(long user, long points)
    {
        await using var db = _factory.CreateDb();
        var row = await db.UploaderPoints.FindAsync(Guild, user);
        if (row is null)
            db.UploaderPoints.Add(
                row = new UploaderPoints { GuildId = Guild, DiscordUserId = user }
            );
        row.Points += points;
        await db.SaveChangesAsync();
    }

    private async Task UploadAsync(byte[] file, long? discordId)
    {
        using var client = _factory.CreateAuthorizedClient(discordId: discordId?.ToString());
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await client.PostAsync("/api/v1/uploads", content);
        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.OK),
            await response.Content.ReadAsStringAsync()
        );
    }
}
