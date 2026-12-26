using Microsoft.Win32.SafeHandles;

namespace SciRescue.Engine.IO;

/// <summary>Keeps a copy of everything read, so a failing drive is never asked for the same bytes twice.</summary>
public sealed class MirrorSource : Source
{
    readonly Source _device;
    readonly SafeFileHandle _copy;

    public MirrorSource(Source device, string copyPath, ReadMap saved)
    {
        _device = device;
        Saved = saved;
        CopyPath = copyPath;
        _copy = File.OpenHandle(copyPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, FileOptions.RandomAccess);
        if (RandomAccess.GetLength(_copy) == 0) Native.Query(_copy, Native.SetSparse, default, 0);
        if (RandomAccess.GetLength(_copy) < device.Length) RandomAccess.SetLength(_copy, device.Length);
    }

    public ReadMap Saved { get; }
    public string CopyPath { get; }
    public override long Length => _device.Length;
    public override int SectorSize => _device.SectorSize;

    public override ReadStatus Read(long offset, Span<byte> buffer, ReadOptions options = ReadOptions.None, List<Extent>? bad = null)
    {
        if (Saved.IsRead(offset, offset + buffer.Length) && offset + buffer.Length <= Length) return FromCopy(offset, buffer);

        var sector = SectorSize;
        var start = offset / sector * sector;
        var end = Math.Min((offset + buffer.Length + sector - 1) / sector * sector, Length);
        if (start != offset || end != offset + buffer.Length)
        {
            var aligned = new byte[Math.Max(end - start, offset + buffer.Length - start)];
            var status = Fetch(start, aligned.AsSpan(0, (int)(end - start)), options, bad);
            aligned.AsSpan((int)(offset - start), buffer.Length).CopyTo(buffer);
            return status;
        }
        return Fetch(offset, buffer, options, bad);
    }

    ReadStatus Fetch(long offset, Span<byte> buffer, ReadOptions options, List<Extent>? bad)
    {
        var holes = new List<Extent>();
        var status = _device.Read(offset, buffer, options, holes);
        if (status == ReadStatus.Dropped || status == ReadStatus.Damaged && holes.Count == 0) return status;
        RandomAccess.Write(_copy, buffer, offset);
        Saved.Set(offset, offset + buffer.Length, Coverage.Read);
        foreach (var h in holes) Saved.Set(h.Offset, h.Offset + h.Length, Coverage.Bad);
        bad?.AddRange(holes);
        return status;
    }

    ReadStatus FromCopy(long offset, Span<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            var n = RandomAccess.Read(_copy, buffer, offset);
            if (n == 0) { buffer.Clear(); return ReadStatus.Damaged; }
            buffer = buffer[n..];
            offset += n;
        }
        return ReadStatus.Ok;
    }

    public override void Dispose()
    {
        _device.Dispose();
        _copy.Dispose();
    }
}

/// <summary>Shows only what the map says was read. The rest looks like zeros and never reaches the drive.</summary>
public sealed class SavedView(Source inner, ReadMap map) : Source
{
    public override long Length => inner.Length;
    public override int SectorSize => inner.SectorSize;

    public override ReadStatus Read(long offset, Span<byte> buffer, ReadOptions options = ReadOptions.None, List<Extent>? bad = null)
    {
        if (offset >= 0 && offset + buffer.Length <= Length && map.IsRead(offset, offset + buffer.Length)) return inner.Read(offset, buffer);
        buffer.Clear();
        var end = Math.Min(offset + buffer.Length, Length);
        for (var at = offset; map.Next(at, end, Coverage.Read) is { } s; at = s.End)
            inner.Read(s.Start, buffer.Slice((int)(s.Start - offset), (int)s.Length));
        return ReadStatus.Damaged;
    }

    public override void Dispose() => inner.Dispose();
}

public sealed class WindowSource(Source inner, long start, long length) : Source
{
    public override long Length => length;
    public override int SectorSize => inner.SectorSize;

