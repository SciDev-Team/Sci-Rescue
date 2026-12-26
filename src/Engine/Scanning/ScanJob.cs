using System.Diagnostics;
using SciRescue.Engine.Carving;
using SciRescue.Engine.FileSystems;
using SciRescue.Engine.IO;

namespace SciRescue.Engine.Scanning;

public enum ScanMode { Quick, Deep, Rescue }

public enum Phase { Opening, Tables, Surface, Retry, Finishing, Done, Stopped, Failed }

public sealed record ScanTarget(string Kind, string Path, string Title, long Length, int SectorSize, long Offset, DriveIdentity? Identity, int Disk);

public sealed record ScanRequest(ScanTarget Target, ScanMode Mode, Category[] Categories, string? MirrorPath, bool Gentle, bool FreeSpaceOnly, bool FromEnd = false);

public sealed record ScanStatus(
    Phase Phase, bool Paused, bool Connected, int Drops, long Position, long Done, long Total, double Speed, double? SecondsLeft,
    double TableProgress, long Bad, long Skipped, double Elapsed, string? Error, string[] Volumes);

public sealed class ScanJob : IDisposable
{
    const int Chunk = 4 << 20;
    const int GentleChunk = 1 << 20;
    const long GentleSpeed = 12 << 20;
    const long FirstSkip = 16 << 20;

    readonly CancellationTokenSource _stop = new();
    readonly ManualResetEventSlim _go = new(true);
    readonly Stopwatch _clock = new();
    readonly Queue<(double At, long Done)> _pace = new();
    readonly List<(long At, byte[] Boot)> _boots = [];
    readonly long[] _seeds;
    readonly HashSet<Category> _wanted;
    readonly SortedList<long, long> _containers = [];
    readonly SortedSet<long> _carved = [];
    readonly int[] _numbers = new int[6];
    volatile FileSystem[] _volumes = [];
    Carver? _carver;
    Source? _raw;
    Source? _source;
    CachedSource? _cache;
    MirrorSource? _mirror;
    DeviceSource? _device;
    OldNtfs? _oldNtfs;
    Thread? _thread;
    string? _error;
    long[]? _leftOver;
    volatile bool _disposed;
    long _position, _doneBefore, _planned;
    double _tables, _elapsedBefore;
    volatile Phase _phase = Phase.Opening;

    public ScanJob(ScanRequest request, ReadMap? map = null, double elapsed = 0, long[]? pending = null)
    {
        Request = request;
        Map = map ?? new ReadMap(request.Target.Length);
        Surface = new Surface(request.Target.Length);
        Results.Added += Surface.Paint;
        _wanted = [.. request.Categories];
        _elapsedBefore = elapsed;
        _seeds = pending ?? [];
    }

    internal Source? Fake { get; init; }
    public ScanRequest Request { get; }
    public long[] Pending => _leftOver ?? _carver?.Pending ?? _seeds;
    public double Elapsed => _elapsedBefore + _clock.Elapsed.TotalSeconds;
    public ReadMap Map { get; }
    public Results Results { get; } = new();
    public Surface Surface { get; }
    public bool Running => _phase is not (Phase.Done or Phase.Stopped or Phase.Failed);
    public event Action? Ended;

    /// <summary>What previews and recovery read from.</summary>
    public Source? View { get; private set; }

    /// <summary>What the screen may read. While a failing drive is being copied, that is only the copy.</summary>
    public Source? Preview => _source is null ? null : _mirror is not null && Running ? Analysis : View;

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "scan", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Reopens a finished scan for browsing and recovery, without reading the drive again.</summary>
    public void OpenFinished()
    {
        if (Request.MirrorPath is { } copy && File.Exists(copy)) View = _source = new SavedView(new ImageSource(copy), Map);
        else Open();
        _tables = 1;
        _phase = Phase.Done;
    }

    public void Pause() { _go.Reset(); _clock.Stop(); }
    public void Resume() { _pace.Clear(); _clock.Start(); _go.Set(); }
    public void Stop() { _stop.Cancel(); _go.Set(); }

