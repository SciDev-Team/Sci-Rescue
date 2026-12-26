using System.Buffers.Binary;
using System.Collections;
using System.Runtime.InteropServices;
using System.Text;
using SciRescue.Engine.IO;

namespace SciRescue.Engine.FileSystems;

sealed class ExFat : FileSystem
{
    readonly record struct Entry(bool Live, bool IsFolder, string Name, uint First, long Size, bool Contiguous, DateTime? Modified, DateTime? Created);

    readonly int _clusterSize;
    readonly long _heap;
    readonly uint _count;
    readonly uint _root;
    readonly long _fatOffset;
    readonly HashSet<uint> _visited = [];
    readonly Dictionary<uint, Folder> _folders = [];
    readonly HashSet<(long, long)> _liveFiles = [];
    uint[] _fat = [];

    ExFat(Source src, long offset, long length, int clusterSize, long heap, uint count, uint root, long fatOffset) : base(src, offset, length)
    {
        _clusterSize = clusterSize;
        _heap = heap;
        _count = count;
        _root = root;
        _fatOffset = fatOffset;
        Live = new BitArray((int)count);
    }

    public override string Name => "exFAT";
    public override int ClusterSize => _clusterSize;
    protected override long HeapStart => _heap;
    protected override long ClusterCount => _count;

    public static ExFat? Open(Source src, long offset, long length, ReadOnlySpan<byte> boot)
    {
        int sectorShift = boot[108], clusterShift = boot[109];
        if (sectorShift is < 9 or > 12 || clusterShift > 25 - sectorShift) return null;
        var fat = BinaryPrimitives.ReadUInt32LittleEndian(boot[80..]);
        var heap = BinaryPrimitives.ReadUInt32LittleEndian(boot[88..]);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(boot[92..]);
        var root = BinaryPrimitives.ReadUInt32LittleEndian(boot[96..]);
        var size = 1 << (sectorShift + clusterShift);
        if (heap == 0 || fat == 0 || root < 2 || root > count + 1 || (long)count * size > length + size) return null;
        var fs = new ExFat(src, offset, length, size, offset + ((long)heap << sectorShift), count, root, offset + ((long)fat << sectorShift));
        fs.ReadLabel();
        return fs;
    }

    void ReadLabel()
    {
        var root = Src.ReadBytes(ClusterOffset(_root), Math.Min(_clusterSize, 4096));
        for (var i = 0; i + 32 <= root.Length && root[i] != 0; i += 32)
            if (root[i] == 0x83 && root[i + 1] <= 11)
                Label = Encoding.Unicode.GetString(root, i + 2, root[i + 1] * 2);
    }

    long ClusterOffset(uint cluster) => _heap + (cluster - 2L) * _clusterSize;

    bool Valid(uint cluster) => cluster >= 2 && cluster < _count + 2;

    void LoadFat()
    {
        if (_fat.Length > 0) return;
        _fat = new uint[_count + 2];
        var bytes = MemoryMarshal.AsBytes(_fat.AsSpan());
        for (var at = 0L; at < bytes.Length; at += 1 << 20)
            Src.Read(_fatOffset + at, bytes.Slice((int)at, (int)Math.Min(1 << 20, bytes.Length - at)));
    }

    public override bool IsPlausible() => Src.ReadBytes(ClusterOffset(_root), 32)[0] is 0x83 or 0x81 or 0x82 or 0x03;

