using LabMonitor.Core.Contracts;

namespace LabMonitor.Core.Security;

/// <summary>
/// Site enrollment code entered by IT staff at installation, e.g. "K7QM-2XRP-9TWD-HC4B".
/// It is only ever exchanged for a per-device credential; it never authenticates payloads.
/// </summary>
public static class EnrollmentCode
{
    public const int MinLength = 8;
    public const int MaxLength = 64;

    /// <summary>Trims, upper-cases and removes spaces; null when the result is not a plausible code.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = string.Concat(value.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        if (normalized.Length is < MinLength or > MaxLength)
        {
            return null;
        }

        return normalized.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-') ? normalized : null;
    }
}

public static class EnrollmentResponseValidator
{
    public const string BearerScheme = "Bearer";
    public const int MaxDeviceIdLength = 100;
    public const int MinCredentialLength = 16;
    public const int MaxCredentialLength = 512;

    /// <returns>The response with a canonical scheme, or null when anything is missing or malformed.</returns>
    public static EnrollmentResponse? Validate(EnrollmentResponse? response)
    {
        if (response is not { DeviceId: { } deviceId, CredentialScheme: { } scheme, Credential: { } credential })
        {
            return null;
        }

        var validDeviceId = deviceId.Length is > 0 and <= MaxDeviceIdLength
                            && deviceId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');
        // RFC 6750 token68 characters only, so the value is safe in an Authorization header.
        var validCredential = credential.Length is >= MinCredentialLength and <= MaxCredentialLength
                              && credential.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~' or '+' or '/' or '=');
        var validScheme = string.Equals(scheme, BearerScheme, StringComparison.OrdinalIgnoreCase);

        return validDeviceId && validCredential && validScheme ? response with { CredentialScheme = BearerScheme } : null;
    }
}

/// <summary>Protected local storage for the site enrollment code (written by the installer).</summary>
public interface IEnrollmentCodeStore
{
    /// <returns>Null when no enrollment code has been configured.</returns>
    Task<string?> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(string code, CancellationToken cancellationToken);

    Task DeleteAsync(CancellationToken cancellationToken);
}
