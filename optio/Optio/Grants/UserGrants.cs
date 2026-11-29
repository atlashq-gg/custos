using Microsoft.EntityFrameworkCore;
using Optio.Storage;

namespace Optio.Grants;

/// <summary>The offline grant of a user to Optio (ADR 0009). One grant for each user, for each
/// guild.</summary>
public sealed class UserGrantRow
{
    /// <summary>The Discord user ID of the user.</summary>
    public required long UserId { get; init; }

    /// <summary>The offline token, encrypted with <see cref="GrantCipher"/>. The context is the
    /// user ID.</summary>
    public required string Token { get; set; }

    /// <summary>The scopes of the grant, separated by spaces.</summary>
    public required string Scopes { get; set; }

    /// <summary>The subject of the user at the authorization server (<c>sub</c>).</summary>
    public required string Subject { get; set; }

    public required DateTimeOffset CreatedAt { get; set; }

    /// <summary>The time of the last refresh of the offline token.</summary>
    public required DateTimeOffset RefreshedAt { get; set; }
}

/// <summary>Reads and writes the grants. The token stays encrypted here.</summary>
internal sealed class GrantStore(OptioDbContext db)
{
    public Task<UserGrantRow?> GetAsync(ulong user, CancellationToken cancellationToken) =>
        db
            .UserGrants.AsNoTracking()
            .SingleOrDefaultAsync(g => g.UserId == (long)user, cancellationToken);

    /// <summary>Keeps the grant, and gives the grant that it replaces, or null.</summary>
    public async Task<UserGrantRow?> SaveAsync(
        UserGrantRow grant,
        CancellationToken cancellationToken
    )
    {
        var earlier = await GetAsync((ulong)grant.UserId, cancellationToken);
        if (earlier is null)
            db.UserGrants.Add(grant);
        else
            db.UserGrants.Update(grant);
        await db.SaveChangesAsync(cancellationToken);
        return earlier;
    }

    /// <summary>Deletes the grant of the user, and gives it, or null.</summary>
    public async Task<UserGrantRow?> DeleteAsync(ulong user, CancellationToken cancellationToken)
    {
        var grant = await GetAsync(user, cancellationToken);
        if (grant is not null)
        {
            await db
                .UserGrants.Where(g => g.UserId == (long)user)
                .ExecuteDeleteAsync(cancellationToken);
        }
        return grant;
    }

    /// <summary>The grant of the user, or null. The row stays locked until the transaction of
    /// the caller ends: another lock, a change, or a delete of the row waits.</summary>
    public async Task<UserGrantRow?> LockAsync(ulong user, CancellationToken cancellationToken) =>
        (
            await db
                .UserGrants.FromSql(
                    $"SELECT * FROM user_grants WHERE user_id = {(long)user} FOR UPDATE"
                )
                .AsNoTracking()
                .ToListAsync(cancellationToken)
        ).SingleOrDefault();

    /// <summary>Keeps the refreshed token of a grant and the time of the refresh.</summary>
    public Task RefreshAsync(
        ulong user,
        string token,
        DateTimeOffset at,
        CancellationToken cancellationToken
    ) =>
        db
            .UserGrants.Where(g => g.UserId == (long)user)
            .ExecuteUpdateAsync(
                s => s.SetProperty(g => g.Token, token).SetProperty(g => g.RefreshedAt, at),
                cancellationToken
            );
}
