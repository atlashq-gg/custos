using Custos.Server.Telemetry;
using NetCord.Gateway;

namespace Custos.Server.Discord;

/// <summary>
/// Counts the gateway events that change the cache of the guilds and their roles (issue #190).
/// The access checks read the roles and the owner of a guild from this cache.
/// </summary>
internal sealed class GatewayEventMetrics(GatewayClient client, ServerMetrics metrics)
    : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        client.GuildCreate += _ => Count("guild_create");
        client.GuildUpdate += _ => Count("guild_update");
        client.GuildDelete += _ => Count("guild_delete");
        client.RoleCreate += _ => Count("role_create");
        client.RoleUpdate += _ => Count("role_update");
        client.RoleDelete += _ => Count("role_delete");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private ValueTask Count(string type)
    {
        metrics.GatewayEvent(type);
        return default;
    }
}
