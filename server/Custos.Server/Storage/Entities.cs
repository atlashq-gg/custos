namespace Custos.Server.Storage;

// The tables of issue #1 ("Extension: guild storage in server/"). guild_id, then war_id, start each
// key of guild data. wars is the only table without guild_id.

/// <summary>Reference data from the Foxhole war API. Not guild data.</summary>
public sealed class War
{
    public required Guid WarId { get; init; }
    public required string Shard { get; init; }
    public required int WarNumber { get; init; }
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>Set when the war API reports the next war.</summary>
    public DateTimeOffset? EndedAt { get; set; }

    public DateTimeOffset? ArchivedAt { get; set; }
    public DateTimeOffset? PurgedAt { get; set; }
}

/// <summary>One row for each accepted upload. The server does not keep the file.</summary>
public sealed class Upload
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }

    /// <summary>A UUID version 7.</summary>
    public required Guid UploadId { get; init; }

    /// <summary>The claim <c>sub</c> of the access token.</summary>
    public required string UserId { get; init; }

    /// <summary>The Discord user ID of the access token. Null for the rows of 0.1.0, and for a
    /// token without the claim when the Discord connection is off.</summary>
    public long? DiscordUserId { get; init; }

    public required DateTimeOffset ReceivedAt { get; init; }
    public required byte[] Sha256 { get; init; }
    public required int SizeBytes { get; init; }

    /// <summary>The stockpiles that the upload made newer: new, changed, or seen again. The
    /// leaderboard gives one point for each (<see cref="Leaderboard"/>). 0 for the rows from
    /// before the leaderboard.</summary>
    public int StockpilesRefreshed { get; set; }
}

/// <summary>The all-time points of a member in a guild on one board (<see cref="Leaderboard"/>).
/// The row stays across wars, so the purge of a war does not remove the points.</summary>
public sealed class MemberPoints
{
    public required long GuildId { get; init; }
    public required long DiscordUserId { get; init; }

    /// <summary>The board, and for the production board also a category: see <see
    /// cref="Leaderboard.BoardKey"/>.</summary>
    public required string Board { get; init; }

    public long Points { get; set; }

    /// <summary>The time of the last points.</summary>
    public DateTimeOffset LastEarnedAt { get; set; }
}

/// <summary>Current state. One row for each structure that a guild knows.</summary>
public sealed class Structure
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }

    /// <summary>See <see cref="EntityIds.Structure"/>.</summary>
    public required Guid StructureId { get; init; }

    /// <summary>The map name, for example <c>OriginHex</c>.</summary>
    public required string Region { get; init; }

    /// <summary><c>NormalizedMapCoords</c> as exact float32.</summary>
    public required float X { get; init; }

    public required float Y { get; init; }

    /// <summary>The structure type. A player can upgrade a structure, so it can change.</summary>
    public required string CodeName { get; set; }

    /// <summary>
    /// The label that the server generates for a new structure. It never changes. Null only for a
    /// row of 0.1.0 until <see cref="LabelBackfill"/> generates it.
    /// </summary>
    public string? GeneratedLabel { get; set; }

    /// <summary>The label that a user set. The label that shows is this label, or <see
    /// cref="GeneratedLabel"/> when it is null.</summary>
    public string? Label { get; set; }

    /// <summary><c>LastUpdated</c> of the state in this row.</summary>
    public required DateTimeOffset ObservedAt { get; set; }

    /// <summary>The latest <c>LastUpdated</c> with the same content.</summary>
    public required DateTimeOffset LastSeenAt { get; set; }

    public required byte[] ContentHash { get; set; }

    /// <summary>The members of the item details that have no table, as JSON.</summary>
    public required string Details { get; set; }
}

/// <summary>Current state. One row for each stockpile.</summary>
public sealed class Stockpile
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }

    /// <summary>See <see cref="EntityIds.Stockpile"/>.</summary>
    public required Guid StockpileId { get; init; }

    public required Guid StructureId { get; init; }

    /// <summary><c>null</c> for the public stockpile.</summary>
    public string? Name { get; init; }

    public required DateTimeOffset ObservedAt { get; set; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required byte[] ContentHash { get; set; }
}

/// <summary>Current state. The server replaces the entries of a stockpile when the stockpile
/// changes.</summary>
public sealed class StockpileEntry
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StockpileId { get; init; }

    /// <summary><c>item</c>, <c>item_crate</c>, <c>vehicle</c>, <c>vehicle_crate</c>,
    /// <c>structure</c>, or <c>structure_crate</c>.</summary>
    public required string Category { get; init; }

    public required string CodeName { get; init; }
    public required int Quantity { get; init; }
}

