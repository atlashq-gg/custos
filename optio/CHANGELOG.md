# Changelog

## Unreleased

### Upgrade

- A scheduled query sends nothing to its targets now. To send its result to a channel or a stream, make it again with `optio_discord_send_message` or `optio_stream_notify` in `approved_tools`, and with the target in the question.

### Changes

- The answer gives each time in the time zone of the user and in the format of the locale ([#249](https://github.com/atlashq-gg/custos/issues/249)). Before, the answer gave the times of the tools in UTC, and the model converted and formatted times itself, for example "14:45 AM". `optio_current_time` has a new argument `times`: it converts UTC times, and gives each with a text to write in the answer. Optio now uses the `locale` of the query request, which it ignored before. When the zone of the user is not known, the result of `optio_current_time` says so, and the answer gives the times in UTC.
- A new test of the category `Evaluation` runs a whole query with the real model, and makes sure that the answer gives a time of a tool in the zone and the format of the user.
- The discovery document names the redirect URI `{PublicBaseUrl}/oauth2callback` ([#247](https://github.com/atlashq-gg/custos/issues/247)). After the login, the browser shows a page of Optio that tells the user that Custos completes the login, and the page sends the browser on to `custos://oauth2callback`. Before, the browser stayed on the last page of Keycloak. The Client ID Metadata Document lists both redirect URIs, so an older Custos still logs in. Keycloak needs no change: the host of Optio is a trusted domain already.
- A scheduled query is silent by default ([#212](https://github.com/atlashq-gg/custos/issues/212)). Optio does not send the answer of the model. Only a call of a message tool sends a message, and the system prompt tells the model to send one only when the question asks for it. Before, each run sent its answer, also an answer such as "no message".
- Each run of a scheduled query can call `optio_discord_dm_me` with no approval, so that the model can tell the owner of a problem.
- `optio_schedule_create` refuses targets for a scheduled query. The run and the views ignore the targets of a scheduled query that an older version made.
- A new test of the category `Evaluation` runs whole scheduled queries with the real model, and makes sure that a run sends a direct message only when its question asks for one.
- The evaluation case "Which crew does the next fuel run?" failed in some runs: the model read the schedules of the user, because "next run" can name a schedule. The case is now "Who leads the fuel crew?", with the same intent: Custos holds no crews.

## 0.2.0-alpha.2

A pre-release, with the fix of the scheduled queries, the message kind `alert`, and the metrics of the Discord interactions.

### Changes

- Each run of a scheduled query failed with `The query failed.`: the model API refused the ID of the opening call of `optio_current_time`, because the reference of a scheduled query has `:` ([#182](https://github.com/atlashq-gg/custos/issues/182)). The ID now has `-` in place of each character that the API does not accept. The query reference does not change.
- The evaluation set sends a case with `approved` with the reference of a scheduled query, as a run does. A new test of the category `Evaluation` sends the first request of a scheduled query to the model API.
- A producer can send an event of the kind `alert`, for a message that needs the attention of the user ([#178](https://github.com/atlashq-gg/custos/issues/178)). Before, Optio did not send such an event, and counted it.
- New metrics of the Discord interactions ([#190](https://github.com/atlashq-gg/custos/issues/190)): `optio.discord.request.duration` (the REST requests of the bot, by outcome and route), `optio.discord.gateway.events` (the gateway events that change the member cache, by type), and `optio.cache.lookups` (the cache hits and misses of the member access and of the token exchange) ([Health and telemetry](README.md#health-and-telemetry)).

## 0.2.0-alpha.1

### Upgrade

- Update [deploy/nats/nats.conf](../deploy/nats/nats.conf) before the upgrade: the user `optio` publishes below `events.optio.>`.
- Change the client `optio` in Keycloak as in [step 5 of the guide](../deploy/keycloak/README.md#5-client-optio), for the offline grant.
- The Discord tools and the schedules send messages through the bot of Optio. Give the bot View Channel and Send Messages in each channel that the members use with Optio ([Discord tools](README.md#discord-tools)).
- To let members who are not administrators moderate Optio, add their roles with `/optioadmin moderators add`.

- For the offline grant, set `GrantKeys` (for example `/run/secrets/Optio__GrantKeys__0`, from `openssl rand -base64 32`). Without a key, Optio has no grant.
- Before the upgrade, add a query role in each guild with `/optioadmin access add`. With no query role, only the administrators of a guild can ask Optio a question.
- The query needs the database (`ConnectionStrings:optio`).
- Remove `MaxQueriesPerHour` and `MaxConversationBytes` from the configuration. Optio no longer reads them.
- For limits of the operator, set `GuildTokensPerHour`, `UserTokensPerHour`, `OperatorGuildId`, and `OperatorRoleIds`. Without them, there is no guild pool, no user cap, and no `/optioctl`.

### Changes

- The offline grant of a user ([ADR 0009](../docs/adr/0009-optio-keeps-an-offline-grant-of-the-user.md)). `/optio grant` gives a link for the code flow of the client `optio`, and `/optio revoke` deletes and revokes the grant. Optio keeps the offline token encrypted in the new table `user_grants`, with the keys of the new option `GrantKeys`. The new endpoints are `GET /grant` and `GET /grant/callback`.
- Keycloak: [step 5](../deploy/keycloak/README.md#5-client-optio) changed. The client `optio` has the standard flow, the redirect URI of the grant callback of Optio, PKCE with `S256`, and the optional client scopes `offline_access` and `custos:client`. Optio uses them for the offline grant of a user ([#141](https://github.com/atlashq-gg/custos/issues/141)). Step 2 and step 8 name the grant too.
- [deploy/nats/nats.conf](../deploy/nats/nats.conf): the user `optio` no longer has `$JS.API.STREAM.INFO.KV_OPTIO_QUERIES` and `$JS.API.CONSUMER.DELETE.KV_OPTIO_QUERIES.>`. Optio does not use them. A broker with the old file still works.
- The settings of a guild are one versioned document, as in the Server. It holds the roles that can ask Optio a question, the text of the guild and of each role for the system prompt, and the tokens in one hour for each role and each member. The migration moves the prompt of each guild into the document. Two changes at the same time both stay.
- `/optioadmin` has the commands `settings view`, `settings update [file]`, `prompt guild`, `prompt role`, `access add`, `access remove`, `limit role`, and `limit user`. They replace `/optioadmin settings`.
- Token use: each request to the model writes a row to the new table `query_usage`. The row holds the guild, the user, a hash of the session, the reference of the query, the model, and the four token counts. It also holds the ID of the response message at the provider of the model (`msg_...` of Anthropic). Each day, Optio removes the rows older than `UsageRetentionDays` (default 90). The new metric `optio.model.tokens` counts the tokens by guild and type.
- Access and limits of a query. An administrator can always ask. Another member needs a query role of the guild. With no query role, only administrators can ask: add a role with `/optioadmin access add` so that members can ask. Optio gets the roles of a user without an open stream from Discord. The limits are tokens in a sliding hour, from the usage rows. There are three limits: the member in the guild, the user in all guilds, and the guild pool. Cache reads do not count. A refusal is `403` or `429` with `Retry-After`. The limits work with more than one instance and after a restart.
- The query needs the database. Optio no longer has `MaxQueriesPerHour` and the count of queries in memory.
- `/optioctl limit guild` and `/optioctl limit user` set the pool of a guild and the cap of a user in the new table `operator_limits`. Optio registers them only in the guild `OperatorGuildId`, for the roles `OperatorRoleIds`. `GuildTokensPerHour` and `UserTokensPerHour` give the defaults. Without them, there is no pool and no cap.
- The system prompt holds the text of each role of the user after the text of the guild. Its first part is the same for each guild and each user, so the cache of the model keeps it.
- A conversation keeps its size in tokens. `MaxContextTokens` (default 100000) replaces `MaxConversationBytes`: Optio no longer removes the oldest queries. A follow-up of a full conversation gets `409` with the type `urn:custos:problem:conversation-full`.
- Notices of the kind `notice` at `NoticePercent` (default 75). After each answer, a notice gives the use of the conversation. When the user asks, a notice gives the highest use of the limits of the user, one time in each hour.
- Usage commands. `/optio usage` is for each member and shows percents only. `/optioadmin usage [user]` shows the tokens in the guild to a guild administrator. `/optioctl usage [guild_id] [user_id]` is for an operator. With no option, it shows all guilds and the 5 guilds with the most use.
- Metrics: `optio.stream.users`, the users with an open stream by guild, and `optio.events.published`, each event one time by guild and source.
- The query accepts the optional members `time_zone` and `locale` of [spec/06-query.md](../spec/06-query.md). A value that is not valid gets `400`. Optio uses the time zone for the internal tools.
- A framework for internal tools: the tools of Optio itself, as the service `optio`. They work as the tools of an MCP service, with the question before a change. No MCP service can have the name `optio`.
- The internal tool `optio_current_time`: the time in UTC and in the zone of the argument or of the query request. Each query calls it after the question, so the model knows the time. The evaluation set has the cases of the internal tools in `evaluation/optio.json`.
- Schedules of the members in the new table `schedules`: one run, or a repeat each day, each week, or each N hours. A scheduler claims each due run for one instance, and runs it at most once. New options: `MaxSchedulesPerUser`, `MinRepeatMinutes`, and `SchedulePollSeconds`.
- The internal Discord tools. They list the channels and the roles, and find a member. They send a direct message to oneself, and a message to a channel or a public thread with role mentions. Optio examines the permissions of the user and of the bot before each message.
- The internal tool `optio_stream_notify`: a stream message to one member of the guild, or to each member with Mention Everyone. Optio publishes it as a producer with the source `optio`, the type `reminder.sent`, and the kind `reminder`.
- The producer event has the optional member `message.kind`: `event` or `reminder` ([docs/producers.md](docs/producers.md)).
- [deploy/nats/nats.conf](../deploy/nats/nats.conf): the user `optio` can publish below `events.optio.>`. Update the broker configuration before the upgrade.
- The delivery of a reminder to its targets. A target is a direct message to the owner, or a channel or a public thread with role mentions. It can also be the stream of a member or of the guild. The owner gets a direct message for each target that fails. The scheduler runs when the query runs.
- The schedule tools `optio_schedule_create`, `optio_schedule_list`, and `optio_schedule_cancel`. A user makes, lists, and cancels the own reminders and scheduled queries in a query. Each channel, role, member, and schedule ID must come from a tool result, also in a target. The question before a create shows the first run in the time zone of the user, and the name of each target.
- The claim of a daily or weekly schedule in a time zone other than UTC failed, because PostgreSQL accepts only UTC. Optio now keeps each next run in UTC.
- Scheduled queries ([#141](https://github.com/atlashq-gg/custos/issues/141)). At each run, Optio asks the question for its owner with the offline grant. It examines the access and the limits of the owner, and refreshes the grant. Then it runs the model with the read tools and the write tools that the owner approved. An approved write tool runs with no question, and a run can never make a schedule. Optio sends the answer to the targets of the schedule. With no grant, the create sends the link of the grant in a direct message.
- The column `approved_tools` of the table `schedules`.
- The refresh of a grant locks the grant in the database. Thus each offline token goes to Keycloak one time, also with more than one instance. A refusal with `invalid_grant` ends the grant, and the owner gets one direct message.
- Moderators of Optio in a guild: administrators, and the roles of the new member `Access.ModeratorRoleIds` of the settings. `/optioadmin moderators add` and `remove` change the list.
- Timeouts. `/optiomod timeout set`, `remove`, and `list` in the new table `member_timeouts`. A timeout of Optio or of Discord blocks the queries, the schedule creation, and the runs of the member. A query of such a member gets `403` with the type `urn:custos:problem:member-timeout`. The member gets a direct message when a moderator gives or removes a timeout.
- `/optio schedules list`, `view`, and `cancel` for the owner. `/optiomod schedules list`, `search`, `view`, and `cancel` for a moderator. A moderator cancel sends the owner a direct message with the reason. Each cancel writes an audit line.
- The metric `optio.schedules.runs` by `guild`, `kind`, and `outcome`.
- A case of the evaluation set can be a run of a scheduled query, with the member `approved`.

## 0.1.0

The first release. Optio is the service that Custos calls ([ADR 0006](../docs/adr/0006-optio-is-the-service-of-the-contract.md)).

- The discovery document and the Client ID Metadata Document of Custos. The discovery document lists the features in `features_supported`: always `upload`, `stream` while the stream is on, and `query` while the query is on. The default `ServiceName` is `Optio`, the name that Custos shows to the user.
- The upload relay: Optio exchanges the token of Custos for a token of the Server (RFC 8693), and sends the body to the upload API of the Server.
- The producer contract [docs/producers.md](docs/producers.md) and its schema [schemas/event.schema.json](schemas/event.schema.json): a domain service publishes each event with its data and its access policy on NATS JetStream ([ADR 0007](../docs/adr/0007-a-broker-carries-domain-events.md)).
- The stream of `spec/05-stream.md` at `GET /api/v1/stream`, with `stream_endpoint` in the discovery document. Optio makes the stream of the events on NATS JetStream at its start. Each open stream has its own reader on the broker, applies the access policy of each event with the roles of the member from Discord, and first sends its position. Without the broker, a stream request gets `503`, and the upload still works.
- The query of `spec/06-query.md` at `POST /api/v1/query`, with `query_endpoint` in the discovery document. The record of each query is in the NATS bucket `OPTIO_QUERIES`, and its messages go to the stream `OPTIO` below `queries.<guild>.<user>.<client>`. The loop calls the Claude API and the read-only tools of the MCP services, with the card of each service in the prompt. A part of a query has a budget of time and of tool calls. The conversation of a client stays in the bucket `OPTIO_CONVERSATIONS` for the follow-up window. The actions `stop`, the replacement by a new query, the limits of one open query for each user and of queries in each hour, and the close of interrupted queries at the start and the stop.
- Changes: a write tool of a service with `WriteScope` waits for the decision of the user. The states `waiting` and `applying`, the actions `accept` and `refuse`, the expiry of a question after `QuestionSeconds`, the question with the rules of code, the check of each ID of a write call, and `result_unknown` after a failed change. A question continues after a restart.
- The prompt of a guild: the database of Optio (PostgreSQL, `ConnectionStrings:optio`) holds the settings of each guild, and readiness checks it. An administrator sets the prompt with `/optioadmin settings` in Discord. The query puts it last in the system prompt.
- The evaluation set: the test category `Evaluation` examines with the real model whether it selects the correct service and tool for a question. [evaluation/custos.json](evaluation/custos.json) is the set of the Server, and `Optio__EvaluationSet` adds a set of the operator. The example [docs/operator-text.example.txt](docs/operator-text.example.txt). A warning in the log when a service gives a new tool.
- The log of Optio holds the log of the Discord gateway: the connection, a close with its code, for example `4014` without the Server Members Intent, and a reconnection. A gateway request that Discord rate limits gives a warning.
- Telemetry: the metrics `optio.events`, `optio.events.age`, `optio.streams`, `optio.queries`, and `optio.tool.calls`. The service name is `Optio`, unless `OTEL_SERVICE_NAME` sets another.
- The AppHost starts the full system: Keycloak, PostgreSQL, NATS, the Server, and Optio. It reads the realm and the NATS configuration from `deploy/`.
- [deploy/README.md](../deploy/README.md) deploys the full system with Docker Compose, with [deploy/nats/nats.conf](../deploy/nats/nats.conf), `compose.yaml`, and `.env.example`.