    public override void Scan(ScanContext ctx)
    {
        LoadFat();
        var lost = new List<FoundFile>();
        var lostFolders = new Stack<(Entry Entry, Folder Folder)>();
        var live = new Stack<(List<uint> Clusters, Folder Folder)>();
        live.Push((Chain(_root), _folders[_root] = new Folder("", null)));
        _visited.Add(_root);

        while (live.Count > 0 && !ctx.Stopped())
        {
            var (clusters, folder) = live.Pop();
            foreach (var c in clusters) MarkLive(c - 2L);
            foreach (var e in ReadFolder(clusters))
            {
                if (!e.Live)
                {
                    if (e.IsFolder) lostFolders.Push((e, folder));
                    else AddLost(lost, e, folder);
                    continue;
                }
                if (!Valid(e.First)) continue;
                var own = Clusters(e, out _);
                foreach (var c in own) MarkLive(c - 2L);
                if (e.IsFolder)
                {
                    if (_visited.Add(e.First)) live.Push((own, _folders[e.First] = new Folder(e.Name, folder)));
                    continue;
                }
                var f = Describe(e.Name, folder, e.Size, ToExtents(own.Select(c => c - 2L), e.Size), Origin.Existing, e.Modified, e.Created);
                _liveFiles.Add((f.FirstOffset, f.Size));
                ctx.Emit(f);
            }
        }
        MarkSystemFiles();

        while (lostFolders.Count > 0 && !ctx.Stopped())
        {
            var (e, parent) = lostFolders.Pop();
            if (Valid(e.First) && !IsLive(ClusterOffset(e.First)) && _visited.Add(e.First))
                Walk(Clusters(e, out _), _folders[e.First] = new Folder(e.Name, parent), lost, lostFolders);
        }
        Emit(lost, ctx);
    }

    void Walk(List<uint> clusters, Folder folder, List<FoundFile> lost, Stack<(Entry, Folder)> pending)
    {
        foreach (var e in ReadFolder(clusters))
            if (e.IsFolder) pending.Push((e, folder));
            else AddLost(lost, e, folder);
    }

    void Emit(List<FoundFile> lost, ScanContext ctx)
    {
        var unique = WithoutEchoes(lost, _liveFiles);
        Judge(unique);
        foreach (var f in unique) ctx.Emit(f);
    }

    void AddLost(List<FoundFile> lost, Entry e, Folder folder)
    {
        if (e.Size <= 0 || !Valid(e.First) || e.Size > _count * (long)_clusterSize) return;
        var own = Clusters(e, out var guessed);
        var f = Describe(e.Name, folder, e.Size, ToExtents(own.Select(c => c - 2L), e.Size), Origin.Deleted, e.Modified, e.Created);
        if (guessed) f.Reason = Reason.Guessed;
        lost.Add(f);
    }

    void MarkSystemFiles()
    {
        var root = Src.ReadBytes(ClusterOffset(_root), _clusterSize);
        for (var i = 0; i + 32 <= root.Length && root[i] != 0; i += 32)
        {
            if (root[i] is not (0x81 or 0x82)) continue;
            foreach (var c in Chain(BinaryPrimitives.ReadUInt32LittleEndian(root.AsSpan(i + 20)))) MarkLive(c - 2L);
        }
    }

    List<uint> Chain(uint first)
    {
        var chain = new List<uint>();
        for (var c = first; Valid(c) && chain.Count <= _count; c = _fat[c])
        {
            chain.Add(c);
            if (chain.Count > 1 && c == first) break;
        }
        return chain;
    }

    List<uint> Clusters(Entry e, out bool guessed)
    {
        var need = (int)Math.Min(Math.Max(1, (e.Size + _clusterSize - 1) / _clusterSize), _count);
        guessed = false;
        if (!e.Contiguous)
        {
            var chain = Chain(e.First);
            if (chain.Count >= need) return chain.GetRange(0, need);
            guessed = true;
        }
        var run = new List<uint>(need);
        for (var c = e.First; run.Count < need && Valid(c); c++) run.Add(c);
        return run;
    }

    IEnumerable<Entry> ReadFolder(List<uint> clusters)
    {
        var data = new byte[Math.Min(clusters.Count * (long)_clusterSize, 256 << 20)];
        for (var i = 0; i < data.Length / _clusterSize; i++) Src.Read(ClusterOffset(clusters[i]), data.AsSpan(i * _clusterSize, _clusterSize));
        return Parse(data);
    }

    static IEnumerable<Entry> Parse(byte[] data)
    {
        for (var i = 0; i + 96 <= data.Length;)
        {
            if (data[i] is 0x85 or 0x05 && ParseSet(data.AsSpan(i)) is { } set)
            {
                yield return set.Entry;
                i += set.Size;
            }
            else i += 32;
        }
    }

