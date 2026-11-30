using Custos.Server.MapData;
using Custos.Server.Storage;

namespace Custos.Server.Pins;

/// <summary>A pin of an upload in the war of the upload, as a workflow observes it.</summary>
/// <param name="Upload">The upload.</param>
/// <param name="StructureId">See <see cref="EntityIds.Structure"/>.</param>
/// <param name="Item">The pin.</param>
/// <param name="SeenAt"><see cref="PinnedItem.LastUpdated"/> in the precision of the
/// database.</param>
public sealed record PinContext(
    Upload Upload,
    Guid StructureId,
    PinnedItem Item,
    DateTimeOffset SeenAt
);

/// <summary>What the section of a workflow in <c>find_structures</c> holds. The server card names
/// each section, and the result of a search explains each section of its page with <paramref
/// name="Legend"/>. Thus the tool description does not grow with each workflow.</summary>
/// <param name="Legend">How to read the members of the section.</param>
/// <param name="Summary">What the section is about, after its name in the card. Omit it when the
/// name is sufficient, for example <c>bunker_tech</c>.</param>
public sealed record PinSection(string Legend, string? Summary = null);

/// <summary>
/// A workflow for the data of pins. The upload pipeline calls it, and it does not know the other
/// workflows. Implement <see cref="PinWorkflow{TContent}"/>, and register it with <see
/// cref="PinServices.AddPinWorkflow{T}"/>. A workflow is scoped: one instance serves one upload or
/// one tool call.
/// </summary>
public interface IPinWorkflow
{
    /// <summary>The name, for logs and for the section in <c>find_structures</c>. Lowercase, with
    /// <c>_</c> between words.</summary>
    string Name { get; }

    /// <summary>What the section of the workflow in <c>find_structures</c> holds, or
    /// <c>null</c> when the workflow gives no section.</summary>
    PinSection? Section { get; }

    /// <summary>The code names of the pins that the workflow reads, or <c>null</c> for all
    /// pins.</summary>
    IReadOnlySet<string>? CodeNames { get; }

    /// <summary>The detail members that the tables of the workflow hold. <c>structures.details</c>
    /// does not keep them. This hides nothing from the workflows.</summary>
    IReadOnlyCollection<string> ClaimedMembers { get; }

    /// <summary>The entities of the history tables of the workflow. Each table has one partition
    /// for each war.</summary>
    IReadOnlyList<Type> HistoryEntities { get; }

    /// <summary>Reads the content of the workflow in a pin, or <c>null</c> when the pin has
    /// none.</summary>
    /// <exception cref="GvasFormatException">The pin has an invalid value.</exception>
    object? Read(PinnedItem item);

    /// <summary>Loads the current state of the structures of an upload, before the first
    /// observation.</summary>
    Task BeginAsync(
        Upload upload,
        IReadOnlyCollection<Guid> structureIds,
        CancellationToken cancellationToken
    );

    /// <summary>Observes the content of a pin, in the transaction of the upload.</summary>
    Task ObserveAsync(PinContext context, object content, CancellationToken cancellationToken);

    /// <summary>Publishes the events of the observed changes, after the commit.</summary>
    Task PublishAsync(Upload upload, CancellationToken cancellationToken);

    /// <summary>The sections of the structures for <c>find_structures</c>, by structure ID. A
    /// structure without a section is absent. Each key is the guild of the record and the
    /// structure.</summary>
    Task<IReadOnlyDictionary<Guid, object>> SectionsAsync(
        Guid warId,
        IReadOnlyCollection<(long GuildId, Guid StructureId)> structures,
        CancellationToken cancellationToken
    );
}

/// <summary>The base of a pin workflow with a typed content. See <see
/// cref="IPinWorkflow"/>.</summary>
public abstract class PinWorkflow<TContent> : IPinWorkflow
    where TContent : class
{
    private static readonly IReadOnlyDictionary<Guid, object> NoSections =
        new Dictionary<Guid, object>();

    public abstract string Name { get; }

    public virtual PinSection? Section => null;

    public virtual IReadOnlySet<string>? CodeNames => null;

    public virtual IReadOnlyCollection<string> ClaimedMembers => [];

    public virtual IReadOnlyList<Type> HistoryEntities => [];

    /// <inheritdoc cref="IPinWorkflow.Read"/>
    public abstract TContent? Read(PinnedItem item);

    public virtual Task BeginAsync(
        Upload upload,
        IReadOnlyCollection<Guid> structureIds,
        CancellationToken cancellationToken
    ) => Task.CompletedTask;

    /// <inheritdoc cref="IPinWorkflow.ObserveAsync"/>
    public abstract Task ObserveAsync(
        PinContext context,
        TContent content,
        CancellationToken cancellationToken
    );

    public virtual Task PublishAsync(Upload upload, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public virtual Task<IReadOnlyDictionary<Guid, object>> SectionsAsync(
        Guid warId,
        IReadOnlyCollection<(long GuildId, Guid StructureId)> structures,
        CancellationToken cancellationToken
    ) => Task.FromResult(NoSections);

    object? IPinWorkflow.Read(PinnedItem item) => Read(item);

    Task IPinWorkflow.ObserveAsync(
        PinContext context,
        object content,
        CancellationToken cancellationToken
    ) => ObserveAsync(context, (TContent)content, cancellationToken);
}
