using System.Globalization;
using System.Net;
using System.Text.Json;
using NetCord.Rest;
using Optio.Discord;

namespace Optio.Harness;

/// <summary>
/// The Discord tools of Optio (#141). They act for the user of the query in the guild of the
/// query. A direct message goes only to the user who asks. A message to a channel or a public
/// thread needs the permissions of <see cref="MessageTargets"/>, and names the user.
/// </summary>
internal static class DiscordTools
{
    public const string ChannelArgument = "channel_id";
    public const string TextArgument = "text";
    public const string RolesArgument = "role_ids";
    public const string SilentArgument = "silent";

    /// <summary>The text argument of a message: 1 to <see cref="MessageTargets.MaxText"/>
    /// characters, or null.</summary>
    internal static string? MessageText(IReadOnlyDictionary<string, JsonElement> arguments) =>
        ToolJson.Text(arguments, TextArgument)?.Trim()
            is { Length: > 0 and <= MessageTargets.MaxText } text
            ? text
            : null;

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>The ID in a text argument, or null.</summary>
    internal static ulong? ParseId(
        IReadOnlyDictionary<string, JsonElement> arguments,
        string name
    ) =>
        ulong.TryParse(ToolJson.Text(arguments, name), CultureInfo.InvariantCulture, out var id)
            ? id
            : null;

    /// <summary>True when the argument is the boolean true.</summary>
    internal static bool Flag(IReadOnlyDictionary<string, JsonElement> arguments, string name) =>
        arguments.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>The role IDs of a call, with no duplicate, or null when one is not an ID.</summary>
    internal static List<ulong>? Roles(IReadOnlyDictionary<string, JsonElement> arguments)
    {
        if (!arguments.TryGetValue(RolesArgument, out var value))
            return [];
        if (value.ValueKind != JsonValueKind.Array)
            return null;
        List<ulong> roles = [];
        foreach (var item in value.EnumerateArray())
        {
            if (
                item.ValueKind != JsonValueKind.String
                || !ulong.TryParse(item.GetString(), CultureInfo.InvariantCulture, out var id)
            )
            {
                return null;
            }
            roles.Add(id);
        }
        return [.. roles.Distinct()];
    }

    private static ToolOutput Error(string text) => new(text, IsError: true);

    private static readonly ToolOutput NoText = Error(
        $"The text of a message has 1 to {MessageTargets.MaxText} characters."
    );

    /// <summary>A refusal of Discord after the checks: no message was sent.</summary>
    private static ToolOutput Refused(RestException e) =>
        Error($"Discord refused the message: {e.Error?.Message ?? e.ReasonPhrase}.");

    internal sealed class ListChannels(MessageTargets targets) : IInternalTool
    {
        public CatalogTool Tool { get; } =
            new(
                "discord_list_channels",
                "List channels",
                "Lists the text channels and the public threads of the guild where the user and "
                    + "the bot of Optio can both send a message.",
                ToolJson.Schema("""{"type":"object","properties":{}}"""),
                ReadOnly: true
            );

