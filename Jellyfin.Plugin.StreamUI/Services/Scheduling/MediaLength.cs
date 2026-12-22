using System.Buffers.Binary;

namespace Jellyfin.Plugin.StreamUI.Services.Scheduling;

/// <summary>Reads how long a clip is from its file header, without starting a media tool for every file.</summary>
internal static class MediaLength
{
    // Limits for damaged files: real headers have far fewer elements before the length
    private const int MaxElements = 5000;

    /// <summary>The length in seconds, or null if the file doesn't say or can't be read.</summary>
    public static double? TryRead(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var seconds = Path.GetExtension(path).Equals(".webm", StringComparison.OrdinalIgnoreCase) ? ReadWebm(file) : ReadMp4(file);
            return seconds > 0 && double.IsFinite(seconds.Value) ? seconds : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static double? ReadMp4(FileStream file)
    {
        if (FindBox(file, 0, file.Length, "moov") is not { } moov || FindBox(file, moov.Start, moov.End, "mvhd") is not { } header) return null;

        Span<byte> buffer = stackalloc byte[32];
        var read = Read(file, header.Start, header.End, buffer);
        uint timescale;
        ulong duration;
        ulong unknown;
        if (read >= 20 && buffer[0] == 0)
        {
            timescale = BinaryPrimitives.ReadUInt32BigEndian(buffer[12..]);
            duration = BinaryPrimitives.ReadUInt32BigEndian(buffer[16..]);
            unknown = uint.MaxValue;
        }
        else if (read >= 32 && buffer[0] == 1)
        {
            timescale = BinaryPrimitives.ReadUInt32BigEndian(buffer[20..]);
            duration = BinaryPrimitives.ReadUInt64BigEndian(buffer[24..]);
            unknown = ulong.MaxValue;
        }
        else
        {
            return null;
        }

        if (timescale == 0) return null;
        if (duration > 0 && duration != unknown) return (double)duration / timescale;

        // Fragmented files keep the length of all fragments in another box
        if (FindBox(file, moov.Start, moov.End, "mvex") is not { } fragments || FindBox(file, fragments.Start, fragments.End, "mehd") is not { } length) return null;

        read = Read(file, length.Start, length.End, buffer);
        return read switch
        {
            >= 12 when buffer[0] == 1 => (double)BinaryPrimitives.ReadUInt64BigEndian(buffer[4..]) / timescale,
            >= 8 when buffer[0] == 0 => (double)BinaryPrimitives.ReadUInt32BigEndian(buffer[4..]) / timescale,
            _ => null
        };
    }

    /// <summary>The content of the first box of a type between two positions.</summary>
    private static (long Start, long End)? FindBox(FileStream file, long start, long end, string type)
    {
        Span<byte> header = stackalloc byte[16];
        Span<char> name = stackalloc char[4];
        for (var i = 0; i < MaxElements && start + 8 <= end; i++)
        {
            var read = Read(file, start, end, header);
            if (read < 8) return null;

            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var headerLength = 8;
            if (size == 1)
            {
                if (read < 16) return null;
                size = BinaryPrimitives.ReadInt64BigEndian(header[8..]);
                headerLength = 16;
            }
            else if (size == 0)
            {
                size = end - start;
            }

            if (size < headerLength || size > end - start) return null;

            System.Text.Encoding.Latin1.GetChars(header[4..8], name);
            if (name.SequenceEqual(type)) return (start + headerLength, start + size);
            start += size;
        }

        return null;
    }

    private static double? ReadWebm(FileStream file)
    {
        const uint SegmentId = 0x18538067, InfoId = 0x1549A966, ClusterId = 0x1F43B675, ScaleId = 0x2AD7B1, DurationId = 0x4489;

        var end = file.Length;
        var position = 0L;
        var nanosecondsPerUnit = 1_000_000.0;
        double? units = null;
        Span<byte> value = stackalloc byte[8];
        for (var i = 0; i < MaxElements && ReadElement(file, position, end) is { } element; i++)
        {
            var size = (int)Math.Min(8, element.End - element.Start);
            switch (element.Id)
            {
                // Look inside these
                case SegmentId or InfoId:
                    position = element.Start;
                    continue;
                // The media itself starts here, so there was no length
                case ClusterId:
                    return Seconds();
                case ScaleId when Read(file, element.Start, element.End, value[..size]) == size:
                    var scale = 0UL;
                    foreach (var b in value[..size]) scale = (scale << 8) | b;
                    nanosecondsPerUnit = scale;
                    break;
                case DurationId when Read(file, element.Start, element.End, value[..size]) == size:
                    units = size switch
                    {
                        4 => BinaryPrimitives.ReadSingleBigEndian(value),
                        8 => BinaryPrimitives.ReadDoubleBigEndian(value),
                        _ => null
                    };
                    break;
            }

            position = element.End;
        }

        return Seconds();

        double? Seconds() => units * nanosecondsPerUnit / 1e9;
    }

    /// <summary>A WebM element: its id with the length marker, and where its content starts and ends.</summary>
    private static (uint Id, long Start, long End)? ReadElement(FileStream file, long position, long end)
    {
        Span<byte> header = stackalloc byte[12];
        var read = Read(file, position, end, header);
        if (read < 2 || header[0] == 0) return null;

        var idLength = System.Numerics.BitOperations.LeadingZeroCount((uint)header[0]) - 23;
        if (idLength > 4 || read <= idLength || header[idLength] == 0) return null;

        var id = 0u;
        foreach (var b in header[..idLength]) id = (id << 8) | b;

        var sizeLength = System.Numerics.BitOperations.LeadingZeroCount((uint)header[idLength]) - 23;
        if (read < idLength + sizeLength) return null;

        var size = header[idLength] & ((1L << (8 - sizeLength)) - 1);
        var isUnknown = size == (1L << (8 - sizeLength)) - 1;
        foreach (var b in header.Slice(idLength + 1, sizeLength - 1))
        {
            size = (size << 8) | b;
            isUnknown &= b == 0xFF;
        }

        // Live recordings don't know the size of the whole; a size past the end means a cut-off file
        var start = position + idLength + sizeLength;
        return (id, start, isUnknown || size > end - start ? end : start + size);
    }

    /// <summary>Reads up to a full buffer, but not past <paramref name="end"/>, and returns the bytes read.</summary>
    private static int Read(FileStream file, long position, long end, Span<byte> buffer)
    {
        file.Position = position;
        var length = (int)Math.Clamp(end - position, 0, buffer.Length);
        return file.ReadAtLeast(buffer[..length], length, throwOnEndOfStream: false);
    }
}
