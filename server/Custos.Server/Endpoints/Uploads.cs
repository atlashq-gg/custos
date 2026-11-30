using System.Diagnostics;
using System.Security.Cryptography;
using Custos.Server.Discord;
using Custos.Server.MapData;
using Custos.Server.Pins;
using Custos.Server.Pins.Stockpiles;
using Custos.Server.Storage;
using Custos.Server.Telemetry;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Custos.Server.Endpoints;

/// <summary>The upload result document (spec/03-upload.md). Unstable in contract version
/// v0.</summary>
public sealed record UploadResult(
    string Status,
    DateTimeOffset ReceivedAt,
    long SizeBytes,
    string Sha256,
    WarInfo? War,
    StockpileSummary[] Stockpiles
);

/// <summary>The war of the upload, as the upload result gives it.</summary>
public sealed record WarInfo(string WarId, int WarNumber);

public sealed record StockpileSummary(string Name, string? Location, int? ItemCount);

internal static class Uploads
{
    public const string Path = "/api/v1/uploads";
    public const string OctetStream = "application/octet-stream";

    public static IEndpointRouteBuilder MapUploads(this IEndpointRouteBuilder app)
    {
        app.MapPost(Path, PostAsync)
            .WithName("UploadMapData")
            .WithTags("Uploads")
            .WithSummary("Upload the full map data file of Foxhole.")
            .Accepts<Stream>(OctetStream)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(Authentication.UploadPolicy)
            .RequireRateLimiting(RateLimiting.UploadPolicy)
            .AddEndpointFilter(CountAsync);

        return app;
    }

