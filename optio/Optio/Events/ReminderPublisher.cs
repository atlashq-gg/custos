using System.Globalization;
using System.Text.Json;
using NATS.Client.Core;
using NATS.Client.JetStream;

namespace Optio.Events;

/// <summary>Publishes a reminder on the stream.</summary>
internal interface IReminderPublisher
{
    /// <summary>Publishes the reminder for <paramref name="user"/>, or for each member of the
    /// guild with no user. A failure of the broker throws.</summary>
    Task PublishAsync(
        ulong guild,
        ulong? user,
        string text,
        string? reference,
        CancellationToken cancellationToken
    );
}

/// <summary>
/// Publishes a reminder on the stream as a producer with the source <c>optio</c> (#141,
/// optio/docs/producers.md). The event has the kind <c>reminder</c>, and goes to one member of the
/// guild, or to each member. Thus the replay window and the rules of the policy apply to it as to
/// each event.
/// </summary>
internal sealed class ReminderPublisher(NatsConnection connection, TimeProvider time)
    : IReminderPublisher
{
    public const string Source = "optio";

    public const string Type = "reminder.sent";

    private readonly NatsJSContext _js = new(connection);

    public async Task PublishAsync(
        ulong guild,
        ulong? user,
        string text,
        string? reference,
        CancellationToken cancellationToken
    )
    {
        var id = Guid.CreateVersion7().ToString();
        var guildId = guild.ToString(CultureInfo.InvariantCulture);
        var body = JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                specversion = "1.0",
                id,
                source = Source,
                type = Type,
                time = time.GetUtcNow(),
                datacontenttype = "application/json",
                data = new
                {
                    policy = new
                    {
                        version = ProducerEvent.PolicyVersion,
                        guild = guildId,
                        roles = user is null ? [guildId] : Array.Empty<string>(),
                        users = user is { } u
                            ? new[] { u.ToString(CultureInfo.InvariantCulture) }
                            : null,
                    },
                    message = new
                    {
                        text,
                        reference,
                        kind = ProducerEvent.ReminderKind,
                    },
                },
            },
            Json
        );
        var headers = new NatsHeaders
        {
            ["Content-Type"] = "application/cloudevents+json",
            ["Nats-Msg-Id"] = id,
        };
        var ack = await _js.PublishAsync(
            $"events.{Source}.{guildId}.{Type}",
            body,
            headers: headers,
            cancellationToken: cancellationToken
        );
        ack.EnsureSuccess();
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };
}
