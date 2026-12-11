using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace Optio.Storage;

/// <summary>The current war of Foxhole, for the war scope of the memories (#270).</summary>
internal interface ICurrentWar
{
    /// <summary>The ID of the current war, or null when Optio knows no war.</summary>
    Task<Guid?> GetAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Reads the current war from the War API at <see cref="OptioOptions.WarApiBaseUrl"/>. An answer
/// is fresh for five minutes, as in the Server, to keep the requests of both services low. When the
/// API does not answer, this gives the last war that it knows, and tries the API again after one
/// minute.
/// </summary>
internal sealed partial class WarApiCurrentWar(
    IHttpClientFactory http,
    IOptions<OptioOptions> options,
    TimeProvider time,
    ILogger<WarApiCurrentWar> logger
) : ICurrentWar, IDisposable
{
    public const string HttpClientName = "war-api";

    public const string Path = "/api/worldconquest/war";

    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(1, 1);

    private Guid? _last;

    private DateTimeOffset? _freshUntil;

    private sealed record ApiWar(Guid WarId);

    /// <summary>Short times: a query waits for the answer.</summary>
    public static void Resilience(HttpStandardResilienceOptions resilience)
    {
        resilience.AttemptTimeout.Timeout = TimeSpan.FromSeconds(3);
        resilience.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(7);
        resilience.Retry.MaxRetryAttempts = 1;
    }

    public async Task<Guid?> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (time.GetUtcNow() < _freshUntil)
                return _last;
            try
            {
                var war = await http.CreateClient(HttpClientName)
                    .GetFromJsonAsync<ApiWar>(
                        OptioOptions.Combine(options.Value.WarApiBaseUrl, Path),
                        cancellationToken
                    );
                if (war is null || war.WarId == Guid.Empty)
                    throw new JsonException("The War API gave no war ID.");
                _last = war.WarId;
                _freshUntil = time.GetUtcNow() + Fresh;
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                LogNoAnswer(logger, e);
                _freshUntil = time.GetUtcNow() + Retry;
            }
            return _last;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The War API did not give the current war")]
    private static partial void LogNoAnswer(ILogger logger, Exception e);
}
