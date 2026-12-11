using Custos.Server.Catalog;
using Custos.Server.Discord;
using Custos.Server.Storage;
using Custos.Server.Telemetry;

namespace Custos.Server.Events;

/// <summary>A member who fulfilled queues of a request. <c>user_id</c> is <c>null</c> for the
/// uploads without a Discord user.</summary>
internal sealed record RequestContributorData(string? UserId, int Queues);

/// <summary>The data of the four request types.</summary>
internal sealed record RequestData(
    EventPolicy Policy,
    EventMessage Message,
    string GuildId,
    int War,
    string RequestId,
    string Category,
    string CodeName,
    string Name,
    int? Queues,
    bool Indefinite,
    int Done,
    int? Rank,
    string State,
    string? UserId,
    IReadOnlyList<RequestContributorData> Contributors
) : EventData(Policy, Message);

/// <summary>Publishes the events of the changes of production requests, and records the time to
/// the fulfilment of a request in the metrics. <see
/// cref="ProductionRequests"/> is public, so it takes this interface, not the internal
/// class.</summary>
public interface IRequestEvents
{
    /// <summary>Publishes the events of the outcomes of one guild, after the commit. The member
    /// of an event is <paramref name="actor"/>, or for an upload (<c>null</c>) the member of each
    /// counted batch.</summary>
    Task PublishAsync(
        long guildId,
        DateTimeOffset time,
        IReadOnlyList<RequestOutcome> outcomes,
        ulong? actor,
        CancellationToken cancellationToken
    );
}

