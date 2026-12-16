using System.Buffers.Binary;

namespace LabMonitor.Server.SoftwareCatalog;

public sealed record ExtractedIcon(byte[] Data, string ContentType, int Width, int Height);

/// <summary>
/// Validates icon bytes taken from an installer's resources. Only PNG and ICO with checked
/// headers and bounded dimensions are kept; they are later served with a fixed content type.
/// </summary>
public static class IconReader
{
    public const int MaxIconBytes = 512 * 1024;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public sealed record GroupEntry(int Width, int Height, int BitCount, int Id);

    /// <summary>Parses an RT_GROUP_ICON resource (GRPICONDIR).</summary>
    public static IReadOnlyList<GroupEntry> ParseGroup(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(data) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) != 1) return [];
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        if (count is 0 or > 256 || data.Length < 6 + count * 14) return [];
        var entries = new List<GroupEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var e = data.Slice(6 + i * 14, 14);
            entries.Add(new GroupEntry(e[0] == 0 ? 256 : e[0], e[1] == 0 ? 256 : e[1], BinaryPrimitives.ReadUInt16LittleEndian(e[6..]), BinaryPrimitives.ReadUInt16LittleEndian(e[12..])));
        }
        return entries;
    }

    /// <summary>Prefers the largest square image up to 256 px, then the deepest colour.</summary>
    public static GroupEntry? ChooseBest(IEnumerable<GroupEntry> entries) =>
        entries.Where(e => e.Width <= 256 && e.Height <= 256).OrderByDescending(e => e.Width * e.Height).ThenByDescending(e => e.BitCount).FirstOrDefault();

    /// <summary>Accepts a PNG image, an ICO file or a raw DIB icon resource (converted to a one-image ICO).</summary>
    public static ExtractedIcon? Normalize(ReadOnlySpan<byte> data)
    {
        if (data.Length is < 24 or > MaxIconBytes) return null;
        if (data.StartsWith(PngSignature)) return Png(data);
        if (data[0] == 0 && data[1] == 0 && data[2] == 1 && data[3] == 0) return Ico(data);
        if (BinaryPrimitives.ReadInt32LittleEndian(data) == 40) return Dib(data);
        return null;
    }

    private static ExtractedIcon? Png(ReadOnlySpan<byte> data)
    {
        if (data.Length < 33 || !data.Slice(12, 4).SequenceEqual("IHDR"u8)) return null;
        var width = BinaryPrimitives.ReadInt32BigEndian(data[16..]);
        var height = BinaryPrimitives.ReadInt32BigEndian(data[20..]);
        return width is > 0 and <= 1024 && height is > 0 and <= 1024 ? new(data.ToArray(), "image/png", width, height) : null;
    }

    private static ExtractedIcon? Ico(ReadOnlySpan<byte> data)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        if (count is 0 or > 64 || data.Length < 6 + count * 16) return null;
        int bestWidth = 0, bestHeight = 0;
        for (var i = 0; i < count; i++)
        {
            var e = data.Slice(6 + i * 16, 16);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(e[8..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(e[12..]);
            if (size == 0 || offset < 6 + count * 16 || offset + (long)size > data.Length) return null;
            int w = e[0] == 0 ? 256 : e[0], h = e[1] == 0 ? 256 : e[1];
            if (w * h > bestWidth * bestHeight) { bestWidth = w; bestHeight = h; }
        }
        return new(data.ToArray(), "image/x-icon", bestWidth, bestHeight);
    }

    private static ExtractedIcon? Dib(ReadOnlySpan<byte> data)
    {
        var width = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        var doubledHeight = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
        if (width is <= 0 or > 256 || doubledHeight <= 0 || doubledHeight / 2 is <= 0 or > 256 || bitCount is not (1 or 4 or 8 or 24 or 32)) return null;
        var height = doubledHeight / 2;
        var ico = new byte[22 + data.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(4), 1);
        ico[6] = (byte)(width == 256 ? 0 : width);
        ico[7] = (byte)(height == 256 ? 0 : height);
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(10), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(ico.AsSpan(12), bitCount);
        BinaryPrimitives.WriteUInt32LittleEndian(ico.AsSpan(14), (uint)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(ico.AsSpan(18), 22);
        data.CopyTo(ico.AsSpan(22));
        return new(ico, "image/x-icon", width, height);
    }
}
