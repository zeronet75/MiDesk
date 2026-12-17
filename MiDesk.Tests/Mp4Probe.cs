// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Buffers.Binary;
using System.Text;

namespace MiDesk.Tests;

internal sealed record Mp4Box(string Type, long Offset, long Size, IReadOnlyList<Mp4Box> Children);

internal sealed record Mp4Track(
    string Handler,
    double DurationSeconds,
    int SampleCount,
    int ChunkCount,
    int SyncSampleCount)
{
    public bool HasIndex => ChunkCount > 0 && SampleCount > 0;
}

internal static class Mp4Probe
{
    private static readonly HashSet<string> Containers = new(StringComparer.Ordinal)
    {
        "moov", "trak", "mdia", "minf", "stbl", "edts", "dinf", "udta", "mvex", "moof", "traf"
    };

    public static IReadOnlyList<Mp4Box> Parse(byte[] data) => ParseRange(data, 0, data.Length);

    public static IReadOnlyList<Mp4Track> Tracks(byte[] data)
    {
        var root = Parse(data);
        var moov = root.FirstOrDefault(box => box.Type == "moov");
        if (moov is null) return Array.Empty<Mp4Track>();

        var tracks = new List<Mp4Track>();
        foreach (var trak in moov.Children.Where(box => box.Type == "trak"))
        {
            var mdia = trak.Children.FirstOrDefault(box => box.Type == "mdia");
            var stbl = mdia?.Children.FirstOrDefault(box => box.Type == "minf")
                ?.Children.FirstOrDefault(box => box.Type == "stbl");
            if (mdia is null || stbl is null) continue;

            var handler = ReadHandler(data, mdia.Children.FirstOrDefault(box => box.Type == "hdlr"));
            var duration = ReadDuration(data, mdia.Children.FirstOrDefault(box => box.Type == "mdhd"));
            var sampleCount = ReadCount(data, stbl.Children.FirstOrDefault(box => box.Type == "stsz"), 8);
            var chunkCount = ReadCount(data, stbl.Children.FirstOrDefault(box => box.Type == "stco"), 4);
            if (chunkCount == 0)
                chunkCount = ReadCount(data, stbl.Children.FirstOrDefault(box => box.Type == "co64"), 4);
            var syncCount = ReadCount(data, stbl.Children.FirstOrDefault(box => box.Type == "stss"), 4);

            tracks.Add(new Mp4Track(handler, duration, sampleCount, chunkCount, syncCount));
        }

        return tracks;
    }

    public static bool HasTopLevel(byte[] data, string type) =>
        Parse(data).Any(box => box.Type == type);

    private static List<Mp4Box> ParseRange(byte[] data, int start, int end)
    {
        var boxes = new List<Mp4Box>();
        var offset = start;
        while (offset + 8 <= end)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
            var type = Encoding.ASCII.GetString(data, offset + 4, 4);
            long header = 8;
            long boxSize = size;
            if (size == 1 && offset + 16 <= end)
            {
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset + 8, 8));
                header = 16;
            }
            else if (size == 0)
            {
                boxSize = end - offset;
            }

            if (boxSize < header || offset + boxSize > end) break;

            var children = Containers.Contains(type)
                ? ParseRange(data, (int)(offset + header), (int)(offset + boxSize))
                : new List<Mp4Box>();
            boxes.Add(new Mp4Box(type, offset, boxSize, children));
            offset += (int)boxSize;
        }

        return boxes;
    }

    private static string ReadHandler(byte[] data, Mp4Box? box) =>
        box is null ? "" : Encoding.ASCII.GetString(data, (int)box.Offset + 16, 4);

    private static double ReadDuration(byte[] data, Mp4Box? box)
    {
        if (box is null) return 0;
        var payload = (int)box.Offset + 8;
        var version = data[payload];
        uint timescale;
        ulong duration;
        if (version == 1)
        {
            timescale = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(payload + 20, 4));
            duration = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(payload + 24, 8));
        }
        else
        {
            timescale = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(payload + 12, 4));
            duration = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(payload + 16, 4));
        }

        return timescale == 0 ? 0 : duration / (double)timescale;
    }

    private static int ReadCount(byte[] data, Mp4Box? box, int fieldOffset)
    {
        if (box is null) return 0;
        var offset = (int)box.Offset + 8 + fieldOffset;
        return offset + 4 <= data.Length
            ? (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4))
            : 0;
    }
}
