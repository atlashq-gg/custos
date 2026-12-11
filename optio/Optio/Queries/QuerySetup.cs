using Optio.Discord;
using Optio.Events;
using Optio.Harness;
using Optio.Schedules;
using Optio.Storage;

namespace Optio.Queries;

internal static class QuerySetup
{
    /// <summary>
    /// Registers the query when the configuration has the stream, the database, the Claude API
    /// key, the system prompt, and one MCP service or more. Without them, the discovery document
    /// has no <c>query_endpoint</c>, and the upload and the stream still work. The database holds
    /// the settings and the usage rows that the access and the limits of a query need.
    /// </summary>
    public static IHostApplicationBuilder AddOptioQuery(this IHostApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(OptioOptions.SectionName).Get<OptioOptions>()
            ?? new OptioOptions();
        if (
            !builder.Services.Any(s => s.ServiceType == typeof(EventStream))
            || !StorageSetup.IsEnabled(builder.Configuration)
            || string.IsNullOrWhiteSpace(options.ClaudeApiKey)
            || string.IsNullOrWhiteSpace(options.SystemPrompt)
            || options.McpServices.Count == 0
        )
        {
            return builder;
        }

        builder.Services.AddHttpClient(McpToolSource.HttpClientName);
        builder.Services.AddSingleton<IModelClient, AnthropicModelClient>();
        builder.Services.AddSingleton<ToolAudit>();
        builder.Services.AddSingleton<McpToolSource>();
        builder.Services.AddSingleton<IInternalTool, CurrentTime>();
        builder.Services.AddSingleton<IInternalTool, CurrentUser>();
        builder.Services.AddSingleton<IDiscordMessenger, DiscordMessenger>();
        builder.Services.AddSingleton<MessageTargets>();
        builder.Services.AddSingleton<IInternalTool, DiscordTools.ListChannels>();
        builder.Services.AddSingleton<IInternalTool, DiscordTools.ListRoles>();
        builder.Services.AddSingleton<IInternalTool, DiscordTools.FindMember>();
        builder.Services.AddSingleton<IInternalTool, DiscordTools.DirectMe>();
        builder.Services.AddSingleton<IInternalTool, DiscordTools.SendMessage>();
        builder.Services.AddSingleton<IReminderPublisher, ReminderPublisher>();
        builder.Services.AddSingleton<IInternalTool, StreamNotify>();
        // The tool source holds the create tool, so the tool gets the source only at a call.
        builder.Services.AddSingleton<IInternalTool>(services =>
            ActivatorUtilities.CreateInstance<ScheduleTools.Create>(services, () =>
                services.GetRequiredService<IToolSource>()
            )
        );
        builder.Services.AddSingleton<IInternalTool, ScheduleTools.List>();
        builder.Services.AddSingleton<IInternalTool, ScheduleTools.Cancel>();
        builder.Services.AddSingleton<IInternalTool, MemoryTools.Read>();
        builder.Services.AddSingleton<IInternalTool, MemoryTools.Save>();
        builder.Services.AddSingleton<IInternalTool, MemoryTools.Update>();
        builder.Services.AddSingleton<IInternalTool, MemoryTools.Delete>();
        builder.Services.AddSingleton<ScheduledQuery>();
        builder.Services.AddSingleton<ScheduleReplies>();
        builder.Services.AddSingleton<MemoryReplies>();
        builder.Services.AddSingleton<IScheduleRunner, ScheduleRunner>();
        builder.Services.AddSingleton<InternalToolSource>();
        builder.Services.AddSingleton<IToolSource>(services => new ToolSources([
            services.GetRequiredService<McpToolSource>(),
            services.GetRequiredService<InternalToolSource>(),
        ]));
        builder.Services.AddSingleton<UsageRecorder>();
        builder.Services.AddSingleton<QueryLimits>();
        builder.Services.AddSingleton<QueryHarness>();
        builder.Services.AddSingleton<QueryStore>();
        builder.Services.AddSingleton<QueryService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<QueryService>());
        builder.Services.AddSingleton<Scheduler>();
        builder.Services.AddHostedService(services => services.GetRequiredService<Scheduler>());
        return builder;
    }
}
