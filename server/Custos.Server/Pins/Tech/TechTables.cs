using Custos.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Custos.Server.Pins.Tech;

/// <summary>Current state. One row for each structure with tech.</summary>
public sealed class StructureTech
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }

    /// <summary>The ID of the <see cref="TechVersion"/> of the progress, or <c>null</c> when no
    /// version matched.</summary>
    public string? Version { get; set; }

    /// <summary>The progress of each tech item in percent, in the order of the file.</summary>
    public required short[] Progress { get; set; }

    public required DateTimeOffset ObservedAt { get; set; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required byte[] ContentHash { get; set; }
}

/// <summary>History. One row for each change of the tech of a structure. One partition for each
/// war.</summary>
public sealed class StructureTechChange
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }
    public required DateTimeOffset ObservedAt { get; init; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required Guid UploadId { get; init; }
    public string? Version { get; init; }
    public required short[] Progress { get; init; }
}

internal sealed class StructureTechConfiguration : IEntityTypeConfiguration<StructureTech>
{
    public void Configure(EntityTypeBuilder<StructureTech> e)
    {
        e.ToTable("structure_tech");
        e.HasKey(t => new
        {
            t.GuildId,
            t.WarId,
            t.StructureId,
        });
        e.HasOne<Structure>()
            .WithMany()
            .HasForeignKey(t => new
            {
                t.GuildId,
                t.WarId,
                t.StructureId,
            })
            .OnDelete(DeleteBehavior.NoAction);
    }
}

/// <summary>No foreign keys, so that the server can drop the partition of a war alone.</summary>
internal sealed class StructureTechChangeConfiguration
    : IEntityTypeConfiguration<StructureTechChange>
{
    public void Configure(EntityTypeBuilder<StructureTechChange> e)
    {
        e.ToTable("structure_tech_changes");
        e.HasKey(t => new
        {
            t.GuildId,
            t.WarId,
            t.StructureId,
            t.ObservedAt,
        });
    }
}
