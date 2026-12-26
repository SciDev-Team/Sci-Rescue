namespace SciRescue.Engine.IO;

public enum Coverage : byte { Unread, Read, Skipped, Bad }

public readonly record struct Stretch(long Start, long End, Coverage State)
{
    public long Length => End - Start;
}

/// <summary>Which parts of the drive have been read. Gaps between spans are unread.</summary>
public sealed class ReadMap
{
    readonly Lock _gate = new();
    readonly List<Stretch> _spans = [];
    readonly long[] _totals = new long[4];

    public ReadMap(long length, IEnumerable<Stretch>? spans = null)
    {
        Length = length;
        foreach (var s in spans ?? []) Set(s.Start, s.End, s.State);
    }

    public long Length { get; }

    public long Total(Coverage state)
    {
        lock (_gate) return state == Coverage.Unread ? Length - _totals.Sum() : _totals[(int)state];
    }

    public Stretch[] Snapshot()
    {
        lock (_gate) return [.. _spans];
    }

    public void Set(long start, long end, Coverage state)
    {
        end = Math.Min(end, Length);
        if (start >= end) return;
        lock (_gate)
        {
            var i = FirstEndingAfter(start);
            if (i > 0 && _spans[i - 1].End == start && _spans[i - 1].State == state) i--;
            var j = i;
            Stretch? left = null, right = null;
            while (j < _spans.Count && _spans[j].Start <= end)
            {
                var s = _spans[j];
                if (s.Start == end && s.State != state) break;
                _totals[(int)s.State] -= s.Length;
                if (s.Start < start)
                {
                    if (s.State == state) start = s.Start;
                    else left = s with { End = start };
                }
                if (s.End > end)
                {
                    if (s.State == state) end = s.End;
                    else right = s with { Start = end };
                }
                j++;
            }
            _spans.RemoveRange(i, j - i);
            foreach (var s in new[] { left, state == Coverage.Unread ? null : new Stretch(start, end, state), right })
            {
                if (s is not { } add) continue;
                _spans.Insert(i++, add);
                _totals[(int)add.State] += add.Length;
            }
        }
    }

    public bool IsRead(long start, long end)
    {
        end = Math.Min(end, Length);
        lock (_gate)
        {
            for (var i = FirstEndingAfter(start); start < end; i++)
            {
                if (i >= _spans.Count || _spans[i].Start > start || _spans[i].State != Coverage.Read) return false;
                start = _spans[i].End;
            }
            return true;
        }
    }

    public long CountRead(long start, long end)
    {
        lock (_gate)
        {
            long sum = 0;
            for (var i = FirstEndingAfter(start); i < _spans.Count && _spans[i].Start < end; i++)
                if (_spans[i].State == Coverage.Read)
                    sum += Math.Min(end, _spans[i].End) - Math.Max(start, _spans[i].Start);
            return sum;
        }
    }

    /// <summary>First stretch in [from, to) whose state is one of the wanted ones, trimmed to the window.</summary>
    public Stretch? Next(long from, long to, Coverage wanted)
    {
        to = Math.Min(to, Length);
        lock (_gate)
        {
            for (var i = FirstEndingAfter(from); from < to; i++)
            {
                var s = i < _spans.Count ? _spans[i] : new Stretch(Length, Length, Coverage.Read);
                if (s.Start > from && wanted == Coverage.Unread) return new Stretch(from, Math.Min(s.Start, to), Coverage.Unread);
                if (i >= _spans.Count) return null;
                if (s.State == wanted && s.Start < to) return new Stretch(Math.Max(from, s.Start), Math.Min(s.End, to), wanted);
                from = Math.Max(from, s.End);
            }
            return null;
        }
    }

    int FirstEndingAfter(long offset)
    {
        int lo = 0, hi = _spans.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_spans[mid].End > offset) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }
}
