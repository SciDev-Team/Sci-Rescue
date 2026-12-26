using System.Buffers.Binary;
using SciRescue.Engine.IO;

namespace SciRescue.Engine.Recovery;

/// <summary>Reads a found file as if it still existed.</summary>
public static class Content
{
    public static ReadStatus Read(Source src, FoundFile f, long at, Span<byte> buffer, ReadOptions options = ReadOptions.None)
    {
        var left = f.Size - at;
        if (left < buffer.Length)
        {
            buffer[(int)Math.Max(0, left)..].Clear();
            buffer = buffer[..(int)Math.Max(0, left)];
        }
        if (f.Inline is { } inline)
        {
            inline.AsSpan((int)at, buffer.Length).CopyTo(buffer);
            return ReadStatus.Ok;
        }
        return f.CompressionUnit > 0 ? ReadPacked(src, f, at, buffer, options) : ReadRuns(src, f.Extents, at, buffer, options);
    }

    static ReadStatus ReadRuns(Source src, Extent[] extents, long at, Span<byte> buffer, ReadOptions options)
    {
        var worst = ReadStatus.Ok;
        foreach (var e in extents)
        {
            if (buffer.Length == 0) break;
            if (at >= e.Length) { at -= e.Length; continue; }
            var part = buffer[..(int)Math.Min(buffer.Length, e.Length - at)];
            if (e.Offset < 0) part.Clear();
            else if (src.Read(e.Offset + at, part, options) is var s && s > worst) worst = s;
            buffer = buffer[part.Length..];
            at = 0;
        }
        buffer.Clear();
        return worst;
    }

    static ReadStatus ReadPacked(Source src, FoundFile f, long at, Span<byte> buffer, ReadOptions options)
    {
        var worst = ReadStatus.Ok;
        var unit = f.CompressionUnit;
        var plain = new byte[unit];
        while (buffer.Length > 0)
        {
            var start = at / unit * unit;
            var stored = Stored(f.Extents, start, unit);
            Array.Clear(plain);
            if (stored > 0)
            {
                var raw = new byte[stored];
                var s = ReadRuns(src, f.Extents, start, raw, options);
                if (s > worst) worst = s;
                if (stored == unit) raw.CopyTo(plain, 0);
                else Unpack(raw, plain);
            }
            var skip = (int)(at - start);
            var part = Math.Min(buffer.Length, unit - skip);
            plain.AsSpan(skip, part).CopyTo(buffer);
            buffer = buffer[part..];
            at += part;
        }
        return worst;
    }

    static int Stored(Extent[] extents, long start, int unit)
    {
        long at = 0, sum = 0;
        foreach (var e in extents)
        {
            var from = Math.Max(at, start);
            var to = Math.Min(at + e.Length, start + unit);
            if (to > from && e.Offset >= 0) sum += to - from;
            at += e.Length;
        }
        return (int)sum;
    }

    internal static void Unpack(ReadOnlySpan<byte> d, Span<byte> output)
    {
        var chunk = 0;
        while (d.Length >= 2 && chunk < output.Length)
        {
            int header = BinaryPrimitives.ReadUInt16LittleEndian(d), size = (header & 0xFFF) + 1;
            if (header == 0 || 2 + size > d.Length) return;
            var body = d.Slice(2, size);
            var target = output.Slice(chunk, Math.Min(4096, output.Length - chunk));
            if ((header & 0x8000) == 0) body[..Math.Min(body.Length, target.Length)].CopyTo(target);
            else UnpackChunk(body, target);
            chunk += 4096;
            d = d[(2 + size)..];
        }
    }

    static void UnpackChunk(ReadOnlySpan<byte> d, Span<byte> output)
    {
        int i = 0, o = 0;
        while (i < d.Length)
        {
            var flags = d[i++];
            for (var bit = 0; bit < 8 && i < d.Length && o < output.Length; bit++, flags >>= 1)
            {
                if ((flags & 1) == 0) { output[o++] = d[i++]; continue; }
                if (i + 2 > d.Length) return;
                int token = BinaryPrimitives.ReadUInt16LittleEndian(d[i..]), shift = 12;
                i += 2;
                for (var n = o - 1; n >= 16; n >>= 1) shift--;
                int back = (token >> shift) + 1, length = (token & (1 << shift) - 1) + 3;
                if (back > o) return;
                for (; length > 0 && o < output.Length; length--, o++) output[o] = output[o - back];
            }
        }
    }
}

/// <summary>Seekable stream over a found file, for decoders and the media player.</summary>
public sealed class ContentStream(Source src, FoundFile file, ReadOptions options = ReadOptions.DontWait) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => file.Size;
    public override long Position { get; set; }
    public ReadStatus Worst { get; private set; }

    public override int Read(Span<byte> buffer)
    {
        var n = (int)Math.Clamp(Length - Position, 0, buffer.Length);
        if (n == 0) return 0;
        var status = Content.Read(src, file, Position, buffer[..n], options);
        if (status > Worst) Worst = status;
        Position += n;
        return n;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => Length + offset };
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
