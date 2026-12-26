using System.Buffers.Binary;
using System.Collections;
using System.Text;
using SciRescue.Engine.IO;

namespace SciRescue.Engine.FileSystems;

sealed class Fat : FileSystem
{
    readonly record struct Entry(bool Live, bool IsFolder, string Name, uint First, bool HighWordLost, long Size, DateTime? Modified, DateTime? Created);

    readonly int _bits;
    readonly int _clusterSize;
    readonly long _heap;
    readonly uint _count;
    readonly uint _root;
    readonly long _rootOffset;
    readonly int _rootBytes;
    readonly long _fatOffset;
    readonly long _fatBytes;
    readonly HashSet<uint> _visited = [];
    readonly Dictionary<uint, Folder> _folders = [];
    readonly HashSet<(long, long)> _liveFiles = [];
    uint[] _fat = [];

    Fat(Source src, long offset, long length, int bits, int clusterSize, long heap, uint count, uint root, long rootOffset, int rootBytes, long fatOffset, long fatBytes)
        : base(src, offset, length)
    {
        _bits = bits;
        _clusterSize = clusterSize;
        _heap = heap;
        _count = count;
        _root = root;
        _rootOffset = rootOffset;
        _rootBytes = rootBytes;
        _fatOffset = fatOffset;
        _fatBytes = fatBytes;
        Live = new BitArray((int)count);
    }

    public override string Name => $"FAT{_bits}";
    public override int ClusterSize => _clusterSize;
    protected override long HeapStart => _heap;
    protected override long ClusterCount => _count;

    public static Fat? Open(Source src, long offset, long length, ReadOnlySpan<byte> b)
    {
        int sector = BinaryPrimitives.ReadUInt16LittleEndian(b[11..]), perCluster = b[13], fats = b[16];
        int reserved = BinaryPrimitives.ReadUInt16LittleEndian(b[14..]), rootEntries = BinaryPrimitives.ReadUInt16LittleEndian(b[17..]);
        if (sector is not (512 or 1024 or 2048 or 4096) || perCluster == 0 || (perCluster & perCluster - 1) != 0 || fats is 0 or > 4 || reserved == 0) return null;
        long total = BinaryPrimitives.ReadUInt16LittleEndian(b[19..]);
        if (total == 0) total = BinaryPrimitives.ReadUInt32LittleEndian(b[32..]);
        long fatSectors = BinaryPrimitives.ReadUInt16LittleEndian(b[22..]);
        if (fatSectors == 0) fatSectors = BinaryPrimitives.ReadUInt32LittleEndian(b[36..]);
        var rootSectors = (rootEntries * 32 + sector - 1) / sector;
        var data = reserved + fats * fatSectors + rootSectors;
        if (fatSectors == 0 || total <= data || total * sector > length + 1024 * 1024) return null;
        var count = (total - data) / perCluster;
        var bits = count < 4085 ? 12 : count < 65525 ? 16 : 32;
        if (bits == 32 != (rootEntries == 0)) return null;
        var label = Encoding.ASCII.GetString(b.Slice(bits == 32 ? 71 : 43, 11)).Trim();
        var root = bits == 32 ? BinaryPrimitives.ReadUInt32LittleEndian(b[44..]) : 0;
        return new Fat(src, offset, length, bits, perCluster * sector, offset + data * sector, (uint)count, root,
            offset + (reserved + fats * fatSectors) * sector, rootEntries * 32, offset + (long)reserved * sector, fatSectors * sector)
        { Label = label == "NO NAME" ? "" : label };
    }

    long ClusterOffset(uint cluster) => _heap + (cluster - 2L) * _clusterSize;

    bool Valid(uint cluster) => cluster >= 2 && cluster < _count + 2;