    public ScanStatus Status()
    {
        var done = Map.Total(Coverage.Read) + Map.Total(Coverage.Bad);
        double speed = 0;
        lock (_pace)
        {
            if (_go.IsSet && _phase is Phase.Surface or Phase.Retry)
            {
                _pace.Enqueue((_clock.Elapsed.TotalSeconds, done));
                while (_pace.Count > 2 && _clock.Elapsed.TotalSeconds - _pace.Peek().At > 12) _pace.Dequeue();
                var (at, before) = _pace.Peek();
                if (_clock.Elapsed.TotalSeconds - at > .5) speed = (done - before) / (_clock.Elapsed.TotalSeconds - at);
            }
        }
        var total = _planned > 0 ? _planned : Map.Length;
        var progress = Math.Max(0, done - _doneBefore);
        double? left = speed > 0 && _phase is Phase.Surface ? Math.Max(0, total - progress) / speed : null;
        return new ScanStatus(_phase, !_go.IsSet, _device?.Connected ?? true, _device?.Drops ?? 0, Volatile.Read(ref _position), progress, total,
            speed, left, _tables, Map.Total(Coverage.Bad), Map.Total(Coverage.Skipped), Elapsed, _error, [.. _volumes.Select(v => v.Label.Length > 0 ? $"{v.Label} ({v.Name})" : v.Name)]);
    }

    void Run()
    {
        _clock.Start();
        try
        {
            Open();
            _phase = Phase.Tables;
            ReadTables();
            _phase = Request.Mode == ScanMode.Quick || ScanSurface() ? Phase.Done : Phase.Stopped;
        }
        catch (OperationCanceledException) { _phase = Phase.Stopped; }
        catch (Exception e)
        {
            _error = e is UnauthorizedAccessException ? "access" : e.Message;
            _phase = Phase.Failed;
        }
        _clock.Stop();
        Results.Touch();
        Ended?.Invoke();
    }

    void Open()
    {
        var target = Request.Target;
        Source raw;
        if (Fake is not null) raw = Fake;
        else if (target.Kind == "image") raw = new ImageSource(target.Path);
        else raw = _device = new DeviceSource(target.Path, target.Identity!, target.SectorSize, _stop.Token);
        if (target.Offset > 0 || target.Length < raw.Length) raw = new WindowSource(raw, target.Offset, target.Length);
        if (Request.MirrorPath is { } copy) raw = _mirror = new MirrorSource(raw, copy, new ReadMap(target.Length, Map.Snapshot().Where(s => s.State == Coverage.Read)));
        _raw = raw;
        _source = _mirror is null ? _cache = new CachedSource(raw) : raw;
        View = _source;
        _oldNtfs = new OldNtfs(Analysis);
    }

    Source? _saved;

    /// <summary>During a rescue, analysis only looks at bytes that are already copied.</summary>
    Source Analysis => _mirror is null ? _source! : _saved ??= new SavedView(_source!, _mirror.Saved);

    ScanContext Context(Action<FoundFile> emit) => new() { Emit = emit, Stopped = () => _stop.IsCancellationRequested, Progress = p => _tables = p };

    void Checkpoint()
    {
        _go.Wait();
        _stop.Token.ThrowIfCancellationRequested();
    }

    void ReadTables()
    {
        _volumes = [.. Partitions.Find(_source!)];
        foreach (var volume in _volumes)
        {
            Checkpoint();
            AddVolume(volume, null);
        }
        _tables = 1;
    }

    void AddVolume(FileSystem volume, Origin? origin)
    {
        var files = new List<FoundFile>();
        try { volume.Scan(Context(files.Add)); }
        catch (Exception e) when (IsNonsense(e)) { }
        _stop.Token.ThrowIfCancellationRequested();
        RecycleBin.Restore(_source!, files);
        if (origin is { } o)
            foreach (var f in files)
            {
                f.Origin = o;
                if (f.FirstOffset >= 0 && _volumes.Any(v => v != volume && v.IsLive(f.FirstOffset))) (f.Condition, f.Reason) = (Condition.Damaged, Reason.Overwritten);
            }
        if (Request.Mode != ScanMode.Rescue) CheckHeads(files, _source!);
        AddAll(files);
    }

    /// <summary>What a parser throws when a damaged volume tells it something impossible.</summary>
    static bool IsNonsense(Exception e) => e is ArgumentException or IndexOutOfRangeException or OverflowException or KeyNotFoundException or InvalidOperationException or OutOfMemoryException;

    void AddAll(List<FoundFile> files)
    {
        foreach (var f in files.OrderBy(f => f.Origin == Origin.Existing)) Add(f);
    }

    void Add(FoundFile f)
    {
        if (!_wanted.Contains(f.Category) || !Fits(f)) return;
        Results.Add(f);
    }

