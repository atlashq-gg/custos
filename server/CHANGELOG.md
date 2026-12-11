# Changelog

## 0.6.0

The production requests: a guild sets goals of full queues of one item of the Mass Production Factory, or indefinite requests without a goal, and the full batches of the members count toward them. The Server keeps who fulfilled each request, and gives the requests through events, MCP tools, Discord commands, a leaderboard, and metrics.

### Upgrade

- The Server applies the migration `ProductionRequests` when it starts. It adds the tables `production_requests` and `production_request_batches`.

### Changes

- Factories: production requests. A guild sets a goal of full queues of one item of the Mass Production Factory, and the full batches of the members count toward it. A request without a goal is indefinite: it counts the queues until a member closes it. A member can close any open request at its done queues. The Server keeps who fulfilled each request. The texts in Discord and in the events call a request an MPF order, with the display name of the item ([Production requests](README.md#production-requests), [#290](https://github.com/atlashq-gg/custos/issues/290)).
- Leaderboard: the requests board gives a member one point for each crate of a full queue that counts for a production request, in total and for each category. `get_leaderboard` and `/custos leaderboard` take the board `requests` ([Leaderboard](README.md#leaderboard), [#290](https://github.com/atlashq-gg/custos/issues/290)).
- Factories: the metrics `custos.requests` (the requests by state), `custos.requests.crates` (the requested and the done crates), `custos.requests.open.age` (the age of each open request, with its requested crates), and `custos.requests.fulfilment.duration` (the time to the fulfilment). Each has the tag `goal`, `finite` or `indefinite` ([Telemetry and health](README.md#telemetry-and-health), [#290](https://github.com/atlashq-gg/custos/issues/290)).
- Factories: the events `request.created` (kind `alert`), `request.progress`, `request.fulfilled`, and `request.cancelled` of the production requests, with the contributors ([Requests](README.md#requests), [#290](https://github.com/atlashq-gg/custos/issues/290)).
- Factories: the MCP tools `get_requests`, `set_request`, `close_request`, and `cancel_request`. The card says that Custos keeps the production requests, and no longer that it does not hold requests ([MCP endpoint](README.md#mcp-endpoint), [#290](https://github.com/atlashq-gg/custos/issues/290)).
- Factories: the commands `/custos requests view`, `/custos requests set`, `/custos requests close`, and `/custos requests cancel` ([Request commands](README.md#request-commands), [#290](https://github.com/atlashq-gg/custos/issues/290)).
- Dependencies: Microsoft.Bcl.Cryptography 10.0.16 (the fix of [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg)), NetCord 1.0.0-beta.32, and ModelContextProtocol.AspNetCore 2.4.1 ([#315](https://github.com/atlashq-gg/custos/pull/315)).

## 0.5.1

The metrics of the production and the stockpiles: the production gives the crates of the war, and each stockpile category has its gauge. No migration.

### Upgrade

- `custos.production.crates` is a gauge (before a counter). Change a dashboard query that applies `rate` or `increase` to it, so that it reads the value directly. In Prometheus, the name loses the suffix `_total`.
- `custos.stockpile.quantity` is gone. Change a dashboard query that reads it to the gauge of the category.

### Changes

- Factories: `custos.production.crates` gives the crates of the current war up to now, by stage, from the database each minute (before a counter of the crates since the start of the Server). In a war, the value only goes up, and a restart loses no crates ([Telemetry and health](README.md#telemetry-and-health), [#289](https://github.com/atlashq-gg/custos/issues/289)).
- Stockpiles: one gauge for each category replaces `custos.stockpile.quantity`: `custos.stockpile.item_crates`, `custos.stockpile.vehicles`, `custos.stockpile.vehicle_crates`, `custos.stockpile.structures` (shippables), and `custos.stockpile.structure_crates`, without the tag `category`. A gauge leaves out the entries with a quantity of 0, so a stockpile without the category is not in it. The loose items have no gauge ([Telemetry and health](README.md#telemetry-and-health), [#298](https://github.com/atlashq-gg/custos/issues/298)).

## 0.5.0

The production of the factories: the Server keeps the batches that the players queue at the factories, with a production leaderboard, the MCP tool `get_production`, and metrics. The pin workflows also have metrics.

### Upgrade

- The Server applies the migration `ProductionTracking` when it starts. It adds the table `structure_factory_batches` and the column `board` of `member_points`, and renames the column `orders` of the factory queues to `batches`.
- `details.factory` of `find_structures` and the event `factory.queues.free` name the queue count `batches` (before `orders`). Change a consumer that reads `orders`.

### Changes

- Factories: the Server keeps the batches of the player who uploads the pin of a Factory or a Mass Production Factory, with the item, the crates, and an estimate of the end, in `structure_factory_batches` ([Factories](README.md#factories), [#289](https://github.com/atlashq-gg/custos/issues/289)).
- Factories: `details.factory` of `find_structures` shows the active batches of the caller in `mine` ([Factories](README.md#factories), [#289](https://github.com/atlashq-gg/custos/issues/289)).
- Leaderboard: the production board gives a member one point for each crate of a new factory batch, in total and for each category. `get_leaderboard` and `/custos leaderboard` take `board` and `category`. The migration `ProductionTracking` adds `board` to `member_points`; the points before are on the upload board ([Leaderboard](README.md#leaderboard), [#289](https://github.com/atlashq-gg/custos/issues/289)).
- Factories: the MCP tool `get_production` gives the crates of the factory batches in the current war, finished or started in a period, by item, category, or member. The card says that Custos counts the crates of the factory batches ([MCP endpoint](README.md#mcp-endpoint), [#289](https://github.com/atlashq-gg/custos/issues/289)).
- Factories: the metrics `custos.production.crates` (the crates of the batches that start and that end, by guild, war, category, item, and stage) and `custos.production.batches.active` (the active batches, by guild and category) ([Telemetry and health](README.md#telemetry-and-health), [#289](https://github.com/atlashq-gg/custos/issues/289)).
- Factories: the word for the queued crates is now batch, because orders are the requests of [#290](https://github.com/atlashq-gg/custos/issues/290). The count of the queue of each category is `batches` (before `orders`) in `details.factory` of `find_structures` and in the event `factory.queues.free`. The migration `ProductionTracking` renames the column `orders` of `structure_factory_queues` and `structure_factory_queue_changes` to `batches` ([Factories](README.md#factories)).
- Pin workflows: the gauges `custos.stockpile.quantity` (each entry of each stockpile), `custos.tunnel.supplies`, `custos.tech.unlocked` (the structures with each unlocked tech item), and `custos.field.nodes`, from the current state each minute, and the histogram `custos.field.respawn.interval` (the time from the depletion of a field to its spawn). The job of the factory metrics also updates the gauges ([Telemetry and health](README.md#telemetry-and-health), [#298](https://github.com/atlashq-gg/custos/issues/298)).

## 0.4.1

The events: the Mass Production Factory announces its free queue places, the full threshold of the fields is lower, and each event names its message kind. No migration.

- Factories: the event `factory.queues.free` (kind `alert`) gives the free queue places of each category of a Mass Production Factory in each upload of its pin, also when the queues do not change ([Factory queues](README.md#factory-queues), [#261](https://github.com/atlashq-gg/custos/issues/261)).
- Fields: `field.full` did not come when a manual input stopped the harvesters below their capacity, because a harvester finishes an order only when its output fits. The event now comes 150 below the capacity of a field, and 15 below it for an oil field ([Fields](README.md#fields), [#260](https://github.com/atlashq-gg/custos/issues/260)).
- Tech: `tech.changed` has the message kind `alert`, so Custos keeps an unlocked tech item 60 seconds in the overlay ([Structure tech](README.md#structure-tech), [#264](https://github.com/atlashq-gg/custos/issues/264)).
- Message kinds: `tunnel.config.changed` has the kind `alert`, and `stockpile.restocked` the kind `event` (before `alert`). Each event names its kind in `message.kind`: `stockpile.changed` and `field.depleted` now have `event`, which Optio used before as the default ([Events](README.md#events), [#266](https://github.com/atlashq-gg/custos/issues/266)).

## 0.4.0

The pin workflows: the Server reads the data of more kinds of pins than the stockpiles, each in its own workflow, with its own tables and history, a section in `find_structures`, and events. It also has the stockpile targets, the level events of the stockpiles, and the leaderboard.

### Upgrade

- Upgrade Optio first, to 0.2.0-alpha.2 or later, which accepts the message kind `alert`. An older Optio does not send the events with this kind (`stockpile.low`, `stockpile.restocked`, `field.spawned`, `field.full`, and `refinery.output.full`), and counts them.
- The Server applies the new migrations when it starts.

### Pin workflows

- Each kind of pin data has its own workflow in `Custos.Server/Pins/`, and the stockpiles are the first. A new workflow needs no change of the upload pipeline or of the search tools ([Pin workflows](README.md#pin-workflows)). The behavior of the stockpiles does not change.
- `find_structures` can show the data of a workflow in `details` of a row. `details_legend` in the result explains each section on the page, and the card of the server names the sections. The tool description does not grow with each workflow.
- A workflow version gives the meaning of the values of a pin for a range of wars. The counter `custos.pins.unknown_versions` counts the pins whose values match no known version.
- Tech: the Server keeps the progress of each tech item of the bunker bases (`FortBaseT1` to `FortBaseT3`), the encampments (`ForwardBase1`), the relic bases (`RelicBase1` to `RelicBase3`), the town bases (`TownBase1` to `TownBase3`), and the Safe Houses (`GarrisonStation`), with the item names of the tech trees of the game, and its history ([Tech](README.md#tech), [#191](https://github.com/atlashq-gg/custos/issues/191), [#225](https://github.com/atlashq-gg/custos/issues/225)). The tables are `structure_tech` and `structure_tech_changes`. `find_structures` shows the tech in `details.tech`, without the locked items (0 %). The event `tech.changed` reports a tech item that reaches 100 % ([Structure tech](README.md#structure-tech)).
- Maintenance tunnels: the Server keeps the filter categories, the range, and the Maintenance Supplies of each tunnel, and their history ([Tunnels](README.md#tunnels-1), [#228](https://github.com/atlashq-gg/custos/issues/228)). The tables are `structure_tunnels` and `structure_tunnel_changes`; the migration renames `tunnels` and `tunnel_changes` of the pre-releases. `find_structures` shows them in `details.tunnel`. The event `tunnel.config.changed` reports a change of a filter or of the range ([Tunnels](README.md#tunnels)).
- Production: the Server keeps the item that an assembly station or a dry dock builds, and its progress, with the history of each change ([Production](README.md#production), [#199](https://github.com/atlashq-gg/custos/issues/199)). The tables are `structure_facilities` and `structure_facility_changes`; the migration renames `facilities` and `facility_changes` of the pre-releases. `find_structures` shows the production in `details.production`, with an estimated finish time. The card no longer says that Custos does not know the production of items.
- Factories: the Server keeps the count of orders in each production queue of a Factory and a Mass Production Factory, with the history of each change ([Factories](README.md#factories), [#218](https://github.com/atlashq-gg/custos/issues/218)). The tables are `structure_factory_queues` and `structure_factory_queue_changes`. `find_structures` shows the queues in `details.factory`, with the free places of each queue.
- Fields: the Server keeps the resource nodes of each resource field and the total in its harvesters, with the history of each change ([Fields](README.md#fields-1), [#216](https://github.com/atlashq-gg/custos/issues/216)). The tables are `structure_fields` and `structure_field_changes`. `find_structures` shows the time of the depletion of a depleted field in `details.field`. The events `field.spawned` (kind `alert`) and `field.depleted` report a spawn and a depletion, and `field.full` (kind `alert`) reports full harvesters in each upload ([Fields](README.md#fields)).
- Refineries: the Server keeps the queue and the outputs of each player at each refinery, and the source material that each player puts in (an estimate from the time and the seconds left, for the contribution of a player), with the history of each change ([Refineries](README.md#refineries-1), [#217](https://github.com/atlashq-gg/custos/issues/217)). The tables are `structure_refinery_queues`, `structure_refinery_queue_changes`, and `structure_refinery_submissions`. `find_structures` shows in `details.refinery` the active orders of the caller and each output (squad, and the caller's personal output), with estimates now. The event `refinery.output.full` (kind `alert`) reports each update with a full output ([Refineries](README.md#refineries)).
- The Server ignored the pins in the map data file of a Warden player: they are in `PinnedMapToolTipsW`, not in `PinnedMapToolTipsC`. An upload of a Warden player gave no structures and no stockpiles. The Server now reads both arrays ([#199](https://github.com/atlashq-gg/custos/issues/199)).
- The debug log of a saved upload no longer counts the changed stockpiles.

### Stockpile targets and levels

- A guild keeps targets for the entries of each stockpile, and named templates of targets, with their history ([Stockpile targets](README.md#stockpile-targets)). The tables are `stockpile_targets`, `target_templates`, `stockpile_target_changes`, and `target_template_changes`.
- The text of a `stockpile.changed` event ranks the changes by the targets of the guild: first a new total below the minimum, then the priority rank, then the size of the change as before ([Events](README.md#events)). The line of an entry with a minimum gives it after the total, and `low!` below it, for example `Rifle crates -10 (30/40, low!)`.
- Events: `stockpile.low` when one or more entries of a stockpile go below their minimum, and `stockpile.restocked` when entries go back to it ([Stockpile levels](README.md#stockpile-levels), [#178](https://github.com/atlashq-gg/custos/issues/178)). Both have the reference `stockpile.low:<stockpile ID>`, so that a restocked message replaces the low message, and the message kind `alert`. Custos keeps such a message 60 seconds in the overlay.
- MCP tools of the targets: `get_stockpile_targets`, `set_stockpile_targets`, `apply_target_template`, `list_target_templates`, `save_target_template`, `delete_target_template`, and `list_target_history`. The card names the targets ([MCP endpoint](README.md#mcp-endpoint)).
- Discord: `/custos targets view, set, apply, history` and `/custos template list, view, create, update, rename, delete, history`, with autocomplete on the stockpiles and the templates, and the targets as a JSON file ([Target commands](README.md#target-commands)).
- `/custosadmin settings update` names a role of `Access.TargetRoleIds` that the guild does not have, as for the other role lists.
- The settings document has `Access.TargetRoleIds` for the new access `targets`. A document without it stays valid, with `SchemaVersion` 1.

### Leaderboard

- The members of a guild ranked by their points, and the all-time points of each member in each guild ([Leaderboard](README.md#leaderboard)). An upload gets one point for each stockpile that it makes newer. The upload row has `stockpiles_refreshed`, and the table is `member_points`. The points start with this release.
- MCP tool `get_leaderboard`: the board of the current war, of the last 7 days, or of all wars. The card names the leaderboard ([MCP endpoint](README.md#mcp-endpoint)).
- Discord: `/custos leaderboard`, with the options `period` and `public` ([Leaderboard](README.md#leaderboard)).
- The settings document has `Leaderboard.Enabled` (default `true`). A document without it stays valid, with `SchemaVersion` 1.

### Tools and telemetry

- The `items` filter of `find_items` and `find_structures` also matches an alias of an item, the names that players use, for example `bmats` for Basic Materials or `shirts` for Soldier Supplies ([Aliases](catalog/README.md#aliases), [#207](https://github.com/atlashq-gg/custos/issues/207)).
- `get_leaderboard` and `list_target_history` give the name of each user in `user_name`, and a template in a result gives `updated_by_name`. The server gets the names from Discord when a tool runs, and keeps them 10 minutes in memory ([#184](https://github.com/atlashq-gg/custos/issues/184)).
- `custos.discord.request.duration` has the tag `route`. New metrics `custos.discord.gateway.events` (the gateway events that change the guild cache, by type) and `custos.cache.lookups` (the cache hits and misses of the guilds and of the member names) ([Telemetry and health](README.md#telemetry-and-health), [#190](https://github.com/atlashq-gg/custos/issues/190)).

## 0.3.0

The Server is a domain service behind Optio ([ADR 0006](../docs/adr/0006-optio-is-the-service-of-the-contract.md)). It publishes its stockpile changes to the event broker ([ADR 0007](../docs/adr/0007-a-broker-carries-domain-events.md)), and serves the query of Optio through its MCP endpoint.

- Removed: the discovery document, the Client ID Metadata Document of Custos, and the options `PublicBaseUrl`, `ServiceName`, `Scopes`, `OpenIdConfiguration`, and `ClientId`. Optio serves them now.
- `Custos:Resource` replaces `Mcp:Resource`. The upload API and `/mcp` accept a token only with this audience. The upload API needs the scope `custos:write`, with no check of `azp`.
- Events: after the commit of an upload, the Server publishes one event `stockpile.changed` for each changed stockpile and each guild that can read it. It publishes to NATS JetStream with `ConnectionStrings:events`, below the subject `events.custos.`, as `optio/docs/producers.md` describes. The event holds the text for a person and the access policy of the guild. An upload does not wait for the broker. The counter `custos.events` counts the events by outcome.
- The text of an event: the place, then the changes as the signed difference and the new total, for example `Rifle crates +20 (40)`, then `+N more`. The options `Custos:ChangeTextMaxChanges` (default `5`) and `Custos:ChangeTextMaxLength` (default `500`, the largest permitted value) set its limits.
- The MCP endpoint gives the card of the Server in `instructions`, and the title `Custos`. A harness with more than one service gives the card to its model.
- A token with the read scope lists `set_structure_label` too, with its annotation `readOnlyHint` false. Its call still needs `custos:write`. Thus a harness knows the write tool before the user accepts a change.
- At the level `debug`, the log shows each saved upload: its pinned items, the items of the current war, and the number of changed stockpiles. A change of a stockpile gives an event, so an upload with no change gives none. Turn it on with `Logging__LogLevel__Custos.Server.Storage.UploadStore=Debug`.
- The OpenTelemetry service name is `Custos` when `OTEL_SERVICE_NAME` does not set one.
- The realm is [deploy/keycloak/custos-realm.json](../deploy/keycloak/custos-realm.json). It has the client `optio` with the standard token exchange, and the optional scope `custos:client`. The AppHost of the Server is gone. The AppHost of Optio starts the full system.

For operators:

- The client ID of Custos is now a URL of Optio, so each user logs in again.
- `Custos__PublicBaseUrl` is gone. `Mcp__Resource` is now `Custos__Resource`.
- The scope `custos-guild` must also be a default scope of the client `optio`.
- [deploy/README.md](../deploy/README.md) deploys the full system with Docker Compose, with the NATS broker and Optio.

## 0.2.0

The server connects to Discord as a bot, gives access by the roles of a member, labels the structures, and serves an MCP endpoint for searches. Contract version `v0` does not change.

- Telemetry: OpenTelemetry traces, metrics, and logs, with OTLP export when the environment has `OTEL_EXPORTER_OTLP_ENDPOINT`. One activity source and one meter, `Custos.Server`. Instruments for uploads, the war API, Discord requests, and MCP tool calls.
- Health checks with the tags `live` and `ready`. The flags `--healthcheck` and `--version`, and a `HEALTHCHECK` in the image.
- The standard resilience handler for the war API, with 15 seconds at most.
- Discord connection with `Discord:Token`, through the gateway with the intent `Guilds`. Without the token, the server works as 0.1.0. The server reads the file `/run/secrets/Discord__Token`.
- `/custosadmin settings view` and `update`: the settings document of a guild with the roles that can report, read, and label, and the guilds that can read the records. The table `guild_settings`.
- An upload needs a member of the guild with the access `report`, with the Discord user ID in the claim `discord_id`. `403` for a refusal, and `503` when Discord does not answer. The column `uploads.discord_user_id`.
- Structure labels: the server generates a unique label for each structure from the place, the type, and a code. `/custos label` changes a label. The server generates the labels of the rows of 0.1.0 when it starts.
- Map data of the war API: the place names and the map items of each region for each war.
- The catalog of the game: its format, its loader, the script that makes it from the Foxhole wiki, and the file with 688 entries. An entry has the crate size (the number in an item crate, or 3 for a vehicle or a structure that the Mass Production Factory can produce) and the pallet size when known. The search tools show both. The file is under CC BY-NC-SA 4.0, so the image licenses are `AGPL-3.0-or-later AND CC-BY-NC-SA-4.0`. Nobody can use the image with the file for a commercial purpose ([catalog/LICENSE.md](catalog/LICENSE.md)).
- MCP endpoint `/mcp` with `Mcp:Enabled`: an OAuth resource server with the metadata document, the scopes `custos:read` and `custos:write`, a guard on each tool, and a rate limit for each caller. The tools `list_guilds`, `find_items`, `find_structures`, and `set_structure_label`. A search also reads the records of the guilds that share with the guild.
- One audit line in the log for each settings change, label change, and MCP tool call.
- Development realm: the user attribute `discord_id`, the client scopes `basic`, `custos-discord`, `custos:read`, and `custos:write`, the policies for the registration of a harness, and PKCE with S256. Keycloak starts with `cimd,resource-indicators`.
- Development realm: the profile and the policy `custos-cimd` accept the Client ID Metadata Document of Claude Code. The permitted domains have `claude.ai` and the hosts of its redirect URIs, and `cimd-resource-indicator-allow-list` has the MCP resource. The user `dev` has the realm role `offline_access`.
- AppHost: the parameters `discord-token` and `discord-user-id`. The dashboard asks for a value that is not set. The server treats an empty `Discord:Token` as no token.

## 0.1.0

First version. Implements contract version `v0`.

- Discovery document from the configuration, with a link to the OpenID configuration of the authorization server.
- Client ID Metadata Document of Custos at `/.well-known/custos-client`. Its URL is the client ID.
- Upload endpoint: size limit, rate limit, and a parser for the map data file.
- The upload requires the claim `active_guild` in the access token, and answers `403` without it. In development, `DevelopmentGuildId` supplies the guild.
- PostgreSQL through EF Core, with migrations that the server applies when it starts.
- Storage for each guild and war: one record for each upload, the current state of structures and stockpiles, and their history. The upload result lists the stockpiles.
- Entity IDs as UUID version 5, so that each guild calculates the same IDs.
- War monitor: it records each new war from the Foxhole war API, creates its history partitions, and ends the earlier war. The server ignores a pinned item from before the start of the war.
- When the war API does not answer, the server uses the last answer. Without an earlier answer, the upload answers `503`.
- `GET /health/alive` for liveness, and `GET /health/ready` with the database.
- OpenAPI document and Scalar page. The document has the version of the build, and the server logs the version when it starts.
- Aspire AppHost with PostgreSQL 18, Keycloak 26.8.2, and a development realm that accepts the CIMD client.
- Container image `ghcr.io/atlashq-gg/custos-server`. Its labels have the version of the build and the license AGPL-3.0-or-later.
