using System.Collections.Concurrent;
using NetCord;
using Optio.Discord;
using Optio.Events;
using static Optio.Tests.Infrastructure.DiscordModels;

namespace Optio.Tests.Infrastructure;

/// <summary>
/// Discord messages for the tests, in the guild of <see cref="FakeMembers"/>. The reader has the
/// nickname Rita. In <c>general</c>, each member and the bot can send. <c>staff</c> denies the
/// members. <c>muted</c> denies the bot. The role Readers is mentionable, the role Officers is not.
/// </summary>
internal sealed class FakeMessenger : IDiscordMessenger
{
    public const ulong Bot = 900000000000000001;
    public const ulong General = 600000000000000001;
    public const ulong Staff = 600000000000000002;
    public const ulong Muted = 600000000000000003;

    public NetCord.Gateway.Guild Model { get; } =
        DiscordModels.Guild(
            FakeMembers.Guild,
            FakeMembers.Owner,
            [
                Role(
                    FakeMembers.Guild,
                    "@everyone",
                    Permissions.ViewChannel | Permissions.SendMessages
                ),
                Role(FakeMembers.ReadRole, "Readers", 0, mentionable: true, position: 2),
                Role(FakeMembers.OtherRole, "Officers", 0, position: 1),
            ],
            [
                Text(General, "general"),
                Text(
                    Staff,
                    "staff",
                    Overwrite(FakeMembers.Guild, true, 0, Permissions.SendMessages),
                    Overwrite(Bot, false, Permissions.SendMessages)
                ),
                Text(Muted, "muted", Overwrite(Bot, false, 0, Permissions.SendMessages)),
            ]
        );

    public ConcurrentQueue<(
        ulong Channel,
        string Content,
        ulong[] Mentions,
        bool Silent
    )> Sent { get; } = new();

    public ConcurrentQueue<(ulong User, string Content)> Direct { get; } = new();

    public GuildView? Guild(ulong guild) =>
        guild == FakeMembers.Guild ? new GuildView(Model, User(guild, Bot)) : null;

    public Task<PartialGuildUser?> MemberAsync(
        ulong guild,
        ulong user,
        CancellationToken cancellationToken
    ) =>
        Task.FromResult<PartialGuildUser?>(
            user switch
            {
                FakeMembers.Owner => User(guild, user),
                FakeMembers.Reader => Member(guild, user, "Rita", FakeMembers.ReadRole),
                _ => null,
            }
        );

    public Task<IReadOnlyList<MemberName>> FindMembersAsync(
        ulong guild,
        string query,
        CancellationToken cancellationToken
    ) =>
        Task.FromResult<IReadOnlyList<MemberName>>(
            "Owen".StartsWith(query, StringComparison.OrdinalIgnoreCase)
                ? [new MemberName(FakeMembers.Owner, "Owen")]
                : []
        );

    public bool DirectFails { get; set; }

    public Task<string> NameAsync(ulong guild, ulong user, CancellationToken cancellationToken) =>
        Task.FromResult(user == FakeMembers.Reader ? "Rea" : "Owen");

    public Task SendAsync(
        ulong channel,
        string content,
        IReadOnlyCollection<ulong> mentions,
        bool silent,
        CancellationToken cancellationToken
    )
    {
        Sent.Enqueue((channel, content, [.. mentions], silent));
        return Task.CompletedTask;
    }

    public Task DirectAsync(ulong user, string content, CancellationToken cancellationToken)
    {
        if (DirectFails)
            throw new HttpRequestException("Discord did not answer.");
        Direct.Enqueue((user, content));
        return Task.CompletedTask;
    }
}

/// <summary>The stream for the tests: it keeps each reminder.</summary>
internal sealed class FakePublisher : IReminderPublisher
{
    public ConcurrentQueue<(
        ulong Guild,
        ulong? User,
        string Text,
        string? Reference
    )> Published { get; } = new();

    public Task PublishAsync(
        ulong guild,
        ulong? user,
        string text,
        string? reference,
        CancellationToken cancellationToken
    )
    {
        Published.Enqueue((guild, user, text, reference));
        return Task.CompletedTask;
    }
}