    public override ReadStatus Read(long offset, Span<byte> buffer, ReadOptions options = ReadOptions.None, List<Extent>? bad = null)
    {
        var take = (int)Math.Clamp(length - offset, 0, buffer.Length);
        buffer[take..].Clear();
        var known = bad?.Count ?? 0;
        var status = offset < 0 || take == 0 ? ReadStatus.Damaged : inner.Read(start + offset, buffer[..take], options, bad);
        for (var i = known; i < bad?.Count; i++) bad[i] = bad[i] with { Offset = bad[i].Offset - start };
        return status == ReadStatus.Ok && take < buffer.Length ? ReadStatus.Damaged : status;
    }

    public override void Dispose() => inner.Dispose();
}

public sealed class CachedSource(Source inner, int blocks = 160) : Source
{
    const int BlockSize = 512 << 10;

    readonly Lock _gate = new();
    readonly Dictionary<long, LinkedListNode<(long Key, byte[] Data)>> _index = [];
    readonly LinkedList<(long Key, byte[] Data)> _recent = new();
    readonly HashSet<long> _rough = [];

    public override long Length => inner.Length;
    public override int SectorSize => inner.SectorSize;

    public override ReadStatus Read(long offset, Span<byte> buffer, ReadOptions options = ReadOptions.None, List<Extent>? bad = null)
    {
        var worst = ReadStatus.Ok;
        byte[]? fresh = null;
        while (buffer.Length > 0)
        {
            if (offset < 0 || offset >= Length) { buffer.Clear(); return ReadStatus.Damaged; }
            var key = offset / BlockSize;
            var at = (int)(offset % BlockSize);
            var size = (int)Math.Min(BlockSize, Length - key * BlockSize);
            var part = buffer[..Math.Min(buffer.Length, size - at)];
            if (!TryCopy(key, at, part))
            {
                var status = ReadStatus.Damaged;
                if (!IsRough(key))
                {
                    fresh ??= new byte[BlockSize];
                    status = inner.Read(key * BlockSize, fresh.AsSpan(0, size), options);
                    if (status == ReadStatus.Ok) Store(key, fresh.AsSpan(0, size));
                    else if (status == ReadStatus.Damaged) MarkRough(key);
                    fresh.AsSpan(at, part.Length).CopyTo(part);
                }
                if (status == ReadStatus.Damaged) status = inner.Read(offset, part, options);
                if (status > worst) worst = status;
            }
            buffer = buffer[part.Length..];
            offset += part.Length;
        }
        return worst;
    }

    public void Offer(long offset, ReadOnlySpan<byte> data)
    {
        if (offset % BlockSize != 0) return;
        for (var at = 0; at < data.Length; at += BlockSize)
        {
            var size = (int)Math.Min(BlockSize, Length - offset - at);
            if (at + size <= data.Length) Store((offset + at) / BlockSize, data.Slice(at, size));
        }
    }

    bool IsRough(long key)
    {
        lock (_gate) return _rough.Contains(key);
    }

    void MarkRough(long key)
    {
        lock (_gate) _rough.Add(key);
    }

    bool TryCopy(long key, int at, Span<byte> target)
    {
        lock (_gate)
        {
            if (!_index.TryGetValue(key, out var node)) return false;
            _recent.Remove(node);
            _recent.AddFirst(node);
            node.Value.Data.AsSpan(at, target.Length).CopyTo(target);
            return true;
        }
    }

    void Store(long key, ReadOnlySpan<byte> data)
    {
        lock (_gate)
        {
            if (_index.ContainsKey(key)) return;
            byte[] room;
            if (_index.Count >= blocks)
            {
                room = _recent.Last!.Value.Data;
                _index.Remove(_recent.Last.Value.Key);
                _recent.RemoveLast();
            }
            else room = new byte[BlockSize];
            data.CopyTo(room);
            _index[key] = _recent.AddFirst((key, room));
        }
    }

    public override void Dispose() => inner.Dispose();
}
