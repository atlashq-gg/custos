using Custos.Server.MapData;
using Custos.Server.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Custos.Server.Pins;

/// <summary>The content of one workflow in a pin.</summary>
public sealed record WorkflowContent(IPinWorkflow Workflow, object Content);

/// <summary>A pin and the content that each workflow read in it.</summary>
public sealed record ReadPin(PinnedItem Item, IReadOnlyList<WorkflowContent> Contents);

/// <summary>
/// All registered pin workflows, for the upload pipeline and the search tools. The order of the
/// workflows is the order of their registration.
/// </summary>
public sealed class PinWorkflows(IEnumerable<IPinWorkflow> workflows)
{
    private readonly IReadOnlyList<IPinWorkflow> _workflows = [.. workflows];

    /// <summary>The detail members that a workflow holds in its own tables.</summary>
    public IReadOnlySet<string> ClaimedMembers { get; } =
        workflows.SelectMany(w => w.ClaimedMembers).ToHashSet(StringComparer.Ordinal);

    public IEnumerable<Type> HistoryEntities => _workflows.SelectMany(w => w.HistoryEntities);

    /// <summary>The workflows with a section, by name.</summary>
    public IReadOnlyDictionary<string, PinSection> Sections =>
        _workflows
            .Where(w => w.Section is not null)
            .ToDictionary(w => w.Name, w => w.Section!, StringComparer.Ordinal);

    /// <summary>Gives each pin to each workflow that reads its code name.</summary>
    /// <exception cref="GvasFormatException">A pin has an invalid value.</exception>
    public IReadOnlyList<ReadPin> Read(IReadOnlyList<PinnedItem> items) =>
        [
            .. items.Select(item => new ReadPin(
                item,
                [
                    .. _workflows
                        .Where(w => w.CodeNames?.Contains(item.CodeName) ?? true)
                        .Select(w => (Workflow: w, Content: w.Read(item)))
                        .Where(c => c.Content is not null)
                        .Select(c => new WorkflowContent(c.Workflow, c.Content!)),
                ]
            )),
        ];

    public async Task BeginAsync(
        Upload upload,
        IReadOnlyCollection<Guid> structureIds,
        CancellationToken cancellationToken
    )
    {
        foreach (var workflow in _workflows)
            await workflow.BeginAsync(upload, structureIds, cancellationToken);
    }

    public async Task PublishAsync(Upload upload, CancellationToken cancellationToken)
    {
        foreach (var workflow in _workflows)
            await workflow.PublishAsync(upload, cancellationToken);
    }

    /// <summary>The sections of each workflow, by structure ID, then by the name of the
    /// workflow.</summary>
    public async Task<IReadOnlyDictionary<Guid, Dictionary<string, object>>> SectionsAsync(
        Guid warId,
        IReadOnlyCollection<(long GuildId, Guid StructureId)> structures,
        CancellationToken cancellationToken
    )
    {
        Dictionary<Guid, Dictionary<string, object>> sections = [];
        if (structures.Count == 0)
            return sections;

        foreach (var workflow in _workflows)
        {
            var found = await workflow.SectionsAsync(warId, structures, cancellationToken);
            foreach (var (structureId, section) in found)
            {
                if (!sections.TryGetValue(structureId, out var byName))
                    sections[structureId] = byName = new Dictionary<string, object>(
                        StringComparer.Ordinal
                    );
                byName[workflow.Name] = section;
            }
        }

        return sections;
    }
}

internal static class PinServices
{
    /// <summary>Registers a pin workflow, as itself and as <see cref="IPinWorkflow"/>, in the
    /// scope of a request.</summary>
    public static IServiceCollection AddPinWorkflow<T>(this IServiceCollection services)
        where T : class, IPinWorkflow
    {
        services.TryAddScoped<PinWorkflows>();
        services.AddScoped<T>();
        services.AddScoped<IPinWorkflow>(provider => provider.GetRequiredService<T>());
        return services;
    }
}
