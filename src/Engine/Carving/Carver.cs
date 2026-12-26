using SciRescue.Engine.IO;

namespace SciRescue.Engine.Carving;

/// <summary>Finds files by their content. Works along with the scan, so measuring a file causes no extra reads.</summary>
sealed class Carver(Source view, Func<long, long, bool> isRead, Func<long, bool> alreadyKnown, Action<Probe> found)
{
    readonly SortedSet<(long Need, long Start)> _queue = [];
    readonly Dictionary<long, (Probe Probe, IEnumerator<long> Steps)> _waiting = [];

    /// <summary>Formats that look like a fresh start at every packet. While one is being followed, others of its kind are held back.</summary>
    readonly Dictionary<string, long> _following = new() { ["ts"] = -1, ["mpg"] = -1, ["mp3"] = -1, ["aac"] = -1 };
    long _reach;

    public long[] Pending => [.. _waiting.Keys];

    public void Resume(IEnumerable<long> starts)
    {
        foreach (var at in starts)
            if (at + 512 <= view.Length && Signatures.Detect(view, at, view.ReadBytes(at, 512)) is { } p) Advance(p, p.Begin(), false);
    }

    public void Inspect(long offset, ReadOnlySpan<byte> block)
    {
        _reach = offset + block.Length;
        for (var i = 0; i + 512 <= block.Length; i += 512) Consider(offset + i, block.Slice(i, 512));
        if (_queue.Count == 0) return;
        foreach (var next in _queue.GetViewBetween((offset, 0), (offset + block.Length, long.MaxValue)).ToArray())
        {
            _queue.Remove(next);
            if (!_waiting.Remove(next.Start, out var w)) continue;
            var kind = w.Probe.Ext;
            if (Advance(w.Probe, w.Steps, false) && _following.GetValueOrDefault(kind, -1) == next.Start) Release(w.Probe, kind);
        }
    }

    void Consider(long at, ReadOnlySpan<byte> sector)
    {
        if (Signatures.Detect(view, at, sector) is not { } p || _waiting.ContainsKey(at) || alreadyKnown(at)) return;
        if (_following.TryGetValue(p.Ext, out var leader))
        {
            if (leader >= 0 && leader < at) return;
            _following[p.Ext] = at;
            var kind = p.Ext;
            if (!Advance(p, p.Begin(), false)) return;
            _following[kind] = -1;
            return;
        }
        Advance(p, p.Begin(), false);
    }

    /// <summary>Looks again at the stretch right behind a finished stream, where the next one may already have begun.</summary>
    void Release(Probe p, string kind)
    {
        _following[kind] = -1;
        var from = (p.Start + Math.Max(p.Size, 512) + 511) / 512 * 512;
        for (var at = Math.Max(from, _reach - (8 << 20)); at + 512 <= _reach && _following[kind] < 0; at += 512) Consider(at, view.ReadBytes(at, 512));
    }

    public void Flush()
    {
        foreach (var (_, w) in _waiting.OrderBy(w => w.Key).ToArray()) Advance(w.Probe, w.Steps, true);
        _waiting.Clear();
        _queue.Clear();
    }

    bool Advance(Probe p, IEnumerator<long> steps, bool final)
    {
        try
        {
            while (true)
            {
                if (!final && p.Need > 0 && !isRead(p.Start, p.Start + Math.Min(p.Need, p.Limit)))
                {
                    _waiting[p.Start] = (p, steps);
                    _queue.Add((p.Start + Math.Min(p.Need, p.Limit), p.Start));
                    return false;
                }
                if (!steps.MoveNext()) break;
                p.Need = steps.Current;
            }
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException or OutOfMemoryException) { return true; }
        if (p.Size <= 0) return true;
        if (p.Condition == Condition.Good && !isRead(p.Start, p.Start + p.Size)) (p.Condition, p.Reason) = (Condition.Partial, Reason.Unreadable);
        found(p);
        return true;
    }
}
