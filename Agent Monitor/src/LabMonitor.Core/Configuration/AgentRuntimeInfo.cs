namespace LabMonitor.Core.Configuration;

/// <summary>Facts about the running agent process, fixed at start-up.</summary>
public sealed record AgentRuntimeInfo(
    string AgentVersion,
    string Environment,
    bool IsWindowsService,
    bool NoSend,
    DateTimeOffset StartedAtUtc);
