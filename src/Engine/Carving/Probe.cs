using System.Buffers.Binary;
using SciRescue.Engine.IO;

namespace SciRescue.Engine.Carving;

/// <summary>A measuring routine yields the relative offset it needs the scan to reach before it can go on.</summary>
delegate IEnumerable<long> Measure(Probe p);

sealed class Probe(Source src, long start, string ext, Measure measure)
{
    public const long MaxSize = 256L << 30;

    public readonly long Start = start;
    public string Ext = ext;
    public long Size;
    public Condition Condition = Condition.Good;
    public Reason Reason;
    public int Width, Height;
    public double Seconds;
    public DateTime? Taken;
    public string? Camera;
    public bool Container;
    public long Need;

    public long Limit { get; } = Math.Min(src.Length - start, MaxSize);

    public IEnumerator<long> Begin() => measure(this).GetEnumerator();

    public byte[] Bytes(long at, int count)
    {
        var data = new byte[count];
        if (at >= 0 && at < Limit) src.Read(Start + at, data.AsSpan(0, (int)Math.Min(count, Limit - at)));
        return data;
    }

    public int Fill(long at, byte[] buffer)
    {
        var n = at < 0 || at >= Limit ? 0 : (int)Math.Min(buffer.Length, Limit - at);
        if (n > 0) src.Read(Start + at, buffer.AsSpan(0, n));
        return n;
    }

    public void Cut(long size, Reason reason = Reason.Incomplete)
    {
        Size = Math.Min(size, Limit);
        Condition = Condition.Damaged;
        Reason = reason;
    }

    public void Finish(long size)
    {
        if (size > Limit) { Cut(Limit); Condition = Condition.Partial; }
        else Size = size;
    }
}

static class Bin
{
    public static ushort Le16(this byte[] d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at));
    public static uint Le32(this byte[] d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));
    public static long Le64(this byte[] d, int at) => BinaryPrimitives.ReadInt64LittleEndian(d.AsSpan(at));
    public static ushort Be16(this byte[] d, int at) => BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(at));
    public static uint Be32(this byte[] d, int at) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at));
    public static long Be64(this byte[] d, int at) => BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(at));
    public static bool Has(this byte[] d, int at, ReadOnlySpan<byte> what) => at >= 0 && at + what.Length <= d.Length && d.AsSpan(at, what.Length).SequenceEqual(what);
    public static int Find(this byte[] d, ReadOnlySpan<byte> what, int from = 0)
    {
        var i = from >= d.Length ? -1 : d.AsSpan(from).IndexOf(what);
        return i < 0 ? -1 : i + from;
    }
}
