using System.Text.Json;
using System.Text.Json.Serialization;
using Custos.Server.Catalog;
using Custos.Server.Discord;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Custos.Server.Storage;

/// <summary>
/// The target of one stockpile entry: the code name, loose or crated, an optional minimum, and an
/// optional priority rank (1 comes first). An entry without a minimum and a rank is empty: in the
/// mode <see cref="TargetMode.Merge"/>, it removes the entry.
/// </summary>
public sealed record TargetEntry(
    string CodeName,
    bool Crated = false,
    int? Minimum = null,
    int? Priority = null
)
{
    [JsonIgnore]
    public bool IsEmpty => Minimum is null && Priority is null;

    [JsonIgnore]
    internal (string CodeName, bool Crated) Key => (CodeName, Crated);
}

/// <summary>How a change combines its entries with the current entries.</summary>
public enum TargetMode
{
    /// <summary>The entries of the change are the full list.</summary>
    Replace,

    /// <summary>An entry of the change replaces the same entry, or removes it when it is
    /// empty. The other entries stay.</summary>
    Merge,
}

/// <summary>The user and the surface of a change, for the history and the audit line.</summary>
public readonly record struct TargetActor(ulong UserId, string Origin);

/// <summary>A target template of a guild.</summary>
public sealed record TemplateRecord(
    Guid TemplateId,
    string Name,
    IReadOnlyList<TargetEntry> Entries,
    DateTimeOffset UpdatedAt,
    ulong UpdatedBy
);

/// <summary>One change of the targets of a stockpile. <paramref name="TemplateId"/> and
/// <paramref name="TemplateName"/> name the template of the action <c>apply</c>.</summary>
public sealed record StockpileTargetHistory(
    DateTimeOffset ChangedAt,
    ulong UserId,
    string Origin,
    string Action,
    string Mode,
    Guid? TemplateId,
    string? TemplateName,
    IReadOnlyList<TargetEntry> Entries
);

/// <summary>One change of a template, with its name and its entries after the change. The action
/// <c>fork</c> has the source template, and <c>copy</c> the source stockpile.</summary>
public sealed record TemplateHistory(
    DateTimeOffset ChangedAt,
    ulong UserId,
    string Origin,
    string Action,
    string? Mode,
    string Name,
    Guid? SourceTemplateId,
    Guid? SourceStockpileId,
    IReadOnlyList<TargetEntry> Entries
);

/// <summary>The result of a change, or the reason why the server refused it.</summary>
public sealed record TargetResult<T>(T? Value, string? Refusal)
    where T : class
{
    public static TargetResult<T> Refused(string reason) => new(null, reason);
}

