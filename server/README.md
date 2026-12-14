# Custos reference server

Contract version `v0`. License: AGPL-3.0-or-later ([LICENSE](LICENSE)), except the catalog of the game, which is under CC BY-NC-SA 4.0 ([catalog/LICENSE.md](catalog/LICENSE.md)).

The domain service of the guild records, behind [optio](../optio/README.md) ([ADR 0006](../docs/adr/0006-optio-is-the-service-of-the-contract.md)). Custos calls Optio, and Optio relays the upload to the upload API of this server with a token of the user. The server parses the map data file and keeps the parsed data in PostgreSQL, for each Discord guild. It does not keep the file.

The server also runs as a Discord bot. The roles of a member in Discord give the access to the records of a guild. An MCP endpoint lets a user search the records and change the labels through an LLM harness, for example the query of Optio.

## Run

Requirements: .NET SDK 10 and Docker. The AppHost of the full system starts this server on `http://localhost:5080`, with Optio, Keycloak, PostgreSQL, and the NATS broker ([deploy/system/README.md](../deploy/system/README.md)):

```sh
dotnet run --project ../deploy/system/Custos.AppHost
```

The parameters `discord-token` and `discord-user-id` of the AppHost are optional. The user secrets of the AppHost hold the values:

```sh
dotnet user-secrets set Parameters:discord-token <bot token> --project ../deploy/system/Custos.AppHost
dotnet user-secrets set Parameters:discord-user-id <your Discord user ID> --project ../deploy/system/Custos.AppHost
```

The server needs a bot token in the correct format: it stops at the start with a token that is not valid. With the bot token, the server connects to Discord, and the MCP endpoint is at `http://localhost:5080/mcp`. The Discord user ID is the user of a token without the claim `discord_id`. The realm gives the user `dev` no Discord user ID.

Keycloak imports [the realm](../deploy/keycloak/custos-realm.json) on each start. Changes in the Keycloak console last for one run. The realm declares the user attribute `discord_id`, and its default client scopes `basic` and `custos-discord` put the claims `sub` and `discord_id` into each access token. A realm file that lists client scopes replaces all built-in scopes of Keycloak, so the file holds `basic` too.

The realm also holds the confidential client `optio` with the standard token exchange, and the optional scope `custos:client`. That scope adds the audience `optio` to the token of Custos, so that Optio can exchange the token for a token of this server. The AppHost makes a new secret for Optio on each start.

## Endpoints