/// <summary>History. One row for each change of a stockpile. One partition for each war.</summary>
public sealed class StockpileChange
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StockpileId { get; init; }

    /// <summary><c>LastUpdated</c> of the first sighting of this state.</summary>
    public required DateTimeOffset ObservedAt { get; init; }

    /// <summary><c>LastUpdated</c> of the last sighting of this state.</summary>
    public required DateTimeOffset LastSeenAt { get; set; }

    public required Guid UploadId { get; init; }

    /// <summary>The entries by category, as JSON, for example <c>{"item_crate": {"RifleC":
    /// 20}}</c>.</summary>
    public required string Entries { get; init; }
}

/// <summary>History. One row for each change of a structure. One partition for each war.</summary>
public sealed class StructureChange
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }
    public required DateTimeOffset ObservedAt { get; init; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required Guid UploadId { get; init; }
    public required string CodeName { get; init; }
    public required string Details { get; init; }
}

/// <summary>
/// The settings document of a guild (<see cref="Discord.GuildSettings"/>). A guild without a row
/// has the default document.
/// </summary>
public sealed class GuildSettingsRow
{
    public required long GuildId { get; init; }

    /// <summary>The document as <c>jsonb</c>.</summary>
    public required string Document { get; set; }

    public required DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The Discord user ID of the last change.</summary>
    public required long UpdatedBy { get; set; }
}

/// <summary>Reference data: the map data of a region for one war, from the war API.</summary>
public sealed class MapRegion
{
    public required Guid WarId { get; init; }
    public required string Region { get; init; }

    /// <summary>The <c>ETag</c> of the static map data, for <c>If-None-Match</c> in the next
    /// war.</summary>
    public string? StaticEtag { get; init; }

    public required DateTimeOffset FetchedAt { get; init; }
}

/// <summary>A place name of a region: an entry of <c>mapTextItems</c> of the static map
/// data.</summary>
public sealed class MapPlace
{
    public required Guid WarId { get; init; }
    public required string Region { get; init; }
    public required int PlaceIndex { get; init; }
    public required string Name { get; init; }
    public required float X { get; init; }
    public required float Y { get; init; }

    /// <summary><c>mapMarkerType</c> is <c>Major</c>.</summary>
    public required bool Major { get; init; }
}

/// <summary>A map item of a region: an entry of <c>mapItems</c> of the public dynamic map data. A
/// structure at its coordinates is a world structure.</summary>
public sealed class MapItem
{
    public required Guid WarId { get; init; }
    public required string Region { get; init; }
    public required int ItemIndex { get; init; }
    public required int IconType { get; init; }
    public required float X { get; init; }
    public required float Y { get; init; }
}

/// <summary>Current state. One row for each structure with tech (<see
/// cref="Pins.Tech.TechWorkflow"/>).</summary>
public sealed class StructureTech
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }

    /// <summary>The ID of the tech version of the progress, or <c>null</c> when no version
    /// matched.</summary>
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

/// <summary>Current state. One row for each maintenance tunnel (<see
/// cref="Pins.Tunnels.TunnelWorkflow"/>).</summary>
public sealed class Tunnel
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }

    /// <summary>The ID of the tunnel version, or <c>null</c> when no version matched.</summary>
    public string? Version { get; set; }

    /// <summary><c>DetailValue</c> as in the file: a set bit is a category that is on.</summary>
    public required short FilterMask { get; set; }

    /// <summary><c>AltDetailValue</c> as in the file: the range in centimetres.</summary>
    public required short Range { get; set; }

    /// <summary>The Maintenance Supplies in the public stockpile (issue #228). <c>null</c> for a
    /// row from before the column.</summary>
    public int? Supplies { get; set; }

    public required DateTimeOffset ObservedAt { get; set; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required byte[] ContentHash { get; set; }
}

/// <summary>History. One row for each change of a maintenance tunnel. One partition for each
/// war.</summary>
public sealed class TunnelChange
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }
    public required DateTimeOffset ObservedAt { get; init; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required Guid UploadId { get; init; }
    public string? Version { get; init; }
    public required short FilterMask { get; init; }
    public required short Range { get; init; }

    /// <summary>See <see cref="Tunnel.Supplies"/>.</summary>
    public int? Supplies { get; init; }
}

