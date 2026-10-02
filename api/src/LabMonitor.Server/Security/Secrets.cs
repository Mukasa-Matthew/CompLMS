using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace LabMonitor.Server.Security;

/// <summary>
/// Generates and hashes device credentials and enrollment codes. Both have enough entropy
/// (256 and ~79 bits) that a fast, unsalted SHA-256 is appropriate and lets them be looked
/// up by hash. Neither value is ever stored or logged in clear text.
/// </summary>
public static class Secrets
{
    public const string CredentialPrefix = "lmd_";

    // No 0/O, 1/I/L: codes are typed by hand from a screen.
    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    private const int CodeGroups = 4;
    private const int CodeGroupLength = 4;

    public static string NewDeviceCredential() => CredentialPrefix + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    /// <summary>A code such as "K7QM-2XRP-9TWD-HC4B".</summary>
    public static string NewEnrollmentCode()
    {
        var groups = new string[CodeGroups];
        for (var g = 0; g < CodeGroups; g++)
        {
            groups[g] = RandomNumberGenerator.GetString(CodeAlphabet, CodeGroupLength);
        }

        return string.Join('-', groups);
    }

    public static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    /// <summary>Canonical form for hashing: upper case without spaces or dashes, so "k7qm 2xrp…" matches.</summary>
    public static string? CanonicalEnrollmentCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 64)
        {
            return null;
        }

        var canonical = string.Concat(code.Where(c => c is not ('-' or ' ' or '\t'))).ToUpperInvariant();
        return canonical.Length >= 8 && canonical.All(char.IsAsciiLetterOrDigit) ? canonical : null;
    }

    /// <returns>The credential from "Authorization: Bearer lmd_…", or null.</returns>
    public static string? ParseBearer(string? authorization)
    {
        const string scheme = "Bearer ";
        if (authorization is null || !authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var token = authorization[scheme.Length..].Trim();
        return token.StartsWith(CredentialPrefix, StringComparison.Ordinal) && token.Length is > 20 and < 200 ? token : null;
    }
}
