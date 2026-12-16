using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>Explicit signature verification states. Only <see cref="Valid"/> can satisfy an approval gate.</summary>
public static class SignatureStatuses
{
    /// <summary>Not checked yet (or the check could not run).</summary>
    public const string VerificationUnavailable = "VerificationUnavailable";
    public const string Valid = "Valid";
    public const string Unsigned = "Unsigned";
    /// <summary>The file does not match its signature, or the signature itself does not verify.</summary>
    public const string Invalid = "Invalid";
    /// <summary>Cryptographically sound, but the certificate chain is not trusted by this server.</summary>
    public const string Untrusted = "Untrusted";
    /// <summary>The certificate was not valid at signing time (no trusted timestamp, or outside validity).</summary>
    public const string Expired = "Expired";
    public const string Revoked = "Revoked";
    /// <summary>Only a SHA-1 digest: not accepted.</summary>
    public const string WeakDigest = "WeakDigest";
    /// <summary>This server cannot verify this container format (for example MSI or MSIX on Linux).</summary>
    public const string Unsupported = "Unsupported";
}

public sealed record SignatureReport(
    string Status,
    string Detail,
    string? Publisher = null,
    string? Subject = null,
    string? Issuer = null,
    string? Thumbprint = null,
    DateTimeOffset? CertificateNotBefore = null,
    DateTimeOffset? CertificateNotAfter = null,
    DateTimeOffset? TimestampedAt = null,
    string? TimestampAuthority = null,
    string? DigestAlgorithm = null);

/// <summary>
/// Verifies the Authenticode signature of a PE file in managed code without running it:
/// <list type="number">
/// <item>recompute the Authenticode image hash (file minus checksum, security directory and certificate table) and compare it with the signed digest;</item>
/// <item>verify the CMS signature over that digest;</item>
/// <item>validate an RFC 3161 or legacy countersignature timestamp over the signature;</item>
/// <item>build the signer's chain for code signing at the timestamp time (or now) against the server's trust store.</item>
/// </list>
/// Revocation is not checked online by default (no data leaves the server); the report says so.
/// </summary>
public static class AuthenticodeVerifier
{
    private const string SpcIndirectDataContent = "1.3.6.1.4.1.311.2.1.4";
    private const string CodeSigningUsage = "1.3.6.1.5.5.7.3.3";
    private const string Rfc3161TimestampAttribute = "1.3.6.1.4.1.311.3.3.1";
    private const string CounterSignatureAttribute = "1.2.840.113549.1.9.6";
    private const string NestedSignatureAttribute = "1.3.6.1.4.1.311.2.4.1";
    private const int MaxCertificateTable = 2 * 1024 * 1024;

    private static readonly Dictionary<string, (string Name, HashAlgorithmName Hash)> Digests = new(StringComparer.Ordinal)
    {
        ["1.3.14.3.2.26"] = ("SHA-1", HashAlgorithmName.SHA1),
        ["2.16.840.1.101.3.4.2.1"] = ("SHA-256", HashAlgorithmName.SHA256),
        ["2.16.840.1.101.3.4.2.2"] = ("SHA-384", HashAlgorithmName.SHA384),
        ["2.16.840.1.101.3.4.2.3"] = ("SHA-512", HashAlgorithmName.SHA512),
    };

    public static SignatureReport VerifyPe(string path, DateTimeOffset now, X509Certificate2Collection? customRoots = null, bool checkRevocationOnline = false)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        var layout = ReadLayout(file);
        if (layout is null) return new(SignatureStatuses.Invalid, "Not a well-formed PE image.");
        var (checksumOffset, securityDirectoryOffset, tableOffset, tableSize) = layout.Value;
        if (tableSize == 0) return new(SignatureStatuses.Unsigned, "The file has no Authenticode signature.");
        if (tableOffset < securityDirectoryOffset + 8 || tableSize < 8 || tableSize > MaxCertificateTable || tableOffset + tableSize > file.Length)
            return new(SignatureStatuses.Invalid, "The certificate table is outside the file or too large.");