    /// <summary>Turns parts that lie outside the drive into holes, and refuses files that have nothing left.</summary>
    bool Fits(FoundFile f)
    {
        if (f.Inline is not null) return true;
        long real = 0;
        for (var i = 0; i < f.Extents.Length; i++)
        {
            var e = f.Extents[i];
            if (e.Offset == -1) continue;
            if (e.Offset >= 0 && e.Length > 0 && e.Offset <= Map.Length - e.Length) { real += e.Length; continue; }
            f.Extents[i] = new Extent(-1, e.Length);
            (f.Condition, f.Reason) = (Condition.Damaged, Reason.Incomplete);
        }
        return real > 0 && f.Size > 0 && (f.Size <= Map.Length || real >= f.Size / 8);
    }

    /// <summary>A name with an extent is only a promise; the first bytes show whether the data is still there.</summary>
    static void CheckHeads(List<FoundFile> files, Source src)
    {
        var head = new byte[512];
        foreach (var f in files.Where(f => f.Condition == Condition.Unknown && f.Extents.Length > 0).OrderBy(f => f.FirstOffset))
        {
            if (f.Origin == Origin.Existing) { f.Condition = Condition.Good; continue; }
            if (f.Reason == Reason.Encrypted) continue;
            var status = Recovery.Content.Read(src, f, 0, head);
            if (status != ReadStatus.Ok) { (f.Condition, f.Reason) = (Condition.Damaged, Reason.Unreadable); continue; }
            var known = Signatures.Matches(f.Ext, head);
            var blank = head.AsSpan().IndexOfAnyExcept((byte)0) < 0;
            if (blank && known != true) (f.Condition, f.Reason) = (Condition.Damaged, Reason.Empty);
            else if (known == false) (f.Condition, f.Reason) = (Condition.Damaged, Reason.HeaderMismatch);
            else if (known == true) f.Condition = f.Reason == Reason.Guessed ? Condition.Partial : Condition.Good;
        }
    }

    bool ScanSurface()
    {
        _phase = Phase.Surface;
        var carver = _carver = new Carver(new SavedView(_source!, Map), Map.IsRead, IsKnown, Found);
        _doneBefore = Request.FreeSpaceOnly ? Map.Total(Coverage.Read) + Map.Total(Coverage.Bad) : 0;
        var plan = Plan();
        _planned = Request.FreeSpaceOnly ? plan.Sum(r => r.End - r.Start) : Map.Length;
        if (_seeds.Length > 0) Results.Hide(f => f.Origin == Origin.Content && _seeds.Contains(f.FirstOffset));
        carver.Resume(_seeds);
        var complete = true;
        try
        {
            foreach (var (start, end) in plan) Sweep(start, end, carver);
            _phase = Phase.Retry;
            Retry(carver);
        }
        catch (OperationCanceledException) when (!_disposed) { complete = false; }

        _phase = Phase.Finishing;
        _leftOver = complete ? [] : carver.Pending;
        carver.Flush();
        if (_mirror is not null && complete) foreach (var (at, boot) in _boots) TryVolume(at, boot);
        var old = _oldNtfs!.Resolve(_volumes);
        CheckHeads(old, Analysis);
        AddAll(old);
        if (Request.Mode == ScanMode.Rescue) CheckHeads(Results.Snapshot(), Analysis);
        return complete;
    }

    List<(long Start, long End)> Plan()
    {
        var plan = new List<(long, long)>();
        if (Request.FreeSpaceOnly && _volumes.Length > 0)
        {
            long start = -1;
            for (long at = 0; at < Map.Length; at += Chunk)
            {
                var free = !_volumes.Any(v => v.Owns(at)) || Free(at);
                if (free && start < 0) start = at;
                if (free || start < 0) continue;
                plan.Add((start, at));
                start = -1;
            }
            if (start >= 0) plan.Add((start, Map.Length));
            return plan;
        }
        if (Request.Mode == ScanMode.Rescue)
            foreach (var f in Results.Snapshot().Where(f => f.Origin != Origin.Existing && f.Size < 512 << 20).OrderBy(f => f.FirstOffset))
                foreach (var e in f.Extents)
                    if (e.Offset >= 0) plan.Add((e.Offset / GentleChunk * GentleChunk, e.Offset + e.Length));
        if (Request.Mode == ScanMode.Rescue) plan.AddRange(Survey());
        plan.Add((0, Map.Length));
        return plan;
    }

    const long Region = 64 << 20;

