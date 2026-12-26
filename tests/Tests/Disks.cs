using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace SciRescue.Tests;

/// <summary>Writes small exFAT volumes by the published specification.</summary>
sealed class ExFatDisk
{
    const int Cluster = 4096, Heap = 128 * 512, FatAt = 24 * 512;
    public readonly byte[] Data;
    readonly int _count;
    readonly bool[] _used;
    readonly Dictionary<int, (int First, int Slot)> _folders = [];
    int _next = 12;

    public ExFatDisk(int size)
    {
        Data = new byte[size];
        _count = (size - Heap) / Cluster;
        _used = new bool[_count];
        foreach (var at in new[] { 0, 12 * 512 })
        {
            var b = Data.AsSpan(at);
            b[0] = 0xEB; b[1] = 0x76; b[2] = 0x90;
            "EXFAT   "u8.CopyTo(b[3..]);
            BinaryPrimitives.WriteInt64LittleEndian(b[72..], size / 512);
            BinaryPrimitives.WriteInt32LittleEndian(b[80..], FatAt / 512);
            BinaryPrimitives.WriteInt32LittleEndian(b[84..], 64);
            BinaryPrimitives.WriteInt32LittleEndian(b[88..], Heap / 512);
            BinaryPrimitives.WriteInt32LittleEndian(b[92..], _count);
            BinaryPrimitives.WriteInt32LittleEndian(b[96..], 4);
            b[108] = 9; b[109] = 3; b[110] = 1;
            b[510] = 0x55; b[511] = 0xAA;
        }
        Chain([2, 3]);
        Chain([4]);
        Chain([5]);
        _folders[4] = (4, 3);
        var root = Data.AsSpan(At(4));
        root[0] = 0x83; root[1] = 4; Encoding.Unicode.GetBytes("TEST").CopyTo(root[2..]);
        root[32] = 0x81; BinaryPrimitives.WriteInt32LittleEndian(root[52..], 2); BinaryPrimitives.WriteInt64LittleEndian(root[56..], (_count + 7) / 8);
        root[64] = 0x82; BinaryPrimitives.WriteInt32LittleEndian(root[84..], 5); BinaryPrimitives.WriteInt64LittleEndian(root[88..], 60);
    }

    public int Root => 4;
    static int At(int cluster) => Heap + (cluster - 2) * Cluster;

    void Chain(int[] clusters)
    {
        for (var i = 0; i < clusters.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(Data.AsSpan(FatAt + clusters[i] * 4), i + 1 < clusters.Length ? (uint)clusters[i + 1] : 0xFFFFFFFF);
            Use(clusters[i], true);
        }
    }

    void Use(int cluster, bool on)
    {
        _used[cluster - 2] = on;
        var bit = cluster - 2;
        if (on) Data[At(2) + bit / 8] |= (byte)(1 << bit % 8);
        else Data[At(2) + bit / 8] &= (byte)~(1 << bit % 8);
    }

    public int Folder(int parent, string name)
    {
        var c = _next++;
        Use(c, true);
        _folders[c] = (c, 0);
        Entry(parent, name, c, Cluster, true, 0x10);
        return c;
    }

    public (int Slot, int[] Clusters) File(int parent, string name, byte[] content, int[]? clusters = null, DateTime? time = null)
    {
        var need = (content.Length + Cluster - 1) / Cluster;
        var contiguous = clusters is null;
        if (clusters is null) { clusters = [.. Enumerable.Range(_next, need)]; _next += need; }
        for (var i = 0; i < need; i++) content.AsSpan(i * Cluster, Math.Min(Cluster, content.Length - i * Cluster)).CopyTo(Data.AsSpan(At(clusters[i])));
        if (contiguous) foreach (var c in clusters) Use(c, true);
        else Chain(clusters);
        return (Entry(parent, name, clusters[0], content.Length, contiguous, 0x20, time), clusters);
    }

