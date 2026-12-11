using System.Text.Json;
using System.Text.Json.Serialization;
using NetCord;
using NetCord.Gateway;
using NetCord.JsonModels;
using NetCord.Rest;

namespace Optio.Tests.Infrastructure;

/// <summary>
/// NetCord objects for the tests, from the JSON of the Discord API: a guild with its roles, text
/// channels, and active threads, and its members. NetCord calculates the permissions from
/// them.
/// </summary>
internal static class DiscordModels
{
    private static readonly RestClient Rest = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static Guild Guild(
        ulong id,
        ulong owner,
        object[] roles,
        object[] channels,
        object[]? threads = null
    ) =>
        new(
            JsonSerializer.Deserialize<JsonGuild>(
                JsonSerializer.Serialize(
                    new
                    {
                        id = Id(id),
                        name = "Guild",
                        owner_id = Id(owner),
                        roles,
                        channels,
                        threads = threads ?? [],
                        members = Array.Empty<object>(),
                        emojis = Array.Empty<object>(),
                        features = Array.Empty<object>(),
                    }
                ),
                Json
            )!,
            0,
            Rest,
            new Dictionaries()
        );

    public static GuildUser User(ulong guild, ulong id, params ulong[] roles) =>
        Member(guild, id, null, roles);

    /// <summary>A member with the nickname <paramref name="nick"/> in the guild.</summary>
    public static GuildUser Member(ulong guild, ulong id, string? nick, params ulong[] roles) =>
        new(
            JsonSerializer.Deserialize<JsonGuildUser>(
                JsonSerializer.Serialize(
                    new
                    {
                        user = new { id = Id(id), username = "user" },
                        nick,
                        roles = roles.Select(Id),
                        joined_at = "2026-01-01T00:00:00Z",
                        deaf = false,
                        mute = false,
                    }
                ),
                Json
            )!,
            guild,
            Rest
        );

    public static object Role(
        ulong id,
        string name,
        Permissions permissions,
        bool mentionable = false,
        int position = 0
    ) =>
        new
        {
            id = Id(id),
            name,
            permissions = (ulong)permissions,
            position,
            color = 0,
            hoist = false,
            managed = false,
            mentionable,
        };

    public static object Text(ulong id, string name, params object[] overwrites) =>
        new
        {
            id = Id(id),
            type = 0,
            name,
            position = 0,
            permission_overwrites = overwrites,
        };

    public static object Thread(ulong id, string name, ulong parent, bool locked = false) =>
        new
        {
            id = Id(id),
            type = 11,
            name,
            parent_id = Id(parent),
            thread_metadata = new
            {
                archived = false,
                auto_archive_duration = 60,
                archive_timestamp = "2026-01-01T00:00:00Z",
                locked,
            },
        };

    public static object Overwrite(ulong id, bool role, Permissions allow, Permissions deny = 0) =>
        new
        {
            id = Id(id),
            type = role ? 0 : 1,
            allow = (ulong)allow,
            deny = (ulong)deny,
        };

    private static string Id(ulong id) =>
        id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The dictionaries of the objects of NetCord.</summary>
    private sealed class Dictionaries : IDictionaryProvider
    {
        public IDictionaryProvider OfDictionary => this;

        IReadOnlyDictionary<TKey, TElement> IDictionaryProvider.CreateDictionary<
            TSource,
            TKey,
            TElement
        >(IEnumerable<TSource> source, Func<TSource, TKey> key, Func<TSource, TElement> element) =>
            source.ToDictionary(key, element);
    }
}