/// <summary>Current state. One row for each production facility (<see
/// cref="Pins.Facilities.FacilityWorkflow"/>).</summary>
public sealed class Facility
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }

    /// <summary>The ID of the facility version, or <c>null</c> when no version matched.</summary>
    public string? Version { get; set; }

    /// <summary><c>AltDetailValue</c> as in the file: the item ID in the high byte, and the
    /// progress in percent in the low byte.</summary>
    public required short Production { get; set; }

    /// <summary><c>DetailValue</c> as in the file: the installed modification, or 0.</summary>
    public required short Modification { get; set; }

    public required DateTimeOffset ObservedAt { get; set; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required byte[] ContentHash { get; set; }
}

/// <summary>History. One row for each change of the production of a facility. One partition for
/// each war.</summary>
public sealed class FacilityChange
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }
    public required DateTimeOffset ObservedAt { get; init; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required Guid UploadId { get; init; }
    public string? Version { get; init; }
    public required short Production { get; init; }
    public required short Modification { get; init; }
}

/// <summary>Current state. The production queues of one factory (<see
/// cref="Pins.Factories.FactoryWorkflow"/>).</summary>
public sealed class FactoryQueues
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }

    /// <summary>The ID of the factory version, or <c>null</c> when no version matched.</summary>
    public string? Version { get; set; }

    /// <summary><c>Values</c>: the count of batches in the queue of each category.</summary>
    public required short[] Batches { get; set; }

    public required DateTimeOffset ObservedAt { get; set; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required byte[] ContentHash { get; set; }
}

/// <summary>History. One row for each change of the queues of a factory. One partition for each
/// war.</summary>
public sealed class FactoryQueuesChange
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }
    public required DateTimeOffset ObservedAt { get; init; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required Guid UploadId { get; init; }
    public string? Version { get; init; }
    public required short[] Batches { get; init; }
}

/// <summary>History. The crates of one item in a batch of one player at a factory (<see
/// cref="Pins.Factories.FactoryWorkflow"/>). A batch of more than one item has one row for each
/// item, with the same key otherwise. One partition for each war.</summary>
public sealed class FactoryBatch
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }

    /// <summary>The user who uploaded the batch: <see cref="Upload.UserId"/>.</summary>
    public required string UserId { get; init; }

    /// <summary>The name of the category in the version, or <c>category N</c>. A player has one
    /// batch in a category at a factory.</summary>
    public required string Category { get; init; }

    /// <summary>The first sighting of the batch.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>The position of the item in the category.</summary>
    public required short Item { get; init; }

    public long? DiscordUserId { get; init; }

    /// <summary>The ID of the factory version, or <c>null</c> when no version matched.</summary>
    public string? Version { get; init; }

    /// <summary>The code name of the item, or <c>null</c> when the version does not know
    /// it.</summary>
    public string? CodeName { get; init; }

    public required short Crates { get; init; }

    /// <summary>The estimate of the end: the first sighting plus the seconds left then. Later
    /// sightings do not change it. The pin shows at most 18 hours, so a longer batch ends
    /// later.</summary>
    public required DateTimeOffset FinishedAt { get; init; }

    public required DateTimeOffset LastSeenAt { get; set; }

    /// <summary>The seconds left at <see cref="LastSeenAt"/>.</summary>
    public required int LastSeconds { get; set; }

    /// <summary>The upload of the first sighting.</summary>
    public required Guid UploadId { get; init; }
}

/// <summary>Current state. A production request of a guild (issue #290): a goal of full queues
/// of one item of the Mass Production Factory, in one war. A guild has one open request for each
/// item in a war.</summary>
public sealed class ProductionRequest
{
    public required long GuildId { get; init; }

    /// <summary>A UUID version 7.</summary>
    public required Guid RequestId { get; init; }

    public required Guid WarId { get; init; }

    /// <summary>The name of the category in the version of the Mass Production Factory.</summary>
    public required string Category { get; init; }

    public required string CodeName { get; init; }

    /// <summary>The goal: the count of full queues, or <c>null</c> for an indefinite request,
    /// which counts the queues without a goal.</summary>
    public int? Queues { get; set; }

    /// <summary>The request has no goal, or had none when a member closed it. The close sets
    /// <see cref="Queues"/> to the done queues, so only this flag keeps the kind.</summary>
    public bool Indefinite { get; set; }

    /// <summary>The full queues that counted.</summary>
    public int Done { get; set; }

    /// <summary>The priority rank, 1 first.</summary>
    public int? Rank { get; set; }

