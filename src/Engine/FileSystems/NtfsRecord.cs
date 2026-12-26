using System.Buffers.Binary;
using System.Text;

namespace SciRescue.Engine.FileSystems;

readonly record struct Run(long Vcn, long Lcn, long Count);

sealed class NtfsRecord
{
    public const int Sparse = 0x8000, Compressed = 0x0001, Encrypted = 0x4000;

    public long Number;
    public ushort Sequence;
    public bool InUse, IsFolder, HasAttributeList;
    public long Base;
    public string? Name;
    public long Parent;
    public ushort ParentSequence;
    public DateTime? Modified, Created;
    public bool HasData;
    public byte[]? Inline;
    public List<Run> Runs = [];
    public long Size, Initialized, Allocated;
    public int CompressionShift;
    public ushort Flags;

    /// <summary>Deleting a file bumps its sequence number, so the one its children remember is one lower.</summary>
    public ushort KnownAs => InUse ? Sequence : (ushort)(Sequence - 1);

    public static NtfsRecord? Parse(Span<byte> d, long number = -1)
    {
        if (d.Length < 512 || !d[..4].SequenceEqual("FILE"u8) || !Fixup(d)) return null;
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(d[22..]);
        var r = new NtfsRecord
        {
            Number = number >= 0 ? number : BinaryPrimitives.ReadUInt32LittleEndian(d[44..]),
            Sequence = BinaryPrimitives.ReadUInt16LittleEndian(d[16..]),
            InUse = (flags & 1) != 0,
            IsFolder = (flags & 2) != 0,
            Base = BinaryPrimitives.ReadInt64LittleEndian(d[32..]) & 0xFFFFFFFFFFFF
        };
        var bestSpace = -1;
        int at = BinaryPrimitives.ReadUInt16LittleEndian(d[20..]);
        var used = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(d[24..]), (uint)d.Length);
        try
        {
            while (at + 24 <= used)
            {
                var type = BinaryPrimitives.ReadUInt32LittleEndian(d[at..]);
                var length = BinaryPrimitives.ReadInt32LittleEndian(d[(at + 4)..]);
                if (type == 0xFFFFFFFF || length < 24 || at + length > d.Length) break;
                r.Read(type, d.Slice(at, length), ref bestSpace);
                at += length;
            }
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException) { }
        return r;
    }

    void Read(uint type, ReadOnlySpan<byte> a, ref int bestSpace)
    {
        var resident = a[8] == 0;
        var value = resident ? a.Slice(BinaryPrimitives.ReadUInt16LittleEndian(a[20..]), BinaryPrimitives.ReadInt32LittleEndian(a[16..])) : default;
        switch (type)
        {
            case 0x10 when resident:
                Created = Time(value);
                Modified = Time(value[8..]);
                break;
            case 0x20:
                HasAttributeList = true;
                break;
            case 0x30 when resident:
                int space = value[65];
                var rank = space switch { 1 => 3, 3 => 2, 0 => 1, _ => 0 };
                if (rank <= bestSpace) break;
                bestSpace = rank;
                Parent = BinaryPrimitives.ReadInt64LittleEndian(value) & 0xFFFFFFFFFFFF;
                ParentSequence = BinaryPrimitives.ReadUInt16LittleEndian(value[6..]);
                Name = Encoding.Unicode.GetString(value.Slice(66, value[64] * 2));
                break;
            case 0x80 when a[9] == 0:
                HasData = true;
                if (resident)
                {
                    Inline = value.ToArray();
                    Size = Initialized = value.Length;
                    break;
                }
                var vcn = BinaryPrimitives.ReadInt64LittleEndian(a[16..]);
                if (vcn == 0)
                {
                    Flags = BinaryPrimitives.ReadUInt16LittleEndian(a[12..]);
                    CompressionShift = BinaryPrimitives.ReadUInt16LittleEndian(a[34..]);
                    Allocated = BinaryPrimitives.ReadInt64LittleEndian(a[40..]);
                    Size = BinaryPrimitives.ReadInt64LittleEndian(a[48..]);
                    Initialized = BinaryPrimitives.ReadInt64LittleEndian(a[56..]);
                }
                Decode(a[BinaryPrimitives.ReadUInt16LittleEndian(a[32..])..], vcn, Runs);
                break;
        }
    }

    static void Decode(ReadOnlySpan<byte> d, long vcn, List<Run> runs)
    {
        long lcn = 0;
        while (d.Length > 0 && d[0] != 0)
        {
            int sizeBytes = d[0] & 15, offsetBytes = d[0] >> 4;
            if (sizeBytes is 0 or > 8 || offsetBytes > 8 || 1 + sizeBytes + offsetBytes > d.Length) return;
            var count = Signed(d.Slice(1, sizeBytes));
            if (count <= 0) return;
            if (offsetBytes > 0) lcn += Signed(d.Slice(1 + sizeBytes, offsetBytes));
            if (lcn < 0) return;
            runs.Add(new Run(vcn, offsetBytes == 0 ? -1 : lcn, count));
            vcn += count;
            d = d[(1 + sizeBytes + offsetBytes)..];
        }
    }

    static long Signed(ReadOnlySpan<byte> d)
    {
        long v = (sbyte)d[^1];
        for (var i = d.Length - 2; i >= 0; i--) v = v << 8 | d[i];
        return v;
    }

    static bool Fixup(Span<byte> d)
    {
        int at = BinaryPrimitives.ReadUInt16LittleEndian(d[4..]), count = BinaryPrimitives.ReadUInt16LittleEndian(d[6..]);
        if (count < 2 || at + count * 2 > 512 || (count - 1) * 512 > d.Length) return false;
        var mark = BinaryPrimitives.ReadUInt16LittleEndian(d[at..]);
        for (var i = 1; i < count; i++)
        {
            var tail = d.Slice(i * 512 - 2, 2);
            if (BinaryPrimitives.ReadUInt16LittleEndian(tail) != mark) return false;
            d.Slice(at + i * 2, 2).CopyTo(tail);
        }
        return true;
    }

    static DateTime? Time(ReadOnlySpan<byte> d)
    {
        var t = BinaryPrimitives.ReadInt64LittleEndian(d);
        return t is > 0x0190000000000000 and < 0x0260000000000000 ? DateTime.FromFileTimeUtc(t).ToLocalTime() : null;
    }

    public Extent[] ToExtents(long volume, int cluster)
    {
        var raw = Flags is var f && (f & Compressed) != 0 && CompressionShift > 0;
        var limit = raw ? long.MaxValue : Math.Min(Initialized > 0 ? Initialized : Size, Size);
        var list = new List<Extent>();
        long at = 0;
        foreach (var run in Runs.OrderBy(r => r.Vcn))
        {
            var start = run.Vcn * cluster;
            if (start > at) list.Add(new Extent(-1, start - at));
            var length = Math.Min(run.Count * cluster, limit - start);
            if (length <= 0) break;
            list.Add(new Extent(run.Lcn < 0 ? -1 : volume + run.Lcn * cluster, length));
            at = start + length;
        }
        if (!raw && at < Size) list.Add(new Extent(-1, Size - at));
        return [.. list];
    }
}