    void LoadFat()
    {
        if (_fat.Length > 0) return;
        var raw = new byte[Math.Min(_fatBytes, (_count + 2L) * _bits / 8 + 4)];
        for (var at = 0; at < raw.Length; at += 1 << 20) Src.Read(_fatOffset + at, raw.AsSpan(at, Math.Min(1 << 20, raw.Length - at)));
        _fat = new uint[_count + 2];
        for (var i = 0; i < _fat.Length; i++)
        {
            var at = (int)((long)i * _bits / 8);
            if (at + 4 > raw.Length) break;
            _fat[i] = _bits switch
            {
                32 => BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at)) & 0x0FFFFFFF,
                16 => BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(at)),
                _ => (uint)(BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(at)) >> (i % 2 * 4) & 0xFFF)
            };
        }
    }

    public override bool IsPlausible()
    {
        var head = Src.ReadBytes(_fatOffset, 4);
        return head[0] >= 0xF0 && head[1] == 0xFF && (_bits == 12 || head[2] == 0xFF || _bits == 16);
    }

    public override void Scan(ScanContext ctx)
    {
        LoadFat();
        var lost = new List<(Entry Entry, Folder Folder)>();
        var lostFolders = new Stack<(Entry Entry, Folder Folder)>();
        var live = new Stack<(byte[] Data, Folder Folder)>();
        var top = new Folder("", null);
        if (_bits == 32)
        {
            _visited.Add(_root);
            _folders[_root] = top;
            live.Push((ReadClusters(Own(_root)), top));
        }
        else live.Push((Src.ReadBytes(_rootOffset, _rootBytes), top));

        while (live.Count > 0 && !ctx.Stopped())
        {
            var (data, folder) = live.Pop();
            foreach (var e in Parse(data))
            {
                if (!e.Live)
                {
                    if (e.IsFolder) lostFolders.Push((e, folder));
                    else lost.Add((e, folder));
                    continue;
                }
                if (!Valid(e.First)) continue;
                var own = Own(e.First);
                if (e.IsFolder)
                {
                    if (_visited.Add(e.First)) live.Push((ReadClusters(own), _folders[e.First] = new Folder(e.Name, folder)));
                    continue;
                }
                var f = Describe(e.Name, folder, e.Size, ToExtents(own.Select(c => c - 2L), e.Size), Origin.Existing, e.Modified, e.Created);
                _liveFiles.Add((f.FirstOffset, f.Size));
                ctx.Emit(f);
            }
        }

        while (lostFolders.Count > 0 && !ctx.Stopped())
        {
            var (e, parent) = lostFolders.Pop();
            if (FindFolder(e) is not { } first || !_visited.Add(first)) continue;
            var folder = _folders[first] = new Folder(e.Name, parent);
            foreach (var child in Parse(ReadClusters(FreeRun(first, FolderClusters(first)))))
                if (child.IsFolder) lostFolders.Push((child, folder));
                else lost.Add((child, folder));
        }
        Emit(lost, Origin.Deleted, ctx);
    }

    void Emit(List<(Entry Entry, Folder Folder)> entries, Origin origin, ScanContext ctx)
    {
        var files = new List<FoundFile>();
        foreach (var (e, folder) in entries)
        {
            if (e.Size <= 0 || e.Size > _count * (long)_clusterSize) continue;
            var first = Resolve(e);
            if (!Valid(first)) continue;
            var need = (int)((e.Size + _clusterSize - 1) / _clusterSize);
            var f = Describe(e.Name, folder, e.Size, ToExtents(Clusters(first, need).Select(c => c - 2L), e.Size), origin, e.Modified, e.Created);
            if (f.Extents.Length > 1) f.Reason = Reason.Guessed;
            files.Add(f);
        }
        var unique = WithoutEchoes(files, _liveFiles);
        Judge(unique);
        foreach (var f in unique) ctx.Emit(f);
    }

    /// <summary>Windows clears the upper half of the start cluster when it deletes from FAT32, so the header has to say which one it was.</summary>
    uint Resolve(Entry e)
    {
        if (!e.HighWordLost || _count < 65536) return e.First;
        var ext = FileTypes.ExtOf(e.Name);
        if (!Carving.Signatures.Knows(ext)) return e.First;
        Span<byte> head = stackalloc byte[512];
        for (var c = e.First; c < _count + 2; c += 65536)
        {
            if (!Valid(c) || _fat[c] != 0) continue;
            Src.Read(ClusterOffset(c), head);
            if (Carving.Signatures.Matches(ext, head) == true) return c;
        }
        return e.First;
    }

    uint? FindFolder(Entry e)
    {
        Span<byte> head = stackalloc byte[64];
        for (var c = e.First; c < _count + 2; c += 65536)
        {
            if (Valid(c) && _fat[c] == 0)
            {
                Src.Read(ClusterOffset(c), head);
                if (IsFolderStart(head) && (SelfCluster(head) & 0xFFFF) == (c & 0xFFFF)) return c;
            }
            if (!e.HighWordLost || _bits != 32) break;
        }
        return null;
    }

    int FolderClusters(uint first)
    {
        var n = 1;
        Span<byte> entry = stackalloc byte[32];
        while (n < 256 && Valid(first + (uint)n) && _fat[first + n] == 0)
        {
            Src.Read(ClusterOffset(first + (uint)n) - 32, entry);
            if (entry[0] == 0 || !Plausible(entry)) break;
            Src.Read(ClusterOffset(first + (uint)n), entry);
            if (entry[0] is 0 or (byte)'.' || !Plausible(entry)) break;
            n++;
        }
        return n;
    }

    static bool Plausible(ReadOnlySpan<byte> e) => e[11] == 0x0F ? e[12] == 0 && e[26] == 0 && e[27] == 0 : (e[11] & 0xC0) == 0 && e[0] != 0 && e[1..11].IndexOfAnyInRange((byte)0, (byte)0x1F) < 0;

    static bool IsFolderStart(ReadOnlySpan<byte> d) => d[..11].SequenceEqual(".          "u8) && (d[11] & 0x10) != 0 && d.Slice(32, 11).SequenceEqual("..         "u8);

    static uint SelfCluster(ReadOnlySpan<byte> entry) => (uint)(BinaryPrimitives.ReadUInt16LittleEndian(entry[20..]) << 16 | BinaryPrimitives.ReadUInt16LittleEndian(entry[26..]));

    List<uint> Own(uint first)
    {
        var chain = Chain(first);
        foreach (var c in chain) MarkLive(c - 2L);
        return chain;
    }

    List<uint> Clusters(uint first, int need)
    {
        if (_fat[first] == 0) return FreeRun(first, need);
        var chain = Chain(first);
        return chain.Count >= need ? chain.GetRange(0, need) : FreeRun(first, need);
    }

    List<uint> FreeRun(uint first, int need)
    {
        var run = new List<uint>(need) { first };
        for (var c = first + 1; run.Count < need && Valid(c); c++)
            if (_fat[c] == 0) run.Add(c);
        return run;
    }

    List<uint> Chain(uint first)
    {
        var chain = new List<uint>();
        for (var c = first; Valid(c) && chain.Count <= _count; c = _fat[c]) chain.Add(c);
        return chain;
    }

    byte[] ReadClusters(List<uint> clusters)
    {
        var data = new byte[Math.Min(clusters.Count, (64 << 20) / _clusterSize) * _clusterSize];
        for (var i = 0; i < data.Length / _clusterSize; i++) Src.Read(ClusterOffset(clusters[i]), data.AsSpan(i * _clusterSize, _clusterSize));
        return data;
    }

    IEnumerable<Entry> Parse(byte[] data)
    {
        var parts = new List<(string Text, byte Checksum)>();
        for (var i = 0; i + 32 <= data.Length && data[i] != 0; i += 32)
        {
            if (data[i + 11] == 0x0F)
            {
                parts.Add((LongPart(data.AsSpan(i, 32)), data[i + 13]));
                continue;
            }
            var e = ParseShort(data.AsSpan(i, 32), parts);
            parts.Clear();
            if (e is { } ok) yield return ok;
        }
    }

    Entry? ParseShort(ReadOnlySpan<byte> d, List<(string Text, byte Checksum)> parts)
    {
        if (d[0] == '.' || (d[11] & 0x08) != 0 || !Plausible(d)) return null;
        var live = d[0] != 0xE5;
        var name = LongName(parts);
        if (name is null || live && parts[^1].Checksum != ShortChecksum(d)) name = ShortName(d, live);
        uint low = BinaryPrimitives.ReadUInt16LittleEndian(d[26..]), high = _bits == 32 ? BinaryPrimitives.ReadUInt16LittleEndian(d[20..]) : 0u;
        return new Entry(live, (d[11] & 0x10) != 0, name, high << 16 | low, !live && high == 0, BinaryPrimitives.ReadUInt32LittleEndian(d[28..]),
            Time(BinaryPrimitives.ReadUInt16LittleEndian(d[24..]), BinaryPrimitives.ReadUInt16LittleEndian(d[22..])),
            Time(BinaryPrimitives.ReadUInt16LittleEndian(d[16..]), BinaryPrimitives.ReadUInt16LittleEndian(d[14..])));
    }

    static string LongPart(ReadOnlySpan<byte> d)
    {
        Span<byte> raw = stackalloc byte[26];
        d.Slice(1, 10).CopyTo(raw);
        d.Slice(14, 12).CopyTo(raw[10..]);
        d.Slice(28, 4).CopyTo(raw[22..]);
        var text = Encoding.Unicode.GetString(raw);
        var end = text.IndexOf('\0');
        return end < 0 ? text : text[..end];
    }

    static string? LongName(List<(string Text, byte Checksum)> parts)
    {
        if (parts.Count == 0) return null;
        var sum = parts[^1].Checksum;
        var name = string.Concat(Enumerable.Reverse(parts).TakeWhile(p => p.Checksum == sum).Select(p => p.Text));
        return name.Length is > 0 and <= 255 ? name : null;
    }

    static string ShortName(ReadOnlySpan<byte> d, bool live)
    {
        var raw = d[..11].ToArray();
        if (!live) raw[0] = (byte)'_';
        else if (raw[0] == 0x05) raw[0] = 0xE5;
        var stem = Encoding.Latin1.GetString(raw, 0, 8).TrimEnd();
        var ext = Encoding.Latin1.GetString(raw, 8, 3).TrimEnd();
        if ((d[12] & 0x08) != 0) stem = stem.ToLowerInvariant();
        if ((d[12] & 0x10) != 0) ext = ext.ToLowerInvariant();
        if (!live) stem = FirstLetter(stem, (d[11] & 0x10) != 0) + stem[1..];
        return ext.Length > 0 ? $"{stem}.{ext}" : stem;
    }

    static readonly (string Tail, char First)[] CameraNames =
        [("MG_", 'I'), ("SC0", 'D'), ("SC1", 'D'), ("SCN", 'D'), ("SCF", 'D'), ("VI_", 'M'), ("OPR", 'G'), ("H01", 'G'), ("JI_", 'D'), ("CIM", 'D')];

    /// <summary>Deleting from FAT wipes the first letter of a short name. Cameras name files by fixed patterns, so theirs can be put back.</summary>
    internal static char FirstLetter(string stem, bool folder)
    {
        var rest = stem[1..];
        if (folder && rest == "CIM") return 'D';
        if (folder && rest.Length == 7 && char.IsAsciiDigit(rest[0]) && char.IsAsciiDigit(rest[1]) && !char.IsAsciiDigit(rest[2])) return '1';
        if (folder || rest.Length != 7 || !rest[^3..].All(char.IsAsciiDigit)) return '_';
        foreach (var (known, first) in CameraNames)
            if (rest.StartsWith(known, StringComparison.OrdinalIgnoreCase)) return first;
        return '_';
    }

    static byte ShortChecksum(ReadOnlySpan<byte> d)
    {
        byte sum = 0;
        foreach (var b in d[..11]) sum = (byte)((sum << 7 | sum >> 1) + b);
        return sum;
    }

    internal static DateTime? Time(ushort date, ushort time)
    {
        int year = 1980 + (date >> 9), month = date >> 5 & 15, day = date & 31, hour = time >> 11, minute = time >> 5 & 63, second = (time & 31) * 2;
        if (month is 0 or > 12 || day == 0 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59) return null;
        return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local);
    }

    public override void Inspect(long offset, ReadOnlySpan<byte> block, ScanContext ctx)
    {
        LoadFat();
        var index = Math.Max(0, (offset - _heap + _clusterSize - 1) / _clusterSize);
        for (; index < _count; index++)
        {
            var at = ToOffset(index) - offset;
            if (at + 64 > block.Length) return;
            if (at < 0 || block[(int)at] != '.' || !IsFolderStart(block[(int)at..])) continue;
            var cluster = (uint)(index + 2);
            var self = SelfCluster(block[(int)at..]);
            if (self != cluster || !_visited.Add(cluster)) continue;

            var parent = SelfCluster(block[((int)at + 32)..]);
            if (!_folders.TryGetValue(cluster, out var folder)) folder = _folders[cluster] = new Folder($"Lost folder {cluster}", _folders.GetValueOrDefault(parent));
            var lost = new List<(Entry, Folder)>();
            foreach (var e in Parse(ReadClusters(Clusters(cluster, FolderClusters(cluster)))))
            {
                if (!e.IsFolder) { lost.Add((e with { HighWordLost = false }, folder)); continue; }
                if (!Valid(e.First)) continue;
                if (_folders.TryGetValue(e.First, out var child)) { if (child.Name.StartsWith("Lost folder ") && child != folder) { child.Name = e.Name; child.Parent ??= folder; } }
                else _folders[e.First] = new Folder(e.Name, folder);
            }
            Emit(lost, Origin.Lost, ctx);
        }
    }
}