    /// <summary><c>open</c>, <c>fulfilled</c>, or <c>cancelled</c>.</summary>
    public required string State { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The Discord user ID of the creator.</summary>
    public required long CreatedBy { get; init; }

    public required DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The Discord user ID of the last change.</summary>
    public required long UpdatedBy { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>The Discord user ID of the change that closed the request, or <c>null</c> when
    /// the last queue closed it.</summary>
    public long? ClosedBy { get; set; }
}

/// <summary>A full queue that counted for a production request: one batch (<see
/// cref="FactoryBatch"/>), with the member of the upload.</summary>
public sealed class ProductionRequestBatch
{
    public required long GuildId { get; init; }
    public required Guid RequestId { get; init; }
    public required Guid StructureId { get; init; }

    /// <summary>The user who uploaded the batch: <see cref="Upload.UserId"/>.</summary>
    public required string UserId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>The Discord user ID of the upload, or <c>null</c> without one.</summary>
    public long? DiscordUserId { get; init; }

    /// <summary>The crates of the batch: a full queue of the item.</summary>
    public required short Crates { get; init; }

    public required Guid UploadId { get; init; }
}

/// <summary>Current state. The queue and the outputs of one player at one refinery (<see
/// cref="Pins.Refineries.RefineryWorkflow"/>).</summary>
public sealed class RefineryQueue
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }

    /// <summary>The user who uploaded the queue: <see cref="Upload.UserId"/>.</summary>
    public required string UserId { get; init; }

    /// <summary>The Discord user ID of the user, when an upload has one.</summary>
    public long? DiscordUserId { get; set; }

    /// <summary>The squad of the queue, or <c>null</c> for a personal queue. A player has one
    /// queue at a refinery, but it can change.</summary>
    public int? SquadId { get; set; }

    /// <summary>The ID of the refinery version, or <c>null</c> when no version matched.</summary>
    public string? Version { get; set; }

    /// <summary>The slots as JSON (<see cref="Pins.Refineries.RefineryWorkflow.Json"/>).</summary>
    public required string Slots { get; set; }

    public required DateTimeOffset ObservedAt { get; set; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required byte[] ContentHash { get; set; }
}

/// <summary>History. One row for each change of the queue of a player at a refinery. One
/// partition for each war.</summary>
public sealed class RefineryQueueChange
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }
    public required string UserId { get; init; }
    public required DateTimeOffset ObservedAt { get; init; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required Guid UploadId { get; init; }
    public int? SquadId { get; init; }
    public string? Version { get; init; }
    public required string Slots { get; init; }
}

/// <summary>History. Source material that a player put in a refinery queue (<see
/// cref="Pins.Refineries.RefineryWorkflow"/>) between two sightings of the queue. One partition
/// for each war.</summary>
public sealed class RefinerySubmission
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }

    /// <summary>See <see cref="RefineryQueue.UserId"/>.</summary>
    public required string UserId { get; init; }

    /// <summary>The first sighting with the new source.</summary>
    public required DateTimeOffset ObservedAt { get; init; }

    /// <summary>The position of the recipe in the version.</summary>
    public required int Recipe { get; init; }

    public long? DiscordUserId { get; init; }
    public int? SquadId { get; init; }
    public string? Version { get; init; }

    /// <summary>The code name of the source material, or <c>null</c> when the version does not
    /// know the recipe.</summary>
    public string? SourceCodeName { get; init; }

    /// <summary>The last sighting before, or <c>null</c> for the first sighting of the queue. The
    /// player put the source in between this time and <see cref="ObservedAt"/>.</summary>
    public DateTimeOffset? PreviousSeenAt { get; init; }

    /// <summary>The rise of the source. The player put in at least this amount: the refinery
    /// uses source material between the sightings.</summary>
    public required int Submitted { get; init; }

    /// <summary>The amount when the queue ran without a stop between the sightings: the source
    /// minus the source of the last sighting that is left after the time. At least <see
    /// cref="Submitted"/>.</summary>
    public required int Estimated { get; init; }

    public required Guid UploadId { get; init; }
}

