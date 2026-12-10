using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Custos.Server.Storage;

/// <summary>
/// The database of the server, PostgreSQL. The names of tables and columns are in snake_case. The
/// history tables have one partition for each war (<see cref="WarRegistry"/>), so the migration
/// creates them with SQL.
/// </summary>
public sealed class CustosDbContext(DbContextOptions<CustosDbContext> options) : DbContext(options)
{
    /// <summary>The name of the connection string, and of the database in the AppHost.</summary>
    public const string ConnectionName = "custos";

    public DbSet<War> Wars => Set<War>();
    public DbSet<Upload> Uploads => Set<Upload>();
    public DbSet<MemberPoints> MemberPoints => Set<MemberPoints>();
    public DbSet<Structure> Structures => Set<Structure>();
    public DbSet<Stockpile> Stockpiles => Set<Stockpile>();
    public DbSet<StockpileEntry> StockpileEntries => Set<StockpileEntry>();
    public DbSet<StockpileChange> StockpileChanges => Set<StockpileChange>();
    public DbSet<StructureChange> StructureChanges => Set<StructureChange>();
    public DbSet<GuildSettingsRow> GuildSettings => Set<GuildSettingsRow>();
    public DbSet<MapRegion> MapRegions => Set<MapRegion>();
    public DbSet<MapPlace> MapPlaces => Set<MapPlace>();
    public DbSet<MapItem> MapItems => Set<MapItem>();
    public DbSet<StructureTech> StructureTech => Set<StructureTech>();
    public DbSet<StructureTechChange> StructureTechChanges => Set<StructureTechChange>();
    public DbSet<Tunnel> Tunnels => Set<Tunnel>();
    public DbSet<TunnelChange> TunnelChanges => Set<TunnelChange>();
    public DbSet<Facility> Facilities => Set<Facility>();
    public DbSet<FacilityChange> FacilityChanges => Set<FacilityChange>();
    public DbSet<FactoryQueues> FactoryQueues => Set<FactoryQueues>();
    public DbSet<FactoryQueuesChange> FactoryQueuesChanges => Set<FactoryQueuesChange>();
    public DbSet<FactoryBatch> FactoryBatches => Set<FactoryBatch>();
    public DbSet<ProductionRequest> ProductionRequests => Set<ProductionRequest>();
    public DbSet<ProductionRequestBatch> ProductionRequestBatches => Set<ProductionRequestBatch>();
    public DbSet<RefineryQueue> RefineryQueues => Set<RefineryQueue>();
    public DbSet<RefineryQueueChange> RefineryQueueChanges => Set<RefineryQueueChange>();
    public DbSet<RefinerySubmission> RefinerySubmissions => Set<RefinerySubmission>();
    public DbSet<Field> Fields => Set<Field>();
    public DbSet<FieldChange> FieldChanges => Set<FieldChange>();
    public DbSet<StockpileTargetsRow> StockpileTargets => Set<StockpileTargetsRow>();
    public DbSet<TargetTemplate> TargetTemplates => Set<TargetTemplate>();
    public DbSet<StockpileTargetChange> StockpileTargetChanges => Set<StockpileTargetChange>();
    public DbSet<TargetTemplateChange> TargetTemplateChanges => Set<TargetTemplateChange>();

    /// <summary>Adds the options that the server and the design-time factory share.</summary>
    public static void Configure(DbContextOptionsBuilder options) =>
        options.UseSnakeCaseNamingConvention();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<War>(e =>
        {
            e.HasKey(w => w.WarId);
            e.Property(w => w.WarId).ValueGeneratedNever();
        });

        model.Entity<Upload>(e =>
        {
            e.HasKey(u => new
            {
                u.GuildId,
                u.WarId,
                u.UploadId,
            });
            e.HasOne<War>()
                .WithMany()
                .HasForeignKey(u => u.WarId)
                .OnDelete(DeleteBehavior.NoAction);
            // The leaderboard of a war and of the last 7 days.
            e.HasIndex(u => new
            {
                u.GuildId,
                u.WarId,
                u.ReceivedAt,
            });
        });

        model.Entity<MemberPoints>(e =>
        {
            e.HasKey(p => new
            {
                p.GuildId,
                p.DiscordUserId,
                p.Board,
            });
        });

        model.Entity<Structure>(e =>
        {
            e.HasKey(s => new
            {
                s.GuildId,
                s.WarId,
                s.StructureId,
            });
            e.Property(s => s.Details).HasColumnType("jsonb");
            e.HasOne<War>()
                .WithMany()
                .HasForeignKey(s => s.WarId)
                .OnDelete(DeleteBehavior.NoAction);
        });

        model.Entity<Stockpile>(e =>
        {
            e.HasKey(s => new
            {
                s.GuildId,
                s.WarId,
                s.StockpileId,
            });
            e.HasOne<Structure>()
                .WithMany()
                .HasForeignKey(s => new
                {
                    s.GuildId,
                    s.WarId,
                    s.StructureId,
                })
                .OnDelete(DeleteBehavior.NoAction);
        });

