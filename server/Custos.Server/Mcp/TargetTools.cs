using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;
using Custos.Server.Catalog;
using Custos.Server.Discord;
using Custos.Server.Storage;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Custos.Server.Mcp;

/// <summary>A target entry in the arguments of a tool.</summary>
public sealed record TargetArgument(
    [property: JsonPropertyName("code_name")]
    [property: Description("The code name of the item, from find_items or find_structures.")]
        string CodeName,
    [property: JsonPropertyName("crated")]
    [property: Description("True for the crates of the item, false for loose items.")]
        bool Crated = false,
    [property: JsonPropertyName("minimum")]
    [property: Description("The minimum quantity, 1 or more.")]
        int? Minimum = null,
    [property: JsonPropertyName("priority")]
    [property: Description("The priority rank, 1 or more. 1 comes first.")]
        int? Priority = null
);

/// <summary>A target entry in a result, with the name of the catalog.</summary>
public sealed record TargetRow(
    string CodeName,
    string DisplayName,
    bool Crated,
    int? Minimum,
    int? Priority
);

public sealed record StockpileTargetsResult(string StockpileId, IReadOnlyList<TargetRow> Entries);

public sealed record TemplateSummary(
    string TemplateId,
    string Name,
    int EntryCount,
    DateTimeOffset UpdatedAt
);

public sealed record TemplateResult(
    string TemplateId,
    string Name,
    DateTimeOffset UpdatedAt,
    string UpdatedBy,
    string? UpdatedByName,
    IReadOnlyList<TargetRow> Entries
);

public sealed record DeletedTemplate(string TemplateId, string Name, bool Deleted = true);

/// <summary>One change in the history. The user ID is a Discord user ID. The name is null when
/// Discord does not give it.</summary>
public sealed record TargetChangeRow(
    DateTimeOffset ChangedAt,
    string UserId,
    string? UserName,
    string Origin,
    string Action,
    string? Mode,
    string? TemplateId,
    string? TemplateName,
    string? SourceTemplateId,
    string? SourceStockpileId,
    IReadOnlyList<TargetRow> Entries
);

