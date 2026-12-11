using Custos.Server.Catalog;
using Custos.Server.Discord;
using Custos.Server.Storage;

namespace Custos.Server.Tests.Discord;

/// <summary>The texts of <c>/custos requests</c> (issue #290).</summary>
public sealed class RequestRepliesTests
{
    private const ulong Alpha = 400000000000000001;
    private const ulong Bravo = 400000000000000002;

    private static readonly GameCatalog Catalog = new([
        new CatalogEntry("RifleC", "Rifle", CatalogKind.Item, "Small Arms", "Colonial"),
    ]);

    [Test]
    public void A_line_gives_the_progress_the_rank_and_the_contributors_as_mentions()
    {
        var request = Request(3, 2, 1, RequestState.Open, [new(Alpha, 1), new(null, 1)]);

        Assert.That(
            RequestReplies.Line(request, Catalog),
            Is.EqualTo($"Rifle (Small Arms): 2/3 queues, rank 1, open. By <@{Alpha}> 1, unknown 1.")
        );
    }

    [Test]
    public void View_without_requests_says_so()
    {
        var title = RequestReplies.Title(RequestFilter.Fulfilled);

        Assert.That(
            RequestReplies.View(title, [], Catalog),
            Is.EqualTo("The fulfilled MPF orders of the current war.\nNo MPF orders.")
        );
    }

    [TestCase(
        RequestChange.Created,
        "The server created the MPF order Rifle: 3 queues of 9 crates."
    )]
    [TestCase(
        RequestChange.Updated,
        "The server changed the MPF order Rifle: 1/3 queues, no rank."
    )]
    [TestCase(RequestChange.Fulfilled, "The MPF order Rifle is fulfilled: 1/3 queues.")]
    [TestCase(RequestChange.Cancelled, "The server cancelled the MPF order Rifle at 1/3 queues.")]
    public void Each_change_has_its_reply(RequestChange change, string text)
    {
        var done = change == RequestChange.Created ? 0 : 1;
        var request = Request(3, done, null, RequestState.Open, [new(Bravo, done)]);

        Assert.That(RequestReplies.Changed(new(change, request), Catalog), Is.EqualTo(text));
    }

    [Test]
    public void An_indefinite_request_has_no_limit_in_its_line_and_its_reply()
    {
        var request = Request(null, 4, null, RequestState.Open, [new(Alpha, 4)]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                RequestReplies.Line(request, Catalog),
                Is.EqualTo($"Rifle (Small Arms): 4 queues, no limit, open. By <@{Alpha}> 4.")
            );
            Assert.That(
                RequestReplies.Changed(new(RequestChange.Created, request), Catalog),
                Is.EqualTo("The server created the MPF order Rifle: queues of 9 crates, no limit.")
            );
        }
    }

    private static RequestRecord Request(
        int? queues,
        int done,
        int? rank,
        RequestState state,
        IReadOnlyList<RequestContributor> contributors
    ) =>
        new(
            Guid.NewGuid(),
            142,
            "Small Arms",
            "RifleC",
            queues,
            done,
            rank,
            state,
            DateTimeOffset.UtcNow,
            Alpha,
            null,
            null,
            contributors
        );
}