    /// <summary>Two small peeks per region tell whether anything is there, so a drive that may die soon spends its time on data first.</summary>
    List<(long Start, long End)> Survey()
    {
        var regions = new List<(long Start, long End)>();
        for (long at = 0; at < Map.Length; at += Region) regions.Add((at, Math.Min(at + Region, Map.Length)));
        if (Request.FromEnd) regions.Reverse();
        var peek = new byte[4096];
        bool Blank(long at) => Map.IsRead(at, at + 4096) || _raw!.Read(at, peek) == ReadStatus.Ok && peek.AsSpan().IndexOfAnyExcept((byte)0) < 0;
        var blank = new List<(long, long)>();
        var full = new List<(long, long)>();
        foreach (var r in regions)
        {
            Checkpoint();
            (Blank(r.Start) && Blank((r.Start + r.End) / 2 / 4096 * 4096) ? blank : full).Add(r);
        }
        return [.. full, .. blank];
    }

    long _skip = FirstSkip, _lastDrop = long.MinValue / 2;

    bool Free(long at)
    {
        for (var o = at; o < Math.Min(at + Chunk, Map.Length); o += 64 << 10)
            if (!_volumes.Any(v => v.IsLive(o))) return true;
        return false;
    }

    void Sweep(long start, long end, Carver carver)
    {
        var size = Request.Mode == ScanMode.Rescue ? GentleChunk : Chunk;
        var buffer = new byte[size];
        while (Map.Next(start, end, Coverage.Unread) is { } gap)
        {
            Checkpoint();
            var at = gap.Start;
            var part = buffer.AsSpan(0, (int)Math.Min(gap.End - at, size - at % size));
            Volatile.Write(ref _position, at);
            var began = Stopwatch.GetTimestamp();
            switch (_raw!.Read(at, part, ReadOptions.WholeOrNothing))
            {
                case ReadStatus.Ok:
                    Map.Set(at, at + part.Length, Coverage.Read);
                    Analyse(at, part, carver);
                    break;
                case ReadStatus.Damaged:
                    Map.Set(at, at + part.Length, Coverage.Skipped);
                    break;
                case ReadStatus.Dropped:
                    _skip = Math.Abs(at - _lastDrop) < 4 * _skip ? Math.Min(_skip * 4, 1L << 30) : FirstSkip;
                    _lastDrop = at;
                    Map.Set(at, Math.Min(at + _skip, gap.End), Coverage.Skipped);
                    break;
            }
            start = Math.Max(start, at);
            if (Request.Gentle) Rest(part.Length, began);
        }
    }

    void Rest(int bytes, long began)
    {
        var target = TimeSpan.FromSeconds((double)bytes / GentleSpeed) - Stopwatch.GetElapsedTime(began);
        if (target > TimeSpan.Zero) _stop.Token.WaitHandle.WaitOne(target);
    }

    const int Step = 256 << 10;
    const int DropsPerSpot = 4;

    /// <summary>Closes in on each skipped stretch from both ends, so only the spot that hurts the drive is given up.</summary>
    void Retry(Carver carver)
    {
        var buffer = new byte[Step];
        var bad = new List<Extent>();
        foreach (var s in Map.Snapshot().Where(s => s.State == Coverage.Skipped).ToArray())
        {
            long start = s.Start, end = s.End;
            var backwards = true;
            for (var drops = 0; start < end;)
            {
                Checkpoint();
                var at = backwards ? Math.Max(start, (end - 1) / Step * Step) : start;
                var stop = backwards ? end : Math.Min(end, (start / Step + 1) * Step);
                var part = buffer.AsSpan(0, (int)(stop - at));
                Volatile.Write(ref _position, at);
                bad.Clear();
                var status = _raw!.Read(at, part, ReadOptions.None, bad);
                var useful = status == ReadStatus.Ok || status == ReadStatus.Damaged && bad.Count > 0;
                Map.Set(at, stop, useful ? Coverage.Read : Coverage.Bad);
                foreach (var b in bad) Map.Set(Math.Max(b.Offset, at), Math.Min(b.Offset + b.Length, stop), Coverage.Bad);
                if (backwards) end = at;
                else start = stop;
                if (useful) Analyse(at, part, carver, status == ReadStatus.Ok);
                if (status != ReadStatus.Dropped) continue;
                backwards = !backwards;
                if (++drops < DropsPerSpot) continue;
                Map.Set(start, end, Coverage.Bad);
                break;
            }
        }
    }

