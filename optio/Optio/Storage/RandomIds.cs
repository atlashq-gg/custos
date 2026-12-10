using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace Optio.Storage;

/// <summary>The IDs of the schedules and the memories: 8 lowercase letters and digits, for
/// example <c>k7m2q9xa</c>.</summary>
internal static class RandomIds
{
    public const int Length = 8;

    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>Adds the row that <paramref name="row"/> makes for a new ID. When another row has
    /// the ID, it tries a new ID, 3 times at most.</summary>
    public static async Task<T> AddAsync<T>(
        DbContext db,
        Func<string, T> row,
        CancellationToken cancellationToken
    )
        where T : class
    {
        for (var attempt = 0; ; attempt++)
        {
            var item = row(RandomNumberGenerator.GetString(Alphabet, Length));
            db.Add(item);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return item;
            }
            catch (DbUpdateException) when (attempt < 2)
            {
                db.Entry(item).State = EntityState.Detached;
            }
        }
    }
}
