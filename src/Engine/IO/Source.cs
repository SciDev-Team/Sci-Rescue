using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SciRescue.Engine.IO;

public enum ReadStatus { Ok, Damaged, Dropped }

[Flags]
public enum ReadOptions
{
    None = 0,
    WholeOrNothing = 1,
    DontWait = 2,
}

public abstract class Source : IDisposable
{
    public abstract long Length { get; }
    public virtual int SectorSize => 512;

    /// <summary>Unreadable parts come back as zeros and are added to the list, if there is one.</summary>
    public abstract ReadStatus Read(long offset, Span<byte> buffer, ReadOptions options = ReadOptions.None, List<Extent>? bad = null);

    public byte[] ReadBytes(long offset, int count, ReadOptions options = ReadOptions.None)
    {
        var data = new byte[count];
        Read(offset, data, options);
        return data;
    }

    public abstract void Dispose();
}

public sealed class ImageSource(string path) : Source
{
    readonly SafeFileHandle _file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);

    public string Path { get; } = path;
    public override long Length { get; } = new FileInfo(path).Length;

    public override ReadStatus Read(long offset, Span<byte> buffer, ReadOptions options = ReadOptions.None, List<Extent>? bad = null)
    {
        while (buffer.Length > 0)
        {
            int n;
            try { n = offset < 0 || offset >= Length ? 0 : RandomAccess.Read(_file, buffer, offset); }
            catch (IOException) { n = 0; }
            if (n == 0) { buffer.Clear(); return ReadStatus.Damaged; }
            buffer = buffer[n..];
            offset += n;
        }
        return ReadStatus.Ok;
    }

    public override void Dispose() => _file.Dispose();
}

public sealed record DriveIdentity(string Model, string Serial, long Length, string Letter, long VolumeOffset)
{
    public bool IsVolume => Letter.Length > 0;
}

public sealed unsafe class DeviceSource : Source
{
    const int BufferSize = 4 << 20;

    static readonly HashSet<int> BadSectorErrors = [23, 27, 30, 121, 483, 1117];

    readonly DriveIdentity _identity;
    readonly byte[] _firstSector;
    readonly CancellationToken _stop;
    readonly Lock _gate = new();
    readonly byte* _buffer = (byte*)NativeMemory.AlignedAlloc(BufferSize, 4096);
    readonly byte* _probe = (byte*)NativeMemory.AlignedAlloc(4096, 4096);
    readonly string _original;
    SafeFileHandle? _handle;
    bool _disposed;
    bool _connected = true;

    public DeviceSource(string path, DriveIdentity identity, int sectorSize, CancellationToken stop)
    {
        Path = _original = path;
        _identity = identity;
        _stop = stop;
        SectorSize = Math.Max(512, sectorSize);
        _handle = Open(path);
        if (_handle is null)
        {
            NativeMemory.AlignedFree(_buffer);
            NativeMemory.AlignedFree(_probe);
            throw new UnauthorizedAccessException(path);
        }
        Length = identity.Length;
        _firstSector = new byte[4096];
        Read(0, _firstSector, ReadOptions.WholeOrNothing | ReadOptions.DontWait);
        _connected = true;
    }

    public string Path { get; private set; }
    public override long Length { get; }
    public override int SectorSize { get; }
    public bool Connected { get => Volatile.Read(ref _connected); private set => Volatile.Write(ref _connected, value); }
    public int Drops { get; private set; }
    public event Action<bool>? ConnectionChanged;

    static SafeFileHandle? Open(string path)
    {
        var h = Native.Open(path, Native.GenericRead, Native.NoBuffering);
        if (h.IsInvalid) { h.Dispose(); return null; }
        Native.DeviceIoControl(h, Native.AllowExtendedDasdIo, null, 0, null, 0, out _, 0);
        return h;
    }

    public static long QueryLength(string path)
    {
        using var h = Native.Open(path, Native.GenericRead);
        return !h.IsInvalid && Native.Query(h, Native.GetLengthInfo, default, 8) is { Length: 8 } raw ? BinaryPrimitives.ReadInt64LittleEndian(raw) : 0;
    }

