using System.Collections;
using SciRescue.Engine.IO;

namespace SciRescue.Engine.FileSystems;

public sealed record Volume(long Offset, long Length, string FileSystem, string Label);

public sealed class ScanContext
{
    public required Action<FoundFile> Emit;
    public required Func<bool> Stopped;
    public Action<double> Progress = _ => { };
}

abstract class FileSystem(Source source, long offset, long length)
{
    protected readonly Source Src = source;
    public long Offset { get; } = offset;
    public long Length { get; } = length;
    public abstract string Name { get; }
    public string Label { get; protected set; } = "";
    public abstract int ClusterSize { get; }
    protected abstract long HeapStart { get; }
    protected abstract long ClusterCount { get; }

    /// <summary>Clusters that belong to files still reachable on the drive.</summary>
    public BitArray Live { get; protected set; } = new(0);

    public abstract void Scan(ScanContext ctx);

    /// <summary>Tells a real volume from a stray copy of its boot sector.</summary>
    public abstract bool IsPlausible();

    public bool Owns(long offset) => offset >= Offset && offset < Offset + Length;

    public bool IsLive(long offset)
    {
        var c = (offset - HeapStart) / ClusterSize;
        return offset >= HeapStart && c < Live.Length && Live[(int)c];
    }

    protected long ToOffset(long index) => HeapStart + index * ClusterSize;

    protected void MarkLive(long index)
    {
        if (index >= 0 && index < Live.Length) Live[(int)index] = true;
    }

    protected Extent[] ToExtents(IEnumerable<long> clusters, long size)
    {
        var list = new List<Extent>();
        long left = size;
        foreach (var c in clusters)
        {
            if (left <= 0) break;
            var take = Math.Min(left, ClusterSize);
            var at = ToOffset(c);
            if (list.Count > 0 && list[^1].Offset + list[^1].Length == at) list[^1] = list[^1] with { Length = list[^1].Length + take };
            else list.Add(new Extent(at, take));
            left -= take;
        }
        return [.. list];
    }

    /// <summary>Sees every block of the deep scan and picks up directories nothing points to any more.</summary>
    public virtual void Inspect(long offset, ReadOnlySpan<byte> block, ScanContext ctx) { }

    /// <summary>Compares lost files against live data and against each other; the newer owner of a cluster wins.</summary>
    protected void Judge(List<FoundFile> lost)
    {
        var taken = new long[lost.Count];
        var headTaken = new bool[lost.Count];
        var rank = Enumerable.Range(0, lost.Count).OrderByDescending(i => lost[i].Created ?? lost[i].Modified ?? DateTime.MinValue).ToArray();
        var edges = new List<(long At, bool Open, int Rank)>();
        for (var r = 0; r < rank.Length; r++)
            foreach (var e in lost[rank[r]].Extents)
                if (e.Offset >= 0 && e.Length > 0)
                {
                    edges.Add((e.Offset, true, r));
                    edges.Add((e.Offset + e.Length, false, r));
                }
        edges.Sort((a, b) => a.At != b.At ? a.At.CompareTo(b.At) : a.Open.CompareTo(b.Open));

        var active = new SortedSet<int>();
        long last = 0;
        foreach (var (at, open, r) in edges)
        {
            if (at > last && active.Count > 1)
                foreach (var loser in active.Skip(1))
                {
                    taken[rank[loser]] += at - last;
                    if (lost[rank[loser]].FirstOffset == last) headTaken[rank[loser]] = true;
                }
            last = at;
            if (open) active.Add(r);
            else active.Remove(r);
        }

        for (var i = 0; i < lost.Count; i++)
        {
            var f = lost[i];
            long total = 0;
            foreach (var e in f.Extents)
            {
                total += e.Length;
                if (e.Offset < 0) continue;
                for (var at = e.Offset; at < e.Offset + e.Length; at += ClusterSize)
                {
                    if (!IsLive(at)) continue;
                    taken[i] += Math.Min(ClusterSize, e.Offset + e.Length - at);
                    if (at == f.FirstOffset) headTaken[i] = true;
                }
            }
            if (total == 0 || taken[i] == 0) continue;
            f.Damage = Math.Min(1, (float)taken[i] / total);
            f.Reason = f.Damage >= 1 ? Reason.Overwritten : Reason.PartlyOverwritten;
            f.Condition = headTaken[i] || f.Damage > .5f ? Condition.Damaged : Condition.Partial;
        }
    }

    protected static FoundFile Describe(string name, Folder? folder, long size, Extent[] extents, Origin origin, DateTime? modified, DateTime? created)
    {
        var ext = FileTypes.ExtOf(name);
        return new FoundFile
        {
            Name = name, Folder = folder, Ext = ext, Category = FileTypes.Of(ext), Size = size, Extents = extents,
            Origin = origin, Modified = modified, Created = created
        };
    }

    /// <summary>Renames and moves leave dead entries behind that point at the same data; keep one per file.</summary>
    protected static List<FoundFile> WithoutEchoes(List<FoundFile> lost, HashSet<(long, long)> live)
    {
        var seen = new HashSet<(long, long)>(live);
        return lost.OrderByDescending(f => f.Created ?? f.Modified ?? DateTime.MinValue)
            .Where(f => f.Extents.Length == 0 || seen.Add((f.FirstOffset, f.Size))).ToList();
    }
}
