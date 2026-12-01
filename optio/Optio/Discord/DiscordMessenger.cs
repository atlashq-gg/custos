using System.Net;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Optio.Telemetry;

namespace Optio.Discord;

/// <summary>A guild from the cache of the bot, and the bot as a member of it.</summary>
internal sealed record GuildView(Guild Guild, PartialGuildUser Bot);

/// <summary>A member of a guild with the name that the guild shows.</summary>
internal sealed record MemberName(ulong UserId, string Name);

/// <summary>The messages of the bot of Optio in Discord (#141).</summary>
internal interface IDiscordMessenger
{
    /// <summary>The guild from the cache. Null when the bot is not in the guild, or the guild is
    /// not ready.</summary>
    GuildView? Guild(ulong guild);

    /// <summary>A member of the guild, from the cache or from Discord. Null when the user is not
    /// a member. A failure of Discord throws.</summary>
    Task<PartialGuildUser?> MemberAsync(
        ulong guild,
        ulong user,
        CancellationToken cancellationToken
    );

    /// <summary>The members of the guild whose name starts with <paramref name="query"/>, 10 at
    /// most.</summary>
    Task<IReadOnlyList<MemberName>> FindMembersAsync(
        ulong guild,
        string query,
        CancellationToken cancellationToken
    );

    /// <summary>The name that the guild shows for a member.</summary>
    Task<string> NameAsync(ulong guild, ulong user, CancellationToken cancellationToken);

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
internal sealed class DiscordMessenger(DiscordGateway gateway, OptioMetrics metrics)
    : IDiscordMessenger
{
    private GatewayClient Client => gateway.Client;

    public GuildView? Guild(ulong guild) =>
        Client.Cache.Guilds.TryGetValue(guild, out var cached)
        && Client.Cache.User is { } self
        && cached.Users.TryGetValue(self.Id, out var bot)
            ? new GuildView(cached, bot)
            : null;

    public async Task<PartialGuildUser?> MemberAsync(
        ulong guild,
        ulong user,
        CancellationToken cancellationToken
    )
    {
        GuildUser? member = null;
        var hit =
            Client.Cache.Guilds.TryGetValue(guild, out var cached)
            && cached.Users.TryGetValue(user, out member);
        metrics.CacheLookup("member", hit);
        if (hit)
            return member;
        try
        {
            // No rate limit wait: the user gets an answer now and asks again.
            return await Client.Rest.GetGuildUserAsync(
                guild,
                user,
                new RestRequestProperties { RateLimitHandling = RestRateLimitHandling.NoRetry },
                cancellationToken
            );
        }
        catch (RestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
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

    public async Task<string> NameAsync(
        ulong guild,
        ulong user,
        CancellationToken cancellationToken
    )
    {
        var member = await Client.Rest.GetGuildUserAsync(
            guild,
            user,
            cancellationToken: cancellationToken
        );
        return member.Nickname ?? member.GlobalName ?? member.Username;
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
}
