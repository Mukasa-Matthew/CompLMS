using System.Net;
using LabMonitor.Core.Contracts;

namespace LabMonitor.Core.Communication;

/// <summary>
/// Transport to the central server. Implementations never throw for network/server
/// problems; they return an <see cref="ApiResult"/> describing the outcome.
/// </summary>
public interface IAgentApiClient
{
    Task<ApiResult> SendHeartbeatAsync(HeartbeatRequest request, CancellationToken cancellationToken);

    Task<ApiResult> SendInventoryAsync(InventoryReport report, CancellationToken cancellationToken);

    Task<ApiResult> SendTelemetryAsync(TelemetryReport report, CancellationToken cancellationToken);
}

/// <summary>Transport for the one-time enrollment exchange. Never throws for network/server problems.</summary>
public interface IEnrollmentClient
{
    Task<EnrollmentResult> EnrollAsync(EnrollmentRequest request, CancellationToken cancellationToken);
}

/// <param name="Response">Set only when <see cref="ApiResult.IsSuccess"/> and the body passed validation.</param>
public sealed record EnrollmentResult(ApiResult Result, EnrollmentResponse? Response = null);

public enum ApiOutcome
{
    /// <summary>Server accepted the payload.</summary>
    Success,

    /// <summary>No ServerUrl configured; nothing was sent.</summary>
    NotConfigured,

    /// <summary>Network, DNS, TLS, timeout or temporary server error: keep data and retry later.</summary>
    TransientFailure,

    /// <summary>401/403: keep data, back off, needs enrollment/credential attention.</summary>
    AuthenticationFailure,

    /// <summary>Server permanently refused this payload (400/413/422...): retrying will not help.</summary>
    Rejected,
}

public sealed record ApiResult(
    ApiOutcome Outcome,
    int? StatusCode = null,
    TimeSpan? RetryAfter = null,
    string? Detail = null,
    ServerAcknowledgement? Acknowledgement = null)
{
    public bool IsSuccess => Outcome == ApiOutcome.Success;

    /// <summary>The payload should be kept for a later attempt.</summary>
    public bool ShouldRetry => Outcome is ApiOutcome.TransientFailure or ApiOutcome.AuthenticationFailure or ApiOutcome.NotConfigured;

    public static ApiResult Success(int? statusCode = null, ServerAcknowledgement? ack = null) =>
        new(ApiOutcome.Success, statusCode, Acknowledgement: ack);

    public static ApiResult NotConfigured() => new(ApiOutcome.NotConfigured, Detail: "ServerUrl is not configured");

    public static ApiResult Transient(string detail, int? statusCode = null, TimeSpan? retryAfter = null) =>
        new(ApiOutcome.TransientFailure, statusCode, retryAfter, detail);

    public static ApiResult Rejected(string detail, int? statusCode = null) => new(ApiOutcome.Rejected, statusCode, Detail: detail);
}

public static class ApiResultClassifier
{
    public static ApiOutcome Classify(HttpStatusCode statusCode, bool duplicateReportIsSuccess = false)
    {
        var code = (int)statusCode;
        return code switch
        {
            >= 200 and < 300 => ApiOutcome.Success,
            409 when duplicateReportIsSuccess => ApiOutcome.Success,
            401 or 403 => ApiOutcome.AuthenticationFailure,
            404 or 405 => ApiOutcome.TransientFailure, // Wrong URL or server not deployed yet: keep data.
            408 or 425 or 429 => ApiOutcome.TransientFailure,
            >= 500 => ApiOutcome.TransientFailure,
            >= 300 and < 400 => ApiOutcome.TransientFailure, // Redirects are disabled; treat as misconfiguration.
            _ => ApiOutcome.Rejected,
        };
    }
}