/// <summary>
/// The targets of the stockpiles and the target templates of a guild (issue #63). Each guild
/// keeps its own targets, also for a stockpile that it reads through sharing. A template stays
/// across wars, and a change of a template does not change a stockpile. Each change adds a row to
/// the history and writes an audit line to the log.
/// </summary>
public sealed partial class StockpileTargets(
    CustosDbContext db,
    GameCatalog catalog,
    GuildSettingsStore settings,
    TimeProvider time,
    ILogger<StockpileTargets> logger
)
{
    /// <summary>The JSON of the entries in the database and in a file: snake_case members, and
    /// no member that an entry does not define.</summary>
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>Reads the entries of a file: a JSON array of entries, each with
    /// <c>code_name</c>, and optional <c>crated</c>, <c>minimum</c>, and <c>priority</c>. The
    /// result has the entries, or the reason for the refusal. A change examines the
    /// entries.</summary>
    public static (IReadOnlyList<TargetEntry>? Entries, string? Refusal) Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<TargetEntry>>(json, Json) is { } entries
                ? (entries, null)
                : (null, "The file is empty.");
        }
        catch (JsonException e)
        {
            return (null, $"The file is not a valid list of targets: {e.Message}");
        }
    }

    /// <summary>The entries as the JSON of a file.</summary>
    public static string ToJson(IReadOnlyList<TargetEntry> entries) =>
        JsonSerializer.Serialize(entries, FileJson);

    private static readonly JsonSerializerOptions FileJson = new(Json) { WriteIndented = true };

    /// <summary>The targets of the guild for a stockpile that it can read. Empty when it has no
    /// targets, and null when the guild cannot read the stockpile.</summary>
    public async Task<IReadOnlyList<TargetEntry>?> GetAsync(
        long guildId,
        Guid stockpileId,
        CancellationToken cancellationToken
    )
    {
        if (await FindWarAsync(guildId, stockpileId, cancellationToken) is not { } warId)
            return null;
        var row = await db
            .StockpileTargets.AsNoTracking()
            .SingleOrDefaultAsync(
                t => t.GuildId == guildId && t.WarId == warId && t.StockpileId == stockpileId,
                cancellationToken
            );
        return row is null ? [] : Read(row.Entries);
    }

    /// <summary>The targets of each guild for the stockpiles of an upload, for the text of the
    /// events. A guild without targets for a stockpile has no key.</summary>
    internal async Task<
        IReadOnlyDictionary<(long GuildId, Guid StockpileId), IReadOnlyList<TargetEntry>>
    > ForEventsAsync(
        Guid warId,
        IReadOnlyCollection<Guid> stockpileIds,
        CancellationToken cancellationToken
    ) =>
        (
            await db
                .StockpileTargets.AsNoTracking()
                .Where(t => t.WarId == warId && stockpileIds.Contains(t.StockpileId))
                .ToListAsync(cancellationToken)
        ).ToDictionary(t => (t.GuildId, t.StockpileId), t => Read(t.Entries));

    /// <summary>Changes the targets of a stockpile with the entries of the user.</summary>
    public Task<TargetResult<IReadOnlyList<TargetEntry>>> SetAsync(
        long guildId,
        Guid stockpileId,
        IReadOnlyList<TargetEntry> entries,
        TargetMode mode,
        TargetActor actor,
        CancellationToken cancellationToken
    ) =>
        Validate(entries) is { } refusal
            ? Task.FromResult(TargetResult<IReadOnlyList<TargetEntry>>.Refused(refusal))
            : ChangeStockpileAsync(
                guildId,
                stockpileId,
                _ =>
                    Task.FromResult<(IReadOnlyList<TargetEntry>, TargetTemplate?)?>(
                        (Canonical(entries), null)
                    ),
                mode,
                actor,
                cancellationToken
            );

    /// <summary>Changes the targets of a stockpile with the entries of a template. A later change
    /// of the template does not change the stockpile.</summary>
    public Task<TargetResult<IReadOnlyList<TargetEntry>>> ApplyAsync(
        long guildId,
        Guid stockpileId,
        Guid templateId,
        TargetMode mode,
        TargetActor actor,
        CancellationToken cancellationToken
    ) =>
        ChangeStockpileAsync(
            guildId,
            stockpileId,
            async ct =>
                await FindTemplateRowAsync(guildId, templateId, ct) is { } template
                    ? (Read(template.Entries), template)
                    : null,
            mode,
            actor,
            cancellationToken
        );

    private async Task<TargetResult<IReadOnlyList<TargetEntry>>> ChangeStockpileAsync(
        long guildId,
        Guid stockpileId,
        Func<CancellationToken, Task<(IReadOnlyList<TargetEntry>, TargetTemplate?)?>> source,
        TargetMode mode,
        TargetActor actor,
        CancellationToken cancellationToken
    )
    {
        await using var transaction = await BeginAsync(guildId, cancellationToken);
        if (await FindWarAsync(guildId, stockpileId, cancellationToken) is not { } warId)
            return TargetResult<IReadOnlyList<TargetEntry>>.Refused(NoStockpile);
        if (await source(cancellationToken) is not { } found)
            return TargetResult<IReadOnlyList<TargetEntry>>.Refused(NoTemplate);
        var (entries, template) = found;

        var row = await db.StockpileTargets.SingleOrDefaultAsync(
            t => t.GuildId == guildId && t.WarId == warId && t.StockpileId == stockpileId,
            cancellationToken
        );
        var result = Combine(row is null ? [] : Read(row.Entries), entries, mode);
        var json = Write(result);
        var now = time.GetUtcNow();
        if (row is null)
        {
            row = new StockpileTargetsRow
            {
                GuildId = guildId,
                WarId = warId,
                StockpileId = stockpileId,
                Entries = json,
                UpdatedAt = now,
                UpdatedBy = (long)actor.UserId,
            };
            db.StockpileTargets.Add(row);
        }
        else
        {
            row.Entries = json;
            row.UpdatedAt = now;
            row.UpdatedBy = (long)actor.UserId;
        }

        db.StockpileTargetChanges.Add(
            new StockpileTargetChange
            {
                GuildId = guildId,
                WarId = warId,
                StockpileId = stockpileId,
                ChangeId = Guid.CreateVersion7(now),
                ChangedAt = now,
                UserId = (long)actor.UserId,
                Origin = actor.Origin,
                Action = template is null ? "set" : "apply",
                Mode = Name(mode),
                TemplateId = template?.TemplateId,
                TemplateName = template?.Name,
                Entries = json,
            }
        );
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        LogStockpileChanged(logger, stockpileId, guildId, actor.UserId, actor.Origin);
        return new(result, null);
    }

    /// <summary>The templates of the guild, by name.</summary>
    public async Task<IReadOnlyList<TemplateRecord>> ListTemplatesAsync(
        long guildId,
        CancellationToken cancellationToken
    ) =>
        [
            .. (
                await db
                    .TargetTemplates.AsNoTracking()
                    .Where(t => t.GuildId == guildId)
                    .ToListAsync(cancellationToken)
            )
                .Select(Record)
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase),
        ];

    public async Task<TemplateRecord?> FindTemplateAsync(
        long guildId,
        Guid templateId,
        CancellationToken cancellationToken
    ) =>
        await db
            .TargetTemplates.AsNoTracking()
            .SingleOrDefaultAsync(
                t => t.GuildId == guildId && t.TemplateId == templateId,
                cancellationToken
            )
            is { } row
            ? Record(row)
            : null;

    /// <summary>Makes a template from the entries of the user.</summary>
    public Task<TargetResult<TemplateRecord>> CreateTemplateAsync(
        long guildId,
        string name,
        IReadOnlyList<TargetEntry> entries,
        TargetActor actor,
        CancellationToken cancellationToken
    ) =>
        Validate(entries) is { } refusal
            ? Task.FromResult(TargetResult<TemplateRecord>.Refused(refusal))
            : AddTemplateAsync(
                guildId,
                name,
                _ =>
                    Task.FromResult<IReadOnlyList<TargetEntry>?>(
                        Combine([], Canonical(entries), TargetMode.Replace)
                    ),
                "create",
                null,
                null,
                actor,
                cancellationToken
            );

    /// <summary>Makes a template from the targets of the guild for a stockpile.</summary>
    public Task<TargetResult<TemplateRecord>> CopyToTemplateAsync(
        long guildId,
        string name,
        Guid stockpileId,
        TargetActor actor,
        CancellationToken cancellationToken
    ) =>
        AddTemplateAsync(
            guildId,
            name,
            ct => GetAsync(guildId, stockpileId, ct),
            "copy",
            null,
            stockpileId,
            actor,
            cancellationToken
        );

    /// <summary>Makes a template from another template.</summary>
    public Task<TargetResult<TemplateRecord>> ForkTemplateAsync(
        long guildId,
        string name,
        Guid templateId,
        TargetActor actor,
        CancellationToken cancellationToken
    ) =>
        AddTemplateAsync(
            guildId,
            name,
            async ct => (await FindTemplateAsync(guildId, templateId, ct))?.Entries,
            "fork",
            templateId,
            null,
            actor,
            cancellationToken
        );

    private async Task<TargetResult<TemplateRecord>> AddTemplateAsync(
        long guildId,
        string name,
        Func<CancellationToken, Task<IReadOnlyList<TargetEntry>?>> source,
        string action,
        Guid? sourceTemplateId,
        Guid? sourceStockpileId,
        TargetActor actor,
        CancellationToken cancellationToken
    )
    {
        name = name.Trim();
        if (NameRefusal(name) is { } refusal)
            return TargetResult<TemplateRecord>.Refused(refusal);

        await using var transaction = await BeginAsync(guildId, cancellationToken);
        if (await source(cancellationToken) is not { } entries)
        {
            return TargetResult<TemplateRecord>.Refused(
                sourceStockpileId is null ? NoTemplate : NoStockpile
            );
        }
        if (await NameTakenAsync(guildId, null, name, cancellationToken))
            return TargetResult<TemplateRecord>.Refused(NameTaken(name));

        var now = time.GetUtcNow();
        var row = new TargetTemplate
        {
            GuildId = guildId,
            TemplateId = Guid.CreateVersion7(now),
            Name = name,
            Entries = Write(entries),
            UpdatedAt = now,
            UpdatedBy = (long)actor.UserId,
        };
        db.TargetTemplates.Add(row);
        AddHistory(row, action, null, sourceTemplateId, sourceStockpileId, actor);
        return await CommitAsync(transaction, row, action, actor, cancellationToken);
    }

    /// <summary>Changes the entries of a template. A stockpile with the template keeps its
    /// targets.</summary>
    public async Task<TargetResult<TemplateRecord>> UpdateTemplateAsync(
        long guildId,
        Guid templateId,
        IReadOnlyList<TargetEntry> entries,
        TargetMode mode,
        TargetActor actor,
        CancellationToken cancellationToken
    )
    {
        if (Validate(entries) is { } refusal)
            return TargetResult<TemplateRecord>.Refused(refusal);

        await using var transaction = await BeginAsync(guildId, cancellationToken);
        if (await FindTemplateRowAsync(guildId, templateId, cancellationToken) is not { } row)
            return TargetResult<TemplateRecord>.Refused(NoTemplate);

        row.Entries = Write(Combine(Read(row.Entries), Canonical(entries), mode));
        Touch(row, actor);
        AddHistory(row, "update", mode, null, null, actor);
        return await CommitAsync(transaction, row, "update", actor, cancellationToken);
    }

    public async Task<TargetResult<TemplateRecord>> RenameTemplateAsync(
        long guildId,
        Guid templateId,
        string name,
        TargetActor actor,
        CancellationToken cancellationToken
    )
    {
        name = name.Trim();
        if (NameRefusal(name) is { } refusal)
            return TargetResult<TemplateRecord>.Refused(refusal);

        await using var transaction = await BeginAsync(guildId, cancellationToken);
        if (await FindTemplateRowAsync(guildId, templateId, cancellationToken) is not { } row)
            return TargetResult<TemplateRecord>.Refused(NoTemplate);
        if (await NameTakenAsync(guildId, templateId, name, cancellationToken))
            return TargetResult<TemplateRecord>.Refused(NameTaken(name));

        row.Name = name;
        Touch(row, actor);
        AddHistory(row, "rename", null, null, null, actor);
        return await CommitAsync(transaction, row, "rename", actor, cancellationToken);
    }

    /// <summary>Deletes a template. Its history stays, and the stockpiles keep their
    /// targets.</summary>
    public async Task<TargetResult<TemplateRecord>> DeleteTemplateAsync(
        long guildId,
        Guid templateId,
        TargetActor actor,
        CancellationToken cancellationToken
    )
    {
        await using var transaction = await BeginAsync(guildId, cancellationToken);
        if (await FindTemplateRowAsync(guildId, templateId, cancellationToken) is not { } row)
            return TargetResult<TemplateRecord>.Refused(NoTemplate);

        db.TargetTemplates.Remove(row);
        AddHistory(row, "delete", null, null, null, actor);
        return await CommitAsync(transaction, row, "delete", actor, cancellationToken);
    }

    /// <summary>The changes of the targets of a stockpile in the records of the guild, the latest
    /// first.</summary>
    public async Task<IReadOnlyList<StockpileTargetHistory>> StockpileHistoryAsync(
        long guildId,
        Guid stockpileId,
        int limit,
        CancellationToken cancellationToken
    ) =>
        [
            .. (
                await db
                    .StockpileTargetChanges.AsNoTracking()
                    .Where(c => c.GuildId == guildId && c.StockpileId == stockpileId)
                    .OrderByDescending(c => c.ChangeId)
                    .Take(limit)
                    .ToListAsync(cancellationToken)
            ).Select(c => new StockpileTargetHistory(
                c.ChangedAt,
                (ulong)c.UserId,
                c.Origin,
                c.Action,
                c.Mode,
                c.TemplateId,
                c.TemplateName,
                Read(c.Entries)
            )),
        ];

    /// <summary>The changes of a template, also of a deleted template, the latest first.</summary>
    public async Task<IReadOnlyList<TemplateHistory>> TemplateHistoryAsync(
        long guildId,
        Guid templateId,
        int limit,
        CancellationToken cancellationToken
    ) =>
        [
            .. (
                await db
                    .TargetTemplateChanges.AsNoTracking()
                    .Where(c => c.GuildId == guildId && c.TemplateId == templateId)
                    .OrderByDescending(c => c.ChangeId)
                    .Take(limit)
                    .ToListAsync(cancellationToken)
            ).Select(c => new TemplateHistory(
                c.ChangedAt,
                (ulong)c.UserId,
                c.Origin,
                c.Action,
                c.Mode,
                c.Name,
                c.SourceTemplateId,
                c.SourceStockpileId,
                Read(c.Entries)
            )),
        ];

    /// <summary>
    /// The war of a stockpile that the guild can read: its own record, or the record of a guild
    /// that shares with it. Null when the guild cannot read the stockpile. The stockpile ID
    /// includes the war.
    /// </summary>
    private async Task<Guid?> FindWarAsync(
        long guildId,
        Guid stockpileId,
        CancellationToken cancellationToken
    )
    {
        List<long> guilds =
        [
            guildId,
            .. (await settings.GetSharingGuildsAsync((ulong)guildId, cancellationToken)).Select(g =>
                (long)g
            ),
        ];
        return await db
            .Stockpiles.AsNoTracking()
            .Where(s => s.StockpileId == stockpileId && guilds.Contains(s.GuildId))
            .Select(s => (Guid?)s.WarId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private Task<TargetTemplate?> FindTemplateRowAsync(
        long guildId,
        Guid templateId,
        CancellationToken cancellationToken
    ) =>
        db.TargetTemplates.SingleOrDefaultAsync(
            t => t.GuildId == guildId && t.TemplateId == templateId,
            cancellationToken
        );

    private Task<bool> NameTakenAsync(
        long guildId,
        Guid? templateId,
        string name,
        CancellationToken cancellationToken
    )
    {
        var lower = name.ToLowerInvariant();
        return db.TargetTemplates.AnyAsync(
            t => t.GuildId == guildId && t.TemplateId != templateId && t.Name.ToLower() == lower,
            cancellationToken
        );
    }

    /// <summary>A transaction with the advisory lock of the guild, so that the changes of one
    /// guild come one after the other.</summary>
    private async Task<IDbContextTransaction> BeginAsync(
        long guildId,
        CancellationToken cancellationToken
    )
    {
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({guildId})",
            cancellationToken
        );
        return transaction;
    }

    private void Touch(TargetTemplate row, TargetActor actor)
    {
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = (long)actor.UserId;
    }

    private void AddHistory(
        TargetTemplate row,
        string action,
        TargetMode? mode,
        Guid? sourceTemplateId,
        Guid? sourceStockpileId,
        TargetActor actor
    )
    {
        var now = time.GetUtcNow();
        db.TargetTemplateChanges.Add(
            new TargetTemplateChange
            {
                GuildId = row.GuildId,
                TemplateId = row.TemplateId,
                ChangeId = Guid.CreateVersion7(now),
                ChangedAt = now,
                UserId = (long)actor.UserId,
                Origin = actor.Origin,
                Action = action,
                Mode = mode is { } m ? Name(m) : null,
                SourceTemplateId = sourceTemplateId,
                SourceStockpileId = sourceStockpileId,
                Name = row.Name,
                Entries = row.Entries,
            }
        );
    }

    private async Task<TargetResult<TemplateRecord>> CommitAsync(
        IDbContextTransaction transaction,
        TargetTemplate row,
        string action,
        TargetActor actor,
        CancellationToken cancellationToken
    )
    {
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        LogTemplateChanged(logger, row.TemplateId, row.GuildId, action, actor.UserId, actor.Origin);
        return new(Record(row), null);
    }

    /// <summary>
    /// The reason to refuse the entries of a user, or null. Each code name must be in the
    /// catalog, a minimum and a rank are 1 or more, and an entry comes one time.
    /// </summary>
    private string? Validate(IReadOnlyList<TargetEntry> entries)
    {
        var seen = new HashSet<(string, bool)>();
        foreach (var entry in entries)
        {
            if (catalog.Find(entry.CodeName) is not { } item)
                return $"The catalog has no code name \"{entry.CodeName}\".";
            if (entry.Minimum < 1 || entry.Priority < 1)
                return $"The minimum and the priority of {entry.CodeName} must be 1 or more.";
            if (!seen.Add((item.CodeName, entry.Crated)))
            {
                return $"The entries hold {entry.CodeName}"
                    + $"{(entry.Crated ? " crated" : "")} more than one time.";
            }
        }
        return null;
    }

    /// <summary>The entries with the code names of the catalog. Call after
    /// <see cref="Validate"/>.</summary>
    private IReadOnlyList<TargetEntry> Canonical(IReadOnlyList<TargetEntry> entries) =>
        [.. entries.Select(e => e with { CodeName = catalog.Find(e.CodeName)!.CodeName })];

    /// <summary>The current entries changed by the entries of a change, in the order of the code
    /// names. An empty entry is not kept.</summary>
    internal static IReadOnlyList<TargetEntry> Combine(
        IReadOnlyList<TargetEntry> current,
        IReadOnlyList<TargetEntry> change,
        TargetMode mode
    )
    {
        var result = mode == TargetMode.Replace ? [] : current.ToDictionary(e => e.Key);
        foreach (var entry in change)
        {
            if (entry.IsEmpty)
                result.Remove(entry.Key);
            else
                result[entry.Key] = entry;
        }
        return
        [
            .. result.Values.OrderBy(e => e.CodeName, StringComparer.Ordinal).ThenBy(e => e.Crated),
        ];
    }

    /// <summary>The rules of a template name: the rules of a user label, and not
    /// empty.</summary>
    private static string? NameRefusal(string name) =>
        name.Length == 0 ? "A template needs a name." : StructureLabels.Refusal(name, "name");

    private static TemplateRecord Record(TargetTemplate row) =>
        new(row.TemplateId, row.Name, Read(row.Entries), row.UpdatedAt, (ulong)row.UpdatedBy);

    internal static IReadOnlyList<TargetEntry> Read(string json) =>
        JsonSerializer.Deserialize<List<TargetEntry>>(json, Json) ?? [];

    private static string Write(IReadOnlyList<TargetEntry> entries) =>
        JsonSerializer.Serialize(entries, Json);

    private static string Name(TargetMode mode) => mode.ToString().ToLowerInvariant();

    private static string NameTaken(string name) => $"Another template has the name \"{name}\".";

    private const string NoStockpile = "The guild cannot read a stockpile with this ID.";
    private const string NoTemplate = "The guild has no template with this ID.";

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Audit: the targets of stockpile {StockpileId} in guild {GuildId} changed by "
            + "user {UserId} through {Origin}"
    )]
    private static partial void LogStockpileChanged(
        ILogger logger,
        Guid stockpileId,
        long guildId,
        ulong userId,
        string origin
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Audit: target template {TemplateId} in guild {GuildId}: {Action} by user "
            + "{UserId} through {Origin}"
    )]
    private static partial void LogTemplateChanged(
        ILogger logger,
        Guid templateId,
        long guildId,
        string action,
        ulong userId,
        string origin
    );
}