        model.Entity<StockpileEntry>(e =>
        {
            e.HasKey(s => new
            {
                s.GuildId,
                s.WarId,
                s.StockpileId,
                s.Category,
                s.CodeName,
            });
            e.HasOne<Stockpile>()
                .WithMany()
                .HasForeignKey(s => new
                {
                    s.GuildId,
                    s.WarId,
                    s.StockpileId,
                })
                .OnDelete(DeleteBehavior.Cascade);
        });

        // No foreign keys, so that the server can drop the partition of a war alone.
        model.Entity<StockpileChange>(e =>
        {
            e.HasKey(s => new
            {
                s.GuildId,
                s.WarId,
                s.StockpileId,
                s.ObservedAt,
            });
            e.Property(s => s.Entries).HasColumnType("jsonb");
        });

        model.Entity<MapRegion>(e =>
        {
            e.HasKey(r => new { r.WarId, r.Region });
            e.HasOne<War>()
                .WithMany()
                .HasForeignKey(r => r.WarId)
                .OnDelete(DeleteBehavior.NoAction);
        });

        model.Entity<MapPlace>(e =>
        {
            e.HasKey(p => new
            {
                p.WarId,
                p.Region,
                p.PlaceIndex,
            });
            e.HasOne<MapRegion>()
                .WithMany()
                .HasForeignKey(p => new { p.WarId, p.Region })
                .OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<MapItem>(e =>
        {
            e.HasKey(i => new
            {
                i.WarId,
                i.Region,
                i.ItemIndex,
            });
            e.HasOne<MapRegion>()
                .WithMany()
                .HasForeignKey(i => new { i.WarId, i.Region })
                .OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<GuildSettingsRow>(e =>
        {
            e.ToTable("guild_settings");
            e.HasKey(s => s.GuildId);
            e.Property(s => s.GuildId).ValueGeneratedNever();
            e.Property(s => s.Document).HasColumnType("jsonb");
            // The reverse lookup of the shared guilds: document @> '{"Sharing": ...}'.
            e.HasIndex(s => s.Document).HasMethod("gin").HasOperators("jsonb_path_ops");
        });

        model.Entity<StructureChange>(e =>
        {
            e.HasKey(s => new
            {
                s.GuildId,
                s.WarId,
                s.StructureId,
                s.ObservedAt,
            });
            e.Property(s => s.Details).HasColumnType("jsonb");
        });

        model.Entity<StructureTech>(e =>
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
        });

        // No foreign keys, so that the server can drop the partition of a war alone.
        model.Entity<StructureTechChange>(e =>
        {
            e.ToTable("structure_tech_changes");
            e.HasKey(t => new
            {
                t.GuildId,
                t.WarId,
                t.StructureId,
                t.ObservedAt,
            });
        });

        model.Entity<Tunnel>(e =>
        {
            e.ToTable("structure_tunnels");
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
        });

        // No foreign keys, so that the server can drop the partition of a war alone.
        model.Entity<TunnelChange>(e =>
        {
            e.ToTable("structure_tunnel_changes");
            e.HasKey(t => new
            {
                t.GuildId,
                t.WarId,
                t.StructureId,
                t.ObservedAt,
            });
        });

        model.Entity<Facility>(e =>
        {
            e.ToTable("structure_facilities");
            e.HasKey(f => new
            {
                f.GuildId,
                f.WarId,
                f.StructureId,
            });
            e.HasOne<Structure>()
                .WithMany()
                .HasForeignKey(f => new
                {
                    f.GuildId,
                    f.WarId,
                    f.StructureId,
                })
                .OnDelete(DeleteBehavior.NoAction);
        });

        // No foreign keys, so that the server can drop the partition of a war alone.
        model.Entity<FacilityChange>(e =>
        {
            e.ToTable("structure_facility_changes");
            e.HasKey(f => new
            {
                f.GuildId,
                f.WarId,
                f.StructureId,
                f.ObservedAt,
            });
        });

        model.Entity<FactoryQueues>(e =>
        {
            e.ToTable("structure_factory_queues");
            e.HasKey(f => new
            {
                f.GuildId,
                f.WarId,
                f.StructureId,
            });
            // The name of the convention is longer than the 63 bytes of PostgreSQL.
            e.HasOne<Structure>()
                .WithMany()
                .HasForeignKey(f => new
                {
                    f.GuildId,
                    f.WarId,
                    f.StructureId,
                })
                .HasConstraintName("fk_structure_factory_queues_structures")
                .OnDelete(DeleteBehavior.NoAction);
        });

        // No foreign keys, so that the server can drop the partition of a war alone.
        model.Entity<FactoryQueuesChange>(e =>
        {
            e.ToTable("structure_factory_queue_changes");
            e.HasKey(f => new
            {
                f.GuildId,
                f.WarId,
                f.StructureId,
                f.ObservedAt,
            });
        });

        // No foreign keys, so that the server can drop the partition of a war alone.
        model.Entity<FactoryBatch>(e =>
        {
            e.ToTable("structure_factory_batches");
            e.HasKey(o => new
            {
                o.GuildId,
                o.WarId,
                o.StructureId,
                o.UserId,
                o.Category,
                o.StartedAt,
                o.Item,
            });
        });

        // One open request for each item of a guild in a war.
        model.Entity<ProductionRequest>(e =>
        {
            e.HasKey(r => new { r.GuildId, r.RequestId });
            e.HasIndex(r => new
                {
                    r.GuildId,
                    r.WarId,
                    r.CodeName,
                })
                .IsUnique()
                .HasFilter("state = 'open'");
            e.HasOne<War>()
                .WithMany()
                .HasForeignKey(r => r.WarId)
                .OnDelete(DeleteBehavior.NoAction);
        });

        // The name of the convention is longer than the 63 bytes of PostgreSQL.
        model.Entity<ProductionRequestBatch>(e =>
        {
            e.HasKey(b => new
            {
                b.GuildId,
                b.RequestId,
                b.StructureId,
                b.UserId,
                b.StartedAt,
            });
            e.HasOne<ProductionRequest>()
                .WithMany()
                .HasForeignKey(b => new { b.GuildId, b.RequestId })
                .HasConstraintName("fk_production_request_batches_production_requests")
                .OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<RefineryQueue>(e =>
        {
            e.ToTable("structure_refinery_queues");
            e.HasKey(r => new
            {
                r.GuildId,
                r.WarId,
                r.StructureId,
                r.UserId,
            });
            e.Property(r => r.Slots).HasColumnType("jsonb");
            // The name of the convention is longer than the 63 bytes of PostgreSQL.
            e.HasOne<Structure>()
                .WithMany()
                .HasForeignKey(r => new
                {
                    r.GuildId,
                    r.WarId,
                    r.StructureId,
                })
                .HasConstraintName("fk_structure_refinery_queues_structures")
                .OnDelete(DeleteBehavior.NoAction);
        });

        // No foreign keys, so that the server can drop the partition of a war alone.
        model.Entity<RefineryQueueChange>(e =>
        {
            e.ToTable("structure_refinery_queue_changes");
            e.HasKey(r => new
            {
                r.GuildId,
                r.WarId,
                r.StructureId,
                r.UserId,
                r.ObservedAt,
            });
            e.Property(r => r.Slots).HasColumnType("jsonb");
        });

        // No foreign keys, so that the server can drop the partition of a war alone.
        model.Entity<RefinerySubmission>(e =>
        {
            e.ToTable("structure_refinery_submissions");
            e.HasKey(r => new
            {
                r.GuildId,
                r.WarId,
                r.StructureId,
                r.UserId,
                r.ObservedAt,
                r.Recipe,
            });
        });

        model.Entity<Field>(e =>
        {
            e.ToTable("structure_fields");
            e.HasKey(f => new
            {
                f.GuildId,
                f.WarId,
                f.StructureId,
            });
            e.HasOne<Structure>()
                .WithMany()
                .HasForeignKey(f => new
                {
                    f.GuildId,
                    f.WarId,
                    f.StructureId,
                })
                .OnDelete(DeleteBehavior.NoAction);
        });

        // No foreign keys, so that the server can drop the partition of a war alone.
        model.Entity<FieldChange>(e =>
        {
            e.ToTable("structure_field_changes");
            e.HasKey(f => new
            {
                f.GuildId,
                f.WarId,
                f.StructureId,
                f.ObservedAt,
            });
        });

        model.Entity<StockpileTargetsRow>(e =>
        {
            e.ToTable("stockpile_targets");
            e.HasKey(t => new
            {
                t.GuildId,
                t.WarId,
                t.StockpileId,
            });
            e.Property(t => t.Entries).HasColumnType("jsonb");
            e.HasOne<War>()
                .WithMany()
                .HasForeignKey(t => t.WarId)
                .OnDelete(DeleteBehavior.NoAction);
        });

        // The migration adds the unique index on lower(name).
        model.Entity<TargetTemplate>(e =>
        {
            e.HasKey(t => new { t.GuildId, t.TemplateId });
            e.Property(t => t.Entries).HasColumnType("jsonb");
        });

        // No foreign keys, so that the server can drop the partition of a war alone.
        model.Entity<StockpileTargetChange>(e =>
        {
            e.HasKey(c => new
            {
                c.GuildId,
                c.WarId,
                c.StockpileId,
                c.ChangeId,
            });
            e.Property(c => c.Entries).HasColumnType("jsonb");
        });

        // No foreign key, so that the history of a template stays after its delete.
        model.Entity<TargetTemplateChange>(e =>
        {
            e.HasKey(c => new
            {
                c.GuildId,
                c.TemplateId,
                c.ChangeId,
            });
            e.Property(c => c.Entries).HasColumnType("jsonb");
        });
    }
}

/// <summary>Creates the context for <c>dotnet ef</c>. A migration needs no connection.</summary>
internal sealed class CustosDbContextDesignTimeFactory
    : IDesignTimeDbContextFactory<CustosDbContext>
{
    public CustosDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CustosDbContext>().UseNpgsql();
        CustosDbContext.Configure(options);
        return new CustosDbContext(options.Options);
    }
}
