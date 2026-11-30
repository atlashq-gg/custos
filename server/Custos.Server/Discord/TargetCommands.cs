using Custos.Server.Storage;
using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

namespace Custos.Server.Discord;

public sealed partial class CustosCommands
{
    public const string StockpileOption = "stockpile";
    public const string TemplateOption = "template";

    /// <summary>
    /// <c>/custos targets</c>: the targets of a stockpile (issue #63). A change needs the access
    /// <c>targets</c>, and a view needs the access <c>read</c>. The commands act on the stockpiles
    /// of the current war.
    /// </summary>
    [SubSlashCommand("targets", "The targets of a stockpile")]
    public sealed class TargetCommands(StockpileTargets targets, TargetReplies replies)
        : ApplicationCommandModule<ApplicationCommandContext>
    {
        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Read)]
        [SubSlashCommand("view", "Show the targets of a stockpile, and attach them as a file")]
        public async Task<InteractionMessageProperties> ViewAsync(
            [SlashCommandParameter(
                Name = StockpileOption,
                Description = "The stockpile",
                AutocompleteProviderType = typeof(StockpileAutocomplete)
            )]
                string stockpile
        )
        {
            if (await replies.StockpileAsync(Context.Interaction, stockpile) is not { } found)
                return TargetReplies.Text(TargetReplies.NoStockpile);
            var entries = await targets.GetAsync(Guild, found.StockpileId, default) ?? [];
            return replies.Show(
                $"The targets of {found.Name}.",
                entries,
                $"custos-targets-{found.StockpileId}.json"
            );
        }

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Targets)]
        [SubSlashCommand("set", "Change the targets of a stockpile from a file")]
        public async Task SetAsync(
            [SlashCommandParameter(
                Name = StockpileOption,
                Description = "The stockpile",
                AutocompleteProviderType = typeof(StockpileAutocomplete)
            )]
                string stockpile,
            [SlashCommandParameter(Name = "file", Description = "The targets (JSON)")]
                Attachment file,
            [SlashCommandParameter(
                Name = "mode",
                Description = "Merge: change the entries of the file. Replace: the full list."
            )]
                TargetMode mode = TargetMode.Merge
        ) => await TargetReplies.DeferAsync(Context.Interaction, async () =>
            {
                if (await replies.StockpileAsync(Context.Interaction, stockpile) is not { } found)
                    return TargetReplies.Text(TargetReplies.NoStockpile);
                var (entries, refusal) = await replies.ReadAsync(file);
                if (entries is null)
                    return TargetReplies.Text($"The server did not change the targets. {refusal}");
                var result = await targets.SetAsync(
                    Guild,
                    found.StockpileId,
                    entries,
                    mode,
                    Actor,
                    default
                );
                return replies.Changed(result, found, $"custos-targets-{found.StockpileId}.json");
            });

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Targets)]
        [SubSlashCommand("apply", "Change the targets of a stockpile with a template")]
        public async Task<InteractionMessageProperties> ApplyAsync(
            [SlashCommandParameter(
                Name = StockpileOption,
                Description = "The stockpile",
                AutocompleteProviderType = typeof(StockpileAutocomplete)
            )]
                string stockpile,
            [SlashCommandParameter(
                Name = TemplateOption,
                Description = "The template",
                AutocompleteProviderType = typeof(TemplateAutocomplete)
            )]
                string template,
            [SlashCommandParameter(
                Name = "mode",
                Description = "Merge: change the entries of the template. Replace: the full list."
            )]
                TargetMode mode = TargetMode.Merge
        )
        {
            if (await replies.StockpileAsync(Context.Interaction, stockpile) is not { } found)
                return TargetReplies.Text(TargetReplies.NoStockpile);
            if (await replies.TemplateAsync(Guild, template) is not { } templateId)
                return TargetReplies.Text(TargetReplies.NoTemplate);
            var result = await targets.ApplyAsync(
                Guild,
                found.StockpileId,
                templateId,
                mode,
                Actor,
                default
            );
            return replies.Changed(result, found, $"custos-targets-{found.StockpileId}.json");
        }

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Read)]
        [SubSlashCommand("history", "Show the latest changes of the targets of a stockpile")]
        public async Task<InteractionMessageProperties> HistoryAsync(
            [SlashCommandParameter(
                Name = StockpileOption,
                Description = "The stockpile",
                AutocompleteProviderType = typeof(StockpileAutocomplete)
            )]
                string stockpile
        )
        {
            if (await replies.StockpileAsync(Context.Interaction, stockpile) is not { } found)
                return TargetReplies.Text(TargetReplies.NoStockpile);
            var changes = await targets.StockpileHistoryAsync(
                Guild,
                found.StockpileId,
                TargetReplies.HistoryLimit,
                default
            );
            return TargetReplies.Text(
                TargetReplies.History(
                    $"The latest changes of the targets of {found.Name}.",
                    changes.Select(c =>
                        TargetReplies.Change(
                            c.ChangedAt,
                            c.UserId,
                            c.TemplateName is null ? c.Action : $"{c.Action} {c.TemplateName}",
                            c.Mode,
                            c.Entries.Count
                        )
                    )
                )
            );
        }

        private long Guild => (long)Context.Interaction.GuildId!.Value;

        private TargetActor Actor => new(Context.User.Id, "discord");
    }

    /// <summary>
    /// <c>/custos template</c>: the target templates of the guild (issue #63). A change needs the
    /// access <c>targets</c>, and a view needs the access <c>read</c>.
    /// </summary>
    [SubSlashCommand("template", "The target templates of the guild")]
    public sealed class TemplateCommands(StockpileTargets targets, TargetReplies replies)
        : ApplicationCommandModule<ApplicationCommandContext>
    {
        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Read)]
        [SubSlashCommand("list", "List the target templates of the guild")]
        public async Task<InteractionMessageProperties> ListAsync()
        {
            var templates = await targets.ListTemplatesAsync(Guild, default);
            return TargetReplies.Text(
                templates.Count == 0
                    ? "The guild has no target templates."
                    : TargetReplies.Lines(
                        "The target templates of the guild.",
                        templates.Select(t =>
                            $"- {t.Name}: {t.Entries.Count} "
                            + (t.Entries.Count == 1 ? "entry" : "entries")
                        )
                    )
            );
        }

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Read)]
        [SubSlashCommand("view", "Show a template, and attach it as a file")]
        public async Task<InteractionMessageProperties> ViewAsync(
            [SlashCommandParameter(
                Name = TemplateOption,
                Description = "The template",
                AutocompleteProviderType = typeof(TemplateAutocomplete)
            )]
                string template
        )
        {
            if (
                await replies.TemplateAsync(Guild, template) is not { } templateId
                || await targets.FindTemplateAsync(Guild, templateId, default) is not { } found
            )
            {
                return TargetReplies.Text(TargetReplies.NoTemplate);
            }
            return replies.Show(
                $"The template {found.Name}.",
                found.Entries,
                $"custos-template-{found.TemplateId}.json"
            );
        }

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Targets)]
        [SubSlashCommand(
            "create",
            "Make a template from a file, from the targets of a stockpile, or from a template"
        )]
        public async Task CreateAsync(
            [SlashCommandParameter(
                Name = "name",
                Description = "The name of the template",
                MaxLength = StructureLabels.MaxLength
            )]
                string name,
            [SlashCommandParameter(Name = "file", Description = "The targets (JSON)")]
                Attachment? file = null,
            [SlashCommandParameter(
                Name = StockpileOption,
                Description = "A stockpile to copy the targets from",
                AutocompleteProviderType = typeof(StockpileAutocomplete)
            )]
                string? stockpile = null,
            [SlashCommandParameter(
                Name = "from",
                Description = "A template to copy",
                AutocompleteProviderType = typeof(TemplateAutocomplete)
            )]
                string? from = null
        ) => await TargetReplies.DeferAsync(Context.Interaction, async () =>
            {
                if (
                    (file is null ? 0 : 1) + (stockpile is null ? 0 : 1) + (from is null ? 0 : 1)
                    != 1
                )
                {
                    return TargetReplies.Text("Give one of the options file, stockpile, and from.");
                }

                TargetResult<TemplateRecord> result;
                if (stockpile is not null)
                {
                    if (
                        await replies.StockpileAsync(Context.Interaction, stockpile)
                        is not { } found
                    )
                    {
                        return TargetReplies.Text(TargetReplies.NoStockpile);
                    }
                    result = await targets.CopyToTemplateAsync(
                        Guild,
                        name,
                        found.StockpileId,
                        Actor,
                        default
                    );
                }
                else if (from is not null)
                {
                    if (await replies.TemplateAsync(Guild, from) is not { } source)
                        return TargetReplies.Text(TargetReplies.NoTemplate);
                    result = await targets.ForkTemplateAsync(Guild, name, source, Actor, default);
                }
                else
                {
                    var (entries, refusal) = await replies.ReadAsync(file!);
                    if (entries is null)
                    {
                        return TargetReplies.Text(
                            $"The server did not make the template. {refusal}"
                        );
                    }
                    result = await targets.CreateTemplateAsync(
                        Guild,
                        name,
                        entries,
                        Actor,
                        default
                    );
                }
                return replies.TemplateChanged(result, "made");
            });

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Targets)]
        [SubSlashCommand("update", "Change the entries of a template from a file")]
        public async Task UpdateAsync(
            [SlashCommandParameter(
                Name = TemplateOption,
                Description = "The template",
                AutocompleteProviderType = typeof(TemplateAutocomplete)
            )]
                string template,
            [SlashCommandParameter(Name = "file", Description = "The targets (JSON)")]
                Attachment file,
            [SlashCommandParameter(
                Name = "mode",
                Description = "Merge: change the entries of the file. Replace: the full list."
            )]
                TargetMode mode = TargetMode.Merge
        ) => await TargetReplies.DeferAsync(Context.Interaction, async () =>
            {
                if (await replies.TemplateAsync(Guild, template) is not { } templateId)
                    return TargetReplies.Text(TargetReplies.NoTemplate);
                var (entries, refusal) = await replies.ReadAsync(file);
                if (entries is null)
                    return TargetReplies.Text($"The server did not change the template. {refusal}");
                var result = await targets.UpdateTemplateAsync(
                    Guild,
                    templateId,
                    entries,
                    mode,
                    Actor,
                    default
                );
                return replies.TemplateChanged(result, "changed");
            });

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Targets)]
        [SubSlashCommand("rename", "Rename a template")]
        public async Task<InteractionMessageProperties> RenameAsync(
            [SlashCommandParameter(
                Name = TemplateOption,
                Description = "The template",
                AutocompleteProviderType = typeof(TemplateAutocomplete)
            )]
                string template,
            [SlashCommandParameter(
                Name = "name",
                Description = "The new name",
                MaxLength = StructureLabels.MaxLength
            )]
                string name
        )
        {
            if (await replies.TemplateAsync(Guild, template) is not { } templateId)
                return TargetReplies.Text(TargetReplies.NoTemplate);
            var result = await targets.RenameTemplateAsync(Guild, templateId, name, Actor, default);
            return replies.TemplateChanged(result, "renamed");
        }

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Targets)]
        [SubSlashCommand("delete", "Delete a template. The stockpiles keep their targets.")]
        public async Task<InteractionMessageProperties> DeleteAsync(
            [SlashCommandParameter(
                Name = TemplateOption,
                Description = "The template",
                AutocompleteProviderType = typeof(TemplateAutocomplete)
            )]
                string template
        )
        {
            if (await replies.TemplateAsync(Guild, template) is not { } templateId)
                return TargetReplies.Text(TargetReplies.NoTemplate);
            var result = await targets.DeleteTemplateAsync(Guild, templateId, Actor, default);
            return TargetReplies.Text(
                result.Value is { } deleted
                    ? $"The server deleted the template {deleted.Name}. Its ID for the history is "
                        + $"{deleted.TemplateId}."
                    : $"The server did not delete the template. {result.Refusal}"
            );
        }

        [RequireGuildAccess<ApplicationCommandContext>(GuildAccess.Read)]
        [SubSlashCommand("history", "Show the latest changes of a template")]
        public async Task<InteractionMessageProperties> HistoryAsync(
            [SlashCommandParameter(
                Name = TemplateOption,
                Description = "The template, or the ID of a deleted template",
                AutocompleteProviderType = typeof(TemplateAutocomplete)
            )]
                string template
        )
        {
            // The ID of a deleted template still has its history.
            if (
                (
                    Guid.TryParse(template, out var id)
                        ? id
                        : await replies.TemplateAsync(Guild, template)
                )
                is not { } templateId
            )
            {
                return TargetReplies.Text(TargetReplies.NoTemplate);
            }
            var changes = await targets.TemplateHistoryAsync(
                Guild,
                templateId,
                TargetReplies.HistoryLimit,
                default
            );
            return TargetReplies.Text(
                changes.Count == 0
                    ? TargetReplies.NoTemplate
                    : TargetReplies.History(
                        $"The latest changes of the template {changes[0].Name}.",
                        changes.Select(c =>
                            TargetReplies.Change(
                                c.ChangedAt,
                                c.UserId,
                                $"{c.Action} {c.Name}",
                                c.Mode,
                                c.Entries.Count
                            )
                        )
                    )
            );
        }

        private long Guild => (long)Context.Interaction.GuildId!.Value;

        private TargetActor Actor => new(Context.User.Id, "discord");
    }
}
