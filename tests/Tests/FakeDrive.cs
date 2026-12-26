using SciRescue.Engine.IO;
using SciRescue.Engine.Scanning;
using SciRescue.Engine;

namespace SciRescue.Tests;

/// <summary>A drive in memory with bad sectors and spots that make it drop off the bus.</summary>
sealed class FakeDrive(byte[] data, (long Start, long End)[]? broken = null, long[]? fatal = null) : Source
{
    public int Drops, Reads;
    public Dictionary<long, int> TimesRead = [];
    public List<long> Big = [];
    public override long Length => data.Length;

    public override ReadStatus Read(long offset, Span<byte> buffer, ReadOptions options = ReadOptions.None, List<Extent>? bad = null)
    {
        Reads++;
        if (buffer.Length >= 1 << 20) Big.Add(offset);
        for (var b = offset >> 20; b <= offset + buffer.Length - 1 >> 20; b++) TimesRead[b] = TimesRead.GetValueOrDefault(b) + 1;
        buffer.Clear();
        long end = offset + buffer.Length;
        if (fatal?.Any(f => f >= offset && f < end) == true) { Drops++; return ReadStatus.Dropped; }
        var hurt = broken?.Any(b => b.Start < end && b.End > offset) == true;
        if (hurt && options.HasFlag(ReadOptions.WholeOrNothing)) return ReadStatus.Damaged;
        data.AsSpan((int)offset, (int)Math.Min(buffer.Length, data.Length - offset)).CopyTo(buffer);
        foreach (var (s, e) in broken ?? [])
        {
            if (s >= end || e <= offset) continue;
            long from = Math.Max(s, offset), to = Math.Min(e, end);
            buffer[(int)(from - offset)..(int)(to - offset)].Clear();
            bad?.Add(new Extent(from, to - from));
        }
        return hurt ? ReadStatus.Damaged : ReadStatus.Ok;
    }

    public override void Dispose() { }

    public static readonly Category[] All = Enum.GetValues<Category>();

    public static ScanJob Scan(Source drive, ScanMode mode, string? mirror = null, bool freeOnly = false, ReadMap? map = null)
    {
        var target = new ScanTarget("fake", "", "Fake", drive.Length, 512, 0, null, -1);
        var job = new ScanJob(new ScanRequest(target, mode, All, mirror, false, freeOnly), map) { Fake = drive };
        using var ended = new ManualResetEventSlim();
        job.Ended += ended.Set;
        job.Start();
        if (!ended.Wait(TimeSpan.FromMinutes(3))) throw new TimeoutException(job.Status().ToString());
        if (job.Status().Error is { } e) throw new InvalidOperationException(e);
        return job;
    }
}
