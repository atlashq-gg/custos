using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Optio.Discord;
using Optio.Grants;
using Optio.Harness;
using Optio.Queries;
using Optio.Schedules;
using Optio.Storage;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The run of a scheduled query: the checks, the refresh of the grant, the harness with
/// the approved tools, and the delivery of the answer. Needs Docker for PostgreSQL.</summary>
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class ScheduledQueryTests : IDisposable
{
    private const ulong Guild = FakeMembers.Guild;
    private const ulong Reader = FakeMembers.Reader;
    private const ulong Owner = FakeMembers.Owner;
    private const string Question = "How many rifles do we have?";

    // The stream gives the factory its fake clock and no hosted service but the migrator and the
    // seed of the query role. The grant key gives Optio the grant.
    private readonly OptioFactory _factory = new(
        stream: true,
        query: true,
        settings: new() { ["Optio:GrantKeys:0"] = Convert.ToBase64String(new byte[32]) }
    );

    private readonly FakeMessenger _discord = new();
    private readonly FakePublisher _stream = new();
    private readonly ScheduleRunner _runner;

    public ScheduledQueryTests()
    {
        var services = _factory.Services;
        var targets = new MessageTargets(_discord, NullLogger<MessageTargets>.Instance);
        var query = new ScheduledQuery(
            services.GetRequiredService<QueryLimits>(),
            services.GetRequiredService<QueryHarness>(),
            _discord,
            services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<IOptions<OptioOptions>>(),
            _factory.Time,
            NullLogger<ScheduledQuery>.Instance
        );
        _runner = new(
            targets,
            _discord,
            _stream,
            query,
            services.GetRequiredService<IMemberTimeouts>(),
            NullLogger<ScheduleRunner>.Instance
        );
    }

    public void Dispose() => _factory.Dispose();

    [Test]
    public async Task Answer_goes_to_each_target_with_the_question_in_Discord_only()
    {
        await GrantAsync();
        _factory.Model.Turns.Enqueue(FakeModel.Answer("We have 40 rifles."));

        var outcome = await RunAsync(
            targets:
            [
                new(ScheduleTargetKind.Direct),
                new(ScheduleTargetKind.Channel, ChannelId: FakeMessenger.General),
                new(ScheduleTargetKind.StreamUser, UserId: Reader),
                new(ScheduleTargetKind.StreamUser, UserId: Owner),
            ]
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("ok"));
            Assert.That(
                _discord.Direct.Single().Content,
                Is.EqualTo($"Scheduled query: {Question}\nWe have 40 rifles.")
            );
            Assert.That(
                _discord.Sent.Single().Content,
                Is.EqualTo($"Scheduled query from <@{Reader}>: {Question}\nWe have 40 rifles.")
            );
            Assert.That(
                _stream.Published.Select(p => (p.User, p.Text, p.Reference)),
                Is.EqualTo(
                    new[]
                    {
                        (
                            (ulong?)Reader,
                            "Scheduled action: We have 40 rifles.",
                            (string?)"schedule:q1"
                        ),
                        (
                            (ulong?)Owner,
                            "Scheduled action from Rea: We have 40 rifles.",
                            "schedule:q1"
                        ),
                    }
                )
            );
        }
    }

    [Test]
    public async Task Run_has_the_read_tools_the_approved_tools_and_the_scheduled_prompt()
    {
        await GrantAsync();

        await RunAsync(approved: [FakeTools.SetLabel]);
        var noApproval = _factory.Model.Requests.Count;
        await RunAsync();

        var requests = _factory.Model.Requests.ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                requests[0].Tools.Select(t => t.Name),
                Is.EqualTo(new[] { FakeTools.FindItems, FakeTools.SetLabel })
            );
            Assert.That(
                requests[noApproval].Tools.Select(t => t.Name),
                Is.EqualTo(new[] { FakeTools.FindItems })
            );
            Assert.That(requests[0].System.Member, Does.Contain("The user is not present"));
            Assert.That(requests[0].Messages[0], Is.EqualTo(new UserMessage(Question)));
        }
    }

    [Test]
    public async Task Approved_write_runs_with_no_question_and_the_refreshed_token()
    {
        await GrantAsync();
        _factory.Model.Turns.Enqueue(FakeModel.Call(FakeTools.FindItems));
        _factory.Model.Turns.Enqueue(
            FakeModel.Call(FakeTools.SetLabel, """{"structure_id":"s-1","label":"Main Depot"}""")
        );
        _factory.Model.Turns.Enqueue(FakeModel.Answer("Done."));

        var outcome = await RunAsync(approved: [FakeTools.SetLabel]);

        var (user, write) = _factory.Tools.Writes.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("ok"));
            Assert.That(write.Call.Name, Is.EqualTo("set_structure_label"));
            Assert.That(user.AccessToken, Is.EqualTo("refreshed"));
            Assert.That(_discord.Direct.Single().Content, Does.EndWith("\nDone."));
        }
    }

    [Test]
    public async Task Write_that_the_schedule_does_not_hold_gets_a_tool_error()
    {
        await GrantAsync();
        _factory.Model.Turns.Enqueue(FakeModel.Call(FakeTools.FindItems));
        _factory.Model.Turns.Enqueue(
            FakeModel.Call(FakeTools.SetLabel, """{"structure_id":"s-1","label":"Main Depot"}""")
        );
        _factory.Model.Turns.Enqueue(FakeModel.Answer("I could not change it."));

        var outcome = await RunAsync();

        var results = (ToolResultsMessage)_factory.Model.Requests.Last().Messages[^1];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("ok"));
            Assert.That(_factory.Tools.Writes, Is.Empty);
            Assert.That(results.Results.Single().IsError, Is.True);
            Assert.That(results.Results.Single().Content, Does.Contain("does not hold this tool"));
        }
    }

    [Test]
    public async Task Approved_write_with_an_ID_that_no_tool_result_gave_does_not_run()
    {
        await GrantAsync();
        _factory.Model.Turns.Enqueue(
            FakeModel.Call(FakeTools.SetLabel, """{"structure_id":"s-9","label":"Main Depot"}""")
        );
        _factory.Model.Turns.Enqueue(FakeModel.Answer("I could not change it."));

        await RunAsync(approved: [FakeTools.SetLabel]);

        var results = (ToolResultsMessage)_factory.Model.Requests.Last().Messages[^1];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(_factory.Tools.Writes, Is.Empty);
            Assert.That(results.Results.Single().Content, Does.Contain("The ID s-9"));
        }
    }

    [Test]
    public async Task Failed_write_gives_result_unknown_and_tells_the_owner()
    {
        await GrantAsync();
        _factory.Tools.WriteFails = true;
        _factory.Model.Turns.Enqueue(FakeModel.Call(FakeTools.FindItems));
        _factory.Model.Turns.Enqueue(
            FakeModel.Call(FakeTools.SetLabel, """{"structure_id":"s-1","label":"Main Depot"}""")
        );

        var outcome = await RunAsync(approved: [FakeTools.SetLabel]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("result_unknown"));
            Assert.That(_discord.Direct.Single().Content, Does.Contain("Its result is not known"));
        }
    }

    [Test]
    public async Task Member_who_lost_the_query_role_gets_a_direct_message_and_no_run()
    {
        await GrantAsync();
        _factory.Members.Members[(Guild, Reader)] = [];

        var outcome = await RunAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("refused"));
            Assert.That(_discord.Direct.Single().User, Is.EqualTo(Reader));
            Assert.That(_discord.Direct.Single().Content, Does.Contain("no role that may ask"));
            Assert.That(_factory.Model.Requests, Is.Empty);
            Assert.That(RefreshCount, Is.Zero);
        }
    }

    [Test]
    public async Task Run_of_an_owner_in_a_timeout_sends_no_message()
    {
        await GrantAsync();
        await ModerationTests.SetAsync(_factory, Reader, null);

        var outcome = await RunAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("timeout"));
            Assert.That(_discord.Direct, Is.Empty);
            Assert.That(_factory.Model.Requests, Is.Empty);
            Assert.That(RefreshCount, Is.Zero);
        }
    }

    [Test]
    public async Task Run_with_no_grant_sends_no_message()
    {
        var outcome = await RunAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("no_grant"));
            Assert.That(_discord.Direct, Is.Empty);
            Assert.That(_factory.Model.Requests, Is.Empty);
        }
    }

    [Test]
    public async Task Refresh_keeps_the_new_offline_token_and_its_time()
    {
        var before = await GrantAsync();
        _factory.Time.Advance(TimeSpan.FromHours(1));

        await RunAsync();

        var grant = await GrantRowAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                _factory.AuthorizationServer.Requests[0].Form["refresh_token"],
                Is.EqualTo("offline-1")
            );
            Assert.That(Decrypt(grant!), Is.EqualTo("offline-2"));
            Assert.That(
                grant!.RefreshedAt,
                Is.EqualTo(before.AddHours(1)).Within(TimeSpan.FromMilliseconds(1))
            );
        }
    }

    [Test]
    public async Task Refused_refresh_deletes_the_grant_and_tells_the_owner_one_time()
    {
        await GrantAsync();
        _factory.AuthorizationServer.Refresh = (
            HttpStatusCode.BadRequest,
            """{"error":"invalid_grant"}"""
        );

        var first = await RunAsync();
        var second = await RunAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first, Is.EqualTo("no_grant"));
            Assert.That(second, Is.EqualTo("no_grant"));
            Assert.That(await GrantRowAsync(), Is.Null);
            Assert.That(
                _discord.Direct.Select(d => d.Content),
                Is.EqualTo(new[] { ScheduledQuery.GrantEnded })
            );
            Assert.That(RefreshCount, Is.EqualTo(1));
        }
    }

    [TestCase(HttpStatusCode.InternalServerError, "{}")]
    [TestCase(HttpStatusCode.BadRequest, """{"error":"invalid_client"}""")]
    public async Task Other_refresh_failure_keeps_the_grant_and_tells_the_owner(
        HttpStatusCode status,
        string body
    )
    {
        await GrantAsync();
        _factory.AuthorizationServer.Refresh = (status, body);

        var outcome = await RunAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("failed"));
            Assert.That(await GrantRowAsync(), Is.Not.Null);
            Assert.That(
                _discord.Direct.Single().Content,
                Does.Contain("The authorization server did not answer.")
            );
        }
    }

    [Test]
    public async Task Model_failure_tells_the_owner_the_cause()
    {
        await GrantAsync();
        _factory.Model.Turns.Enqueue(new ModelTurn("", [], ModelStop.Refusal));

        var outcome = await RunAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo("failed"));
            Assert.That(
                _discord.Direct.Single().Content,
                Is.EqualTo(
                    "Optio did not answer the scheduled query q1: The model did not answer this "
                        + "query."
                )
            );
        }
    }

    [Test]
    public async Task Refreshes_of_one_grant_at_the_same_time_send_each_token_one_time()
    {
        await GrantAsync();
        // Each refresh token works one time, and a refresh takes long enough for the others to
        // start. Each refresh has its own flow, as in another instance.
        _factory.AuthorizationServer.OneUseRefresh = true;
        _factory.AuthorizationServer.RefreshDelay = TimeSpan.FromMilliseconds(200);

        var outcomes = await Task.WhenAll(
            Enumerable
                .Range(0, 3)
                .Select(_ =>
                    _factory.Services.GetRequiredService<GrantFlow>().RefreshAsync(Reader, default)
                )
        );

        var sent = _factory
            .AuthorizationServer.Requests.Where(r => r.Form["grant_type"] == "refresh_token")
            .Select(r => r.Form["refresh_token"]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcomes.Select(o => o.Outcome), Is.All.EqualTo(RefreshOutcome.Refreshed));
            Assert.That(sent, Is.EquivalentTo(new[] { "offline-1", "offline-r1", "offline-r2" }));
            Assert.That(Decrypt((await GrantRowAsync())!), Is.EqualTo("offline-r3"));
        }
    }

    private int RefreshCount =>
        _factory.AuthorizationServer.Requests.Count(r => r.Form["grant_type"] == "refresh_token");

    private Task<string> RunAsync(ScheduleTarget[]? targets = null, string[]? approved = null) =>
        _runner.RunAsync(
            new ScheduledRun(
                "q1",
                Guild,
                Reader,
                ScheduleKind.Query,
                Question,
                _factory.Time.GetUtcNow(),
                targets ?? [],
                approved ?? [],
                "Europe/Oslo"
            ),
            default
        );

    /// <summary>Gives the reader a grant with the offline token <c>offline-1</c>, and gives the
    /// time of the grant.</summary>
    private async Task<DateTimeOffset> GrantAsync()
    {
        var now = _factory.Time.GetUtcNow();
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<GrantStore>()
            .SaveAsync(
                new UserGrantRow
                {
                    UserId = (long)Reader,
                    Token = _factory
                        .Services.GetRequiredService<GrantCipher>()
                        .Encrypt("offline-1", GrantFlow.Context(Reader)),
                    Scopes = "offline_access custos:read",
                    Subject = "subject",
                    CreatedAt = now,
                    RefreshedAt = now,
                },
                default
            );
        return now;
    }

    private async Task<UserGrantRow?> GrantRowAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<GrantStore>()
            .GetAsync(Reader, default);
    }

    private string? Decrypt(UserGrantRow grant) =>
        _factory
            .Services.GetRequiredService<GrantCipher>()
            .Decrypt(grant.Token, GrantFlow.Context(Reader));
}
