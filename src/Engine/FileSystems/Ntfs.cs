using System.Buffers.Binary;
using System.Collections;
using SciRescue.Engine.IO;

namespace SciRescue.Engine.FileSystems;

sealed class Ntfs : FileSystem
{
    readonly int _cluster;
    readonly int _record;
    readonly long _mft;
    readonly long _mirror;
    readonly long _clusters;

    Ntfs(Source src, long offset, long length, int cluster, int record, long mft, long mirror, long clusters) : base(src, offset, length)
    {
        _cluster = cluster;
        _record = record;
        _mft = mft;
        _mirror = mirror;
        _clusters = clusters;
    }

    public override string Name => "NTFS";
    public override int ClusterSize => _cluster;
    protected override long HeapStart => Offset;
    protected override long ClusterCount => _clusters;
    public List<Extent> MftExtents { get; } = [];
    public int RecordSize => _record;

    public static Ntfs? Open(Source src, long offset, long length, ReadOnlySpan<byte> b)
    {
        int sector = BinaryPrimitives.ReadUInt16LittleEndian(b[11..]);
        int perCluster = b[13] <= 128 ? b[13] : 1 << 256 - b[13];
        if (sector is not (512 or 1024 or 2048 or 4096) || perCluster == 0) return null;
        var cluster = sector * perCluster;
        var record = (sbyte)b[64] is var r && r < 0 ? 1 << -r : r * cluster;
        if (record is < 512 or > 65536) return null;
        var total = BinaryPrimitives.ReadInt64LittleEndian(b[40..]);
        long mft = BinaryPrimitives.ReadInt64LittleEndian(b[48..]), mirror = BinaryPrimitives.ReadInt64LittleEndian(b[56..]);
        if (total <= 0 || total * sector > length + (1 << 20) || mft <= 0 || mft * cluster > length) return null;
        return new Ntfs(src, offset, length, cluster, record, offset + mft * cluster, offset + mirror * cluster, total / perCluster);
    }

    public override bool IsPlausible() => new[] { _mft, _mirror }.Any(at => Src.ReadBytes(at, 4).AsSpan().SequenceEqual("FILE"u8));

    public override void Scan(ScanContext ctx)
    {
        var table = NtfsRecord.Parse(Src.ReadBytes(_mft, _record), 0);
        if (table is not { Runs.Count: > 0 }) table = NtfsRecord.Parse(Src.ReadBytes(_mirror, _record), 0);
        if (table is not { Runs.Count: > 0 }) return;

        MftExtents.AddRange(table.ToExtents(Offset, _cluster));
        var tree = new NtfsTree(Offset, _cluster);
        if (table.HasAttributeList) CompleteTable(tree);
        LoadBitmap();

        long number = 0, total = MftExtents.Sum(e => e.Length) / _record;
        var buffer = new byte[1 << 20];
        foreach (var e in MftExtents.ToArray())
            for (long at = 0; at < e.Length; at += buffer.Length)
            {
                if (ctx.Stopped()) return;
                var part = buffer.AsSpan(0, (int)Math.Min(buffer.Length, e.Length - at));
                if (e.Offset < 0) part.Clear();
                else Src.Read(e.Offset + at, part);
                for (var i = 0; i + _record <= part.Length; i += _record, number++)
                    if (NtfsRecord.Parse(part.Slice(i, _record), number) is { } r) tree.Add(r);
                ctx.Progress((double)number / total);
            }

        var lost = new List<FoundFile>();
        var liveFiles = new HashSet<(long, long)>();
        foreach (var (f, live) in tree.Files())
        {
            if (!live) { lost.Add(f); continue; }
            if (f.FirstOffset >= 0) liveFiles.Add((f.FirstOffset, f.Size));
            ctx.Emit(f);
        }
        var unique = WithoutEchoes(lost, liveFiles);
        Judge(unique);
        foreach (var f in unique) ctx.Emit(f);
    }