    /// <summary>Counts each upload that the handler answers, by outcome.</summary>
    private static async ValueTask<object?> CountAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next
    )
    {
        var metrics = context.HttpContext.RequestServices.GetRequiredService<ServerMetrics>();
        try
        {
            var result = await next(context);
            var status = (result as INestedHttpResult)?.Result ?? result;
            metrics.Upload(
                (status as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK
            );
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            metrics.Upload(StatusCodes.Status500InternalServerError);
            throw;
        }
    }

    private static async Task<Results<Ok<UploadResult>, ProblemHttpResult>> PostAsync(
        HttpRequest request,
        IOptions<CustosOptions> options,
        IHostEnvironment environment,
        WarApiClient warApi,
        WarRegistry wars,
        UploadStore store,
        PinWorkflows workflows,
        StockpileWorkflow stockpileWorkflow,
        TimeProvider time,
        ActivitySource activities,
        ServerMetrics metrics,
        [FromServices] GuildAccessEvaluator? access,
        CancellationToken cancellationToken
    )
    {
        var receivedAt = time.GetUtcNow();
        var user = request.HttpContext.User;
        var guildId = TokenClaims.GuildId(user, options.Value, environment);
        if (guildId is null)
        {
            return Problem(
                StatusCodes.Status403Forbidden,
                "No guild",
                $"The access token has no valid claim {TokenClaims.ActiveGuild}. "
                    + "Choose a guild when you log in."
            );
        }

        var discordUserId = TokenClaims.DiscordUserId(user, options.Value, environment);
        // Without the Discord connection, the server examines no role, as in 0.1.0.
        if (access is not null && await RefuseAsync(guildId, discordUserId) is { } refusal)
            return refusal;

        var maxBytes = options.Value.UploadMaxBytes;

        if (
            !MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !type.MediaType.Equals(OctetStream, StringComparison.OrdinalIgnoreCase)
        )
        {
            return Problem(
                StatusCodes.Status415UnsupportedMediaType,
                "Unsupported media type",
                $"The body must be {OctetStream}."
            );
        }

        if (request.ContentLength > maxBytes)
            return TooLarge(maxBytes);

        // One byte more than the limit, so that a body without Content-Length can be found too
        // large.
        var body = new MemoryStream();
        var limited = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limited is { IsReadOnly: false })
            limited.MaxRequestBodySize = maxBytes + 1L;

        try
        {
            await request.Body.CopyToAsync(body, cancellationToken);
        }
        catch (BadHttpRequestException e)
            when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TooLarge(maxBytes);
        }

        if (body.Length > maxBytes)
            return TooLarge(maxBytes);

        var bytes = body.GetBuffer().AsMemory(0, (int)body.Length);
        IReadOnlyList<ReadPin> pins;
        using (var activity = activities.StartActivity("Parse map data"))
        {
            var started = time.GetTimestamp();
            try
            {
                var items = MapDataFile.Parse(bytes);
                activity?.SetTag("custos.pinned_items", items.Count);
                pins = workflows.Read(items);
            }
            catch (GvasFormatException e)
            {
                activity?.SetStatus(ActivityStatusCode.Error, e.Message);
                return Problem(
                    StatusCodes.Status422UnprocessableEntity,
                    "Not a map data file",
                    e.Message
                );
            }
            finally
            {
                metrics.UploadParsed(time.GetElapsedTime(started));
            }
        }

        // The key of an entity needs the war, and the server does not keep the file. Thus Custos
        // tries again.
        var war = await warApi.GetCurrentWarAsync(cancellationToken);
        if (war is null)
        {
            return Problem(
                StatusCodes.Status503ServiceUnavailable,
                "War unknown",
                "The Foxhole war API did not answer. Try again later."
            );
        }

        var warStartedAt = await wars.RecordAsync(war, cancellationToken);
        var upload = new Upload
        {
            GuildId = guildId.Value,
            WarId = war.WarId,
            UploadId = Guid.CreateVersion7(receivedAt),
            UserId = user.FindFirst("sub")?.Value ?? "",
            DiscordUserId = discordUserId,
            ReceivedAt = receivedAt,
            Sha256 = SHA256.HashData(bytes.Span),
            SizeBytes = bytes.Length,
        };
        await store.SaveAsync(upload, pins, warStartedAt, cancellationToken);

        return TypedResults.Ok(
            new UploadResult(
                "accepted",
                receivedAt,
                upload.SizeBytes,
                Convert.ToHexStringLower(upload.Sha256),
                new WarInfo(war.WarId.ToString("D"), war.WarNumber),
                [.. stockpileWorkflow.Summaries]
            )
        );

        // An upload needs a member of the guild with the access report.
        async Task<ProblemHttpResult?> RefuseAsync(long? guild, long? discordUser)
        {
            if (discordUser is null)
            {
                return Problem(
                    StatusCodes.Status403Forbidden,
                    "No Discord user",
                    $"The access token has no valid claim {options.Value.DiscordIdClaim}. "
                        + "Ask the operator of the server to link your Discord account."
                );
            }

            AccessCheck check;
            try
            {
                check = await access.EvaluateAsync(
                    (ulong)guild!.Value,
                    (ulong)discordUser.Value,
                    cancellationToken
                );
            }
            catch (DiscordUnavailableException)
            {
                return Problem(
                    StatusCodes.Status503ServiceUnavailable,
                    "Discord unavailable",
                    "The server could not read your roles from Discord. Try again later."
                );
            }

            return check switch
            {
                { Status: MemberStatus.BotNotInGuild } => Problem(
                    StatusCodes.Status403Forbidden,
                    "Guild without the bot",
                    "The Discord bot of this server is not in your guild."
                ),
                { Status: MemberStatus.NotMember } => Problem(
                    StatusCodes.Status403Forbidden,
                    "Not a member",
                    "You are not a member of the guild of your login."
                ),
                _ when !check.Has(GuildAccess.Report) => Problem(
                    StatusCodes.Status403Forbidden,
                    "No access",
                    "You have no role that can report changes in this guild."
                ),
                _ => null,
            };
        }
    }

    private static ProblemHttpResult TooLarge(int maxBytes) =>
        Problem(
            StatusCodes.Status413PayloadTooLarge,
            "File too large",
            $"The body is larger than {maxBytes} bytes."
        );

    private static ProblemHttpResult Problem(int status, string title, string detail) =>
        TypedResults.Problem(statusCode: status, title: title, detail: detail);
}
