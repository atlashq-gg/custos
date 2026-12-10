using Microsoft.EntityFrameworkCore;
using Optio.Harness;
using Optio.Queries;
using Optio.Telemetry;

namespace Optio.Storage;

/// <summary>The tokens of one request to the model for a query, for the audit and the
/// limits.</summary>
public sealed class QueryUsageRow
{
    public long Id { get; init; }
    public required DateTimeOffset At { get; init; }
    public required long GuildId { get; init; }
    public required long UserId { get; init; }

    /// <summary>The key of the client: a hash of the claim <c>sid</c>, not the claim.</summary>
    public required string ClientKey { get; init; }

    public required string QueryReference { get; init; }
    public required string Model { get; init; }

    /// <summary>The ID of the response message at the provider of the model, for example
    /// <c>msg_...</c> of Anthropic. Null when the provider gave none.</summary>
    public string? ExternalReference { get; init; }

    public required long InputTokens { get; init; }
    public required long OutputTokens { get; init; }
    public required long CacheReadTokens { get; init; }
    public required long CacheWriteTokens { get; init; }
}

/// <summary>
/// Records the token use of each request to the model: a row in the database, and the metric
/// <see cref="OptioMetrics.ModelTokens"/>. A failure of the database does not
/// stop the query: it gives an error in the log.
/// </summary>
internal sealed partial class UsageRecorder(
    IServiceScopeFactory scopes,
    OptioMetrics metrics,
    TimeProvider time,
    ILogger<UsageRecorder> logger
)
{
    public async Task RecordAsync(QueryRecord query, ModelUsage usage)
    {
        metrics.TokensUsed(query.Guild, usage);
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<OptioDbContext>();
            db.QueryUsage.Add(
                new QueryUsageRow
                {
                    At = time.GetUtcNow(),
                    GuildId = (long)query.Guild,
                    UserId = (long)query.User,
                    ClientKey = query.Client,
                    QueryReference = query.Reference,
                    Model = usage.Model,
                    ExternalReference = usage.MessageId,
                    InputTokens = usage.Input,
                    OutputTokens = usage.Output,
                    CacheReadTokens = usage.CacheRead,
                    CacheWriteTokens = usage.CacheWrite,
                }
            );
            // The row stays when the query stops: the model used the tokens.
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            LogNotRecorded(logger, e, query.Reference);
        }
    }

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "The token use of query {Reference} is not in the database"
    )]
    private static partial void LogNotRecorded(ILogger logger, Exception e, string reference);
}
