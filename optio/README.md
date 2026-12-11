# Optio

Optio is the service that Custos calls ([ADR 0006](../docs/adr/0006-optio-is-the-service-of-the-contract.md)). It implements the contract of [spec/](../spec/README.md): the discovery document, the upload, the stream, and the query. It calls the domain services, for example the [server](../server/README.md), with a token of the user for each service.

Optio serves the discovery document and the Client ID Metadata Document of Custos, and relays the upload. It sends the events of the domain services on the stream. It answers the questions of the user with a model and the MCP tools of the domain services.

## Run

Requirements: .NET SDK 10 and Docker. The AppHost of the full system starts Optio on `http://localhost:5090`, with the Server, Keycloak, PostgreSQL, and the NATS broker ([deploy/system/README.md](../deploy/system/README.md)):

```sh
dotnet run --project ../deploy/system/Custos.AppHost
```

Optio has the stream only with the parameter `optio-discord-token`, and the query only with the parameter `claude-api-key`.

## Endpoints

| Endpoint | Content |
|---|---|
| `GET /.well-known/custos-configuration` | The discovery document ([spec](../spec/01-discovery.md)). |
| `GET /.well-known/custos-client` | The Client ID Metadata Document (CIMD) of Custos. Its URL is the client ID. It lists `custos://oauth2callback` and `{PublicBaseUrl}/oauth2callback` as redirect URIs. |
| `GET /oauth2callback` | The redirect URI of the login of Custos, which the discovery document names ([spec](../spec/02-authentication.md#redirect-uri)). The page tells the user that Custos completes the login, and sends the browser on to `custos://oauth2callback` with the same query. |
| `POST /api/v1/uploads` | The upload ([spec](../spec/03-upload.md)), relayed to the upload API of the server. |
| `GET /api/v1/stream` | The stream ([spec](../spec/05-stream.md)). Only when the stream is configured. |
| `POST /api/v1/query` | The query ([spec](../spec/06-query.md)). Only when the query is configured. |
| `GET /grant`, `GET /grant/callback` | The offline grant of a user ([Grant](#grant)). Only when the grant is configured. |
| `GET /health/alive`, `GET /health/ready` | The health checks. |

## Upload

1. Custos logs in with the scopes of the discovery document. The scope `custos:client` gives its token the audience `optio`.
2. Optio accepts a token with the audience `optio` and the client of Custos in `azp`.
3. Optio examines the content type (`415`) and the size (`413`).
4. Optio exchanges the token for a token of the server with the scope `custos:write` (RFC 8693). It keeps the exchanged token in memory until 30 seconds before it expires.
5. Optio sends the body as a stream to the upload API of the server. It gives back the status, the body, and `Retry-After` of the server with no change.

When the authorization server refuses the exchange, or the server does not answer, the upload gets `503`. The server applies the upload interval and the Discord roles.

## Stream

The stream sends the events of the domain services to Custos ([spec](../spec/05-stream.md), [ADR 0007](../docs/adr/0007-a-broker-carries-domain-events.md)). It is on when the configuration has the broker and the Discord token. Then the discovery document lists `stream` in `features_supported`, and has `stream_endpoint`.

1. When Optio starts, it makes the stream `OPTIO` on the broker, or sets its settings again. The broker keeps the events for the replay window, and removes each event at its age.
2. A stream opens with a token of Custos. The guild is the claim `active_guild`, and the user is the claim `discord_id`.
3. Optio gets the roles of that member from Discord through its own bot, with the intent `GUILD_MEMBERS`. It follows only the members with an open stream.
4. The stream first sends its position: an SSE `id` with no `data`. The `id` holds the creation time of the broker stream and the sequence, for example `1764090192512-142`.
5. Each open stream has its own reader on the broker, from its position: after `Last-Event-ID`, or from now. A position of another broker stream, or after its end, starts from now.
6. Optio sends each event whose policy the member matches ([docs/producers.md](docs/producers.md#policy)), with the roles of now. A role change applies in less than 1 second.

| Answer | Cause |
|---|---|
| `403` | The token names no guild or user, or the user is not a member of the guild. |
| `429` | The user has `MaxStreamsPerUser` open streams. `Retry-After` is 60 seconds. |
| `503` | The broker is not available, or Discord did not answer in 10 seconds. |

- The stream sends a comment each 15 seconds with no event, and it ends when the token expires.
- When the bot is not in the guild, the stream sends one `error` message and stays open.
- When Discord does not know a guild yet, the reader waits until the guild is ready.
- When the reader fails, for example because an operator removed the broker stream, the stream ends. At the next connection, Optio makes the broker stream again.
- Optio keeps no events in memory. It holds only the count of open streams of each user.

## Query

The query answers a question of the user in plain language, on the stream ([spec](../spec/06-query.md)). It is on when the stream and the database are on and the configuration has `ClaudeApiKey`, `SystemPrompt`, and one item of `McpServices` or more. Then the discovery document lists `query` in `features_supported`, and has `query_endpoint`.

1. Custos sends `POST /api/v1/query` with a reference that it makes and the question. The client is the claim `sid` of the token, so a token with no `sid` gets `403`. Optio then examines the [access and the limits](#access-and-limits).
2. Optio writes the record of the query to the bucket `OPTIO_QUERIES`, and responds `202`. Each change of state is a compare-and-set on the record, and the winner publishes the message of the change below `queries.<guild>.<user>.<client>` in the stream `OPTIO`. Thus the messages replay with the events, and only the streams of the client get them.
3. The model gets the system prompt, a section for each MCP service with its card, `OperatorText`, and the tools of the services. It also gets the guild, and the texts of the guild and of the roles of the user. Each tool name is `{service}_{tool}`. Code sets the argument `guild_id`. A tool that the service does not mark read-only is a write tool, and only a service with `WriteScope` gives its write tools.
4. Each tool call publishes a status, for example `Custos: Find items`. A failure of a tool goes to the model as a tool error. A service that is not available is not in the tool list, and the prompt states it.
5. A part has a budget of `PartBudgetSeconds` and of `MaxToolCallsPerPart` tool calls. At the end of a budget, the model gets one last step in which it cannot call a tool.
6. When the model calls a write tool, no call of that step runs. The query goes to `waiting` with the question, for `QuestionSeconds`. After `accept`, it goes to `applying`: Optio gets a token of the write scope from the token of the decision, and runs the calls of the step. The results go to the model, and the loop continues in a new part. After `refuse` or the end of the question, the query closes, and nothing changes.
7. The query closes with the answer. The question, the tool calls, the results, and the answer go to the conversation of the client in the bucket `OPTIO_CONVERSATIONS`. A query in the follow-up window continues the conversation, unless it has `new_conversation`. The conversation also keeps its size: the input and the output of its last request to the model.

| Answer | Cause |
|---|---|
| `403` | The token names no guild, user, or session. Or the user is not a member of the guild or has no query role, or Optio is not in the guild. |
| `404` | An action for a reference that is not the last query of the client. |
| `409` | Another client of the user has an open query, or the state of the query does not permit the action. Or a change of the last query is still in progress after 10 seconds. Also `409` with the type `urn:custos:problem:conversation-full` when the conversation has `MaxContextTokens` or more. The user then starts a new conversation. |
| `429` | The use of the user or of the guild reached a limit. `Retry-After` gives the wait. |
| `503` | The broker, Discord, or the database is not available. |

- A new query of a client closes its open query with the cause `replaced`. `stop` closes it with `stopped`.
- A stream that opens sends the state of the open query of its client after the position.
- Optio keeps the card and the tool list of each service for `CatalogMinutes`, and gets them again with the token of a query. It gets a token of the user for the read scope of each service by exchange.
- When a new tool list has a tool that the earlier list did not have, Optio uses the tool at once and writes a warning: the [evaluation set](#evaluation) did not run with it.
- At its start, Optio closes each query that an earlier instance left open, with the cause `interrupted`. At a normal stop, it closes its running queries the same way.
- Optio also has internal tools: the tools of Optio itself ([#141](https://github.com/atlashq-gg/custos/issues/141)). They are the service `optio`, with the tool names `optio_{tool}` and a section in the system prompt. `HiddenTools`, the question before a change, the audit line, and `optio.tool.calls` apply to them as to the tools of an MCP service. They need no token of a domain service. With no internal tool, the prompt has no section for `optio`.
- The internal tool `optio_current_time` gives the time in UTC with the weekday, and the local time in an IANA zone. Its zone is the argument `time_zone`, else the `time_zone` of the query request. Each query calls it after the question, with no status, so the model knows the time with no request. This call does not count in `MaxToolCallsPerPart`. When `HiddenTools` holds it, the query has no such call.
- With the argument `times`, `optio_current_time` converts UTC times of the tool results to the local zone. Each time has a `text` in the format of the `locale` of the query request, else in a 24-hour format. Without a known zone, the text is in UTC and says so. The system prompt tells the model to write each time of the answer with this text, so that the model does not convert or format a time itself. A scheduled query has no locale.
- The internal tool `optio_current_user` gives the user who asks ([#337](https://github.com/atlashq-gg/custos/issues/337)): the Discord user ID, the display name in the guild (the nickname, else the global name, else the username), the username, the roles with their IDs, whether the user is an administrator, and the name of the guild. Each query calls it after `optio_current_time`, in the same turn and in the same way: no status, and no count in `MaxToolCallsPerPart`. When `HiddenTools` holds it, the query has no such call. When Discord does not answer, its result is an error, and the query continues.
- The Discord tools act in Discord for the user, through the bot of Optio ([Discord tools](#discord-tools)).
- Each tool call writes an audit line to the log.
- The system prompt has two parts. The first part is the same for each guild and each user, so the cache of the model keeps it. The second part holds the guild and the text of the guild ([settings](#settings-of-a-guild)). Then it holds the text of each role of the user, in the order of the role IDs, and the index of the [memories](#memories) that the user sees. Each part of a query reads the settings, the roles, and the memories again. When Optio cannot read them, the query fails.
- Optio sends a notice to the streams of the client (kind `notice`, [spec](../spec/05-stream.md)) when the conversation has `NoticePercent` of `MaxContextTokens` or more, for example `Conversation 80% full.` (reference `conversation`).
- An internal write tool can run a call with no question, for example a change of an own [memory](#memory-tools). The ID rule applies to it. When a step also holds a write call with a question, no call of the step runs before the question.
- The question: the model writes it in the argument `confirm_text` of the write tool. Code uses it only when it is one line of 120 characters at most, holds each text value of 40 characters or less, and each quoted text comes from the call or from a tool result of the query. Code then gives each quoted text the case of its source. Else code makes the question from the tool title and the values, for example `Set the label of a structure? "Main Depot"`. Code sets the argument `confirm` of a write tool to true.
- Each ID of a write call must come from a tool result of the query. An ID is the text of an argument with a name that ends in `_id`, at any depth. Each text item of an argument with a name that ends in `_ids` is also an ID. Else no call of the step runs, and the model gets a tool error.
- A failure of a service during `applying` closes the query with `result_unknown`. A new query of the client waits up to 10 seconds for a change in progress.
- A question continues after a restart of Optio: the record holds the step. A running query closes with `interrupted`, or with `result_unknown` during a change.

## Discord tools

The internal Discord tools act for the user of the query in the guild of the query, through the bot of Optio. Each tool that sends a message is a write tool: the user accepts each message first.

| Tool | Kind | Content |
|---|---|---|
| `optio_discord_list_channels` | read | The text channels and the public threads where the user and the bot can both send. |
| `optio_discord_list_roles` | read | The roles of the guild, and whether the user can mention each role. |
| `optio_discord_find_member` | read | The members whose name starts with a text, 10 at most, with their IDs. |
| `optio_discord_dm_me` | write | A direct message to the user who asks. No tool sends a direct message to another user. |
| `optio_discord_send_message` | write | A message to a text channel or a public thread, with role mentions, silent or not. |
| `optio_stream_notify` | write | A stream message of the kind `reminder` to one member of the guild, or to each member. With no target, it goes to the user who asks. |

Optio examines the permissions of Discord before each message:

- A message to a channel needs View Channel and Send Messages, for the user and for the bot. A public thread needs Send Messages in Threads instead. A locked thread also needs Manage Threads. A private thread is not a target.
- A role mention, silent or not, needs a mentionable role or Mention Everyone, for the user and for the bot.
- NetCord, the Discord library of Optio, calculates the permissions from the roles and the overwrites of the channel. A thread has the permissions of its parent channel. The owner and an administrator have each permission.
- A message to a channel starts with `Message from @user:`. The mention of the user notifies nobody. Only the roles of the call get a notification, never `@everyone`, `@here`, or a user in the text.
- A stream message to another member needs only that the target is a member of the guild. A stream message to the guild needs Mention Everyone. Optio publishes it as a producer with the source `optio` ([docs/producers.md](docs/producers.md)).
- A message to another member starts with `Message from <name>:`, and a stream message is cut to 500 characters.
- A text has 1 to 500 characters.

## Access and limits

Before a query starts, Optio examines the user in the guild of the token:

1. The user must be a member of the guild. Optio has the roles of a user with an open stream. For another user, it gets the member from Discord.
2. The user must have no timeout in Optio and no timeout in Discord ([moderation](#moderation)). A user in a timeout gets `403` with the type `urn:custos:problem:member-timeout`.
3. An administrator (the owner, or a role with the permission Administrator) can always ask. Another member needs a role in `Access.QueryRoleIds` ([settings](#settings-of-a-guild)). A limit of a user gives no access.
4. The use is the sum of the input, output, and cache write tokens of the [usage rows](#token-use) in the last hour. Cache reads are free. Optio admits the query while each use is below its limit:

| Limit | Use | Value |
|---|---|---|
| Member | The user in the guild | `Limits.Users` of the user, else the largest of `Limits.Roles` of the roles of the user, else none. None for an administrator. |
| User cap | The user in all guilds | The operator limit of the user, else `UserTokensPerHour`, else none. |
| Guild pool | All members of the guild | The operator limit of the guild, else `GuildTokensPerHour`, else none. |

- Optio knows the tokens of a query only after the model answers. Thus one query can go over a limit.
- The wait in `Retry-After` is the time until enough of the oldest rows leave the hour, so that the use falls below each limit.
- The use comes from the rows in the database, so it is the same in each instance and after a restart.
- When the use of a limit is at `NoticePercent` or more, the query starts. The client also gets a notice (reference `quota`) for the highest of these limits. Examples: `Quota 80%. Resets in 10 min.` and `Guild quota 90%. Resets in 25 min.` The reset is the time until the use falls below `NoticePercent`. A user gets this notice one time in each hour, only when the user asks.

A member sees the own use with `/optio usage` in Discord. The reply holds percents only. It shows the highest use of the member limit and the user cap, with the reset time at `NoticePercent` or more. It also shows the use of the guild pool. A member with no query role gets only that answer. Each reply is ephemeral.

An operator sets the pool of a guild and the cap of a user with `/optioctl` in Discord. Optio registers it only in the guild `OperatorGuildId`, and only a member with a role in `OperatorRoleIds` can use it. Each reply is ephemeral.

| Command | Result |
|---|---|
| `limit guild guild_id:G [tokens]` | Sets the pool of guild `G`. No value sets the default of the configuration. |
| `limit user user_id:U [tokens]` | Sets the cap of user `U`. No value sets the default of the configuration. |
| `usage [guild_id:G] [user_id:U]` | Shows the use of guild `G` against its pool, and of user `U` in all guilds against the cap. With no option, it shows the use of all guilds and the 5 guilds with the most use. |

Optio keeps the operator limits in the table `operator_limits`. Each change writes an audit line to the log.

## Token use

Each request to the model gives four token counts: the input, the output, the input from the cache, and the input into the cache. Optio adds them to the metric `optio.model.tokens`. Optio also writes a row for each request to the table `query_usage`, for the audit and the limits. The row holds no text of the query. Its columns are:

- the time, the guild, and the user
- a hash of the session, and the reference of the query
- the model, and the four counts
- the external reference: the ID of the response message at the provider of the model, for example `msg_...` of Anthropic

- A query that fails or stops keeps the rows of its requests.
- When the database does not take a row, the query continues. Optio writes an error to the log.
- Optio removes the rows older than `UsageRetentionDays` when it starts, and then each day.

## Schedules

A member can have schedules in a guild ([#141](https://github.com/atlashq-gg/custos/issues/141)). A schedule is a reminder, a text that Optio sends at a time, or a question that Optio asks for the member at a time. Optio keeps the schedules in the table `schedules`.

- Each schedule has an ID of 8 lowercase letters and digits, for example `k7m2q9xa`.
- Each run is at the start of a minute. Optio moves a first run with seconds forward to the next minute. With the default `SchedulePollSeconds`, a run starts in the first 30 seconds of its minute.
- A schedule runs one time, or repeats each day, each week, or each N hours. A daily or weekly schedule keeps the local time of its first run in its IANA time zone. A change of daylight saving time does not move it.
- A member has at most `MaxSchedulesPerUser` active schedules in a guild. A schedule repeats each `MinRepeatMinutes` at most often.
- The scheduler of each instance looks for due runs each `SchedulePollSeconds`. Each due run goes to one instance.
- Each run runs at most once. Optio moves the next run forward before the run starts. Thus a run that fails, or that a stop of Optio interrupts, does not run again.
- After a stop of Optio, a recurring schedule that missed runs runs one time. Then it continues at its next time.
- Each run writes a line to the log, with the outcome.

The run of a reminder sends its text to each target of the schedule. A reminder with no target is a direct message to its owner.

| Target | Text |
|---|---|
| A direct message to the owner | `Reminder: <text>` |
| A text channel or a public thread, with roles to mention, silent or not | `Reminder from @owner: <roles> <text>` |
| The stream of the owner | `Reminder: <text>` |
| The stream of another member | `Reminder from <name>: <text>` |
| The stream of each member of the guild | `Reminder from <name>: <text>` |

- At each run, Optio examines the permissions of the owner and of the bot again, as for a [Discord tool](#discord-tools). A target that they do not permit now gets nothing.
- The owner gets a direct message for the targets that failed, with the cause of each.
- A run of an owner in a [timeout](#moderation) does not start. Its outcome is `timeout`, and the owner gets no message.
- The outcome of a run is `ok`, `partial` when some targets failed, or `failed`.
- A stream message of a run has the reference `schedule:<id>`, so that the next run of the schedule replaces it.

The run of a scheduled query asks its question for the owner, with the [grant](#grant) of the owner:

1. Optio examines the membership, the query roles, and the token limits of the owner, as for a query. A refusal stops the run, and the owner gets a direct message with the cause.
2. Optio refreshes the grant of the owner. With no grant, the run stops with no message.
3. The model gets the question, the read tools, `optio_discord_dm_me`, and only the write tools that the owner approved. The system prompt tells the model that the owner is not present, and that only a message tool sends a message. The run has the budget of one part of a query.
4. An approved write tool runs with no question. The ID rule applies to it. A write tool that the schedule does not hold gets a tool error. Thus a scheduled run can never make a schedule.
5. Optio sends the answer of the model to nobody ([#212](https://github.com/atlashq-gg/custos/issues/212)). The token use counts in the limits of the owner.

- A scheduled query sends a message only with a message tool: `optio_discord_dm_me`, `optio_discord_send_message`, or `optio_stream_notify`. The model sends a message only when the question asks for one, and each condition of the question is true. Thus a question such as "Send me a direct message if a stockpile holds fewer than 10 rifles" sends nothing while each stockpile holds 10 rifles or more.
- `optio_discord_dm_me` is always available to a run, also when the owner did not approve it. Thus the model can tell the owner of a problem, for example a failed tool.
- A run that fails sends the owner a direct message with the cause: a failure of the model, the time, or the authorization server.
- The outcome is `ok` (also with no message), `refused` (the access or the limits), `no_grant`, `failed`, `timeout`, or `result_unknown` (a write call failed, so the result of the change is not known).
- A scheduled run stores no conversation. It does not count as the open query of the owner.

### Schedule tools

A user makes, lists, and cancels the own schedules in a query, with the internal schedule tools. A schedule is a reminder or a scheduled query.

| Tool | Kind | Content |
|---|---|---|
| `optio_schedule_create` | write | A schedule: its kind, its text or question, its first run, its repeat, the targets of a reminder, and the approved tools of a scheduled query. |
| `optio_schedule_list` | read | The active schedules of the user in the guild, by the next run, with their IDs. |
| `optio_schedule_cancel` | write | Cancels an active schedule of the user. |

- The kind is `reminder` (the default) or `query`.
- The first run is a local date and time with no offset. Its zone is the argument `time_zone`, else the `time_zone` of the query request, else UTC.
- A reminder has at most 5 targets. With no target, Optio sends a direct message to the user.
- The arguments of each target are fixed: the channel or the public thread, the roles, silent or not, the member, or the guild. At a run, the model does not choose them.
- The question before a create shows the text, the first run in the time zone of the user who asks, the repeat, and the name of each target of a reminder. The question before a cancel shows the text of the schedule.
- Each channel, role, member, and schedule ID must come from a tool result of the query, also in a target.
- The create examines the permissions of each target after the user accepts. The run examines them again.
- A user cancels only the own schedules.

A scheduled query has these rules:

- The user approves its write tools by name, at most 10. A run calls an approved tool with no question. A write tool of a service is approvable, and so are `optio_discord_dm_me`, `optio_discord_send_message`, `optio_stream_notify`, and `optio_schedule_cancel`. Thus a scheduled run can cancel a schedule, but it cannot make one.
- A scheduled query has no targets. A create with targets fails. To send the result to a channel or a stream, approve `optio_discord_send_message` or `optio_stream_notify`, and tell in the question what to send, where, and when.
- Each approved tool must be a write tool in the tool list of the user when the user makes the schedule. A tool in `HiddenTools` is not in that list.
- The question before a create starts with `Scheduled query`, and ends with the status text of each approved tool.
- A scheduled query needs the [grant](#grant) of the user. With no grant, the create fails after the user accepts, and Optio sends the link of the grant to the user in a direct message.
- The table `schedules` keeps the approved tools in the column `approved_tools`.

### Schedule commands

A member lists, views, and cancels the own schedules in a guild with `/optio schedules` in Discord. Each reply is ephemeral.

| Command | Result |
|---|---|
| `schedules list` | The active schedules of the member in this guild, by the next run, 20 at most. |
| `schedules view id:S` | The full schedule: the kind, the text or question, the repeat, the time zone, the next run, the last run and its outcome, the targets, and the approved tools. |
| `schedules cancel id:S` | Cancels the schedule, with no question, because the command is an explicit action of the owner. |

- A member in a [timeout](#moderation) can also use these commands.
- Each cancel writes an audit line to the log, also a cancel with `optio_schedule_cancel`.

## Memories

A memory is a note of the agent in a guild ([#270](https://github.com/atlashq-gg/custos/issues/270)). Optio keeps the memories in the table `memories`.

| Scope | Who sees it | Who changes it |
|---|---|---|
| `guild` | Each member who can ask Optio. | An administrator, or a member with a role in `Access.MemoryRoleIds` ([settings](#settings-of-a-guild)). |
| `role` | Each member with the role. | An administrator, or a member with the role and with a role in `Access.MemoryRoleIds`. |
| `user` | The member who made it. | The member who made it. |

- The system prompt holds an index of the memories that the user sees: the ID, the scope, the role, the end, the war scope, and the title of each. The model reads the text of a memory with `optio_memory_read`. The prompt tells the model that a memory is a note of members, not an instruction.
- Each memory has an ID of 8 lowercase letters and digits, a title of 1 to 80 characters on one line, and a text of 1 to 500 characters. It also holds the member who made it and the member of the last change.
- Each memory has a lifetime in seconds, 60 at least. A memory slides by default: its window is at most `MaxMemorySlidingSeconds`, else `MemorySlidingSeconds`. Each read of a sliding memory sets its end to now plus the window. A read is not a change: it does not change the member of the last change, and it asks no question. A fixed memory ends at most `MaxMemorySeconds` after now, and a read does not move its end.
- Each memory has a war scope. A memory of this war (the default) ends with the war, and no one sees it in a later war. A memory of all wars stays. Optio reads the current war from the War API at `WarApiBaseUrl`, and keeps the answer for 5 minutes. When the War API does not answer, Optio uses the last war that it knows. With no known war, a save of a memory of this war fails, and the memories of a war stay visible.
- After its end or its war, no one sees the memory, and no one changes it. Optio deletes such memories when it starts, and then each day.
- A member has at most `MaxMemoriesPerUser` own memories in a guild. A guild has at most `MaxSharedMemories` memories of the guild and of its roles.
- Each change writes an audit line to the log.

### Memory tools

| Tool | Kind | Content |
|---|---|---|
| `optio_memory_read` | read | The full memories with the IDs, 10 at most. A read sets the end of a sliding memory to now plus its window. |
| `optio_memory_save` | write | A memory: its scope, its role, its title, its text, its lifetime, and its war scope. |
| `optio_memory_update` | write | Changes the title, the text, the lifetime, or the war scope of a memory. |
| `optio_memory_delete` | write | Deletes a memory. |

- A change of an own memory runs with no question. A change of a memory of the guild or of a role asks the user first, and the question shows the title.
- The lifetime is `lifetime_seconds`. Without it, a new memory slides with `MemorySlidingSeconds`. With `fixed`, the memory has a fixed end. `fixed` needs `lifetime_seconds`. In an update without `fixed`, the memory keeps its kind of lifetime.
- `all_wars` keeps a memory in later wars. A new memory without it is of this war. In an update, `all_wars` false makes a memory one of this war, and without it the war scope stays.
- The IDs and the titles of the index count as a tool result of the query. Thus a write call can name a memory of the index, and its question can quote its title.
- A user changes only the memories that the user sees. Optio examines the privilege of a shared change when it runs.
- A scheduled query gets the index and can read a memory. No memory write tool is approvable.

### Memory commands

A member lists, views, and deletes the memories that the member sees with `/optio memories` in Discord. Each reply is ephemeral.

| Command | Result |
|---|---|
| `memories list` | The memories that the member sees in this guild, 20 at most: the own memories, and the memories of the guild and of the roles of the member when the member can ask Optio. |
| `memories view id:M` | The full memory: the scope, the war scope, the title, the text, the end, the member who made it, and the last change. A view is not a read: it does not move the end of a sliding memory. |
| `memories delete id:M` | Deletes a memory that the member can change, with no question, because the command is an explicit action of the member. |

- A member in a [timeout](#moderation) can also use these commands.
- Moderators have `/optiomod memories` ([moderation](#moderation)).

## Grant

A scheduled query runs when its user is not there. Optio then needs a lasting grant of the user ([ADR 0009](../docs/adr/0009-optio-keeps-an-offline-grant-of-the-user.md)). Optio uses the grant only for the scheduled queries of the user.

1. The user sends `/optio grant` in Discord. Optio replies with a link that works for 10 minutes.
2. The link goes to `GET /grant`, which sends the browser to Keycloak for the code flow of the client `optio` with PKCE.
3. The user logs in. Keycloak sends the browser to `GET /grant/callback`.
4. Optio gets the tokens. It refuses a token whose `discord_id` is not the user of the link. Then it keeps the offline token, and shows a page.

- The grant requests the scopes of Custos (`Scopes`), `offline_access`, and the read scope and the write scope of each service of `McpServices`. A new service needs a new grant from each user.
- One grant for each user, for each guild. A new grant replaces the earlier one.
- `/optio grant` needs the query access of the guild. The reply shows the date of the current grant.
- `/optio revoke` deletes the grant, and revokes its offline token at Keycloak. The user can also end the offline session in the account console of Keycloak. The schedules stay, but the scheduled queries do not run until a new grant.
- The table `user_grants` holds the offline token as a JWE in the compact serialization (RFC 7516), with direct encryption by AES-256-GCM. Its protected header holds the algorithm (`"alg":"dir"`, `"enc":"A256GCM"`) and the key ID `kid`: the JWK thumbprint of the key (RFC 7638). The user ID is the JWE AAD, so a value does not work in the row of another user.
- The keys come from `GrantKeys`, not from the database. The first key encrypts, and each key decrypts. To change the key, put the new key first and keep the old key after it. A grant that the old key encrypts works, and its next refresh encrypts it with the new key. A lost key ends each grant.
- A grant with no use for the Offline Session Idle time of the realm ends ([Keycloak setup](../deploy/keycloak/README.md#2-realm-settings)).
- Each run of a scheduled query refreshes the offline token with `grant_type=refresh_token`, and keeps the new offline token. The refreshed access token has the audience `optio`, and the token exchange of [ADR 0006](../docs/adr/0006-optio-is-the-service-of-the-contract.md) gives the token of each service. A refresh locks the row of the grant in the database until it keeps the new token. Thus two refreshes of one grant, also in two instances, run one after the other, and each offline token goes to Keycloak one time. This works also with "Revoke Refresh Token" on. A new grant or a revoke waits for the refresh.
- A refresh that Keycloak refuses with `invalid_grant` ends the grant: the grant was revoked, or it was not used for too long. Optio deletes the grant with no revocation, because its token can share the offline session of a new grant. The user gets one direct message. A token that no key of `GrantKeys` decrypts also ends the grant. Another failure of a refresh leaves the grant, and that run fails.
- Without a key, the database, or an MCP service, Optio has no grant. `/optio grant` then replies that the grant is not available.

## Moderation

A moderator of Optio in a guild is an administrator, or a member with a role in `Access.ModeratorRoleIds` ([settings](#settings-of-a-guild)). A moderator is not always an administrator. Thus Discord shows `/optiomod` to each member, and each command examines the role. Each reply is ephemeral, and each change writes an audit line to the log.

| Command | Result |
|---|---|
| `timeout set user:@U [seconds] [reason]` | Gives the member a timeout in Optio. With no `seconds`, the timeout has no end: it stays until a moderator removes it. A new timeout replaces the earlier one. |
| `timeout remove user:@U` | Removes the timeout of the member. |
| `timeout list` | The members of the guild in a timeout of Optio, with the end and the reason of each. |
| `schedules list [user:@U]` | The active schedules of the guild, or of one member, with the owner of each, 20 at most. |
| `schedules search text:T` | The active schedules whose text or question holds `T`, or whose targets hold a channel, a role, or a member whose name holds `T`. A member name must start with `T`. Case does not matter. |
| `schedules view id:S` | The full schedule, with its owner. |
| `schedules cancel id:S reason:R` | Cancels the schedule. The owner gets a direct message with the schedule and the reason. The message does not name the moderator. |
| `memories list [user:@U]` | The [memories](#memories) of the guild, or the memories that one member made, with the creator of each, 20 at most. |
| `memories search text:T` | The memories whose title or text holds `T`. Case does not matter. |
| `memories view id:M` | The full memory, with its creator. |
| `memories delete id:M reason:R` | Deletes the memory. The creator gets a direct message with the title and the reason. The message does not name the moderator. |

- A member in a timeout cannot ask Optio and cannot make a schedule. The schedules of the member stay, but they do not run.
- A timeout of the member in Discord (`communication_disabled_until`) applies in Optio too. Optio reads it at each query, schedule creation, and run.
- A moderator cannot give a timeout to a bot, to an administrator or the owner of the guild, or to another moderator.
- The member gets a direct message when a moderator gives or removes a timeout, with the end and the reason. The message does not name the moderator.
- The longest timeout with an end is 10 years.
- Optio keeps the timeouts in the table `member_timeouts`. A timeout with an end in the past has no effect.

## Settings of a guild

The database of Optio holds one settings document for each guild. Its members are in PascalCase, and each ID is a string. A guild without a document has the default.

```json
{
  "SchemaVersion": 1,
  "Access": {
    "QueryRoleIds": ["500000000000000001"],
    "ModeratorRoleIds": ["500000000000000003"],
    "MemoryRoleIds": ["500000000000000004"]
  },
  "Prompts": {
    "Guild": "Answer in French.",
    "Roles": { "500000000000000001": "The member leads a logistics crew." }
  },
  "Limits": {
    "Roles": { "500000000000000001": 50000 },
    "Users": { "400000000000000002": 10000 }
  }
}
```

| Member | Content |
|---|---|
| `Access.QueryRoleIds` | The roles that can ask Optio a question, 25 at most. Empty: an administrator only. |
| `Access.ModeratorRoleIds` | The roles of the [moderators](#moderation), 25 at most. Empty: an administrator only. |
| `Access.MemoryRoleIds` | The roles that change the shared [memories](#memories), 25 at most. A member with such a role changes the memories of the guild, and of the roles that the member has. Empty: an administrator only. An administrator changes each memory. |
| `Prompts.Guild` | The text of the guild for the system prompt, 1000 characters at most. |
| `Prompts.Roles` | The text of each role for the system prompt, 500 characters at most, 25 roles at most. |
| `Limits.Roles` | The tokens in one hour for a member with the role, 25 roles at most. |
| `Limits.Users` | The tokens in one hour for one member. It replaces the limits of the roles of the member. |

An administrator of the guild changes the settings with `/optioadmin` in Discord. Each reply is ephemeral.

| Command | Result |
|---|---|
| `settings view` | Shows the document, and attaches it as a file. |
| `settings update [file]` | Replaces the document from a file (`MaxSettingsFileBytes` at most) or from a form. The reply names each role ID that the guild does not have. |
| `prompt guild` | A form with the text of the guild. An empty form removes the text. |
| `prompt role role:@R` | A form with the text of a role. An empty form removes the text. |
| `access add role:@R`, `access remove role:@R` | Adds or removes a role in `Access.QueryRoleIds`. |
| `moderators add role:@R`, `moderators remove role:@R` | Adds or removes a role in `Access.ModeratorRoleIds`. |
| `memories add role:@R`, `memories remove role:@R` | Adds or removes a role in `Access.MemoryRoleIds`. |
| `limit role role:@R [tokens]` | Sets the limit of a role. No value removes it. |
| `limit user user:@U [tokens]` | Sets the limit of a member. No value removes it. |
| `usage [user:@U]` | Shows the use of the guild against its pool in tokens. With a member, also the use of that member in this guild and the source of the member limit. It does not show the cap of the member, because the cap counts the use in other guilds. |

Each change writes an audit line to the log. When two changes of a guild come at the same time, Optio applies each of them.

## Producers

A domain service sends events to Optio through NATS JetStream. Each event holds the text for the user and the policy that tells who can read it. The contract for such a producer is [docs/producers.md](docs/producers.md), with the schema [schemas/event.schema.json](schemas/event.schema.json). A new producer needs a NATS user, and no change in Optio.

The NATS configuration of development is [deploy/nats/nats.conf](../deploy/nats/nats.conf). It holds the users `custos` and `optio` with their permissions. Each user reads its password from an environment variable of the NATS server.

## Configuration

The section `Optio` in `appsettings.json` or environment variables (`Optio__PublicBaseUrl`). A secret can be a file in `/run/secrets`, for example `/run/secrets/Optio__OptioClientSecret`.

| Key | Default | Content |
|---|---|---|
| `PublicBaseUrl` | (required) | The origin of Optio as Custos sees it. |
| `Authority` | (required) | The issuer URL of the authorization server. |
| `OpenIdConfiguration` | `{Authority}/.well-known/openid-configuration` | The metadata document of the authorization server. |
| `CustosClientId` | `{PublicBaseUrl}/.well-known/custos-client` | The client ID of Custos. |
| `OptioClientId` | `optio` | The client ID of Optio, and the audience of a token of Custos. |
| `OptioClientSecret` | (required) | The secret of the client `optio`. |
| `UploadApiUrl` | (required) | The upload API of the server, for example `http://server:8080/api/v1/uploads`. |
| `UploadScope` | `custos:write` | The scope of the token for the upload API. |
| `ServiceName` | `Optio` | The name that Custos shows. |
| `ServiceDocumentation` | (none) | A page for humans about the service. |
| `Scopes` | `["openid", "custos:client"]` | The scopes that Custos requests. |
| `UploadMaxBytes` | `4194304` | The largest upload body. It must be equal to the value of the server. |
| `UploadMinIntervalSeconds` | `60` | The upload interval in the discovery document. It must be equal to the value of the server. |
| `ReplayWindowMinutes` | `15` | How long the broker keeps the events for a replay: the maximum age of the broker stream. |
| `StreamMaxMegabytes` | `100` | The maximum size of the broker stream. The broker then removes the oldest events. |
| `MaxStreamsPerUser` | `5` | The open streams of one user. |
| `DiscordToken` | (none) | The token of the Discord bot of Optio. Without it, Optio has no stream. |
| `DevelopmentGuildId` | (none) | The guild of a stream whose token has no claim `active_guild`. Only in the environment `Development`, as in the server. `1236389163276959888` in development. |
| `DevelopmentDiscordUserId` | (none) | The user of a stream whose token has no claim `discord_id`. Only in the environment `Development`. |
| `ClaudeApiKey` | (none) | The key of the Claude API. Keep it in `/run/secrets/Optio__ClaudeApiKey`. Without it, Optio answers no query. |
| `ModelId` | `claude-haiku-5-5` | The model of the query. |
| `ModelEffort` | `medium` | The effort of the model: `low`, `medium`, `high`, `xhigh`, or `max`. |
| `SystemPrompt` | (none) | The system prompt. [docs/system-prompt.example.txt](docs/system-prompt.example.txt) is an example. Without it, Optio answers no query. |
| `OperatorText` | (none) | The text about the services together: the words that they share, and how their records relate. [docs/operator-text.example.txt](docs/operator-text.example.txt) is an example. |
| `McpServices` | `[]` | The MCP services of the query. Each item has `Name` (lowercase letters and digits, at most 16, not `optio`), `Url`, `ReadScope`, and optionally `WriteScope`, `Title`, and `Card`. Without `WriteScope`, the query uses no write tool of the service. `Card` replaces the card that the service gives. |
| `HiddenTools` | `[]` | The tools that the model does not get, as `{service}_{tool}`. |
| `FollowUpMinutes` | `10` | The follow-up window, and the lifetime of a conversation. |
| `MaxContextTokens` | `100000` | The largest conversation in tokens, from 1000 to 1000000. A follow-up of a larger conversation gets `409`. |
| `NoticePercent` | `75` | The use of a limit or of the conversation, in percent, from which the client gets a notice. |
| `QuestionSeconds` | `60` | The lifetime of a question before a change. |
| `PartBudgetSeconds` | `60` | The budget of time of one part of a query. |
| `MaxToolCallsPerPart` | `8` | The budget of tool calls of one part of a query. |
| `CatalogMinutes` | `10` | How long Optio keeps the card and the tool list of a service. |
| `MaxSettingsFileBytes` | `2097152` (2 MiB) | The largest file of `/optioadmin settings update`, from 1024 bytes to 10 MiB. |
| `UsageRetentionDays` | `90` | How long Optio keeps the usage rows, from 1 to 3650 days. |
| `MaxSchedulesPerUser` | `10` | The active schedules of one member in one guild, from 1 to 1000. |
| `MinRepeatMinutes` | `60` | The shortest interval of a recurring schedule, from 1 to 10080 minutes. |
| `SchedulePollSeconds` | `30` | How often the scheduler looks for due runs, from 1 to 300 seconds. A run can start this late. |
| `MaxMemoriesPerUser` | `25` | The own [memories](#memories) of one member in one guild, from 1 to 1000. |
| `MaxSharedMemories` | `50` | The memories of a guild and of its roles, from 1 to 1000. |
| `MemorySlidingSeconds` | `21600` (6 hours) | The window of a sliding memory when the model gives none, from 60 seconds to `MaxMemorySlidingSeconds`. |
| `MaxMemorySlidingSeconds` | `2592000` (30 days) | The longest window of a sliding memory, from 60 to 315360000 seconds. |
| `MaxMemorySeconds` | `7776000` (90 days) | The longest lifetime of a fixed memory, from 60 to 315360000 seconds. |
| `WarApiBaseUrl` | `https://war-service-live.foxholeservices.com` | The base URL of the Foxhole War API, for the war scope of the memories. |
| `GuildTokensPerHour` | (none) | The default pool of a guild: the tokens of all its members in one hour. |
| `UserTokensPerHour` | (none) | The default cap of a user: the tokens of the user in all guilds in one hour. |
| `OperatorGuildId` | (none) | The guild of the operators, the only guild with `/optioctl`. Without it, Optio has no `/optioctl`. |
| `OperatorRoleIds` | `[]` | The roles of the operator guild that can use `/optioctl`. `OperatorGuildId` needs one or more. |
| `GrantKeys` | `[]` | The keys of the offline grants, each 32 bytes in Base64. The first key encrypts. Keep them in `/run/secrets/Optio__GrantKeys__0` and the next files. Without a key, Optio has no grant. |

The connection string of the database is `ConnectionStrings:optio` (`ConnectionStrings__optio`), for PostgreSQL. Optio applies its migrations when it starts. Without it, Optio has no settings of a guild, no usage rows, no commands, and no query.

The connection string of the broker is `ConnectionStrings:events` (`ConnectionStrings__events`), a NATS URL with the user `optio`, for example `nats://optio:...@broker:4222`. Without it, Optio has no stream. Optio starts without the broker, and connects again by itself.

## Health and telemetry

| Endpoint | Content |
|---|---|
| `GET /health/alive` | `Healthy` while the process runs. |
| `GET /health/ready` | `Healthy` when Optio can serve requests. With a database, Optio also checks it. |

- `optio --version` prints the version.
- `optio --healthcheck` asks `/health/alive` on this machine. The exit code is 0 for a healthy service. The `HEALTHCHECK` of the image uses it.
- Optio exports traces, metrics, and logs with OTLP when the environment has `OTEL_EXPORTER_OTLP_ENDPOINT`. Its activity source and its meter have the name `Optio`. The service name is `Optio`, unless `OTEL_SERVICE_NAME` sets another.

| Metric | Content |
|---|---|
| `optio.events` | The events that the reader of each open stream got, by `outcome`: `sent`, `denied` (the policy does not permit it), `no_bot` (the bot is not in the guild), or `invalid` (not valid, or an unknown policy version). |
| `optio.events.age` | The age of each event when Optio sends it, by `source`. A high age in normal operation shows that a client or Optio is slow. |
| `optio.streams` | The open streams, by `user_agent.name` and `user_agent.version`. |
| `optio.stream.users` | The users with one open stream or more, by `guild`. |
| `optio.events.published` | The events on the broker, by `guild` and `source`. It counts each event one time, not for each stream. Each instance of Optio counts each event. |
| `optio.queries` | The queries that closed, by `cause` of [spec/06-query.md](../spec/06-query.md), for example `answer`, `failed`, or `interrupted`, and by `user_agent.name` and `user_agent.version`. |
| `optio.tool.calls` | The tool calls of the queries, by `service`, `tool`, and `outcome`: `ok`, `error` (the tool gave an error), or `failed` (no result from the service). |
| `optio.model.tokens` | The tokens of the requests to the model, by `guild` and `type`: `input`, `output`, `cache_read`, or `cache_write`. |
| `optio.schedules.runs` | The runs of the [schedules](#schedules), by `guild`, `kind` (`reminder` or `query`), and `outcome`: `ok`, `partial`, `failed`, `refused`, `no_grant`, `result_unknown`, or `timeout`. |
| `optio.discord.request.duration` | The requests of the bot to the REST API of Discord, in seconds, by `outcome` (`ok`, `client_error`, `rate_limited` (`429`), `server_error` (`5xx`), or `error` (no answer)) and `route` (the method and the path, with `{id}` for each ID and token, for example `GET /guilds/{id}/members/{id}`). A lookup that a cache answers is not a request. |
| `optio.discord.gateway.events` | The gateway events that change the cache of the members and their roles, by `type`: `ready`, `guild_create`, `member_chunk`, `member_add`, `member_update`, or `member_remove`. |
| `optio.cache.lookups` | The lookups in a cache, by `cache` and `result` (`hit` or `miss`). `member_connect`: the roles of a user when a stream opens. `member_access`: the roles of a user for a query or a command, from the streams of the user. `member`: a member in the cache of the gateway. `token_exchange`: a token of the exchange with the authorization server. |

The tags `user_agent.name` and `user_agent.version` are the name and the version of the client, for example `Custos` and `0.5.0`. They come from the first product of the header `User-Agent` ([spec/README.md](../spec/README.md#conventions)). A header in another format, and a scheduled query, give no such tags. The ASP.NET Core metric `http.server.request.duration` also has the tags, but only for an authenticated request.

## Format

```sh
dotnet tool restore
dotnet csharpier format .
```

CSharpier does not wrap comments and strings. CI fails on a line of more than 100 characters.

## Tests

```sh
dotnet test Optio.slnx
```

## Evaluation

The evaluation set examines whether the model selects the correct service and tool for a question. Run it when a card, the system prompt, the operator text, the tool list of a service, or the model changes. Each case is one call of the real model. CI does not run it, because each run costs money.

```sh
export Optio__ClaudeApiKey=...                  # required, else the tests skip
export Optio__EvaluationSet=/path/to/set.json   # optional: a set of the operator
dotnet test Optio.Tests --filter TestCategory=Evaluation
```

The repository holds the set of the server: [evaluation/custos.json](evaluation/custos.json). A test of the server makes sure that its card and its tools are equal to those of the server. [evaluation/optio.json](evaluation/optio.json) holds the cases of the internal tools that need no domain service. A case that needs the tools of a service, for example a scheduled query about the stockpiles, is in the set of that service, because each set gives the model only its own services. A set with other services stays with the operator.

The model gets the system prompt, the tools, and the call of the current time after the question, as in a query. A case can name an internal tool as `optio_{tool}`. A further test runs whole scheduled queries with fake tools of Custos, and makes sure that a run sends a direct message only when its question asks for one. The system prompt is the example [docs/system-prompt.example.txt](docs/system-prompt.example.txt), or `Optio__SystemPrompt`. The other options also come from the environment, for example `Optio__ModelId` and `Optio__ModelEffort`.

| Member | Content |
|---|---|
| `services` | Each service: `name` and `title` as in the configuration, `card`, `write` (true when the configuration gives a `WriteScope`), and `tools` as the service gives them, each with `name`, `title`, `description`, `read_only`, and `input_schema`. |
| `hidden_tools` | As `HiddenTools` in the configuration. |
| `operator_text` | As `OperatorText` in the configuration. Optional. |
| `cases` | Each case: `question`, and `tools`, the tools that the model can call first, as `{service}_{tool}`. A case passes when the first turn of the model calls one tool or more, and only tools of the list. With an empty list, the model must answer with no tool call. |
| `cases[].memories` | Optional. The memories in the index of the prompt, each with `memory_id`, `scope`, `title`, and the `role_id` of a role memory. |
| `cases[].approved` | Optional. With it, the case is a run of a [scheduled query](#schedules): the system prompt of a scheduled run, the read tools, `optio_discord_dm_me`, and only these write tools. An empty list approves no other write tool. |

## Container

The image is `ghcr.io/atlashq-gg/custos-optio`. The container serves HTTP on port 8080.

| Tag | Source |
|---|---|
| `X.Y.Z`, `X.Y` | The Git tag `optio-X.Y.Z`. |
| `X.Y.Z-<pre>` | The Git tag `optio-X.Y.Z-<pre>` of a pre-release, for example `optio-0.1.0-alpha.1`. A pre-release does not change `X.Y`. |
| `unstable` | Each push to `main` that changes `optio/`. |
| `sha-<commit>` | Each push to `main` that changes `optio/`. |

```sh
docker build -t custos-optio .
docker run --rm -p 8080:8080 custos-optio
```

## Deploy

[deploy/README.md](../deploy/README.md) deploys the full system: Keycloak, PostgreSQL, the broker, the Server, and Optio.

## License

AGPL-3.0-or-later ([LICENSE](LICENSE)).
