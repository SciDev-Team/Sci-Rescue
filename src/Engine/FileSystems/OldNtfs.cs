using SciRescue.Engine.IO;

namespace SciRescue.Engine.FileSystems;

/// <summary>Collects NTFS file records left over from a volume that was formatted or lost, and works out where that volume used to start.</summary>
sealed class OldNtfs(Source src)
{
    const int RecordSize = 1024;

    readonly List<(long At, NtfsRecord Record)> _records = [];
    readonly HashSet<long> _seen = [];

    public int Count => _records.Count;

    public void Inspect(long offset, ReadOnlySpan<byte> block, IReadOnlyList<FileSystem> mounted)
    {
        for (var i = 0; i + 512 <= block.Length; i += 512)
        {
            if (block[i] != 'F' || !block.Slice(i, 4).SequenceEqual("FILE"u8)) continue;
            var at = offset + i;
            if (InLiveTable(at, mounted) || !_seen.Add(at)) continue;
            if (NtfsRecord.Parse(src.ReadBytes(at, RecordSize)) is { } r) _records.Add((at, r));
        }
    }

    static bool InLiveTable(long at, IReadOnlyList<FileSystem> mounted)
    {
        foreach (var fs in mounted)
            if (fs is Ntfs n)
                foreach (var e in n.MftExtents)
                    if (at >= e.Offset && at < e.Offset + e.Length) return true;
        return false;
    }

    public List<FoundFile> Resolve(IReadOnlyList<FileSystem> mounted)
    {
        var files = new List<FoundFile>();
        if (_records.Count == 0) return files;
        foreach (var group in Geometries(mounted))
        {
            var tree = new NtfsTree(group.Volume, group.Cluster);
            foreach (var (_, r) in _records) tree.Add(r);
            foreach (var (f, _) in tree.Files())
            {
                f.Origin = Origin.Lost;
                files.Add(f);
            }
            break;
        }
        return files;
    }

    IEnumerable<(long Volume, int Cluster)> Geometries(IReadOnlyList<FileSystem> mounted)
    {
        var cluster = _records.Where(r => r.Record is { Allocated: > 0, Runs.Count: > 0, CompressionShift: 0, HasAttributeList: false })
            .Select(r => r.Record.Allocated / r.Record.Runs.Sum(x => x.Count)).Where(c => c is >= 512 and <= 2 << 20)
            .GroupBy(c => c).OrderByDescending(g => g.Count()).Select(g => (int)g.Key).FirstOrDefault(4096);

        var candidates = new HashSet<long>();
        foreach (var (at, r) in _records)
        {
            if (r.Number > 1 || r.Runs.Count == 0 || r.Name is not ("$MFT" or "$MFTMirr")) continue;
            candidates.Add(at - r.Number * RecordSize - r.Runs[0].Lcn * cluster);
        }
        foreach (var fs in mounted) candidates.Add(fs.Offset);
        foreach (var usual in new[] { 1L << 20, 0, 63 * 512, 64 << 10, 4 << 20 }) candidates.Add(usual);

        return candidates.Where(c => c >= 0 && c % 512 == 0 && c < src.Length)
            .Select(c => (Volume: c, Score: Score(c, cluster))).OrderByDescending(c => c.Score).Select(c => (c.Volume, cluster));
    }

    int Score(long volume, int cluster)
    {
        var score = 0;
        Span<byte> head = stackalloc byte[512];
        foreach (var (_, r) in _records.Where(r => r.Record is { Name: not null, IsFolder: false, Runs.Count: > 0 } && Carving.Signatures.Knows(FileTypes.ExtOf(r.Record.Name))).Take(60))
        {
            var at = volume + r.Runs[0].Lcn * cluster;
            if (r.Runs[0].Lcn < 0 || at + 512 > src.Length) continue;
            src.Read(at, head);
            if (Carving.Signatures.Matches(FileTypes.ExtOf(r.Name!), head) == true) score++;
        }
        return score;
    }
}