    static (Entry Entry, int Size)? ParseSet(ReadOnlySpan<byte> d)
    {
        var size = (d[1] + 1) * 32;
        if (d[1] is < 2 or > 18 || size > d.Length || (d[32] & 0x7F) != 0x40 || (d[64] & 0x7F) != 0x41 || Checksum(d[..size]) != BinaryPrimitives.ReadUInt16LittleEndian(d[2..])) return null;
        var stream = d.Slice(32, 32);
        int letters = stream[3];
        var name = new StringBuilder(letters);
        for (var i = 64; i < size && name.Length < letters; i += 32)
            name.Append(Encoding.Unicode.GetString(d.Slice(i + 2, 30)));
        if (name.Length < letters) return null;
        var attributes = BinaryPrimitives.ReadUInt16LittleEndian(d[4..]);
        return (new Entry(
            d[0] == 0x85, (attributes & 0x10) != 0, name.ToString(0, letters),
            BinaryPrimitives.ReadUInt32LittleEndian(stream[20..]), BinaryPrimitives.ReadInt64LittleEndian(stream[24..]), (stream[1] & 2) != 0,
            Time(BinaryPrimitives.ReadUInt32LittleEndian(d[12..]), d[21], d[23]), Time(BinaryPrimitives.ReadUInt32LittleEndian(d[8..]), d[20], d[22])), size);
    }

    static ushort Checksum(ReadOnlySpan<byte> set)
    {
        ushort sum = 0;
        for (var i = 0; i < set.Length; i++)
        {
            if (i is 2 or 3) continue;
            var b = i % 32 == 0 ? (byte)(set[i] | 0x80) : set[i];
            sum = (ushort)((sum << 15 | sum >> 1) + b);
        }
        return sum;
    }

    static DateTime? Time(uint stamp, byte hundredths, byte zone)
    {
        if (Fat.Time((ushort)(stamp >> 16), (ushort)stamp) is not { } t) return null;
        t = t.AddMilliseconds(Math.Min((byte)199, hundredths) * 10);
        if ((zone & 0x80) == 0) return t;
        var quarters = (sbyte)(zone << 1) >> 1;
        return DateTime.SpecifyKind(t.AddMinutes(-15 * quarters), DateTimeKind.Utc).ToLocalTime();
    }

    public override void Inspect(long offset, ReadOnlySpan<byte> block, ScanContext ctx)
    {
        LoadFat();
        var index = Math.Max(0, (offset - _heap + _clusterSize - 1) / _clusterSize);
        for (; index < _count; index++)
        {
            var at = ToOffset(index) - offset;
            if (at + 96 > block.Length) return;
            if (at < 0 || block[(int)at] is not (0x85 or 0x05) || (block[(int)at + 32] & 0x7F) != 0x40) continue;
            var cluster = (uint)(index + 2);
            if (_visited.Contains(cluster) || Live[(int)index]) continue;
            var data = Src.ReadBytes(ToOffset(index), _clusterSize);
            if (ParseSet(data) is null || !_visited.Add(cluster)) continue;

            var folder = _folders.TryGetValue(cluster, out var known) ? known : _folders[cluster] = new Folder($"Lost folder {cluster}", null);
            var lost = new List<FoundFile>();
            foreach (var e in Parse(data))
            {
                if (!e.IsFolder) { AddLost(lost, e, folder); continue; }
                if (!Valid(e.First)) continue;
                if (_folders.TryGetValue(e.First, out var child)) Adopt(child, e.Name, folder);
                else _folders[e.First] = new Folder(e.Name, folder);
            }
            foreach (var f in lost) f.Origin = Origin.Lost;
            Emit(lost, ctx);
        }
    }

    static void Adopt(Folder child, string name, Folder parent)
    {
        if (child.Parent is not null || !child.Name.StartsWith("Lost folder ")) return;
        for (var p = parent; p is not null; p = p.Parent)
            if (p == child) return;
        child.Name = name;
        child.Parent = parent;
    }
}