/// <summary>
/// The events of the production requests (issue #290): <see cref="CreatedType"/>, <see
/// cref="ProgressType"/>, <see cref="FulfilledType"/>, and <see cref="CancelledType"/>. They go
/// to the guild of the request only, with the policy of its read roles. Each event of a request
/// has the reference <c>request:&lt;ID&gt;</c>, so that it replaces the last message of the
/// request in Custos. A change of the queues or the rank of an open request gives no event.
/// </summary>
internal sealed partial class RequestEvents(
    GuildSettingsStore settings,
    GameCatalog catalog,
    ServerMetrics metrics,
    ILogger<RequestEvents> logger,
    MemberNames? names = null,
    EventPublisher? publisher = null
) : IRequestEvents
{
    public const string CreatedType = "request.created";
    public const string ProgressType = "request.progress";
    public const string FulfilledType = "request.fulfilled";
    public const string CancelledType = "request.cancelled";

    /// <summary>The most contributors in the text of <see cref="FulfilledType"/>.</summary>
    public const int TextMaxContributors = 5;

    /// <summary>A failure does not fail the change, which is already committed. The metrics
    /// count it.</summary>
    public async Task PublishAsync(
        long guildId,
        DateTimeOffset time,
        IReadOnlyList<RequestOutcome> outcomes,
        ulong? actor,
        CancellationToken cancellationToken
    )
    {
        foreach (var outcome in outcomes)
            RecordFulfilment(guildId, outcome);
        if (publisher is null || outcomes.Count == 0)
            return;
        try
        {
            var found = await settings.GetAsync((ulong)guildId, cancellationToken);
            var policy = new EventPolicy(
                EventAudience.Id(guildId),
                [.. found.Access.ReadRoleIds.Select(EventAudience.Id)]
            );
            var members = await NamesAsync(guildId, outcomes, cancellationToken);
            foreach (var outcome in outcomes)
            {
                if (Type(outcome.Change) is not { } type)
                    continue;
                var userId = actor ?? Member(outcome.Batch);
                publisher.Publish(
                    type,
                    time,
                    Data(guildId, policy, outcome, userId, Text(outcome, userId, members))
                );
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            metrics.Event(EventOutcome.Failed);
            LogFailed(logger, e, guildId);
        }
    }

    /// <summary>Records the time from the creation to the fulfilment of a fulfilled
    /// request.</summary>
    private void RecordFulfilment(long guildId, RequestOutcome outcome)
    {
        var request = outcome.Request;
        if (outcome.Change != RequestChange.Fulfilled || request.ClosedAt is not { } closedAt)
            return;
        metrics.RequestFulfilled(
            new RequestTags(guildId, request.Category, request.CodeName, request.Indefinite),
            closedAt - request.CreatedAt
        );
    }

    private static string? Type(RequestChange change) =>
        change switch
        {
            RequestChange.Created => CreatedType,
            RequestChange.Counted => ProgressType,
            RequestChange.Fulfilled => FulfilledType,
            RequestChange.Cancelled => CancelledType,
            _ => null,
        };

    /// <summary>The text of an event, for example <c>MPF Order Argenti r.II Rifle: 2/3 queues
    /// (+1 Alpha)</c>. People call a request an MPF order.
    /// A member without a name has no name in the text.</summary>
    internal string Text(
        RequestOutcome outcome,
        ulong? userId,
        IReadOnlyDictionary<ulong, string?> members
    )
    {
        var request = outcome.Request;
        var name = catalog.DisplayName(request.CodeName);
        var progress = request.Progress;
        string? Of(ulong? id) => id is { } value ? members.GetValueOrDefault(value) : null;

        switch (outcome.Change)
        {
            case RequestChange.Created:
                var rank = request.Rank is { } r ? $", rank {r}" : "";
                return request.Queues is { } goal
                    ? $"MPF Order {name}: {goal} queues of {request.QueueCrates} crates{rank}"
                    : $"MPF Order {name}: queues of {request.QueueCrates} crates, no limit{rank}";
            case RequestChange.Counted:
                return $"MPF Order {name}: {progress}"
                    + (Of(userId) is { } member ? $" (+1 {member})" : " (+1)");
            case RequestChange.Cancelled:
                return $"MPF Order {name}: cancelled at {progress}";
            default:
                var named = request
                    .Contributors.Take(TextMaxContributors)
                    .Select(c => $"{Of(c.DiscordUserId) ?? "unknown"} {c.Queues}")
                    .ToList();
                var more = request.Contributors.Count - named.Count;
                if (more > 0)
                    named.Add($"+{more} more");
                return $"MPF Order {name}: done, {progress}"
                    + (named.Count > 0 ? $" ({string.Join(", ", named)})" : "");
        }
    }

    private RequestData Data(
        long guildId,
        EventPolicy policy,
        RequestOutcome outcome,
        ulong? userId,
        string text
    )
    {
        var request = outcome.Request;
        return new RequestData(
            policy,
            new EventMessage(
                text,
                $"request:{request.RequestId}",
                outcome.Change == RequestChange.Created
                    ? EventMessage.AlertKind
                    : EventMessage.EventKind
            ),
            EventAudience.Id(guildId),
            request.War,
            request.RequestId.ToString(),
            request.Category,
            request.CodeName,
            catalog.DisplayName(request.CodeName),
            request.Queues,
            request.Indefinite,
            request.Done,
            request.Rank,
            ProductionRequests.Name(request.State),
            userId is { } id ? EventAudience.Id(id) : null,
            [
                .. request.Contributors.Select(c => new RequestContributorData(
                    c.DiscordUserId is { } member ? EventAudience.Id(member) : null,
                    c.Queues
                )),
            ]
        );
    }

    private static ulong? Member(ProductionRequestBatch? batch) =>
        batch?.DiscordUserId is { } id ? (ulong)id : null;

    /// <summary>The names of the members in the texts. Without Discord, none.</summary>
    private async Task<IReadOnlyDictionary<ulong, string?>> NamesAsync(
        long guildId,
        IReadOnlyList<RequestOutcome> outcomes,
        CancellationToken cancellationToken
    )
    {
        if (names is null)
            return new Dictionary<ulong, string?>();
        var ids = outcomes
            .SelectMany(o => o.Request.Contributors.Select(c => c.DiscordUserId))
            .Concat(outcomes.Select(o => Member(o.Batch)))
            .OfType<ulong>();
        return await names.GetAsync((ulong)guildId, ids, cancellationToken);
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The request events of guild {GuildId} were not published"
    )]
    private static partial void LogFailed(ILogger logger, Exception exception, long guildId);
}