    void CompleteTable(NtfsTree scratch)
    {
        var known = MftExtents.Sum(e => e.Length);
        var pieces = new List<Run>(NtfsRecord.Parse(Src.ReadBytes(_mft, _record), 0)!.Runs);
        for (long at = 0; at < Math.Min(known, 4 << 20); at += _record)
            if (NtfsRecord.Parse(Src.ReadBytes(MftExtents[0].Offset + at, _record)) is { InUse: true, Base: 0, Number: > 0, HasData: true, Name: null } part && part.Runs.Count > 0 && part.Runs[0].Vcn > 0)
                pieces.AddRange(part.Runs);
        MftExtents.Clear();
        long vcn = 0;
        foreach (var run in pieces.OrderBy(r => r.Vcn).DistinctBy(r => r.Vcn))
        {
            if (run.Vcn != vcn) break;
            MftExtents.Add(new Extent(run.Lcn < 0 ? -1 : Offset + run.Lcn * _cluster, run.Count * _cluster));
            vcn += run.Count;
        }
    }

    void LoadBitmap()
    {
        if (MftExtents.Count == 0 || NtfsRecord.Parse(Src.ReadBytes(MftExtents[0].Offset + 6L * _record, _record), 6) is not { Runs.Count: > 0 } r) return;
        var bits = new byte[Math.Min((_clusters + 7) / 8, Array.MaxLength)];
        long at = 0;
        foreach (var e in r.ToExtents(Offset, _cluster))
        {
            for (long done = 0; done < e.Length && at < bits.Length; done += 1 << 20)
            {
                var part = bits.AsSpan((int)at, (int)Math.Min(Math.Min(1 << 20, e.Length - done), bits.Length - at));
                if (e.Offset >= 0) Src.Read(e.Offset + done, part);
                at += part.Length;
            }
        }
        Live = new BitArray(bits);
    }
}

sealed class NtfsTree(long volume, int cluster)
{
    readonly Dictionary<(long, ushort), Folder> _folders = new() { [(5, 5)] = new Folder("", null) };
    readonly List<NtfsRecord> _files = [];
    readonly Dictionary<long, NtfsRecord> _split = [];
    readonly List<NtfsRecord> _pieces = [];

    public int Count => _files.Count;

    public void Add(NtfsRecord r)
    {
        if (r.Base != 0) { if (r.HasData) _pieces.Add(r); return; }
        if (r.Name is null) return;
        if (r.IsFolder)
        {
            if (r.Number == 5) return;
            var folder = FolderOf(r.Number, r.KnownAs);
            folder.Name = r.Name;
            var parent = FolderOf(r.Parent, r.ParentSequence);
            if (!Contains(parent, folder)) folder.Parent = parent;
            return;
        }
        if (r.Number < 24 && r.Name.StartsWith('$')) return;
        if (r.HasAttributeList) _split[r.Number] = r;
        if (r.HasData || r.HasAttributeList) _files.Add(r);
    }

    static bool Contains(Folder start, Folder target)
    {
        var guard = 0;
        for (var f = start; f is not null && guard++ < 256; f = f.Parent)
            if (f == target) return true;
        return false;
    }

    Folder FolderOf(long number, ushort sequence)
    {
        if (!_folders.TryGetValue((number, sequence), out var f)) f = _folders[(number, sequence)] = new Folder($"Lost folder {number}", null);
        return f;
    }

    public IEnumerable<(FoundFile File, bool Live)> Files()
    {
        foreach (var p in _pieces)
        {
            if (!_split.TryGetValue(p.Base, out var owner)) continue;
            if (p.Size > owner.Size) (owner.Size, owner.Initialized, owner.Flags, owner.CompressionShift) = (p.Size, p.Initialized, p.Flags, p.CompressionShift);
            owner.Runs.AddRange(p.Runs);
            owner.Inline ??= p.Inline;
        }
        foreach (var r in _files)
        {
            if (r.Size <= 0) continue;
            var ext = FileTypes.ExtOf(r.Name!);
            var f = new FoundFile
            {
                Name = r.Name!, Folder = FolderOf(r.Parent, r.ParentSequence), Ext = ext, Category = FileTypes.Of(ext), Size = r.Size,
                Modified = r.Modified, Created = r.Created, Origin = r.InUse ? Origin.Existing : Origin.Deleted,
                Inline = r.Inline, Extents = r.Inline is null ? r.ToExtents(volume, cluster) : [],
                CompressionUnit = (r.Flags & NtfsRecord.Compressed) != 0 && r.CompressionShift > 0 ? cluster << r.CompressionShift : 0
            };
            if (r.Inline is null && f.Extents.All(e => e.Offset < 0) && !r.InUse) continue;
            if (r.Inline is not null) f.Condition = Condition.Good;
            if ((r.Flags & NtfsRecord.Encrypted) != 0) f.Reason = Reason.Encrypted;
            yield return (f, r.InUse);
        }
    }
}
