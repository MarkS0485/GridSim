namespace GridSimSample;

/// <summary>The sample's log messages, generated at compile time (no boxing, no formatting when the level is off).</summary>
internal static partial class Log
{
    [LoggerMessage(1001, LogLevel.Information, "GridSim refused a request: {Type}")]
    public static partial void Refused(ILogger logger, Exception exception, string type);

    [LoggerMessage(1002, LogLevel.Information, "gridsim rpc host listening on {Endpoint}: {Tool} ({Status})")]
    public static partial void RpcHostStarted(ILogger logger, string endpoint, string tool, string status);

    [LoggerMessage(1003, LogLevel.Warning, "Study {Job} failed")]
    public static partial void StudyFailed(ILogger logger, Exception exception, string job);
}