        var table = new byte[tableSize];
        file.Position = tableOffset;
        file.ReadExactly(table);
        var length = BinaryPrimitives.ReadInt32LittleEndian(table);
        var type = BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(6));
        if (length < 8 || length > table.Length || type != 2) return new(SignatureStatuses.Invalid, "The certificate table does not contain a PKCS#7 signature.");

        var cms = new SignedCms();
        try { cms.Decode(table.AsSpan(8, length - 8)); }
        catch (CryptographicException) { return new(SignatureStatuses.Invalid, "The signature is malformed."); }
        if (cms.ContentInfo.ContentType.Value != SpcIndirectDataContent || cms.SignerInfos.Count != 1)
            return new(SignatureStatuses.Invalid, "The signature is not an Authenticode signature.");

        if (ReadIndirectDigest(cms.ContentInfo.Content) is not var (algorithmOid, signedDigest) || !Digests.TryGetValue(algorithmOid, out var digest))
            return new(SignatureStatuses.Invalid, "The signed digest uses an unknown format or algorithm.");

        var actual = HashImage(file, digest.Hash, checksumOffset, securityDirectoryOffset, tableOffset, tableSize);
        if (!CryptographicOperations.FixedTimeEquals(actual, signedDigest))
            return new(SignatureStatuses.Invalid, "The file contents do not match the signed digest: it was modified after signing.", DigestAlgorithm: digest.Name);

        var signer = cms.SignerInfos[0];
        try { cms.CheckSignature(verifySignatureOnly: true); }
        catch (CryptographicException) { return new(SignatureStatuses.Invalid, "The signature does not verify.", DigestAlgorithm: digest.Name); }
        if (signer.Certificate is not { } certificate) return new(SignatureStatuses.Invalid, "The signer certificate is missing.");

        var (timestamp, authority) = ReadTimestamp(signer);
        var nested = signer.UnsignedAttributes.Cast<CryptographicAttributeObject>().Where(a => a.Oid.Value == NestedSignatureAttribute).Sum(a => a.Values.Count);
        var report = new SignatureReport(SignatureStatuses.Valid, "", Publisher(certificate), certificate.Subject, certificate.Issuer, certificate.Thumbprint,
            certificate.NotBefore.ToUniversalTime(), certificate.NotAfter.ToUniversalTime(), timestamp, authority, digest.Name);

        using var chain = new X509Chain();
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(CodeSigningUsage));
        chain.ChainPolicy.RevocationMode = checkRevocationOnline ? X509RevocationMode.Online : X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = (timestamp ?? now).UtcDateTime;
        chain.ChainPolicy.ExtraStore.AddRange(cms.Certificates);
        if (customRoots is { Count: > 0 })
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.AddRange(customRoots);
        }

        var revocation = checkRevocationOnline ? "Revocation was checked online." : "Revocation was not checked (offline policy).";
        var nestedNote = nested > 0 ? $" {nested} additional nested signature(s) were not evaluated." : "";
        var timeNote = timestamp is null ? "No trusted timestamp: the certificate is evaluated at the current time." : $"Timestamped {timestamp:u} by {authority}.";
        if (chain.Build(certificate))
        {
            if (digest.Hash == HashAlgorithmName.SHA1)
                return report with { Status = SignatureStatuses.WeakDigest, Detail = $"Signed with a SHA-1 digest only, which is not accepted. {timeNote}" };
            return report with { Status = SignatureStatuses.Valid, Detail = $"Signature and file digest verified; chain trusted for code signing. {timeNote} {revocation}{nestedNote}" };
        }

        var flags = chain.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, s) => all | s.Status);
        var status = flags.HasFlag(X509ChainStatusFlags.Revoked) ? SignatureStatuses.Revoked
            : flags.HasFlag(X509ChainStatusFlags.NotTimeValid) ? SignatureStatuses.Expired
            : flags.HasFlag(X509ChainStatusFlags.NotValidForUsage) || flags.HasFlag(X509ChainStatusFlags.NotSignatureValid) ? SignatureStatuses.Invalid
            : SignatureStatuses.Untrusted;
        return report with { Status = status, Detail = $"Signature and file digest verified, but the certificate chain failed: {flags}. {timeNote} {revocation}{nestedNote}" };
    }

    /// <summary>Offsets of the checksum, the security directory entry and the certificate table.</summary>
    private static (long Checksum, long SecurityDirectory, long TableOffset, int TableSize)? ReadLayout(FileStream file)
    {
        if (file.Length < 1024) return null;
        var head = new byte[(int)Math.Min(file.Length, 4096)];
        file.ReadExactly(head);
        if (head[0] != 'M' || head[1] != 'Z') return null;
        var pe = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(0x3C));
        if (pe < 0x40 || pe + 24 + 2 > head.Length || BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(pe)) != 0x00004550) return null;
        var optional = pe + 24;
        var magic = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(optional));
        var directories = magic switch { 0x10b => optional + 96, 0x20b => optional + 112, _ => -1 };
        if (directories < 0 || directories + 5 * 8 > head.Length) return null;
        if (BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(directories - 4)) < 5) return (optional + 64, directories + 4 * 8, 0, 0);
        var security = directories + 4 * 8;
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(security));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(security + 4));
        return (optional + 64, security, offset, size > int.MaxValue ? int.MaxValue : (int)size);
    }

    private static byte[] HashImage(FileStream file, HashAlgorithmName algorithm, long checksum, long security, long tableOffset, int tableSize)
    {
        using var hash = IncrementalHash.CreateHash(algorithm);
        var buffer = new byte[64 * 1024];
        void Range(long start, long end)
        {
            file.Position = start;
            for (var remaining = end - start; remaining > 0;)
            {
                var read = file.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (read == 0) throw new EndOfStreamException();
                hash.AppendData(buffer, 0, read);
                remaining -= read;
            }
        }

        Range(0, checksum);
        Range(checksum + 4, security);
        Range(security + 8, tableOffset);
        Range(tableOffset + tableSize, file.Length);
        return hash.GetHashAndReset();
    }

    /// <summary>SpcIndirectDataContent ::= SEQUENCE { data SpcAttributeTypeAndOptionalValue, messageDigest DigestInfo }.</summary>
    private static (string Algorithm, byte[] Digest)? ReadIndirectDigest(byte[] content)
    {
        try
        {
            var reader = new AsnReader(content, AsnEncodingRules.BER);
            if (reader.PeekTag().HasSameClassAndValue(Asn1Tag.PrimitiveOctetString))
                reader = new AsnReader(reader.ReadOctetString(), AsnEncodingRules.BER);
            var indirect = reader.ReadSequence();
            indirect.ReadEncodedValue();
            var digestInfo = indirect.ReadSequence();
            var algorithm = digestInfo.ReadSequence();
            var oid = algorithm.ReadObjectIdentifier();
            return (oid, digestInfo.ReadOctetString());
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    private static (DateTimeOffset? At, string? Authority) ReadTimestamp(SignerInfo signer)
    {
        foreach (var attribute in signer.UnsignedAttributes.Cast<CryptographicAttributeObject>())
        {
            if (attribute.Oid.Value == Rfc3161TimestampAttribute)
            {
                foreach (var value in attribute.Values)
                {
                    if (Rfc3161TimestampToken.TryDecode(value.RawData, out var token, out _) &&
                        token.VerifySignatureForSignerInfo(signer, out var authority))
                        return (token.TokenInfo.Timestamp.ToUniversalTime(), authority is null ? null : Publisher(authority));
                }
            }
            else if (attribute.Oid.Value == CounterSignatureAttribute)
            {
                foreach (var counter in signer.CounterSignerInfos)
                {
                    try
                    {
                        counter.CheckSignature(verifySignatureOnly: true);
                        var time = counter.SignedAttributes.Cast<CryptographicAttributeObject>().SelectMany(a => a.Values.Cast<AsnEncodedData>())
                            .OfType<Pkcs9SigningTime>().FirstOrDefault();
                        if (time is not null) return (new DateTimeOffset(time.SigningTime.ToUniversalTime(), TimeSpan.Zero), counter.Certificate is null ? null : Publisher(counter.Certificate));
                    }
                    catch (CryptographicException)
                    {
                        // An invalid countersignature is ignored: the certificate is then evaluated at the current time.
                    }
                }
            }
        }

        return (null, null);
    }

    private static string Publisher(X509Certificate2 certificate)
    {
        var name = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        return string.IsNullOrWhiteSpace(name) ? certificate.Subject : name;
    }
}