| Endpoint | Content |
|---|---|
| `POST /api/v1/uploads` | The upload API. Optio relays the upload of Custos ([spec](../spec/03-upload.md)) to it. It parses the file, keeps the data for the guild of the user, and returns the stockpiles in the file. It needs no public route. |
| `GET /openapi/v1.json` | The OpenAPI document, generated from the code. |
| `GET /docs` | The Scalar page for the OpenAPI document. |
| `GET /health/alive` | The liveness check. It does not check the database. |
| `GET /health/ready` | The readiness check, with the database. |
| `POST /mcp` | The MCP endpoint ([MCP endpoint](#mcp-endpoint)). Only with `Mcp:Enabled` and the Discord connection. |
| `GET /.well-known/oauth-protected-resource` | The metadata document of the MCP endpoint (RFC 9728). |

## Configuration

The section `Custos` in `appsettings.json` or environment variables (`Custos__Authority`). The connection string of PostgreSQL is `ConnectionStrings:custos` (`ConnectionStrings__custos`). The connection string of the event broker is `ConnectionStrings:events`, a NATS URL with the broker user, for example `nats://custos:...@broker:4222` ([Events](#events)). The AppHost sets both.

| Key | Default | Content |
|---|---|---|
| `Authority` | (required) | The issuer URL of the authorization server. |
| `Resource` | (required) | The audience of the tokens of the server: the URL of the MCP endpoint as a client sees it, for example `https://custos.example.com/mcp`. The upload API and `/mcp` accept a token only with this value in `aud`. `http://localhost:5080/mcp` in development. |
| `UploadMaxBytes` | `4194304` | The largest upload body. It must be equal to the value of Optio. |
| `UploadMinIntervalSeconds` | `60` | The shortest time between two uploads of one user. `10` in development. |
| `DevelopmentGuildId` | (none) | The guild of an upload whose token has no claim `active_guild`. The server uses it only in the environment `Development`. `1236389163276959888` in development. |
| `DiscordIdClaim` | `discord_id` | The claim of the access token with the Discord user ID, as a string. |
| `DevelopmentDiscordUserId` | (none) | The Discord user of an upload whose token has no claim `DiscordIdClaim`. The server uses it only in the environment `Development`. |
| `WarApiBaseUrl` | `https://war-service-live.foxholeservices.com` | The origin of the Foxhole war API. Each shard has its own host. The server gets the current war from `/api/worldconquest/war` on it. If the API does not answer, the server uses the last answer. Without an earlier answer, an upload gets `503`. |
| `Shard` | `live` | A stable label for the shard of `WarApiBaseUrl`. The war API does not label its shard. The label is a part of the ID of each structure, so do not change it during a war. The server supports one shard. |
| `CatalogPath` | `catalog/catalog.json` | The catalog of the game ([catalog/](catalog/README.md)). A relative path starts at the folder of the server. Without the file, each name is the code name. |
| `WarPollIntervalSeconds` | `300` | The time between two requests for the current war. `0` stops the requests. |
| `ChangeTextMaxChanges` | `5` | The largest number of change lines in the text of a stockpile event ([Events](#events)). |
| `ChangeTextMaxLength` | `500` | The largest number of characters in the text of a stockpile event. `500` is the limit of the stream, and the largest permitted value. |

## Guilds

The server is multi-tenant. A tenant is a Discord guild. The access token names the guild of the user in the claim `active_guild`, as the guild ID in a string. A custom authenticator in Keycloak lets the user choose the guild and sets the claim. That authenticator is not part of this repository.

An upload without a valid `active_guild` gets `403`. In the environment `Development`, `DevelopmentGuildId` supplies the guild when the claim is absent. For production, see [The claim `active_guild`](../deploy/keycloak/README.md#42-custos-guild).

### Access for uploads

With the [Discord connection](#discord) on, an upload needs a member of the guild with the access `report` ([Guild settings](#guild-settings)). The access token names the Discord user in the claim `discord_id` ([The claim `discord_id`](../deploy/keycloak/README.md#3-user-attribute-discord_id)).

| Case | Answer |
|---|---|
| The token has no valid claim `discord_id`. | `403` |
| The bot is not in the guild. | `403` |
| The user is not a member of the guild, or has no role that can report. | `403` |
| Discord does not answer. | `503`. Custos tries again at the next interval. |

In the environment `Development`, `DevelopmentDiscordUserId` supplies the user when the claim is absent. In the AppHost, set it with `dotnet user-secrets set Parameters:discord-user-id <id> --project ../deploy/system/Custos.AppHost`.

The table `uploads` keeps the Discord user ID of each upload. It is null for an upload that came before the server had the Discord connection. Without the Discord connection, the server examines no role, and keeps the claim when the token has it.

## Discord

The server connects to Discord as a bot when the configuration has `Discord:Token` (`Discord__Token`). The token comes from the environment variable `Discord__Token`, or from the file `/run/secrets/Discord__Token`. A file in `/run/secrets` replaces an environment variable of the same key, also when the file is empty. Without the token, the connection is off, and the server writes a warning to the log when it starts. An upload then works as in 0.1.0.

- The bot uses the gateway with the intent `Guilds` only. It needs no privileged intent.
- The bot reads the roles of a member with Get Guild Member for each upload and each MCP call. A slash command gets the roles in the interaction.
- In development, set the token in the user secrets of the AppHost ([Run](#run)).

### The Discord application

1. In the [Discord Developer Portal](https://discord.com/developers/applications), create an application.
2. On the page **Bot**, reset the token, and copy it. Keep the three privileged intents off.
3. Give the token to the Server as `Discord:Token` ([Deploy](../deploy/README.md#5-write-the-compose-file)).
4. Invite the bot to each guild with this link. Replace `<application ID>` with the ID on the page **General Information**:

   ```text
   https://discord.com/oauth2/authorize?client_id=<application ID>&scope=bot%20applications.commands&permissions=0
   ```

The bot sends no message to a channel, so the link asks for no permission. A public leaderboard is the response to a command, not a message of the bot. The server registers the commands `/custosadmin` and `/custos` when it starts ([Structure labels](#structure-labels), [Target commands](#target-commands), [Leaderboard](#leaderboard)).

NOTE: The Discord connection was tested on 2026-11-20 in one guild where the bot has a role with the Administrator permission: the commands, the access rule for uploads, and the MCP tools. A guild where the bot has no permission was not tested.

### Guild settings

A guild administrator configures the guild with `/custosadmin settings`. The two commands need the Administrator permission. Each reply is ephemeral.

| Command | Content |
|---|---|
| `/custosadmin settings view` | Shows the settings document, and attaches it as a file. |
| `/custosadmin settings update` | Replaces the full document. With the option `file`, from a JSON file. Without it, from a form that shows the current document. |

The document:

```json
{
  "SchemaVersion": 1,
  "Access": {
    "ReportRoleIds": [],
    "ReadRoleIds": ["111111111111111111"],
    "LabelRoleIds": ["222222222222222222"],
    "TargetRoleIds": ["222222222222222222"]
  },
  "Sharing": {
    "ReadGuildIds": ["333333333333333333"]
  },
  "Leaderboard": {
    "Enabled": true
  }
}
```

| Member | Content |
|---|---|
| `Access.ReportRoleIds` | The roles that can upload. Empty: each member of the guild. |
| `Access.ReadRoleIds` | The roles that can read the records of the guild. Empty: an administrator only. |
| `Access.LabelRoleIds` | The roles that can change the label of a structure. Empty: an administrator only. |
| `Access.TargetRoleIds` | The roles that can change the targets of a stockpile and the target templates ([Stockpile targets](#stockpile-targets)). Empty: an administrator only. |
| `Sharing.ReadGuildIds` | The other guilds that can read the records of this guild. |
| `Leaderboard.Enabled` | Turns the [leaderboard](#leaderboard) on or off. Default: `true`. |

- An administrator is the guild owner, or a member with the Administrator permission. An administrator has each kind of access.
- Each ID is a string. The server refuses a document with a `SchemaVersion` other than `1`, an unknown member, an ID that is not a snowflake, this guild in `ReadGuildIds`, or more than 25 entries in one list.
- The server accepts a role that the guild does not have, and names it in the reply.
- A guild without settings has the document with empty lists and the leaderboard on.
- The server writes one audit line to the log for each change, with the guild and the user.
- The server reads the roles of a member from Discord for each request, and keeps no cache. Thus a role change applies to the next request.

## Structure labels

The map data holds no name for a structure. The server generates a label for each new structure, and a user can change it.

- A world structure gets the place and the type, for example "Fort Barley Seaport". A structure is a world structure when the war API lists a map item at its coordinates.
- A player-built structure gets the place, the type, and a code, for example "Fort Barley Bunker Base K7Q2". The code is 4 characters of the structure ID in Crockford base32. Thus each guild generates the same label for one structure.
- The place is the nearest place name of the region, from the static map data of the war API. Without the map data of the region, the region name replaces the place.
- The type is the display name of the [catalog](catalog/README.md), without the tier. Without a catalog entry, the type is the code name.
- The label that shows is the label of a user, or else the generated label. It is unique in one guild and one war, without regard to case. If a generated label exists, the server adds the code, or more characters of the code.
- The server never changes a generated label. The structure ID includes the war, so the labels start again at each war.
- When it starts, the server generates a label for each structure that has none.

`/custos label` changes a label. The option `structure` has autocomplete on the labels of the current war. Without the option `label`, the generated label shows again. The command needs the access `label` ([Guild settings](#guild-settings)).

A user label has 1 to 64 characters: letters, digits, spaces, and `-` `'` `.` `,` `(` `)` `/` `&` `+`. A label goes into Discord messages and into the context of an LLM, so the server refuses other characters. A change of a label is not a change of the structure: the history does not record it. The server writes one audit line to the log for each change.

## Stockpile targets

A guild sets targets for the entries of a stockpile, and keeps named templates of targets. Issue #63 holds the design.

- A target names one entry: the code name of the [catalog](catalog/README.md), loose or crated. It has a minimum, a priority rank, or both. Rank 1 comes first. The server refuses a code name that the catalog does not hold, a minimum or a rank below 1, and an entry that comes two times.
- A change has the mode `replace` or `merge`. With `replace`, the entries of the change are the full list. With `merge`, an entry of the change replaces the same entry, and the other entries stay. An entry without a minimum and a rank removes the entry.
- Each guild keeps its own targets, also for a stockpile that it reads through sharing ([Guilds](#guilds)). The stockpile ID includes the war, so the targets of a stockpile end with the war.
- A template is a named list of entries of the guild. It stays across wars. A user makes a template from a list of entries, from the targets of a stockpile (copy), or from another template (fork). The name follows the rules of a user label ([Structure labels](#structure-labels)), and it is unique in the guild without regard to case.
- A user applies a template to a stockpile with the mode `replace` or `merge`. A later change or delete of the template does not change the stockpile.
- The history records each change of the targets of a stockpile and of a template. A row holds the time, the Discord user, the origin, the action, the mode, the template, and the entries after the change. The history of a template stays after its delete. The server also writes one audit line to the log for each change.
- A change needs the access `targets` ([Guild settings](#guild-settings)). The MCP tools read and change the targets ([MCP endpoint](#mcp-endpoint)).
- The targets rank the changes in the text of a `stockpile.changed` event ([Events](#events)).

### Target commands

The commands act on the stockpiles of the current war. The option `stockpile` has autocomplete on the stockpiles that the guild can read, for example `Fort Barley Seaport, Main`. The options `template` and `from` have autocomplete on the templates. Each reply is ephemeral.

| Command | Access | Content |
|---|---|---|
| `/custos targets view` | `read` | Shows the targets of a stockpile, and attaches them as a file. |
| `/custos targets set` | `targets` | Changes the targets of a stockpile from a file, with the option `mode`. |
| `/custos targets apply` | `targets` | Changes the targets of a stockpile with a template, with the option `mode`. |
| `/custos targets history` | `read` | Shows the latest 10 changes of the targets of a stockpile. |
| `/custos template list` | `read` | Lists the templates. |
| `/custos template view` | `read` | Shows a template, and attaches it as a file. |
| `/custos template create` | `targets` | Makes a template with a name, from one of the options `file`, `stockpile`, or `from`. |
| `/custos template update` | `targets` | Changes the entries of a template from a file, with the option `mode`. |
| `/custos template rename` | `targets` | Renames a template. |
| `/custos template delete` | `targets` | Deletes a template. The reply gives its ID for the history. |
| `/custos template history` | `read` | Shows the latest 10 changes of a template. The option also takes the ID of a deleted template. |

A file is a JSON array of entries, as `view` attaches it. `crated` is `false` when it is absent. The server refuses a file larger than 256 KiB, and a member that an entry does not define.

```json
[
  { "code_name": "RifleC", "crated": true, "minimum": 40, "priority": 1 },
  { "code_name": "Cloth", "minimum": 500 }
]
```

## Production requests

A guild sets goals for the Mass Production Factory: a number of full queues of one item. The batches of the members count toward the goal, and the server keeps who fulfilled each request. Issue #290 holds the design.

People call a request an MPF order: the texts in Discord and in the events say "MPF order". The names of the commands, the tools, the event types, and the metrics say "request". A text gives the display name of the item from the [catalog](catalog/README.md), for example `Argenti r.II Rifle`. The data gives the code name, for example `RifleC`.

- A request names one item of the Mass Production Factory, a goal of 1 or more full queues, and an optional priority rank (1 first). It is for the current war. A guild has one open request for each item: a new request of the item changes the goal and the rank of the open request.
- A request without a goal is indefinite. It counts the queues of the item, and only a member closes it. A change can add or remove the goal of an open request.
- A full queue is 9 crates of the item, or 5 crates for `Vehicles` and `Structures`. Only a batch of a Mass Production Factory with the crates of a full queue of the one item counts, as one queue ([Factories](#factories)). A smaller batch, a batch with more than one item, and a batch of a Factory count 0.
- A batch counts at its first sighting, when the first sighting is after the creation of the request. A request counts the batches of the uploads of its guild only.
- The last queue fulfils a request with a goal. A goal at or below the done queues also fulfils it. A member can close an open request: its goal becomes the done queues, and it is fulfilled. A request without done queues cannot close: a member cancels it. A closed or cancelled request does not count more batches.
- The server keeps each batch that counted, with the Discord user of its upload. Thus a request gives its contributors: the members and their queues. A batch from an upload without a Discord user counts, without a member.
- The item is a code name of the Mass Production Factory, a display name, or a part of one, as for the search tools. The server refuses an item that matches no item of the Mass Production Factory, or more than one.
- The open requests come first by rank, 1 first. The requests without a rank share one place after the ranked requests. The requests of one place come by the display name of the item. Then come the closed requests, the last closed first.
- A change needs the access `targets` ([Guild settings](#guild-settings)). The server writes one audit line to the log for each change.
- Each crate of a counted queue is a point of its member on the requests board ([Leaderboard](#leaderboard)).
- The metrics `custos.requests`, `custos.requests.crates`, `custos.requests.open.age`, and `custos.requests.fulfilment.duration` give the requests, their crates, the age of the open requests, and the time to their fulfilment ([Telemetry and health](#telemetry-and-health)).
- A new request, a counted queue, a fulfilled request, and a cancelled request each give an event ([Requests](#requests)).

### Request commands

The commands act on the requests of the current war. The option `item` has autocomplete on the items of the Mass Production Factory, for example `Rifle (Small Arms)`. The option `request` has autocomplete on the open requests. Each reply is ephemeral, and the mentions of the members do not notify.

| Command | Access | Content |
|---|---|---|
| `/custos requests view` | `read` | Shows the requests, each with its progress, rank, state, and contributors. The option `state` is `Open` (default), `Fulfilled`, `Cancelled`, or `All`. The option `member` shows only the requests that the member fulfilled queues of. |
| `/custos requests set` | `targets` | Creates a request of an item with the options `queues` and `rank`, or changes the open request of the item. Without `queues`, the request has no goal (indefinite). Without `rank`, it has no rank. |
| `/custos requests close` | `targets` | Closes an open request as fulfilled: its goal becomes the done queues. |
| `/custos requests cancel` | `targets` | Cancels an open request. The queues that counted stay. |

## Leaderboard

The leaderboard ranks the members of a guild by their points, as an incentive to keep the records current. Issues #152, #289, and #290 hold the design.

- Each board has its own source of points: `uploads` (the default), `production`, and `requests`.
- `member_points` keeps the all-time points of each member in each guild on each board, in `board`: `uploads`, `production`, `production/<category>` for each production category, `requests`, and `requests/<category>`. The table has no `war_id`, so the purge of a war does not remove the points. Each source also keeps its own rows, for the points of a war or a week.

### Points of an upload

- An upload gets one point for each stockpile that it makes newer. This is a new stockpile, a changed stockpile, or the same content with a newer time. A stockpile with older or equal data gives no point, so a repeat upload gets nothing.
- The upload row keeps its points in `stockpiles_refreshed`. The points go to the Discord user of the upload, in the guild of the upload, also when other guilds read the records. An upload without a Discord user ID gives no points.
- The points start with the release that added the leaderboard. Older uploads have no points.

### Points of production

- A new batch at a factory gets one point for each crate, at its first sighting ([Factories](#factories)). The points go to the Discord user of the upload, on the production board in total and on the board of the category. A later sighting of the same batch gives no points. An upload without a Discord user ID gives no points.
- The points of a war or a week come from `structure_factory_batches`, by the time of the first sighting.

### Points of requests

- A full queue that counts for a production request gets one point for each crate ([Production requests](#production-requests)). The points go to the Discord user of the upload, on the requests board in total and on the board of the category. An upload without a Discord user ID gives no points.
- The points of a war or a week come from `production_request_batches`, by the time of the first sighting of the batch.

### Board

- The board has the period `war` (the current war), `week` (the last 7 days of the current war), or `all` (all wars). A row has the rank, the member, the points of the period, and the all-time points. Equal points share a rank (1, 1, 3). In a shared rank, the member with the earlier last points comes first.
- The board shows the top 10, and the row of the caller when the caller is not in the top 10.
- The MCP tool `get_leaderboard` gives the board ([MCP endpoint](#mcp-endpoint)).
- `/custos leaderboard` gives the board in Discord, with the options `period` (`War` by default, `Week`, or `All`), `board` (`Uploads` by default, `Production`, or `Requests`), and `category` (only with `Production` or `Requests`). The production and requests boards count crates. The reply is ephemeral, with the row of the caller. With the option `public` true, the board is the response in the channel, without the row of the caller. Each member is a mention that does not notify.
- The board needs the access `read` ([Guild settings](#guild-settings)). `Leaderboard.Enabled` turns it off for a guild. The server counts the points also when the board is off.

## MCP endpoint

<!-- site:mcp-settings -->

`/mcp` is an MCP (Model Context Protocol) endpoint with stateless HTTP. A user searches the records of a guild through an LLM harness. The endpoint is an OAuth resource server: the authorization server issues the tokens, and the server validates them. It needs `Mcp:Enabled` and the [Discord connection](#discord).

| Key | Default | Content |
|---|---|---|
| `Mcp:Enabled` | `false` | Without `true`, the server maps no MCP endpoint. |
| `Mcp:Authority` | `Custos:Authority` | The issuer of the MCP tokens. |
| `Mcp:ReadScope` | `custos:read` | The scope of the read tools. |
| `Mcp:WriteScope` | `custos:write` | The scope of the write tools and of the upload API. |
| `Mcp:RequestsPerMinute` | `60` | The largest number of requests of one caller in one minute. Each call can cost a request to Discord. |

<!-- /site:mcp-settings -->

- `Custos:Resource` is the URL of the endpoint as a harness sees it. Its path must be `/mcp`.
- The server serves the metadata document (RFC 9728) at `/.well-known/oauth-protected-resource` on the origin of `Custos:Resource`. `/.well-known/oauth-protected-resource/mcp` redirects to it.
- A request without a valid token gets `401` with `WWW-Authenticate: Bearer resource_metadata="...", scope="custos:read custos:write"`.
- The token needs the audience `Custos:Resource`, the claim `discord_id`, and the scope of the tool. A token of Optio from a token exchange has the same form.
- The upload API accepts a token with the audience `Custos:Resource` and the scope `custos:write`. The Discord roles of the member decide the rest. Thus an MCP harness with `custos:write` can also call the upload API.
- A token with the read scope lists each tool, also the write tools, so that a harness knows them before the user accepts a change. A token without the read scope lists only the tools of its scope. A call without the scope of the tool gets `403` with `error="insufficient_scope"`.
- A refusal for access is a tool result with `isError` and a problem body: `urn:custos:mcp:forbidden`, `urn:custos:mcp:not-visible`, or `urn:custos:mcp:discord-unavailable`. A missing guild, a guild without the bot, and a guild where the caller is not a member get the same `not-visible` answer.
- The server writes one audit line to the log for each tool call.
- The member `instructions` of the MCP initialize result holds the card of the server: the records that the server holds, and the records that it does not hold. A harness with more than one service gives the card to the model, so that the model selects the correct service. The evaluation set of Optio ([optio/evaluation/custos.json](../optio/evaluation/custos.json)) holds the same card and tools, and a test makes sure that they are equal.
- The SDK serves the metadata document only to a request whose scheme and host are equal to `Custos:Resource`. Behind a reverse proxy, set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, so that the server applies `X-Forwarded-Proto` and `X-Forwarded-For`.

| Tool | Scope | Access | Result |
|---|---|---|---|
| `list_guilds` | read | (token only) | Each guild of the bot where the caller is a member: the ID, the name, the access, the current war, and the guilds that share their records with it. |
| `find_items` | read | `read` | One row for each matching item in each stockpile: the item, the quantity, the stockpile, the structure with its label, and the time of the last sighting. One total for each item. |
| `find_structures` | read | `read` | One row for each matching structure: the label, the generated label, the type, the category, the region, the place, and its stockpiles with their entries. |
| `set_structure_label` | write | `label` | Changes the label of a structure in the records of the guild, or removes it. The result gives the old label and the new label. |
| `get_stockpile_targets` | read | `read` | The targets of the guild for a stockpile ([Stockpile targets](#stockpile-targets)). |
| `list_target_templates` | read | `read` | The templates of the guild, or one template with its entries. |
| `list_target_history` | read | `read` | The changes of the targets of a stockpile, or of a template, the latest first. |
| `set_stockpile_targets` | write | `targets` | Changes the targets of the guild for a stockpile. |
| `apply_target_template` | write | `targets` | Changes the targets of a stockpile with the entries of a template. |
| `save_target_template` | write | `targets` | Makes a template from entries, from a stockpile, or from a template. Or renames a template, or changes its entries. |
| `delete_target_template` | write | `targets` | Deletes a template. |
| `get_leaderboard` | read | `read` | The members of the guild ranked by their points ([Leaderboard](#leaderboard)). |
| `get_production` | read | `read` | The crates of the factory batches of the members in the current war, by item, category, or member ([Factories](#factories)). |
| `get_requests` | read | `read` | The production requests of the current war, with the members who fulfilled them ([Production requests](#production-requests)). |
| `set_request` | write | `targets` | Creates a request, or changes the queues and the rank of the open request of the item. |
| `close_request` | write | `targets` | Closes an open request as fulfilled at its done queues. |
| `cancel_request` | write | `targets` | Cancels an open request. |

The search tools take the argument `guild_id`, and the filters `items`, `stockpiles`, `structures`, and `structure_categories`.

- Each filter is a list. A row matches when it matches one value of each list that the call gives. A filter that matches nothing gives an empty list, not a refusal.
- `items` matches a part of the code name or of the display name of the [catalog](catalog/README.md), or a full alias, without regard to case. A code name without a catalog entry matches too.
- `stockpiles` takes a stockpile ID, a part of a name, or `public`. `structures` takes a structure ID or a part of a label. `structure_categories` matches the category of the catalog or the code name.
- `war` is a war number. The default is the current war.
- `limit` is 50 by default and 200 at most. `total` gives the number of all rows, and `next_cursor` gets the next page.
- `applied` gives the war, the access of the caller, and the code names that each item filter matched.
- A search for guild B reads the records of B and of each guild that lists B in `Sharing.ReadGuildIds`. A row from another guild names it in `origin_guild`. For a stockpile that two guilds know, the row comes from the record with the latest sighting. A structure shows the label of B when B has its own record of it, else the label of the guild of the record.
- `set_structure_label` changes only a record of the guild of `guild_id`. It applies the rules of a user label ([Structure labels](#structure-labels)). Its audit line names MCP as the origin. A token with only the read scope lists it, but cannot call it.
- The target tools apply the rules of [Stockpile targets](#stockpile-targets). An entry has `code_name`, `crated`, `minimum`, and `priority`. `mode` is `merge` by default. The mode `replace` and `delete_target_template` remove entries, so they need `confirm` true. Optio sets it after the user accepts the change.
- A target tool accepts a stockpile that the guild can read: its own, or one of a guild that shares with it. Another stockpile gets the `not-visible` answer. `list_target_history` gives 20 changes by default and 100 at most, and each change names the Discord user with `user_id` and `user_name`. A template in a result has `updated_by` and `updated_by_name`.
- The request tools apply the rules of [Production requests](#production-requests), for the guild of `guild_id` only. `get_requests` takes `state`: `open` (default), `fulfilled`, `cancelled`, or `all`, and `member`: a Discord user ID, for the requests that the member fulfilled queues of. A request has `request_id`, `item`, `category`, `queues`, `indefinite` (true when the request has no goal, or had none when a member closed it), `queue_crates` (the crates of one full queue), `done`, `rank`, `state`, `created_at`, `created_by`, `created_by_name`, `closed_at`, `closed_by`, `closed_by_name`, and `contributors` (each with `user_id`, `user_name`, and `queues`). An indefinite request has no `queues`. `set_request` takes `item`, `queues` (absent: no goal), and `rank`. `close_request` and `cancel_request` take `request_id` and `confirm`. Their result is the request, with `change`: `created`, `updated`, `fulfilled`, or `cancelled`.
- A name of a user is the nickname in the guild, else the global name, else the user name. The server gets it from Discord with Get Guild Member when a tool runs, and keeps it 10 minutes in memory. The database keeps no names. The name is null when the user is not a member, or when Discord does not answer (#184).
- `get_leaderboard` takes `period`: `war` (default), `week`, or `all`, `board`: `uploads` (default), `production`, or `requests`, and `category`: a production category, only with `production` or `requests`, without regard to case. The result also has `board` and `category`. It gives `items` (the top 10), `you` (the row of the caller when it is not in the top 10), `total` (the members with points), and `war` (null for `all`). A row has `rank`, `user_id` (a Discord user ID), `user_name`, `points`, and `total_points`. A guild with the board off gets a refusal.
- `get_production` reads the factory batches of the guild of `guild_id` in the current war, not the records of the guilds that share with it. It takes `items` (as the search tools), `categories` (production categories, without regard to case), `stage`: `finished` (default, the estimate of the end in the period and not after now) or `started` (the first sighting in the period), `from` and `to` (ISO 8601 times; the default is the start of the war and now, and a later `to` is now), and `group_by`: `item` (default), `category`, or `member`. A row has `crates` and `batches` (a batch is the items of one player in one category at one factory with one first sighting), and its key: `category` and `item` (or `item_index` when the factory version does not know the item), `category`, or `user_id` and `user_name` (no `user_id` for uploads without a Discord user). The result also has `war`, `stage`, `group_by`, `from`, `to`, `categories`, `matched_items`, and the totals `crates` and `batches`.
- An item shows `crate_size` and `pallet_size` when the [catalog](catalog/README.md) has them. A row or an entry with `crated` true counts crates, so the number of units is `quantity` times `crate_size`. `crate_size` is the number in an item crate, or in a shippable crate for a vehicle or a structure. `pallet_size` is the number of items in a pallet.
- The names of reserve stockpiles and the labels are text from players. The results give them as values of JSON members only.

The development realm has the optional client scopes `custos:read` and `custos:write`, each with an audience mapper for `CUSTOS_MCP_RESOURCE` and the `discord_id` mapper. It permits an anonymous client registration from `localhost` and `127.0.0.1`, and each client must use PKCE with S256. The user `dev` has the realm role `offline_access`, because Claude Code requests that scope. It also accepts the Client ID Metadata Document of Claude Code (`https://claude.ai/oauth/claude-code-client-metadata`): the profile `custos-cimd` permits the domains `claude.ai`, `localhost`, and `127.0.0.1`, and the resource of the MCP endpoint. Keycloak starts with the features `cimd` and `resource-indicators`.

## Events

An upload can change a stockpile, unlock a tech item, change the settings of a maintenance tunnel, show a resource field that spawned, is depleted, or is full, or show a full refinery output. A production request also gives events. For each such change, the server publishes an event to the event broker. The contract is [optio/docs/producers.md](../optio/docs/producers.md), and the decision is [ADR 0007](../docs/adr/0007-a-broker-carries-domain-events.md).

- Without `ConnectionStrings:events`, the server publishes no events.
- The server publishes after the commit of the upload, with the JetStream publish of NATS. The subject is `events.custos.<guild>.<type>`, for example `events.custos.<guild>.stockpile.changed`.
- The server publishes one event for each changed stockpile and each guild that can read it. These are the guild of the upload and each guild in its `Sharing.ReadGuildIds`. The policy of an event names that guild and its `Access.ReadRoleIds`.
- An upload does not wait for the broker, and it succeeds without the broker. The server keeps at most 1000 events in memory, and drops the oldest. It waits at most 3 seconds for the acknowledgement of an event, and it does not publish an event again. The client of the broker connects again by itself.
- The metric `custos.events` counts the events by outcome: `published`, `no_stream` (the stream is missing), `dropped` (the queue was full), and `failed` (no acknowledgement).
- The broker user of the server can only publish below `events.custos.`, and it reads only its own replies (`_INBOX.custos.`).

An event of the type `stockpile.changed` has these members in `data`, after `policy`:

| Member | Content |
|---|---|
| `message.text` | The text for a person. The first line holds the label and the stockpile. Then come at most `ChangeTextMaxChanges` changes, each with its signed difference and the new total in parentheses, for example `Rifle crates +20 (40)` or `Basic Materials -400 (0)`. An entry with a minimum also gives the minimum after the total, and `low!` when the total is below it: `Rifle crates +10 (50/40)` or `Rifle crates -10 (30/40, low!)`. Then comes `+N more`. A new stockpile gives one line, for example `Fort Barley Seaport, Main: new, 12 items`. At most `ChangeTextMaxLength` characters. When the text is too long, it has fewer change lines. |
| `message.reference` | `stockpile:<stockpile ID>`, so that a new change of the stockpile replaces its message in Custos. |
| `message.kind` | `event`. Each event type names its kind ([spec/05-stream.md](../spec/05-stream.md#kinds)): `alert` for a change that needs the attention of the user, else `event`. Custos shows an alert longer than an event. |
| `guild_id` | The guild of the policy. |
| `origin_guild` | The guild of the upload. |
| `stockpile_id`, `stockpile_name` | The stockpile. The public stockpile has the name `Public`. |
| `structure_id`, `structure_label` | The structure of the stockpile. When the guild of the policy has its own record, the label is its label, as in a search. |
| `war` | The war number. |
| `observed_at` | The time of the change in the game, from the file. |

The `time` of the event is the time when the server received the upload. The text gives the most important change first:

1. A new total below the minimum of its target ([Stockpile targets](#stockpile-targets)).
2. The priority rank of the target, 1 first. An entry without a rank comes after each entry with a rank.
3. An entry that goes to 0.
4. The largest change in crates. A loose entry counts as its quantity divided by the crate size of the catalog.
5. A decrease before an increase of the same size.

The targets are the targets of the guild of the policy. Without its own targets for the stockpile, the guild gets the targets of the guild of the upload, as for the labels. When only an entry with the quantity 0 changed, the server publishes no event.

### Stockpile levels

A target with a minimum ([Stockpile targets](#stockpile-targets)) also gives events of the level of its entry. An entry is low when its total is below the minimum. An entry that the stockpile does not hold has the total 0. The server compares the totals before and after the change, after the `stockpile.changed` event of the same change:

- `stockpile.low` when one or more entries become low. The text lists all low entries of the stockpile, the new ones first.
- `stockpile.restocked` when no entry becomes low, and one or more entries go back to the minimum. The text lists those entries, then the entries that are still low.
- A change inside the low range, a new stockpile, and a change of the targets give no level event.

Both types have the members of `stockpile.changed`, with these differences:

| Member | Content |
|---|---|
| `message.text` | The first line holds the label, the stockpile, and `below the minimum` or `restocked`. Each next line gives one entry with its total and its minimum, for example `Rifle crates (30/40, low!)` or `Rifle crates (45/40)`. The limits are `ChangeTextMaxChanges` and `ChangeTextMaxLength`, as for `stockpile.changed`. |
| `message.reference` | `stockpile.low:<stockpile ID>`, for both types. Thus a `stockpile.restocked` event replaces the `stockpile.low` message of the stockpile in Custos, and a `stockpile.changed` event does not. |
| `message.kind` | `alert` for `stockpile.low`, and `event` for `stockpile.restocked`. |
| `low` | The entries below the minimum after the change. Each has `code_name`, `crated`, `name`, `total`, and `minimum`. |
| `restocked` | The entries that went back to the minimum, with the same members. Empty for `stockpile.low`. |

The targets are the same as for `stockpile.changed`.

### Structure tech

The tech workflow publishes `tech.changed` when a tech item of a structure reaches 100 %, for example the Advanced Bunker of a bunker base. Each item compares with its progress at the last sighting, so a change from 0 % to 100 % between two uploads also gives the event. Build progress below 100 % gives no event, and a drop gives no event. The first sighting of a structure gives no event. Only the progress of the same tech version compares. The policy and the guilds are as for `stockpile.changed`.

| Member | Content |
|---|---|
| `message.text` | The label and the unlocked items, for example `Fort Barley Bunker Base: tech unlocked: Advanced Bunker`. |
| `message.reference` | `tech:<structure ID>`. |
| `message.kind` | `alert`. |
| `guild_id`, `origin_guild`, `structure_id`, `structure_label`, `war`, `observed_at` | As for `stockpile.changed`. |
| `version` | The tech version of the structure, for example `fort_base.1`, or `null` when no version matched. |
| `unlocked` | The names of the items that reached 100 %. |

### Tunnels

The tunnel workflow publishes `tunnel.config.changed` when a filter category or the range of a maintenance tunnel changes. The first sighting of a tunnel gives no event. Only the settings of the same tunnel version compare. A change of a bit that is not a category gives no event. The policy and the guilds are as for `stockpile.changed`.

| Member | Content |
|---|---|
| `message.text` | The label and what changed, for example `Fort Barley Tunnel: configuration changed; range adjusted from 40m to 30.5m`. A change of the filters gives `configuration changed`, and a change of the range gives `range adjusted from <old>m to <new>m`. |
| `message.reference` | `tunnel:<structure ID>`. |
| `message.kind` | `alert`. |
| `guild_id`, `origin_guild`, `structure_id`, `structure_label`, `war`, `observed_at` | As for `stockpile.changed`. |
| `version` | The tunnel version of the structure, for example `tunnel.1`, or `null` when no version matched. |
| `range_m`, `previous_range_m` | The new and the old range in metres. |
| `filters_on`, `filters_off` | The categories that are on and off after the change. |

### Fields

The field workflow publishes `field.spawned` when the resource nodes of a field go up, and `field.depleted` when they go from more than 0 to 0. An oil field gives neither event. It publishes `field.full` in each upload that is not stale while the total in the harvesters of a field is at the full threshold of the field (`FieldWorkflow.FullAt`), also the first sighting and an unchanged state. The threshold is below the capacity, because a harvester stops when the output of its next order does not fit: 15 below 150 for an oil field, and 150 below 7500 for another field. The first sighting of a field gives no `field.spawned` or `field.depleted` event. The policy and the guilds are as for `stockpile.changed`.

The pin changes only when a player views the field. Thus the event comes with the first upload after the change, and the change happened between `previous_seen_at` and `observed_at`.

| Member | Content |
|---|---|
| `message.text` | The label and the change, for example `Fort Barley Salvage Field: field spawned (174 nodes)`, `Fort Barley Salvage Field: field depleted`, or `Fort Barley Oil Field: storage full (150)`. |
| `message.reference` | `field:<structure ID>`, for all three types. Thus a new event of the field replaces its message in Custos. |
| `message.kind` | `alert` for `field.spawned` and `field.full`, and `event` for `field.depleted`. |
| `guild_id`, `origin_guild`, `structure_id`, `structure_label`, `war`, `observed_at` | As for `stockpile.changed`. |
| `nodes`, `previous_nodes` | The nodes after and before the change. |
| `stored`, `previous_stored` | The total in the harvesters after and before the change. |
| `previous_seen_at` | The last sighting of the field before the change. The `previous_` members are not there for the first sighting of a full field. |

### Refineries

The refinery workflow publishes `refinery.output.full` for each full output slot in each upload that is not stale. This includes the first sighting and an unchanged state. The policy and the guilds are as for `stockpile.changed`.

| Member | Content |
|---|---|
| `message.text` | The label, the access, and the output, for example `Fort Barley Refinery: squad 573 output full: Diesel (12000)` or `Fort Barley Refinery: personal output full: Basic Materials (12500)`. |
| `message.reference` | `refinery:<structure ID>:<access>:<refined code name>`, where the access is `squad-<squad ID>` or `personal`. |
| `message.kind` | `alert`. |
| `guild_id`, `origin_guild`, `structure_id`, `structure_label`, `war`, `observed_at` | As for `stockpile.changed`. |
| `access` | `squad` or `personal`. |
| `squad_id` | The squad ID of the game, for a squad output. |
| `user_id` | The Discord user ID of the uploader, when the upload has one. |
| `refined_code_name`, `refined`, `limit` | The refined material, the amount in the slot, and the limit of the slot. |

### Factory queues

The factory workflow publishes `factory.queues.free` for each Mass Production Factory in each upload that is not stale. This includes the first sighting and an unchanged state. A Factory, and a Mass Production Factory without a known version, give no event. The policy and the guilds are as for `stockpile.changed`.

| Member | Content |
|---|---|
| `message.text` | The label and the free places of each category with free places, for example `Fort Barley Mass Production Factory: free places: Small Arms 23, Heavy Arms 24`, or `Fort Barley Mass Production Factory: no free places`. |
| `message.reference` | `factory:<structure ID>`. Thus a new event of the factory replaces its message in Custos. |
| `message.kind` | `alert`. |
| `guild_id`, `origin_guild`, `structure_id`, `structure_label`, `war`, `observed_at` | As for `stockpile.changed`. |
| `version` | The factory version of the structure, for example `mass_production.1`. |
| `categories` | Each category with `name`, `batches`, and `free`, as in `details.factory` of `find_structures`. |

### Requests

The [production requests](#production-requests) give four event types. An event goes to the guild of the request only, and its policy names that guild and its `Access.ReadRoleIds`. A change of the queues or the rank of an open request gives no event.

- `request.created` when a member creates a request.
- `request.progress` when a full queue of an upload counts, and the request is not done.
- `request.fulfilled` when the last queue counts, when a member sets a goal at or below the done queues, or when a member closes the request.
- `request.cancelled` when a member cancels a request.

| Member | Content |
|---|---|
| `message.text` | The display name of the item and the state, for example `MPF Order Argenti r.II Rifle: 3 queues of 9 crates, rank 1`, `MPF Order BMS - Packmule Flatbed: queues of 5 crates, no limit`, `MPF Order Argenti r.II Rifle: 2/3 queues (+1 Alpha)`, `MPF Order BMS - Packmule Flatbed: 2 queues (+1 Alpha)` without a goal, `MPF Order Argenti r.II Rifle: done, 3/3 queues (Alpha 2, Bravo 1)`, or `MPF Order Argenti r.II Rifle: cancelled at 1/3 queues`. The text of `request.fulfilled` names at most 5 contributors, with `unknown` for a member without a name, then `+N more`. |
| `message.reference` | `request:<request ID>`, for the four types. Thus each event of a request replaces its message in Custos. |
| `message.kind` | `alert` for `request.created`, and `event` for the other types. |
| `guild_id` | The guild of the request. |
| `war` | The war number. |
| `request_id`, `category`, `code_name`, `name` | The request and its item. |
| `queues`, `indefinite`, `done`, `rank`, `state` | The goal (`null` without a goal), true for an indefinite request, the full queues that counted, the priority rank or `null`, and `open`, `fulfilled`, or `cancelled`. |
| `user_id` | The member of the change, or of the counted queue. `null` for an upload without a Discord user. |
| `contributors` | Each member with full queues that counted: `user_id` (`null` without a Discord user) and `queues`, most queues first. |

The `time` of `request.progress` and of a `request.fulfilled` by a queue is the time when the server received the upload. For a change of a member, it is the time of the change.

## Pin workflows

A pin workflow reads one kind of data in the pins of an upload, stores it, publishes its events, and shows it in `find_structures`. The stockpiles are a workflow. The workflows are in [Custos.Server/Pins/](Custos.Server/Pins/). A workflow does not know the other workflows, and the upload pipeline does not know what a workflow reads. The metrics `custos.stockpile.*` give the crates, vehicles, and structures of all stockpiles ([Telemetry and health](#telemetry-and-health)).

The parser ([MapDataFile.cs](Custos.Server/MapData/MapDataFile.cs)) reads only the identity of each pin: the region, the coordinates, the code name, `LastUpdated`, and `RenderState`. It gives the recent and the initial item details to the workflows as JSON, with all members. Each workflow reads the members that it needs, also members that another workflow reads.

An upload goes through these steps:

1. The parser reads the file.
2. Each workflow whose code names match a pin reads its content in the pin. An invalid value gives the status 422.
3. In one transaction, the store records the structure of each pin. Then it gives the content of the pin to each workflow. The workflow compares it with its current state ([Observations.cs](Custos.Server/Pins/Observations.cs)), and writes its current and history rows.
4. After the commit, each workflow publishes its events. [EventAudience.cs](Custos.Server/Events/EventAudience.cs) gives the guilds that read the upload, their policies, and their labels.

`structures.details` keeps the detail members that no workflow holds in its own tables. For a new war, the server creates the partitions of the history tables of all workflows.

To add a workflow:

1. Make a folder in `Custos.Server/Pins/`.
2. Add the entities to [Storage/Entities.cs](Custos.Server/Storage/Entities.cs), and their configuration and sets to [CustosDbContext.cs](Custos.Server/Storage/CustosDbContext.cs). All table definitions stay in `Storage/`. Give a table that holds a facet of a structure the prefix `structure_` ([Storage](#storage)).
3. Add a migration. Write the partitioned history table, and its partitions for the existing wars, with SQL.
4. Add a class that extends `PinWorkflow<TContent>`. Set `Name` and `CodeNames`, and write `Read` and `ObserveAsync`. Override `HistoryEntities`, `BeginAsync`, and `PublishAsync` when the workflow needs them. For a section in `find_structures`, override `SectionsAsync` and `Section`.
5. Register the workflow in `Program.cs` with `AddPinWorkflow<T>()`.
6. Document a new event type in [Events](#events). A new section changes the card, so copy the card into `optio/evaluation/custos.json` (`EvaluationSetTests` gives it).
7. Add tests for `Read`, the storage, and the events.

`find_structures` shows the section of each workflow in `details`, by the name of the workflow. A structure without a section has no `details`. The tool description does not name the sections, so it does not grow with each workflow:

- The card of the server names each section, for example `tech`. `Section.Summary` adds a short text after the name, for example `tunnel (maintenance tunnels)`. Omit it when the name is sufficient. The server makes the card from the registered workflows when it starts. Thus the model knows the data before a call.
- `Section.Legend` explains only what the member names cannot say. It leaves out a member that derives from an explained member, for example `source_left_now` after `source_left`, and a member that repeats in other sections, for example `version`. The result of `find_structures` holds `details_legend` with the legend of each section on its page only.

### Tech

The tech workflow ([Pins/Tech/](Custos.Server/Pins/Tech/)) reads `Values` of each structure with a tech tree: the progress of each tech item.

- A tech version gives the names of the items in the order of `Values`. [TechVersions.cs](Custos.Server/Pins/Tech/TechVersions.cs) holds the versions, with their sources in the game files.
- The server stores the progress by index, with the ID of the version. It reads a row with the version of the row, never with the newest version. Thus old rows stay readable after a game update changes the tech.
- A version never changes after a release. For a game update, add a new version with the first war number that has the new tech. For a pin, the server uses the newest version of its code name with the same count of items. The first war of that version must not be after the war of the upload.
- When no version matches, the server stores the progress with no version, and the metric `custos.pins.unknown_versions` counts the pin. The items then show as `tech 1`, `tech 2`, and so on.
- `structure_tech` keeps the current progress, and `structure_tech_changes` each change.
- In `find_structures`, `details.tech` holds `version` and `items`, each with `name` and `progress`. A locked item (0 %) is not in `items`.
- The metric `custos.tech.unlocked` counts the structures with each unlocked item ([Telemetry and health](#telemetry-and-health)).

### Tunnels

The tunnel workflow ([Pins/Tunnels/](Custos.Server/Pins/Tunnels/)) reads the settings of a maintenance tunnel (`MaintenanceTunnel`): the filter mask in `DetailValue` and the range in `AltDetailValue`. The stockpile of a tunnel is in the stockpile workflow, as for all pins.

- A tunnel version gives the category of each bit of the mask. [TunnelVersions.cs](Custos.Server/Pins/Tunnels/TunnelVersions.cs) holds the versions. The rules are as for the [tech versions](#tech). The server stores the raw values with the ID of the version, and reads a row with its own version.
- The workflow also keeps the Maintenance Supplies of the public stockpile as `supplies`, so the history gives the use of supplies over time (#228). A change of the supplies gives a history row but no event. A row from before the column has no supplies.
- `structure_tunnels` keeps the current settings, and `structure_tunnel_changes` each change.
- In `find_structures`, `details.tunnel` holds `version`, `range_m`, `filters_on`, `filters_off`, and `supplies`.
- The metric `custos.tunnel.supplies` gives the supplies of each tunnel ([Telemetry and health](#telemetry-and-health)).

### Production

The production workflow ([Pins/Facilities/](Custos.Server/Pins/Facilities/)) reads the item that an assembly station or a dry dock builds, its progress, and the installed modification (#199). The stockpile of the facility is in the stockpile workflow, as for all pins. The workflow publishes no event. [FacilityWorkflow.cs](Custos.Server/Pins/Facilities/FacilityWorkflow.cs) describes the values of the pin.

- A facility version gives the items with their build times, and the items of each modification. [FacilityVersions.cs](Custos.Server/Pins/Facilities/FacilityVersions.cs) holds the versions, with their sources in the game files. The rules are as for the [tech versions](#tech). The server stores the raw values with the ID of the version, and reads a row with its own version.
- `structure_facilities` keeps the current production, and `structure_facility_changes` each change. Thus the history gives the start and the rate of each build.
- In `find_structures`, `details.production` holds `version`, `modification`, `idle`, `item_id`, `code_name`, `name`, `progress`, `observed_at`, and `estimated_finish_at`. The estimate is `observed_at` plus the rest of the build time.

### Fields

The field workflow ([Pins/Fields/](Custos.Server/Pins/Fields/)) reads the resource fields (#216). The stockpile of a field is in the stockpile workflow, as for all pins.

- `structure_fields` keeps the nodes of each field (`DetailValue`), the sum of its public stockpile as `stored`, and `depleted_at`: the first sighting at 0 nodes after a sighting with nodes. A spawn clears it. `structure_field_changes` keeps each change of the nodes or of `stored`.
- The pin changes only when a player views the field. Thus a spawn or a depletion is a window between two sightings in the history.
- The values need no index map, so the workflow has no versions.
- In `find_structures`, `details.field` holds `depleted_at`. Only a depleted field has the section.
- The metrics `custos.field.nodes` and `custos.field.respawn.interval` give the nodes of each field and the time from a depletion to the next spawn ([Telemetry and health](#telemetry-and-health)).

### Factories

The factory workflow ([Pins/Factories/](Custos.Server/Pins/Factories/)) reads the production queues of a Factory (`Factory`) and a Mass Production Factory (`MassProduction`) (#218). For a Mass Production Factory, it publishes `factory.queues.free` ([Factory queues](#factory-queues)).

- `Values` holds the count of batches in the queue of each category. A factory version gives the categories and the queue size. [FactoryVersions.cs](Custos.Server/Pins/Factories/FactoryVersions.cs) holds the versions, with their sources in the game files. The rules are as for the [tech versions](#tech). Without a version, the categories show as `category 1`, `category 2`, and so on, with no free places.
- `structure_factory_queues` keeps the current queues, and `structure_factory_queue_changes` each change.
- `FactoryEntries` holds the batches of the player who uploads (#289): the category, the seconds left, and the item of each crate. A batch is the crates that one player queues in one category of a factory at one time. A factory version also gives the items of each category. `structure_factory_batches` keeps one row for each item of a batch, with the player and an estimate of the end: the first sighting plus the seconds left. A later sighting of the same items with seconds left that did not go up is the same batch, and does not change the estimate. Otherwise it is a new batch. The MCP tool `get_production` gives the crates of the batches by item, category, or member ([MCP endpoint](#mcp-endpoint)). The metrics `custos.production.crates` and `custos.production.batches.active` give the crates of the war and the active batches ([Telemetry and health](#telemetry-and-health)).
- A factory version also gives the crates of a full batch: 4 in a Factory, 9 in a Mass Production Factory, and 5 for its `Vehicles` and `Structures`. A new full batch of one item of a Mass Production Factory counts for the open request of the item ([Production requests](#production-requests)). `production_requests` keeps the requests, and `production_request_batches` the batches that counted.
- In `find_structures`, `details.factory` holds `version`, `batches`, `categories` (each with `name`, `batches`, and `free`), and `observed_at`. For the caller of the tool, `mine` holds the batches that are active by their estimate: `category`, `items` (each with `code_name`, `name`, and `crates`), `started_at`, and `estimated_finish_at`.

### Refineries

The refinery workflow ([Pins/Refineries/](Custos.Server/Pins/Refineries/)) reads the orders and the outputs of a refinery (`Refinery`) (#217). The stockpile of the refinery is in the stockpile workflow, as for all pins. [RefineryWorkflow.cs](Custos.Server/Pins/Refineries/RefineryWorkflow.cs) describes the values of the pin.

- `structure_refinery_queues` keeps one row for each player at each refinery, with the slots as JSON. `structure_refinery_queue_changes` keeps each change.
- `structure_refinery_submissions` keeps the source material that a player put in, for each order, between two sightings of the player's queue. The table is for statistics of the contributions later; no tool reads it now.
  - `estimated` is the contribution: the new source minus the rest of the source of the last sighting, which goes down with the time against its seconds left.
  - `submitted` is the rise of the source, the lower limit.
  - The first sighting of a queue counts all its source, with no `previous_seen_at`.
- A refinery version gives the recipes in the order of `Index`, with the ratio and the output limit. [RefineryVersions.cs](Custos.Server/Pins/Refineries/RefineryVersions.cs) holds the versions, with their sources in the game files. The rules are as for the [tech versions](#tech).
- In `find_structures`, `details.refinery` shows what is active now, for the caller of the tool: `mine` (the active orders of the caller) and `outputs` (each squad output, and the personal output of the caller). [RefineryEstimates.cs](Custos.Server/Pins/Refineries/RefineryEstimates.cs) gives the estimates now. The section does not show the queue or the submissions of each player.

## Storage

The server keeps the parsed data in PostgreSQL. It applies its migrations when it starts. Issue #1 holds the design ("Extension: guild storage in `server/`").

- `guild_id`, then `war_id`, start the key of each table of guild data. `wars`, `guild_settings`, `target_templates`, `target_template_changes`, and `member_points` are the tables without `war_id`. `wars` is the only table without `guild_id`.
- `guild_settings` holds the settings document of each guild as `jsonb` ([Guild settings](#guild-settings)).
- `stockpile_targets` and `target_templates` hold the target entries as `jsonb` ([Stockpile targets](#stockpile-targets)). `stockpile_targets` has no foreign key to `stockpiles`, because the stockpile can be a record of another guild. A unique index on `lower(name)` keeps a template name unique in one guild. The history is in `stockpile_target_changes`, with one partition for each war, and in `target_template_changes`, without partitions, because a template stays across wars.
- `structures` has `generated_label` and `label` ([Structure labels](#structure-labels)). A unique index on `lower(coalesce(label, generated_label))` keeps the label that shows unique in one guild and one war.
- `map_regions`, `map_places`, and `map_items` hold the map data of each region for each war. They are reference data, as `wars` is.
- The current state is in `structures`, `stockpiles`, and `stockpile_entries`. The history is in `structure_changes` and `stockpile_changes`. The history keeps a change, not a sighting: for equal content, the server only moves `last_seen_at`. Data that is not newer than the last sighting changes nothing.
- A table that holds a facet of a structure has the prefix `structure_`, and its history table ends in `_changes`: `structure_tech` ([Tech](#tech)), `structure_tunnels` ([Tunnels](#tunnels-1)), `structure_facilities` ([Production](#production)), `structure_fields` ([Fields](#fields-1)), `structure_factory_queues` with `structure_factory_batches` ([Factories](#factories)), and `structure_refinery_queues` with `structure_refinery_submissions` ([Refineries](#refineries-1)).
- The ID of a structure is a UUID version 5 of the shard, the war, the region, and the coordinates as exact float32. The ID of a stockpile is a UUID version 5 of the structure and the name. Thus each guild calculates the same IDs ([EntityIds.cs](Custos.Server/Storage/EntityIds.cs)).
- The server keeps a public stockpile only when it has entries, or when the server already knows it.
- The server ignores a pinned item with `LastUpdated` before the start of the war.

### Wars

The war monitor asks the war API for the current war on an interval. An upload does the same. For a new war, the server adds the row to `wars`, creates the partitions of the history tables, and sets `ended_at` on the earlier war. Then the war monitor gets the static map data and the public dynamic map data of each region one time for the war. The request for the static data has `If-None-Match` with the `ETag` of the earlier war. A region that does not answer gets a new request at the next interval. A partition name has the war number, for example `stockpile_changes_w142`. The archive and the purge of a war are not automated.

### Migrations

The server applies all pending migrations when it starts, before it accepts requests. The container image does this too, so a deployment needs no .NET SDK and no separate migration step. EF Core locks the migration history while it applies migrations.

To add a migration in development:

```sh
dotnet tool restore
dotnet ef migrations add <Name> --project Custos.Server --output-dir Storage/Migrations
```

EF Core cannot declare a partitioned table. A migration that creates or changes a history table must use SQL for it, as the migration `Initial` does.

## Authentication with Keycloak

Custos logs in through Optio: Keycloak gets the Client ID Metadata Document (CIMD) of Custos from Optio ([optio/README.md](../optio/README.md)). The server sees only tokens that Optio gets through a token exchange (RFC 8693), and tokens of MCP harnesses.

- A token of the server has the audience `Custos:Resource`. The scope of the server adds it: `custos:read` or `custos:write`.
- An exchanged token has `azp` `optio`, the claim `discord_id`, and the claims of the scopes of the client `optio`. A claim of a scope that only the client of Custos has, for example `active_guild` from a hardcoded scope, is not in it. Give such a scope to the client `optio` too.
- An exchanged token expires no later than the token of Custos.

## Telemetry and health

The server sends traces, metrics, and logs through OpenTelemetry. It exports them with OTLP only when the environment has `OTEL_EXPORTER_OTLP_ENDPOINT`. The standard variables `OTEL_EXPORTER_OTLP_*` configure the exporter. The service name is `Custos`, and `OTEL_SERVICE_NAME` replaces it. The server also adds `service.version`. In development, the Aspire dashboard shows the three signals.

- Instrumentation: ASP.NET Core, `HttpClient`, the .NET runtime, Npgsql, and the metrics of EF Core. The traces leave out the health endpoints.
- The server has one activity source and one meter, each with the name `Custos.Server` and the version of the build.

The tags of a structure are `guild`, `structure` (the ID), `label` (the label that shows), and `structure_type` (the code name). A job updates the gauges of the pin workflows each minute from the current state: the last state that an upload gave. The first update is one minute after the start.

| Instrument | Unit | Content |
|---|---|---|
| `custos.uploads` | `{upload}` | The uploads that reached the handler, with the tag `outcome`: `accepted`, `forbidden`, `too_large`, `not_map_data`, `unavailable`, or `error`. A refusal before the handler (`401`, `415`, `429`) is only in the metrics of ASP.NET Core. |
| `custos.upload.parse.duration` | `s` | The time to parse the map data file. |
| `custos.discord.request.duration` | `s` | The requests of the bot to the REST API of Discord, with the tags `outcome` (`ok`, `client_error`, `rate_limited` (`429`), `server_error` (`5xx`), or `error` (no answer)) and `route` (the method and the path, with `{id}` for each ID and token, for example `GET /guilds/{id}/members/{id}`). A lookup that a cache answers is not a request. |
| `custos.discord.gateway.events` | `{event}` | The gateway events that change the cache of the guilds and their roles, with the tag `type`: `guild_create`, `guild_update`, `guild_delete`, `role_create`, `role_update`, or `role_delete`. |
| `custos.cache.lookups` | `{lookup}` | The lookups in a cache of Discord data, with the tags `cache` and `result` (`hit` or `miss`). `guild`: a guild of an access check in the gateway cache. `member_name`: a name of a user for a tool result. |
| `custos.war_api.answers` | `{answer}` | The requests to the war API, with the tag `outcome`: `fresh`, `stale` (the server used the last answer), or `none`. |
| `custos.pins.unknown_versions` | `{pin}` | The pins whose values match no known version of their structure, with the tag `workflow`, for example `tech`. Add a version for a game update when this count grows. |
| `custos.production.crates` | `{crate}` | A gauge: the crates of the factory batches of the current war up to now ([Factories](#factories)), with the tags `guild`, `war`, `category`, `item` (the code name, or `unknown`), and `stage`: `started` (the first sighting is not after now) or `finished` (the estimated end is not after now). In a war, the value only goes up. A job reads it from the database each minute, so a restart loses no crates. The first run is one minute after the start of the server. |
| `custos.production.batches.active` | `{batch}` | The factory batches of the current war that have started and not ended by the estimate, with the tags `guild` and `category`. The job of `custos.production.crates` updates it each minute. |
| `custos.requests` | `{request}` | A gauge: the [production requests](#production-requests) of the current war, with the tags `guild`, `war`, `category`, `item`, `state` (`open`, `fulfilled`, or `cancelled`), and `goal` (`finite` or `indefinite`). A request keeps `indefinite` after a member closes it. The job of `custos.production.crates` updates it each minute. |
| `custos.requests.crates` | `{crate}` | A gauge: the crates of the production requests of the current war, with the tags of `custos.requests` without `state`, and `stage`: `requested` (the goals of the requests that are not cancelled; an open indefinite request has no goal) or `done` (the full queues that counted). For example, the `requested` crates of an item give the crates that the guild requested in the war. |
| `custos.requests.open.age` | `s` | A gauge: the time since the creation of each open production request, with the tags `guild`, `category`, `item`, `goal`, and `requested_crates` (the crates of the goal, or `none`). |
| `custos.requests.fulfilment.duration` | `s` | The time from the creation to the fulfilment of a production request, with the tags `guild`, `category`, `item`, and `goal`. A close by a member is a fulfilment too. The buckets go from 10 minutes to 2 weeks. A query with `goal="finite"` leaves out the indefinite requests. |
| `custos.stockpile.item_crates` | `{crate}` | The item crates of each stockpile of the current war, with the tags of the structure, `stockpile` (the name, or `public`), and `item` (the code name). An item with a quantity of 0 is not in the gauge, so a stockpile without item crates is not in it. A sum gives a total, for example the item crates of a stockpile. |
| `custos.stockpile.vehicles` | `{vehicle}` | The vehicles of each stockpile, with the tags and the rule of 0 of `custos.stockpile.item_crates`. |
| `custos.stockpile.vehicle_crates` | `{crate}` | The vehicle crates of each stockpile, with the tags and the rule of 0 of `custos.stockpile.item_crates`. |
| `custos.stockpile.structures` | `{structure}` | The structures (shippables) of each stockpile, with the tags and the rule of 0 of `custos.stockpile.item_crates`. |
| `custos.stockpile.structure_crates` | `{crate}` | The structure crates of each stockpile, with the tags and the rule of 0 of `custos.stockpile.item_crates`. The loose items of a stockpile have no metric. |
| `custos.tunnel.supplies` | `{supply}` | The Maintenance Supplies of each maintenance tunnel of the current war, with the tags of the structure. |
| `custos.tech.unlocked` | `{structure}` | The structures of the current war with a tech item unlocked, with the tags `guild`, `structure_type`, and `tech` (the name of the item). |
| `custos.field.nodes` | `{node}` | The resource nodes that remain in each resource field of the current war, with the tags of the structure. |
| `custos.field.respawn.interval` | `s` | The time from the depletion of a resource field to its spawn, with the tags `guild` and `structure_type`. The spawn is in the window from the last sighting at 0 nodes to the first sighting with nodes, so the value is the middle of the window minus `depleted_at`. A window over one hour gives no value. The buckets go from 5 minutes to 6 hours; the backend gives the percentiles, for example `histogram_quantile(0.95, ...)` in Prometheus. |

The health checks have tags. `/health/alive` runs the checks with the tag `live`, and `/health/ready` the checks with the tag `ready`. `ready` holds the database only.

Two flags run before the server starts:

| Flag | Content |
|---|---|
| `--version` | Writes the version of the build, and stops. |
| `--healthcheck` | Gets `/health/alive` of the server on this machine, and stops. The exit code is `0` for a healthy server, and `1` for all other answers. The URL comes from `ASPNETCORE_URLS`, else from `ASPNETCORE_HTTP_PORTS`, else port 8080. |

The client of the war API has the standard resilience handler: 3 attempts of at most 5 seconds each, and 15 seconds in total. After that, the rule of the last answer applies (`WarApiBaseUrl` in [Configuration](#configuration)).

## Format

[CSharpier](https://csharpier.com) formats the C# code. `.editorconfig` sets the line width to 100 characters.

```sh
dotnet tool restore
dotnet csharpier format .
```

CSharpier does not wrap comments and strings. Keep them at 100 characters or less by hand. CI runs `dotnet csharpier check .` and fails on a longer line. The generated migration files are excluded.

## Tests

```sh
dotnet test
```

The tests check the JSON documents against the schemas in [spec/schemas](../spec/schemas/). The tests need Docker: they start PostgreSQL with Testcontainers, and each test server gets its own database. The test in the category `Integration` also starts Keycloak and does the full login. Use `--filter "Category!=Integration"` to skip it.

## Container

CI publishes the image `ghcr.io/atlashq-gg/custos-server`:

| Tag | Content |
|---|---|
| `X.Y.Z`, `X.Y` | The release from the Git tag `server-X.Y.Z`. |
| `X.Y.Z-<pre>` | The pre-release from the Git tag `server-X.Y.Z-<pre>`, for example `server-0.3.0-alpha.1`. A pre-release does not change `X.Y`. |
| `unstable` | The latest build of `main`. |
| `sha-<commit>` | The build of one commit on `main`. |

```sh
docker pull ghcr.io/atlashq-gg/custos-server:unstable
```

The image holds the catalog of the game, a file from the Foxhole wiki under CC BY-NC-SA 4.0 ([catalog/LICENSE.md](catalog/LICENSE.md)). The label `org.opencontainers.image.licenses` names both licenses. The NonCommercial term applies to the image. For a commercial use, build the image without `catalog/catalog.json`.

To build and run the image locally:

```sh
docker build -t custos-server .
docker run -p 8080:8080 -e Custos__Resource=https://records.example.com/mcp -e Custos__Authority=https://id.example.com/realms/custos -e ConnectionStrings__custos="Host=db;Database=custos;Username=custos;Password=..." custos-server
```

## Deploy

[deploy/README.md](../deploy/README.md) deploys the full system: Keycloak, PostgreSQL, the broker, this server, and Optio. Only `/mcp` and its metadata document need a public route.
