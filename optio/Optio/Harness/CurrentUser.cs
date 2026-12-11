using System.Globalization;
using System.Text.Json;
using Optio.Discord;
using Optio.Streams;

namespace Optio.Harness;

/// <summary>
/// The internal tool <c>optio_current_user</c> (#337): the user who asks, in the guild of the
/// query. The harness calls it at the start of each query, after <see cref="CurrentTime"/>
/// (<see cref="OpeningCall"/>), so the model knows who asks with no request. The names are texts
/// of Discord users, and the output is data for the model.
/// </summary>
internal sealed class CurrentUser(MessageTargets targets) : IInternalTool
{
    public const string Name = "current_user";

    public const string ModelName = $"{InternalToolSource.Service}_{Name}";

    public CatalogTool Tool { get; } =
        new(
            Name,
            "Current user",
            "Gives the user who asks: the Discord user ID, the display name in the guild, the "
                + "username, the roles, and whether the user is an administrator, with the name of "
                + "the guild. Optio calls it at the start of each question.",
            ToolJson.Schema("""{"type":"object","properties":{}}"""),
            ReadOnly: true
        );

    /// <summary>The call of the tool at the start of the query <paramref name="reference"/>, as
    /// <see cref="CurrentTime.OpeningCall"/>.</summary>
    public static ToolCall OpeningCall(string reference) =>
        new(
            $"optio-user-{CurrentTime.CallId(reference)}",
            ModelName,
            new Dictionary<string, JsonElement>()
        );

    public async Task<ToolOutput> CallAsync(
        ToolUser user,
        IReadOnlyDictionary<string, JsonElement> arguments,
        CancellationToken cancellationToken
    )
    {
        var (member, error) = await targets.MemberAsync(user.Guild, user.User, cancellationToken);
        if (member is null)
            return new(error!, IsError: true);
        var guild = member.Guild.Guild;
        var self = member.Member;
        var facts = new GuildFacts(
            guild.Id,
            guild.OwnerId,
            guild.Roles.ToDictionary(r => r.Key, r => r.Value.Permissions)
        );
        return new(
            ToolJson.Serialize(
                new
                {
                    user_id = Id(self.Id),
                    display_name = self.Nickname ?? self.GlobalName ?? self.Username,
                    username = self.Username,
                    roles = guild
                        .Roles.Values.Where(r => self.RoleIds.Contains(r.Id))
                        .OrderByDescending(r => r.Position)
                        .Select(r => new { role_id = Id(r.Id), name = r.Name }),
                    administrator = AccessPolicy.IsAdministrator(
                        facts,
                        new MemberFacts(self.Id, [.. self.RoleIds])
                    ),
                    guild_name = guild.Name,
                }
            )
        );
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
