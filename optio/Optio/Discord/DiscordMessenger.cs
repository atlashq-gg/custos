using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Optio.Streams;

namespace Optio.Discord;

/// <summary>A guild as the cache of the bot holds it: the facts of the policy, the text channels
/// and the public threads, the roles without <c>@everyone</c>, and the bot as a member.</summary>
internal sealed record GuildView(
    GuildFacts Facts,
    IReadOnlyList<ChannelFacts> Channels,
    IReadOnlyList<RoleFacts> Roles,
    MemberFacts Bot
);

/// <summary>A member of a guild with the name that the guild shows.</summary>
internal sealed record MemberName(ulong UserId, string Name);

/// <summary>The messages of the bot of Optio in Discord (#141).</summary>
internal interface IDiscordMessenger
{
    /// <summary>The guild from the cache. Null when the bot is not in the guild, or the guild is
    /// not ready.</summary>
    GuildView? Guild(ulong guild);

    /// <summary>The members of the guild whose name starts with <paramref name="query"/>, 10 at
    /// most.</summary>
    Task<IReadOnlyList<MemberName>> FindMembersAsync(
        ulong guild,
        string query,
        CancellationToken cancellationToken
    );

    /// <summary>Sends a message to a channel or a thread. Only the roles in
    /// <paramref name="mentions"/> get a notification, and none with
    /// <paramref name="silent"/>.</summary>
    Task SendAsync(
        ulong channel,
        string content,
        IReadOnlyCollection<ulong> mentions,
        bool silent,
        CancellationToken cancellationToken
    );

    /// <summary>Sends a direct message to a user. The message notifies nobody else.</summary>
    Task DirectAsync(ulong user, string content, CancellationToken cancellationToken);
}

/// <summary>The messenger through the gateway client of the bot. The guilds, the channels, the
/// active threads, and the roles come from the cache of NetCord.</summary>
internal sealed class DiscordMessenger(DiscordGateway gateway) : IDiscordMessenger
{
    private GatewayClient Client => gateway.Client;

    public GuildView? Guild(ulong guild)
    {
        if (
            !Client.Cache.Guilds.TryGetValue(guild, out var cached)
            || Client.Cache.User is not { } self
            || !cached.Users.TryGetValue(self.Id, out var bot)
        )
        {
            return null;
        }

        var facts = new GuildFacts(
            cached.Id,
            cached.OwnerId,
            cached.Roles.ToDictionary(r => r.Key, r => r.Value.Permissions)
        );
        List<ChannelFacts> channels =
        [
            .. cached
                .Channels.Values.Where(c => c is TextGuildChannel)
                .OrderBy(c => c.Position)
                .Select(c => new ChannelFacts(c.Id, ((INamedChannel)c).Name, false, Overwrites(c))),
        ];
        foreach (var thread in cached.ActiveThreads.Values.OfType<PublicGuildThread>())
        {
            if (cached.Channels.TryGetValue(thread.ParentId, out var parent))
            {
                channels.Add(
                    new ChannelFacts(
                        thread.Id,
                        thread.Name,
                        true,
                        Overwrites(parent),
                        thread.Metadata.Locked
                    )
                );
            }
        }
        return new GuildView(
            facts,
            channels,
            [
                .. cached
                    .Roles.Values.Where(r => r.Id != cached.Id)
                    .OrderByDescending(r => r.Position)
                    .Select(r => new RoleFacts(r.Id, r.Name, r.Mentionable)),
            ],
            new MemberFacts(bot.Id, [.. bot.RoleIds])
        );
    }

    public async Task<IReadOnlyList<MemberName>> FindMembersAsync(
        ulong guild,
        string query,
        CancellationToken cancellationToken
    )
    {
        var users = await Client.Rest.FindGuildUserAsync(
            guild,
            query,
            10,
            cancellationToken: cancellationToken
        );
        return
        [
            .. users.Select(u => new MemberName(u.Id, u.Nickname ?? u.GlobalName ?? u.Username)),
        ];
    }

    public Task SendAsync(
        ulong channel,
        string content,
        IReadOnlyCollection<ulong> mentions,
        bool silent,
        CancellationToken cancellationToken
    ) =>
        Client.Rest.SendMessageAsync(
            channel,
            Message(content, mentions, silent),
            cancellationToken: cancellationToken
        );

    public async Task DirectAsync(ulong user, string content, CancellationToken cancellationToken)
    {
        var direct = await Client.Rest.GetDMChannelAsync(
            user,
            cancellationToken: cancellationToken
        );
        await direct.SendMessageAsync(
            Message(content, [], silent: false),
            cancellationToken: cancellationToken
        );
    }

    /// <summary>A message whose text cannot notify a user, <c>@everyone</c>, or
    /// <c>@here</c>.</summary>
    private static MessageProperties Message(
        string content,
        IReadOnlyCollection<ulong> mentions,
        bool silent
    ) =>
        new()
        {
            Content = content,
            AllowedMentions = new AllowedMentionsProperties
            {
                Everyone = false,
                AllowedRoles = mentions,
                AllowedUsers = [],
                ReplyMention = false,
            },
            Flags = silent ? MessageFlags.SuppressNotifications : null,
        };

    private static List<Overwrite> Overwrites(IGuildChannel channel) =>
        [
            .. channel.PermissionOverwrites.Values.Select(o => new Overwrite(
                o.Id,
                o.Type == PermissionOverwriteType.Role,
                o.Allowed,
                o.Denied
            )),
        ];
}