/// <summary>Current state. One row for each resource field (<see
/// cref="Pins.Fields.FieldWorkflow"/>).</summary>
public sealed class Field
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }

    /// <summary><c>DetailValue</c>: the resource nodes that remain. 0 is a depleted field, and an
    /// oil field always has 0.</summary>
    public required short Nodes { get; set; }

    /// <summary>The total in the harvesters at the field: the items of the public
    /// stockpile.</summary>
    public required int Stored { get; set; }

    /// <summary>The depletion: the first sighting at 0 nodes after a sighting with nodes. A spawn
    /// clears it. <c>null</c> when the server saw no depletion since the last spawn, and for an
    /// oil field.</summary>
    public DateTimeOffset? DepletedAt { get; set; }

    public required DateTimeOffset ObservedAt { get; set; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required byte[] ContentHash { get; set; }
}

/// <summary>History. One row for each change of a resource field. One partition for each
/// war.</summary>
public sealed class FieldChange
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StructureId { get; init; }
    public required DateTimeOffset ObservedAt { get; init; }
    public required DateTimeOffset LastSeenAt { get; set; }
    public required Guid UploadId { get; init; }
    public required short Nodes { get; init; }
    public required int Stored { get; init; }
}

/// <summary>
/// Current state. The targets of a guild for one stockpile in one war (<see
/// cref="StockpileTargets"/>). The stockpile can be a record of a guild that shares with this
/// guild, so the row has no foreign key to <see cref="Stockpile"/>.
/// </summary>
public sealed class StockpileTargetsRow
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StockpileId { get; init; }

    /// <summary>The entries as JSON (<see cref="StockpileTargets.Json"/>).</summary>
    public required string Entries { get; set; }

    public required DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The Discord user ID of the last change.</summary>
    public required long UpdatedBy { get; set; }
}

/// <summary>Current state. A named list of target entries of a guild. A template stays across
/// wars.</summary>
public sealed class TargetTemplate
{
    public required long GuildId { get; init; }

    /// <summary>A UUID version 7.</summary>
    public required Guid TemplateId { get; init; }

    /// <summary>Unique in the guild without regard to case.</summary>
    public required string Name { get; set; }

    /// <summary>The entries as JSON (<see cref="StockpileTargets.Json"/>).</summary>
    public required string Entries { get; set; }

    public required DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The Discord user ID of the last change.</summary>
    public required long UpdatedBy { get; set; }
}

/// <summary>History. One row for each change of the targets of a stockpile. One partition for
/// each war.</summary>
public sealed class StockpileTargetChange
{
    public required long GuildId { get; init; }
    public required Guid WarId { get; init; }
    public required Guid StockpileId { get; init; }

    /// <summary>A UUID version 7, so the order of the IDs is the order of the changes.</summary>
    public required Guid ChangeId { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }

    /// <summary>The Discord user ID.</summary>
    public required long UserId { get; init; }

    /// <summary><c>discord</c> or <c>mcp</c>.</summary>
    public required string Origin { get; init; }

    /// <summary><c>set</c> or <c>apply</c>.</summary>
    public required string Action { get; init; }

    /// <summary><c>replace</c> or <c>merge</c>.</summary>
    public required string Mode { get; init; }

    /// <summary>The template of <c>apply</c>, with its name at the time of the change.</summary>
    public Guid? TemplateId { get; init; }

    public string? TemplateName { get; init; }

    /// <summary>The entries after the change, as JSON.</summary>
    public required string Entries { get; init; }
}

/// <summary>History. One row for each change of a target template. A template stays across wars,
/// so the table has no partitions.</summary>
public sealed class TargetTemplateChange
{
    public required long GuildId { get; init; }
    public required Guid TemplateId { get; init; }

    /// <summary>A UUID version 7, so the order of the IDs is the order of the changes.</summary>
    public required Guid ChangeId { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }

    /// <summary>The Discord user ID.</summary>
    public required long UserId { get; init; }

    /// <summary><c>discord</c> or <c>mcp</c>.</summary>
    public required string Origin { get; init; }

    /// <summary><c>create</c>, <c>copy</c>, <c>fork</c>, <c>update</c>, <c>rename</c>, or
    /// <c>delete</c>.</summary>
    public required string Action { get; init; }

    /// <summary><c>replace</c> or <c>merge</c> for <c>update</c>.</summary>
    public string? Mode { get; init; }

    /// <summary>The source of <c>fork</c>.</summary>
    public Guid? SourceTemplateId { get; init; }

    /// <summary>The source of <c>copy</c>.</summary>
    public Guid? SourceStockpileId { get; init; }

    /// <summary>The name after the change.</summary>
    public required string Name { get; init; }

    /// <summary>The entries after the change, as JSON. For <c>delete</c>, the last
    /// entries.</summary>
    public required string Entries { get; init; }
}