    int Entry(int folder, string name, int first, long size, bool contiguous, int attributes, DateTime? time = null)
    {
        var (_, slot) = _folders[folder];
        var names = (name.Length + 14) / 15;
        var at = At(folder) + slot * 32;
        _folders[folder] = (folder, slot + 2 + names);
        var set = Data.AsSpan(at, (2 + names) * 32);
        set[0] = 0x85; set[1] = (byte)(1 + names);
        BinaryPrimitives.WriteUInt16LittleEndian(set[4..], (ushort)attributes);
        var t = time ?? new DateTime(2026, 5, 4, 10, 20, 30);
        var stamp = (uint)((t.Year - 1980) << 25 | t.Month << 21 | t.Day << 16 | t.Hour << 11 | t.Minute << 5 | t.Second / 2);
        foreach (var i in new[] { 8, 12, 16 }) BinaryPrimitives.WriteUInt32LittleEndian(set[i..], stamp);
        set[32] = 0xC0; set[33] = (byte)(contiguous ? 3 : 1); set[35] = (byte)name.Length;
        BinaryPrimitives.WriteInt64LittleEndian(set[40..], size);
        BinaryPrimitives.WriteInt32LittleEndian(set[52..], first);
        BinaryPrimitives.WriteInt64LittleEndian(set[56..], size);
        for (var i = 0; i < names; i++)
        {
            set[64 + i * 32] = 0xC1;
            Encoding.Unicode.GetBytes(name.Substring(i * 15, Math.Min(15, name.Length - i * 15))).CopyTo(set[(66 + i * 32)..]);
        }
        ushort sum = 0;
        for (var i = 0; i < set.Length; i++) if (i is not (2 or 3)) sum = (ushort)(((sum & 1) << 15 | sum >> 1) + set[i]);
        BinaryPrimitives.WriteUInt16LittleEndian(set[2..], sum);
        return at;
    }

    public void Delete(int slot, IEnumerable<int> clusters)
    {
        for (var i = 0; i <= Data[slot + 1]; i++) Data[slot + i * 32] &= 0x7F;
        foreach (var c in clusters) Use(c, false);
    }

    public void DeleteFolder(int parent, int cluster)
    {
        for (var at = At(parent); Data[at] != 0; at += 32)
            if (Data[at] == 0x85 && BinaryPrimitives.ReadInt32LittleEndian(Data.AsSpan(at + 52)) == cluster) { Delete(at, [cluster]); return; }
    }

    public void QuickFormat()
    {
        Data.AsSpan(FatAt, Heap - FatAt).Clear();
        Data.AsSpan(At(2), 3 * Cluster).Slice(0, 2 * Cluster).Clear();
        Data.AsSpan(At(4) + 96, Cluster - 96).Clear();
        Chain([2, 3]);
        Chain([4]);
        Chain([5]);
    }
}

/// <summary>Writes small NTFS volumes: file records, runs, compression, and the bookkeeping Windows does on delete.</summary>
sealed partial class NtfsDisk
{
    public const int Cluster = 4096;
    const int Record = 1024, MftCluster = 16, MftClusters = 64;
    public readonly byte[] Data;
    readonly int _base, _clusters;
    int _record = 40, _free = 200;

    public NtfsDisk(int size, int partition = 0)
    {
        Data = new byte[size];
        _base = partition;
        _clusters = (size - partition) / Cluster - 1;
        WriteBoot(partition);
        WriteBoot(partition + (size - partition) / 512 * 512 - 512);
        Put(0, 1, true, false, "$MFT", 5, NonResident(MftClusters * Cluster, [(MftCluster, MftClusters)]));
        Put(1, 1, true, false, "$MFTMirr", 5, NonResident(4096, [(4, 1)]));
        Put(5, 5, true, true, ".", 5, null);
        Put(6, 6, true, false, "$Bitmap", 5, NonResident((_clusters + 7) / 8, [(8, 2)]));
        for (var c = 0; c < 100; c++) Use(c, true);
        Data.AsSpan(RecordAt(0), 4096).CopyTo(Data.AsSpan(_base + 4 * Cluster));
    }

    int RecordAt(int number) => _base + MftCluster * Cluster + number * Record;

    void WriteBoot(int at)
    {
        var b = Data.AsSpan(at, 512);
        b[0] = 0xEB; b[1] = 0x52; b[2] = 0x90;
        "NTFS    "u8.CopyTo(b[3..]);
        BinaryPrimitives.WriteUInt16LittleEndian(b[11..], 512);
        b[13] = Cluster / 512;
        BinaryPrimitives.WriteInt64LittleEndian(b[40..], (Data.Length - _base) / 512 - 1);
        BinaryPrimitives.WriteInt64LittleEndian(b[48..], MftCluster);
        BinaryPrimitives.WriteInt64LittleEndian(b[56..], 4);
        b[64] = 0xF6;
        b[510] = 0x55; b[511] = 0xAA;
    }

