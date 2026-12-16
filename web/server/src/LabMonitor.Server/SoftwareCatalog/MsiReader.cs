using System.Buffers.Binary;
using System.Text;

namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>
/// Bounded parsers for Windows Installer database streams, extracted by sandboxed 7-Zip.
/// Only the string pool, the Property table and the SummaryInformation property set are read.
/// </summary>
public static class MsiReader
{
    public const int MaxStringCount = 200_000;

    /// <summary>Decodes !_StringPool and !_StringData. Index 0 is the null string.</summary>
    public static (string?[] Strings, int ReferenceBytes)? ReadStrings(ReadOnlySpan<byte> pool, ReadOnlySpan<byte> data)
    {
        if (pool.Length < 4 || pool.Length % 4 != 0) return null;
        var codepage = BinaryPrimitives.ReadUInt32LittleEndian(pool);
        var referenceBytes = (codepage & 0x8000_0000) != 0 ? 3 : 2;
        var encoding = (codepage & 0xFFFF) == 65001 ? Encoding.UTF8 : Encoding.Latin1;
        var words = pool.Length / 2;
        if (words / 2 > MaxStringCount) return null;
        var strings = new List<string?> { null };
        var offset = 0;
        for (var i = 2; i + 1 < words;)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(pool[(i * 2)..]);
            int references = BinaryPrimitives.ReadUInt16LittleEndian(pool[(i * 2 + 2)..]);
            if (length == 0 && references == 0) { strings.Add(null); i += 2; continue; }
            if (length == 0)
            {
                // A string longer than 64 KiB uses the following entry for its full length.
                if (i + 3 >= words) return null;
                length = (BinaryPrimitives.ReadUInt16LittleEndian(pool[(i * 2 + 6)..]) << 16) | BinaryPrimitives.ReadUInt16LittleEndian(pool[(i * 2 + 4)..]);
                i += 4;
            }
            else i += 2;
            if (length < 0 || offset + (long)length > data.Length) return null;
            strings.Add(encoding.GetString(data.Slice(offset, length)));
            offset += length;
        }
        return (strings.ToArray(), referenceBytes);
    }

    /// <summary>Reads the two-column Property table, stored column by column.</summary>
    public static Dictionary<string, string> ReadProperties(ReadOnlySpan<byte> table, string?[] strings, int referenceBytes)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var rowBytes = referenceBytes * 2;
        if (table.Length == 0 || table.Length % rowBytes != 0) return result;
        var rows = table.Length / rowBytes;
        for (var row = 0; row < rows; row++)
        {
            var name = Lookup(table, row * referenceBytes, referenceBytes, strings);
            var value = Lookup(table, (rows + row) * referenceBytes, referenceBytes, strings);
            if (name is not null && value is not null) result.TryAdd(name, value);
        }
        return result;
    }

    private static string? Lookup(ReadOnlySpan<byte> table, int offset, int width, string?[] strings)
    {
        var index = BinaryPrimitives.ReadUInt16LittleEndian(table[offset..]) | (width == 3 ? table[offset + 2] << 16 : 0);
        return index > 0 && index < strings.Length ? strings[index] : null;
    }

    /// <summary>Reads string properties (codepage-encoded VT_LPSTR) from the SummaryInformation stream.</summary>
    public static Dictionary<int, string> ReadSummary(ReadOnlySpan<byte> stream)
    {
        var result = new Dictionary<int, string>();
        if (stream.Length < 48 || BinaryPrimitives.ReadUInt16LittleEndian(stream) != 0xFFFE) return result;
        var section = BinaryPrimitives.ReadUInt32LittleEndian(stream[44..]);
        if (section > stream.Length - 8) return result;
        var s = stream[(int)section..];
        var size = BinaryPrimitives.ReadUInt32LittleEndian(s);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(s[4..]);
        if (size > s.Length || count > 64 || 8 + count * 8 > size) return result;
        s = s[..(int)size];
        var encoding = Encoding.Latin1;
        for (var i = 0; i < count; i++)
        {
            var id = (int)BinaryPrimitives.ReadUInt32LittleEndian(s[(8 + i * 8)..]);
            var at = BinaryPrimitives.ReadUInt32LittleEndian(s[(12 + i * 8)..]);
            if (at > s.Length - 8) continue;
            var type = BinaryPrimitives.ReadUInt32LittleEndian(s[(int)at..]);
            if (id == 1 && type == 2 && BinaryPrimitives.ReadUInt16LittleEndian(s[((int)at + 4)..]) == 65001) encoding = Encoding.UTF8;
            if (type != 30) continue;
            var length = BinaryPrimitives.ReadUInt32LittleEndian(s[((int)at + 4)..]);
            if (length == 0 || length > 4096 || at + 8 + length > s.Length) continue;
            result[id] = encoding.GetString(s.Slice((int)at + 8, (int)length)).TrimEnd('\0');
        }
        return result;
    }

    /// <summary>The Template summary property is "Platform;Languages".</summary>
    public static string? ArchitectureFromTemplate(string? template) =>
        template?.Split(';', 2)[0].Trim() switch
        {
            "x64" or "AMD64" => "x64",
            "Intel" => "x86",
            "Arm64" => "ARM64",
            _ => null,
        };
}
