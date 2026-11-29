using Optio.Telemetry;

namespace Optio.Harness;

/// <summary>The audit line and the metric of each tool call, for each source of
/// tools.</summary>
internal sealed partial class ToolAudit(OptioMetrics metrics, ILogger<ToolAudit> logger)
{
    /// <summary>Writes the audit line of a call, and counts it in
    /// <c>optio.tool.calls</c>.</summary>
    public void Call(ToolUser user, string service, string tool, string outcome)
    {
        LogToolCall(logger, user.User, user.Guild, service, tool, outcome);
        metrics.ToolCall(service, tool, outcome);
    }

    /// <summary>Writes the failure of a call that gave no result.</summary>
    public void Failed(Exception exception, string service, string tool) =>
        LogCallFailed(logger, exception, service, tool);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The tool {Tool} of {Service} failed")]
    private static partial void LogCallFailed(
        ILogger logger,
        Exception exception,
        string service,
        string tool
    );

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Tool call: user {User}, guild {Guild}, service {Service}, tool {Tool}, "
            + "outcome {Outcome}"
    )]
    private static partial void LogToolCall(
        ILogger logger,
        ulong user,
        ulong guild,
        string service,
        string tool,
        string outcome
    );
}