    void Use(int cluster, bool on)
    {
        var at = _base + 8 * Cluster + cluster / 8;
        if (on) Data[at] |= (byte)(1 << cluster % 8);
        else Data[at] &= (byte)~(1 << cluster % 8);
    }

    static byte[] Attribute(uint type, byte[] body, bool resident, ushort flags = 0)
    {
        var a = new byte[((resident ? 24 : 0) + body.Length + 7) / 8 * 8];
        body.CopyTo(a, resident ? 24 : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(a, type);
        BinaryPrimitives.WriteInt32LittleEndian(a.AsSpan(4), a.Length);
        a[8] = (byte)(resident ? 0 : 1);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(12), flags);
        if (!resident) return a;
        BinaryPrimitives.WriteInt32LittleEndian(a.AsSpan(16), body.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(20), 24);
        return a;
    }

    static byte[] NonResident(long size, (int Lcn, int Count)[] runs, long startVcn = 0, int unitShift = 0)
    {
        var list = new List<byte>();
        var last = 0;
        long clusters = 0;
        foreach (var (lcn, count) in runs)
        {
            clusters += count;
            if (lcn < 0) { list.Add(0x02); list.AddRange(BitConverter.GetBytes((ushort)count)); continue; }
            list.Add(0x42);
            list.AddRange(BitConverter.GetBytes((ushort)count));
            list.AddRange(BitConverter.GetBytes(lcn - last));
            last = lcn;
        }
        list.Add(0);
        var body = new byte[64 + list.Count];
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(16), startVcn);
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(24), startVcn + clusters - 1);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(32), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(34), (ushort)unitShift);
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(40), clusters * Cluster);
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(48), size);
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(56), size);
        list.CopyTo(0, body, 64, list.Count);
        return Attribute(0x80, body, false, (ushort)(unitShift > 0 ? 1 : 0));
    }

    void Put(int number, ushort sequence, bool live, bool folder, string? name, int parent, byte[]? data, int owner = 0, bool list = false)
    {
        var r = Data.AsSpan(RecordAt(number), Record);
        r.Clear();
        "FILE"u8.CopyTo(r);
        BinaryPrimitives.WriteUInt16LittleEndian(r[4..], 48);
        BinaryPrimitives.WriteUInt16LittleEndian(r[6..], 3);
        BinaryPrimitives.WriteUInt16LittleEndian(r[16..], sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(r[20..], 56);
        BinaryPrimitives.WriteUInt16LittleEndian(r[22..], (ushort)((live ? 1 : 0) | (folder ? 2 : 0)));
        BinaryPrimitives.WriteInt32LittleEndian(r[28..], Record);
        BinaryPrimitives.WriteInt64LittleEndian(r[32..], owner == 0 ? 0 : (uint)owner | 1L << 48);
        BinaryPrimitives.WriteInt32LittleEndian(r[44..], number);
        var at = 56;
        void Add(byte[] a, Span<byte> target) { a.CopyTo(target[at..]); at += a.Length; }
        if (name is not null)
        {
            var standard = new byte[48];
            var time = new DateTime(2026, 3, 2, 12, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
            for (var i = 0; i < 4; i++) BinaryPrimitives.WriteInt64LittleEndian(standard.AsSpan(i * 8), time);
            Add(Attribute(0x10, standard, true), r);
            if (list) Add(Attribute(0x20, new byte[32], true), r);
            var file = new byte[66 + name.Length * 2];
            BinaryPrimitives.WriteInt64LittleEndian(file, (uint)parent | (parent == 5 ? 5L : 1L) << 48);
            file[64] = (byte)name.Length; file[65] = 1;
            Encoding.Unicode.GetBytes(name).CopyTo(file, 66);
            Add(Attribute(0x30, file, true), r);
        }
        if (data is not null) Add(data, r);
        BinaryPrimitives.WriteUInt32LittleEndian(r[at..], 0xFFFFFFFF);
        BinaryPrimitives.WriteInt32LittleEndian(r[24..], at + 8);
        r[48] = 7;
        for (var i = 1; i <= 2; i++) { r.Slice(i * 512 - 2, 2).CopyTo(r[(48 + i * 2)..]); r[i * 512 - 2] = 7; r[i * 512 - 1] = 0; }
    }

    public int Folder(int parent, string name)
    {
        Put(_record, 1, true, true, name, parent, null);
        return _record++;
    }

    public int Small(int parent, string name, byte[] content)
    {
        Put(_record, 1, true, false, name, parent, Attribute(0x80, content, true));
        return _record++;
    }

    public (int Number, (int Lcn, int Count)[] Runs) File(int parent, string name, byte[] content, int pieces = 1, bool split = false)
    {
        var need = (content.Length + Cluster - 1) / Cluster;
        var runs = new List<(int, int)>();
        for (var i = 0; i < pieces; i++)
        {
            var count = i == pieces - 1 ? need - need / pieces * i : need / pieces;
            runs.Add((_free, count));
            _free += count + 3;
        }
        Write(content, runs);
        var number = _record++;
        if (!split) Put(number, 1, true, false, name, parent, NonResident(content.Length, [.. runs]));
        else
        {
            var half = runs.Count / 2;
            Put(number, 1, true, false, name, parent, NonResident(content.Length, [.. runs[..half]]), list: true);
            Put(_record++, 1, true, false, null, 0, NonResident(0, [.. runs[half..]], runs[..half].Sum(r => r.Item2)), owner: number);
        }
        return (number, [.. runs]);
    }

    void Write(byte[] content, List<(int Lcn, int Count)> runs)
    {
        var done = 0;
        foreach (var (lcn, count) in runs)
        {
            for (var i = 0; i < count; i++) Use(lcn + i, true);
            var n = Math.Min(count * Cluster, content.Length - done);
            if (n > 0) content.AsSpan(done, n).CopyTo(Data.AsSpan(_base + lcn * Cluster));
            done += count * Cluster;
        }
    }

    [LibraryImport("ntdll")] private static partial int RtlGetCompressionWorkSpaceSize(ushort format, out uint size, out uint fragment);
    [LibraryImport("ntdll")] private static partial int RtlCompressBuffer(ushort format, byte[] input, int size, byte[] output, int outputSize, int chunk, out int final, byte[] workspace);

    public static byte[]? Pack(byte[] unit)
    {
        RtlGetCompressionWorkSpaceSize(2, out var size, out _);
        var output = new byte[unit.Length + 4096];
        return RtlCompressBuffer(2, unit, unit.Length, output, output.Length, 4096, out var final, new byte[size]) == 0 ? output[..final] : null;
    }

    public (int Number, (int Lcn, int Count)[] Runs) Compressed(int parent, string name, byte[] content)
    {
        const int unit = 16 * Cluster;
        var runs = new List<(int, int)>();
        for (var at = 0; at < content.Length; at += unit)
        {
            var plain = new byte[unit];
            content.AsSpan(at, Math.Min(unit, content.Length - at)).CopyTo(plain);
            if (plain.All(b => b == 0)) { runs.Add((-1, 16)); continue; }
            var packed = Pack(plain);
            var count = packed is null || packed.Length > unit - Cluster ? 16 : (packed.Length + Cluster - 1) / Cluster;
            Write(count == 16 ? plain : packed!, [(_free, count)]);
            runs.Add((_free, count));
            if (count < 16) runs.Add((-1, 16 - count));
            _free += count + 1;
        }
        Put(_record, 1, true, false, name, parent, NonResident(content.Length, [.. runs], 0, 4));
        return (_record++, [.. runs.Where(r => r.Item1 >= 0)]);
    }

    public void Delete(int number, (int Lcn, int Count)[]? runs = null)
    {
        var r = Data.AsSpan(RecordAt(number), Record);
        r[22] &= 0xFE;
        var sequence = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(r[16..]) + 1);
        BinaryPrimitives.WriteUInt16LittleEndian(r[16..], sequence);
        foreach (var (lcn, count) in runs ?? [])
            for (var i = 0; i < count; i++) Use(lcn + i, false);
    }

    public void Overwrite(int lcn, byte[] content) => Write(content, [(lcn, (content.Length + Cluster - 1) / Cluster)]);
}