        public async Task<ToolOutput> CallAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        )
        {
            var (member, error) = await targets.MemberAsync(
                user.Guild,
                user.User,
                cancellationToken
            );
            if (member is null)
                return Error(error!);
            return new(
                ToolJson.Serialize(
                    MessageTargets
                        .Writable(member)
                        .Select(c => new
                        {
                            channel_id = Id(c.Id),
                            name = ChannelPermissions.Name(c),
                            thread = c is NetCord.GuildThread,
                        })
                )
            );
        }
    }

    internal sealed class ListRoles(MessageTargets targets) : IInternalTool
    {
        public CatalogTool Tool { get; } =
            new(
                "discord_list_roles",
                "List roles",
                "Lists the roles of the guild, and whether the user can mention each role in a "
                    + "message. A channel can change this: the message examines it again.",
                ToolJson.Schema("""{"type":"object","properties":{}}"""),
                ReadOnly: true
            );

        public async Task<ToolOutput> CallAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        )
        {
            var (member, error) = await targets.MemberAsync(
                user.Guild,
                user.User,
                cancellationToken
            );
            if (member is null)
                return Error(error!);
            var guild = member.Guild.Guild;
            var everyone = ChannelPermissions.CanNotifyGuild(guild, member.Member);
            return new(
                ToolJson.Serialize(
                    guild
                        .Roles.Values.Where(r => r.Id != guild.Id)
                        .OrderByDescending(r => r.Position)
                        .Select(r => new
                        {
                            role_id = Id(r.Id),
                            name = r.Name,
                            can_mention = r.Mentionable || everyone,
                        })
                )
            );
        }
    }

    internal sealed class FindMember(IDiscordMessenger discord, MessageTargets targets)
        : IInternalTool
    {
        public CatalogTool Tool { get; } =
            new(
                "discord_find_member",
                "Find member",
                "Finds the members of the guild whose name starts with the text, 10 at most, "
                    + "with their user IDs.",
                ToolJson.Schema(
                    """
                    {
                      "type": "object",
                      "properties": {
                        "name": { "type": "string", "description": "The start of the name." }
                      },
                      "required": ["name"]
                    }
                    """
                ),
                ReadOnly: true
            );

        public async Task<ToolOutput> CallAsync(
            ToolUser user,
            IReadOnlyDictionary<string, JsonElement> arguments,
            CancellationToken cancellationToken
        )
        {
            if (ToolJson.Text(arguments, "name")?.Trim() is not { Length: > 0 } name)
                return Error("Give the start of the name.");
            var (member, error) = await targets.MemberAsync(
                user.Guild,
                user.User,
                cancellationToken
            );
            if (member is null)
                return Error(error!);
            var found = await discord.FindMembersAsync(user.Guild, name, cancellationToken);
            return new(
                ToolJson.Serialize(found.Select(m => new { user_id = Id(m.UserId), name = m.Name }))
            );
        }
    }

    internal sealed class DirectMe(IDiscordMessenger discord) : IInternalTool
    {
        public const string Name = "discord_dm_me";

        public const string ModelName = $"{InternalToolSource.Service}_{Name}";

        public CatalogTool Tool { get; } =
            new(
                Name,
                "Send me a direct message",
                "Sends a direct message from the bot of Optio to the user who asks. It cannot "
                    + "send a direct message to another user.",
                ToolJson.Schema(
                    $$"""
                    {
                      "type": "object",
                      "properties": {
                        "text": {
                          "type": "string",
                          "description": "The text, {{MessageTargets.MaxText}} characters at most."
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
            if (MessageText(arguments) is not { } text)
                return NoText;
            try
            {
                await discord.DirectAsync(user.User, text, cancellationToken);
            }
            catch (RestException e) when (e.StatusCode == HttpStatusCode.Forbidden)
            {
                return Refused(e);
            }
            return new("Sent.");
        }
    }

    internal sealed class SendMessage(IDiscordMessenger discord, MessageTargets targets)
        : IInternalTool
    {
        public CatalogTool Tool { get; } =
            new(
                "discord_send_message",
                "Send a message",
                "Sends a message to a text channel or a public thread of the guild, for the user. "
                    + "The message starts with the name of the user. It can mention roles, with or "
                    + "without a notification. Find the channel with discord_list_channels first.",
                ToolJson.Schema(
                    $$"""
                    {
                      "type": "object",
                      "properties": {
                        "channel_id": { "type": "string" },
                        "text": {
                          "type": "string",
                          "description": "The text, {{MessageTargets.MaxText}} characters at most."
                        },
                        "role_ids": {
                          "type": "array",
                          "items": { "type": "string" },
                          "description": "The roles to mention."
                        },
                        "silent": {
                          "type": "boolean",
                          "description": "True: the mentions send no notification."
                        }
                      },
                      "required": ["channel_id", "text"]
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
            if (MessageText(arguments) is not { } text)
                return NoText;
            if (
                ParseId(arguments, ChannelArgument) is not { } channel
                || Roles(arguments) is not { } roles
            )
            {
                return Error("Give the channel ID and the role IDs as text.");
            }
            var silent = Flag(arguments, SilentArgument);
            var (member, error) = await targets.MemberAsync(
                user.Guild,
                user.User,
                cancellationToken
            );
            if (member is null)
                return Error(error!);
            if (MessageTargets.CheckMessage(member, channel, roles) is { } refusal)
                return Error(refusal);
            try
            {
                await discord.SendAsync(
                    channel,
                    MessageTargets.Content("Message", user.User, roles, text),
                    roles,
                    silent,
                    cancellationToken
                );
            }
            catch (RestException e) when (e.StatusCode == HttpStatusCode.Forbidden)
            {
                return Refused(e);
            }
            return new("Sent.");
        }
    }
}