    void Analyse(long at, ReadOnlySpan<byte> part, Carver carver, bool whole = true)
    {
        if (whole) _cache?.Offer(at, part);
        for (var i = 0; i + 512 <= part.Length; i += 512)
            if (part[i + 510] == 0x55 && part[i + 511] == 0xAA && Partitions.LooksLikeBoot(part.Slice(i, 512)))
            {
                if (_mirror is null) TryVolume(at + i, part.Slice(i, 512));
                else if (_boots.Count < 64) _boots.Add((at + i, part.Slice(i, 512).ToArray()));
            }
        foreach (var v in _volumes)
            try { v.Inspect(at, part, Context(Lost)); }
            catch (Exception e) when (IsNonsense(e)) { }
        _oldNtfs!.Inspect(at, part, _volumes);
        carver.Inspect(at, part);
    }

    /// <summary>A boot sector may be the backup copy, so its volume can start earlier than the sector itself.</summary>
    void TryVolume(long at, ReadOnlySpan<byte> boot)
    {
        if (_volumes.Length > 24 || _volumes.Any(v => at == v.Offset || at - v.Offset is 6 * 512 or 12 * 512 || at == v.Offset + v.Length - 512 || v.IsLive(at))) return;
        var sectors = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(boot[40..]);
        foreach (var start in new[] { at, at - 6 * 512, at - 12 * 512, at - sectors * 512 })
        {
            if (start < 0 || start > at || Partitions.FromBootSector(Analysis, start, Map.Length - start, boot) is not { } found) continue;
            if (_volumes.Any(v => v.Offset == found.Offset && v.Name == found.Name) || !found.IsPlausible()) continue;
            _volumes = [.. _volumes, found];
            AddVolume(found, Origin.Lost);
            return;
        }
    }

    void Lost(FoundFile f)
    {
        CheckHeads([f], Analysis);
        Add(f);
    }

    bool IsKnown(long offset)
    {
        if (Results.At(offset) is { } f) return f.Walked || !Walkable(f);
        foreach (var v in _volumes)
            if (v.IsLive(offset)) return true;
        int lo = 0, hi = _containers.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_containers.Keys[mid] < offset) lo = mid + 1;
            else hi = mid;
        }
        return lo > 0 && _containers.Values[lo - 1] > offset;
    }

    static bool Walkable(FoundFile f) => f is { Origin: Origin.Deleted or Origin.Lost, CompressionUnit: 0, Extents.Length: 1 } && f.Condition != Condition.Damaged;

    /// <summary>A file found by name gets its structure checked on the way, and its picture size and camera filled in.</summary>
    void Walk(FoundFile f, Probe p)
    {
        f.Walked = true;
        (f.Width, f.Height, f.Seconds, f.Camera) = (p.Width, p.Height, p.Seconds, p.Camera);
        if (p.Condition == Condition.Good && p.Size <= f.Size) (f.Condition, f.Reason) = (Condition.Good, Reason.None);
        else if (p.Condition != Condition.Good && f.Condition != Condition.Partial) (f.Condition, f.Reason) = (p.Condition, p.Reason);
        Results.Touch();
    }

    void Found(Probe p)
    {
        if (IsKnown(p.Start)) return;
        if (Results.At(p.Start) is { } named) { Walk(named, p); return; }
        if (p.Container && p.Condition == Condition.Good && p.Size > 4096)
        {
            _containers[p.Start] = p.Start + p.Size;
            if (_carved.GetViewBetween(p.Start + 1, p.Start + p.Size - 1).Count > 0)
                Results.Hide(f => f.Origin == Origin.Content && f.FirstOffset > p.Start && f.FirstOffset < p.Start + p.Size);
        }
        var category = FileTypes.Of(p.Ext);
        if (!_wanted.Contains(category)) return;
        _carved.Add(p.Start);
        Results.Add(new FoundFile
        {
            Name = NameFor(p, category), Ext = p.Ext, Category = category, Origin = Origin.Content, Size = p.Size, Extents = [new Extent(p.Start, p.Size)],
            Condition = p.Condition, Reason = p.Reason, Modified = p.Taken, Width = p.Width, Height = p.Height, Seconds = p.Seconds, Camera = p.Camera
        });
    }

    string NameFor(Probe p, Category c)
    {
        var number = ++_numbers[(int)c];
        if (p.Taken is { } t) return $"{(c == Category.Photo ? "IMG" : c == Category.Video ? "VID" : "FILE")}_{t:yyyyMMdd_HHmmss}.{p.Ext}";
        return $"{c.ToString().ToLowerInvariant()}_{number:D5}.{p.Ext}";
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        _thread?.Join(8000);
        _source?.Dispose();
        if (_source is null) _device?.Dispose();
        _stop.Dispose();
    }
}