/// <summary>
/// The tools of the stockpile targets and the target templates (issue #63). They call
/// <see cref="StockpileTargets"/>, which holds the rules. The mode <c>replace</c> and a delete
/// remove entries, so they need <c>confirm</c>.
/// </summary>
[McpServerToolType]
public sealed class TargetTools(
    McpCallContext context,
    IServiceProvider services,
    StockpileTargets targets,
    GameCatalog catalog,
    MemberNames members
) : McpTools(context, services)
{
    private const int DefaultHistory = 20;
    private const int MaxHistory = 100;

    private const string ModeDescription =
        "merge (default): an entry replaces the same entry, an entry without minimum and "
        + "priority removes it, and the other entries stay. replace: the entries are the full "
        + "list, and it needs confirm.";

    [McpServerTool(
        Name = "get_stockpile_targets",
        Title = "Get the targets of a stockpile",
        ReadOnly = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Read, GuildAccess.Read)]
    [Description(
        "The targets of the guild for a stockpile: for each item, loose or crated, a minimum "
            + "quantity, a priority rank, or both. The targets rank the changes in the stockpile "
            + "messages. Empty when the guild has no targets for the stockpile."
    )]
    public Task<CallToolResult> GetStockpileTargets(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("The ID of the stockpile, from find_items or find_structures.")]
            string stockpile_id,
        CancellationToken cancellationToken = default
    ) => RunAsync("get_stockpile_targets", async () =>
        {
            var stockpileId = ParseStockpile(stockpile_id);
            var entries = await targets.GetAsync(Guild, stockpileId, cancellationToken)
                ?? throw new McpDeniedException(McpProblem.NotVisible());
            return new StockpileTargetsResult(stockpile_id, Rows(entries));
        });

    [McpServerTool(
        Name = "set_stockpile_targets",
        Title = "Set the targets of a stockpile",
        ReadOnly = false,
        Idempotent = true,
        Destructive = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Write, GuildAccess.Targets)]
    [Description(
        "Change the targets of the guild for a stockpile. Each entry names an item, loose or "
            + "crated, with a minimum, a priority, or both. "
            + ModeDescription
    )]
    public Task<CallToolResult> SetStockpileTargets(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("The ID of the stockpile, from find_items or find_structures.")]
            string stockpile_id,
        [Description("The target entries.")] TargetArgument[] entries,
        [Description("merge or replace.")] string mode = "merge",
        [Description("True after the user accepts a replace.")] bool confirm = false,
        CancellationToken cancellationToken = default
    ) => RunAsync("set_stockpile_targets", async () =>
        {
            var stockpileId = ParseStockpile(stockpile_id);
            var targetMode = ParseMode(mode, confirm);
            await EnsureVisibleAsync(stockpileId, cancellationToken);
            var result = await targets.SetAsync(
                Guild,
                stockpileId,
                Entries(entries),
                targetMode,
                Actor,
                cancellationToken
            );
            return new StockpileTargetsResult(stockpile_id, Rows(Value(result)));
        });

    [McpServerTool(
        Name = "apply_target_template",
        Title = "Apply a target template to a stockpile",
        ReadOnly = false,
        Idempotent = true,
        Destructive = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Write, GuildAccess.Targets)]
    [Description(
        "Change the targets of the guild for a stockpile with the entries of a template. A later "
            + "change of the template does not change the stockpile. "
            + ModeDescription
    )]
    public Task<CallToolResult> ApplyTargetTemplate(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("The ID of the stockpile, from find_items or find_structures.")]
            string stockpile_id,
        [Description("The ID of the template, from list_target_templates.")] string template_id,
        [Description("merge or replace.")] string mode = "merge",
        [Description("True after the user accepts a replace.")] bool confirm = false,
        CancellationToken cancellationToken = default
    ) => RunAsync("apply_target_template", async () =>
        {
            var stockpileId = ParseStockpile(stockpile_id);
            var templateId = ParseTemplate(template_id);
            var targetMode = ParseMode(mode, confirm);
            await EnsureVisibleAsync(stockpileId, cancellationToken);
            var result = await targets.ApplyAsync(
                Guild,
                stockpileId,
                templateId,
                targetMode,
                Actor,
                cancellationToken
            );
            return new StockpileTargetsResult(stockpile_id, Rows(Value(result)));
        });

    [McpServerTool(
        Name = "list_target_templates",
        Title = "List the target templates",
        ReadOnly = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Read, GuildAccess.Read)]
    [Description(
        "The target templates of the guild, by name. A template is a named list of target "
            + "entries that a user applies to stockpiles, and it stays across wars. With "
            + "template_id, the one template with its entries."
    )]
    public Task<CallToolResult> ListTargetTemplates(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("The ID of one template.")] string? template_id = null,
        CancellationToken cancellationToken = default
    ) => RunAsync<object>("list_target_templates", async () =>
        {
            if (template_id is not null)
            {
                var template = await targets.FindTemplateAsync(
                    Guild,
                    ParseTemplate(template_id),
                    cancellationToken
                ) ?? throw new McpException("The guild has no template with this ID.");
                return await TemplateAsync(template, cancellationToken);
            }

            var all = await targets.ListTemplatesAsync(Guild, cancellationToken);
            return new McpList<TemplateSummary>(
                [
                    .. all.Select(t => new TemplateSummary(
                        Id(t.TemplateId),
                        t.Name,
                        t.Entries.Count,
                        t.UpdatedAt
                    )),
                ],
                all.Count
            );
        });

    [McpServerTool(
        Name = "save_target_template",
        Title = "Save a target template",
        ReadOnly = false,
        Idempotent = false,
        Destructive = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Write, GuildAccess.Targets)]
    [Description(
        "Make or change a target template of the guild. Without template_id, it makes a "
            + "template with the name, from entries, from the targets of from_stockpile_id, or "
            + "from the template from_template_id. With template_id, name renames the template, "
            + "and entries change it. A change of a template does not change the stockpiles. A "
            + "name has 1 to 64 characters: letters, digits, spaces, and - ' . , ( ) / & +. It "
            + "is unique in the guild. "
            + ModeDescription
    )]
    public Task<CallToolResult> SaveTargetTemplate(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("The ID of the template to change. Absent: a new template.")]
            string? template_id = null,
        [Description("The name of a new template, or the new name.")] string? name = null,
        [Description("The target entries.")] TargetArgument[]? entries = null,
        [Description("merge or replace, for a change of the entries.")] string mode = "merge",
        [Description("A stockpile to copy the targets from, for a new template.")]
            string? from_stockpile_id = null,
        [Description("A template to copy, for a new template.")] string? from_template_id = null,
        [Description("True after the user accepts a replace.")] bool confirm = false,
        CancellationToken cancellationToken = default
    ) => RunAsync("save_target_template", async () =>
        {
            if (template_id is null)
                return await CreateAsync(name, entries, from_stockpile_id, from_template_id);

            var templateId = ParseTemplate(template_id);
            if (from_stockpile_id is not null || from_template_id is not null)
                throw new McpException("A source is only for a new template.");
            if (name is null && entries is null)
                throw new McpException("Give a name, entries, or both.");
            var targetMode = entries is null ? TargetMode.Merge : ParseMode(mode, confirm);

            TemplateRecord? template = null;
            if (name is not null)
            {
                template = Value(
                    await targets.RenameTemplateAsync(
                        Guild,
                        templateId,
                        name,
                        Actor,
                        cancellationToken
                    )
                );
            }
            if (entries is not null)
            {
                template = Value(
                    await targets.UpdateTemplateAsync(
                        Guild,
                        templateId,
                        Entries(entries),
                        targetMode,
                        Actor,
                        cancellationToken
                    )
                );
            }
            return await TemplateAsync(template!, cancellationToken);

            async Task<TemplateResult> CreateAsync(
                string? newName,
                TargetArgument[]? newEntries,
                string? stockpile,
                string? source
            )
            {
                if (newName is null)
                    throw new McpException("A new template needs a name.");
                if (
                    (newEntries is null ? 0 : 1)
                        + (stockpile is null ? 0 : 1)
                        + (source is null ? 0 : 1)
                    != 1
                )
                {
                    throw new McpException(
                        "A new template needs one of entries, from_stockpile_id, and "
                            + "from_template_id."
                    );
                }

                TargetResult<TemplateRecord> made;
                if (stockpile is not null)
                {
                    var stockpileId = ParseStockpile(stockpile);
                    await EnsureVisibleAsync(stockpileId, cancellationToken);
                    made = await targets.CopyToTemplateAsync(
                        Guild,
                        newName,
                        stockpileId,
                        Actor,
                        cancellationToken
                    );
                }
                else if (source is not null)
                {
                    made = await targets.ForkTemplateAsync(
                        Guild,
                        newName,
                        ParseTemplate(source),
                        Actor,
                        cancellationToken
                    );
                }
                else
                {
                    made = await targets.CreateTemplateAsync(
                        Guild,
                        newName,
                        Entries(newEntries!),
                        Actor,
                        cancellationToken
                    );
                }
                return await TemplateAsync(Value(made), cancellationToken);
            }
        });

    [McpServerTool(
        Name = "delete_target_template",
        Title = "Delete a target template",
        ReadOnly = false,
        Idempotent = false,
        Destructive = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Write, GuildAccess.Targets)]
    [Description(
        "Delete a target template of the guild. The stockpiles keep their targets, and the "
            + "history of the template stays. It needs confirm."
    )]
    public Task<CallToolResult> DeleteTargetTemplate(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("The ID of the template, from list_target_templates.")] string template_id,
        [Description("True after the user accepts the delete.")] bool confirm = false,
        CancellationToken cancellationToken = default
    ) => RunAsync("delete_target_template", async () =>
        {
            var templateId = ParseTemplate(template_id);
            if (!confirm)
                throw new McpException("A delete needs confirm true after the user accepts it.");
            var deleted = Value(
                await targets.DeleteTemplateAsync(Guild, templateId, Actor, cancellationToken)
            );
            return new DeletedTemplate(Id(deleted.TemplateId), deleted.Name);
        });

    [McpServerTool(
        Name = "list_target_history",
        Title = "List the history of targets",
        ReadOnly = true,
        OpenWorld = false
    )]
    [McpGuard(McpScope.Read, GuildAccess.Read)]
    [Description(
        "The changes of the targets of a stockpile, or of a target template, the latest first: "
            + "the time, the Discord user ID, the name of the user, the action, the mode, the "
            + "template, and the entries after the change. Give stockpile_id or template_id."
    )]
    public Task<CallToolResult> ListTargetHistory(
        [Description("The ID of the Discord guild.")] string guild_id,
        [Description("The ID of a stockpile.")] string? stockpile_id = null,
        [Description("The ID of a template, also of a deleted one.")] string? template_id = null,
        [Description("The number of changes, 20 by default and 100 at most.")] int limit = 20,
        CancellationToken cancellationToken = default
    ) => RunAsync("list_target_history", async () =>
        {
            if ((stockpile_id is null) == (template_id is null))
                throw new McpException("Give stockpile_id or template_id.");
            limit = Math.Clamp(limit, 1, MaxHistory);

            if (stockpile_id is not null)
            {
                var changes = await targets.StockpileHistoryAsync(
                    Guild,
                    ParseStockpile(stockpile_id),
                    limit,
                    cancellationToken
                );
                var names = await NamesAsync(changes.Select(c => c.UserId), cancellationToken);
                return new McpList<TargetChangeRow>(
                    [
                        .. changes.Select(c => new TargetChangeRow(
                            c.ChangedAt,
                            Id(c.UserId),
                            names[c.UserId],
                            c.Origin,
                            c.Action,
                            c.Mode,
                            c.TemplateId is { } t ? Id(t) : null,
                            c.TemplateName,
                            null,
                            null,
                            Rows(c.Entries)
                        )),
                    ],
                    changes.Count
                );
            }

            var templateChanges = await targets.TemplateHistoryAsync(
                Guild,
                ParseTemplate(template_id!),
                limit,
                cancellationToken
            );
            var templateNames = await NamesAsync(
                templateChanges.Select(c => c.UserId),
                cancellationToken
            );
            return new McpList<TargetChangeRow>(
                [
                    .. templateChanges.Select(c => new TargetChangeRow(
                        c.ChangedAt,
                        Id(c.UserId),
                        templateNames[c.UserId],
                        c.Origin,
                        c.Action,
                        c.Mode,
                        template_id,
                        c.Name,
                        c.SourceTemplateId is { } t ? Id(t) : null,
                        c.SourceStockpileId is { } s ? Id(s) : null,
                        Rows(c.Entries)
                    )),
                ],
                templateChanges.Count
            );
        });

    private long Guild => (long)Context.GuildId!.Value;

    private TargetActor Actor => new(Context.CallerId!.Value, "mcp");

    /// <summary>Refuses a stockpile that the guild cannot read, as the search tools hide
    /// it.</summary>
    private async Task EnsureVisibleAsync(Guid stockpileId, CancellationToken cancellationToken)
    {
        if (await targets.GetAsync(Guild, stockpileId, cancellationToken) is null)
            throw new McpDeniedException(McpProblem.NotVisible());
    }

    private IReadOnlyList<TargetRow> Rows(IReadOnlyList<TargetEntry> entries) =>
        [
            .. entries.Select(e => new TargetRow(
                e.CodeName,
                catalog.DisplayName(e.CodeName),
                e.Crated,
                e.Minimum,
                e.Priority
            )),
        ];

    private async Task<TemplateResult> TemplateAsync(TemplateRecord t, CancellationToken token)
    {
        var names = await NamesAsync([t.UpdatedBy], token);
        return new(
            Id(t.TemplateId),
            t.Name,
            t.UpdatedAt,
            Id(t.UpdatedBy),
            names[t.UpdatedBy],
            Rows(t.Entries)
        );
    }

    private Task<IReadOnlyDictionary<ulong, string?>> NamesAsync(
        IEnumerable<ulong> userIds,
        CancellationToken token
    ) => members.GetAsync(Context.GuildId!.Value, userIds, token);

    private static IReadOnlyList<TargetEntry> Entries(TargetArgument[] entries) =>
        [.. entries.Select(e => new TargetEntry(e.CodeName, e.Crated, e.Minimum, e.Priority))];

    private static T Value<T>(TargetResult<T> result)
        where T : class => result.Value ?? throw new McpException(result.Refusal!);

    private static Guid ParseStockpile(string id) =>
        Guid.TryParse(id, out var value)
            ? value
            : throw new McpDeniedException(McpProblem.NotVisible());

    private static Guid ParseTemplate(string id) =>
        Guid.TryParse(id, out var value)
            ? value
            : throw new McpException("The guild has no template with this ID.");

    /// <summary>The mode of a change. A replace removes entries, so it needs
    /// <paramref name="confirm"/>.</summary>
    private static TargetMode ParseMode(string mode, bool confirm) =>
        mode switch
        {
            "merge" => TargetMode.Merge,
            "replace" when confirm => TargetMode.Replace,
            "replace" => throw new McpException(
                "A replace needs confirm true after the user accepts it."
            ),
            _ => throw new McpException("The mode is merge or replace."),
        };

    private static string Id(Guid id) => id.ToString();

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
