using System.Globalization;
using System.Text.Json;
using Optio.Discord;
using Optio.Events;

namespace Optio.Harness;

/// <summary>
/// The internal tool <c>optio_stream_notify</c> (#141): a stream message of the kind
/// <c>reminder</c> to the Custos of one member of the guild, or of each member. A message to the
/// guild needs Mention Everyone. A message to another member names the user.
/// </summary>
internal sealed class StreamNotify(
    MessageTargets targets,
    IDiscordMessenger discord,
    IReminderPublisher publisher
) : IInternalTool
{
    public const string UserArgument = "user_id";
    public const string EveryoneArgument = "everyone";

    public CatalogTool Tool { get; } =
        new(
            "stream_notify",
            "Notify on the stream",
            "Sends a message to the Custos overlay of one member of the guild, or of each member "
                + "with everyone true. With neither, it goes to the user who asks. A message to "
                + "another member starts with the name of the user. Find a member with "
                + "discord_find_member first.",
            ToolJson.Schema(
                $$"""
                {
                  "type": "object",
                  "properties": {
                    "text": {
                      "type": "string",
                      "description": "The text, {{MessageTargets.MaxText}} characters at most."
                    },
                    "user_id": { "type": "string", "description": "The member." },
                    "everyone": {
                      "type": "boolean",
                      "description": "True: each member of the guild."
                    }
                  },
                  "required": ["text"]
                }
                """
            ),
            ReadOnly: false
        );

    public async Task<ToolOutput> CallAsync(
        ToolUser user,
        IReadOnlyDictionary<string, JsonElement> arguments,
        CancellationToken cancellationToken
    )
    {
        if (DiscordTools.MessageText(arguments) is not { } text)
        {
            return new(
                $"The text of a message has 1 to {MessageTargets.MaxText} characters.",
                IsError: true
            );
        }
        var everyone =
            arguments.TryGetValue(EveryoneArgument, out var e) && e.ValueKind == JsonValueKind.True;
        ulong? target = user.User;
        if (everyone)
        {
            target = null;
        }
        else if (ToolJson.Text(arguments, UserArgument) is { } id)
        {
            if (!ulong.TryParse(id, CultureInfo.InvariantCulture, out var parsed))
                return new("Give the user ID as text.", IsError: true);
            target = parsed;
        }

        var (member, error) = await targets.MemberAsync(user.Guild, user.User, cancellationToken);
        if (member is null)
            return new(error!, IsError: true);
        if (await targets.CheckStreamAsync(member, target, cancellationToken) is { } refusal)
            return new(refusal, IsError: true);
        if (target != user.User)
        {
            var name = await discord.NameAsync(user.Guild, user.User, cancellationToken);
            text = MessageTargets.StreamText($"Message from {name}: ", text);
        }
        await publisher.PublishAsync(user.Guild, target, text, null, cancellationToken);
        return new("Sent.");
    }
}