    public override ReadStatus Read(long offset, Span<byte> buffer, ReadOptions options = ReadOptions.None, List<Extent>? bad = null)
    {
        var status = ReadStatus.Ok;
        while (buffer.Length > 0)
        {
            if (offset < 0 || offset >= Length) { buffer.Clear(); return ReadStatus.Damaged; }
            var skip = (int)(offset % SectorSize);
            var take = (int)Math.Min(Math.Min(buffer.Length, BufferSize - skip), Length - offset);
            var span = (int)Math.Min((skip + take + SectorSize - 1L) / SectorSize * SectorSize, BufferSize);
            if (!Enter(options)) { buffer.Clear(); return ReadStatus.Dropped; }
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var part = ReadAligned(offset - skip, span, 0, options, bad);
                if (part == ReadStatus.Dropped) { buffer.Clear(); return ReadStatus.Dropped; }
                if (part == ReadStatus.Damaged) status = ReadStatus.Damaged;
                new ReadOnlySpan<byte>(_buffer + skip, take).CopyTo(buffer);
            }
            finally { _gate.Exit(); }
            buffer = buffer[take..];
            offset += take;
        }
        return status;
    }

    bool Enter(ReadOptions options)
    {
        if (!options.HasFlag(ReadOptions.DontWait)) { _gate.Enter(); return true; }
        return Connected && _gate.TryEnter(4000);
    }

    ReadStatus ReadAligned(long offset, int count, int at, ReadOptions options, List<Extent>? bad)
    {
        var error = ReadRaw(offset, count, at);
        if (error == 0) return ReadStatus.Ok;

        if (!BadSectorErrors.Contains(error) && !StillThere())
        {
            Connected = false;
            if (options.HasFlag(ReadOptions.DontWait)) return ReadStatus.Dropped;
            Drops++;
            WaitForReturn();
            return ReadStatus.Dropped;
        }
        if (options.HasFlag(ReadOptions.WholeOrNothing))
        {
            new Span<byte>(_buffer + at, count).Clear();
            return ReadStatus.Damaged;
        }
        if (count <= Math.Max(SectorSize, 4096))
        {
            if (ReadRaw(offset, count, at) == 0) return ReadStatus.Ok;
            new Span<byte>(_buffer + at, count).Clear();
            bad?.Add(new Extent(offset, count));
            return ReadStatus.Damaged;
        }
        var step = Math.Max(Math.Max(SectorSize, 4096), count / 8 / 4096 * 4096);
        var worst = ReadStatus.Ok;
        for (var done = 0; done < count; done += step)
        {
            var part = ReadAligned(offset + done, Math.Min(step, count - done), at + done, options, bad);
            if (part == ReadStatus.Dropped) return part;
            if (part == ReadStatus.Damaged) worst = part;
        }
        return worst;
    }

    int ReadRaw(long offset, int count, int at)
    {
        if (_handle is null) return 21;
        var o = new NativeOverlapped { OffsetLow = (int)offset, OffsetHigh = (int)(offset >> 32) };
        if (!Native.ReadFile(_handle, _buffer + at, (uint)count, out var read, &o)) return Marshal.GetLastPInvokeError();
        if (read < count) new Span<byte>(_buffer + at + read, count - (int)read).Clear();
        return 0;
    }

    bool StillThere()
    {
        _handle?.Dispose();
        _handle = Reopen();
        return _handle is not null;
    }

    SafeFileHandle? Reopen()
    {
        foreach (var path in Candidates())
        {
            var h = Open(path);
            if (h is null) continue;
            var o = new NativeOverlapped();
            var probe = new Span<byte>(_probe, 4096);
            if (Native.ReadFile(h, _probe, 4096, out var n, &o) && n > 0 && LooksSame(probe)) { Path = path; return h; }
            h.Dispose();
        }
        return null;
    }

    /// <summary>Windows flips a few bookkeeping bytes in the boot sector when a drive comes back, so an exact match would refuse the right drive.</summary>
    bool LooksSame(ReadOnlySpan<byte> sector)
    {
        var different = 0;
        for (var i = 0; i < sector.Length; i++) if (sector[i] != _firstSector[i]) different++;
        return different <= 8;
    }

    IEnumerable<string> Candidates()
    {
        List<DriveInfoEx> drives;
        try { drives = Drives.List(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var d in drives.Where(d => d.Model == _identity.Model && d.Serial == _identity.Serial))
        {
            if (!_identity.IsVolume && d.Length == _identity.Length) yield return d.Path;
            foreach (var v in d.Volumes)
                if (_identity.IsVolume && v.Letter is not null && v.Offset == _identity.VolumeOffset)
                    yield return @"\\.\" + v.Letter;
        }
        yield return _original;
    }

    void WaitForReturn()
    {
        ConnectionChanged?.Invoke(false);
        while (!StillThere())
        {
            if (_stop.WaitHandle.WaitOne(2000)) _stop.ThrowIfCancellationRequested();
        }
        Connected = true;
        ConnectionChanged?.Invoke(true);
    }

    public override void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _handle?.Dispose();
            NativeMemory.AlignedFree(_buffer);
            NativeMemory.AlignedFree(_probe);
        }
    }
}
