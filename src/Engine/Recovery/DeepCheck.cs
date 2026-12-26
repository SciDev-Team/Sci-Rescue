using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace SciRescue.Engine.Recovery;

public sealed record DeepResult(string Kind, int Checked, int Intact);

/// <summary>Looks inside a file. A header can be perfect while the middle belongs to another file.</summary>
public static class DeepCheck
{
    const long LargestArchive = 512L << 20;

    public static bool Supports(FoundFile f) => f.Ext is "mp4" or "mov" or "m4v" or "3gp" or "zip" or "docx" or "xlsx" or "pptx" or "apk" or "jar" or "epub" or "odt" or "ods" or "odp";

    public static DeepResult? Run(FoundFile f, Stream s, int samples, CancellationToken stop) => f.Ext switch
    {
        "mp4" or "mov" or "m4v" or "3gp" => Frames(s, samples, stop),
        _ when Supports(f) && f.Size <= LargestArchive => Entries(s, stop),
        _ => null
    };

    static DeepResult? Entries(Stream s, CancellationToken stop)
    {
        int done = 0, good = 0;
        try
        {
            using var zip = new ZipArchive(s, ZipArchiveMode.Read, true);
            var buffer = new byte[1 << 16];
            foreach (var e in zip.Entries)
            {
                if (stop.IsCancellationRequested) break;
                if (e.Length == 0) continue;
                done++;
                try
                {
                    using var content = e.Open();
                    var crc = 0xFFFFFFFF;
                    for (int n; (n = content.Read(buffer)) > 0;) crc = Carving.Images.Crc(crc, buffer.AsSpan(0, n));
                    if (~crc == e.Crc32) good++;
                }
                catch (InvalidDataException) { }
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException) { return new DeepResult("entries", Math.Max(1, done), good); }
        return done == 0 ? null : new DeepResult("entries", done, good);
    }

    static DeepResult? Frames(Stream s, int samples, CancellationToken stop)
    {
        try
        {
            if (Movie(s) is not { } movie || Track(movie) is not { } track) return null;
            var (offsets, first, sizes) = track;
            samples = Math.Min(samples, offsets.Length);
            int done = 0, good = 0;
            for (var i = 0; i < samples && !stop.IsCancellationRequested; i++)
            {
                var chunk = (int)((long)i * offsets.Length / samples);
                if (first[chunk] >= sizes.Length) break;
                done++;
                if (Intact(s, offsets[chunk], sizes[first[chunk]])) good++;
            }
            return done == 0 ? null : new DeepResult("frames", done, good);
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { return null; }
    }

    static byte[] At(Stream s, long at, int count)
    {
        var d = new byte[count];
        s.Position = Math.Clamp(at, 0, s.Length);
        s.ReadAtLeast(d, count, false);
        return d;
    }

    static byte[]? Movie(Stream s)
    {
        for (long at = 0; at + 16 <= s.Length;)
        {
            var h = At(s, at, 16);
            long size = BinaryPrimitives.ReadUInt32BigEndian(h);
            if (size == 1) size = BinaryPrimitives.ReadInt64BigEndian(h.AsSpan(8));
            if (size < 8) return null;
            if (h.AsSpan(4, 4).SequenceEqual("moov"u8)) return size < 256 << 20 ? At(s, at + 8, (int)size - 8) : null;
            at += size;
        }
        return null;
    }

    static IEnumerable<(string Type, int Start, int End)> Boxes(byte[] d, int start, int end)
    {
        for (var at = start; at + 8 <= end;)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at));
            if (size < 8 || at + size > end) yield break;
            yield return (Encoding.Latin1.GetString(d, at + 4, 4), at + 8, at + size);
            at += size;
        }
    }

    static (int Start, int End)? Path(byte[] d, int start, int end, params string[] names)
    {
        foreach (var name in names)
        {
            var hit = Boxes(d, start, end).FirstOrDefault(b => b.Type == name);
            if (hit.Type is null) return null;
            (start, end) = (hit.Start, hit.End);
        }
        return (start, end);
    }

    static (long[] Offsets, int[] First, int[] Sizes)? Track(byte[] d)
    {
        int U32(int at) => BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(at));
        foreach (var t in Boxes(d, 0, d.Length).Where(b => b.Type == "trak"))
        {
            if (Path(d, t.Start, t.End, "mdia", "hdlr") is not { } h || !d.AsSpan(h.Start + 8, 4).SequenceEqual("vide"u8)) continue;
            if (Path(d, t.Start, t.End, "mdia", "minf", "stbl") is not { } table) continue;
            if (Path(d, table.Start, table.End, "stsd") is not { } kind || Encoding.Latin1.GetString(d, kind.Start + 12, 4) is not ("avc1" or "avc3" or "hvc1" or "hev1")) continue;
            if (Path(d, table.Start, table.End, "stsz") is not { } z || Path(d, table.Start, table.End, "stsc") is not { } c) continue;
            var narrow = Path(d, table.Start, table.End, "stco");
            var chunks = narrow ?? Path(d, table.Start, table.End, "co64");
            if (chunks is not { } o) continue;

            var offsets = new long[U32(o.Start + 4)];
            for (var i = 0; i < offsets.Length; i++) offsets[i] = narrow is null ? BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(o.Start + 8 + i * 8)) : (uint)U32(o.Start + 8 + i * 4);
            int same = U32(z.Start + 4), count = U32(z.Start + 8);
            if (count > 50_000_000) return null;
            var sizes = new int[count];
            for (var i = 0; i < count; i++) sizes[i] = same > 0 ? same : U32(z.Start + 12 + i * 4);
            var first = new int[offsets.Length];
            int groups = U32(c.Start + 4), g = 0, sample = 0;
            for (var i = 0; i < offsets.Length; i++)
            {
                while (g + 1 < groups && U32(c.Start + 8 + (g + 1) * 12) <= i + 1) g++;
                first[i] = sample;
                sample += U32(c.Start + 8 + g * 12 + 4);
            }
            return offsets.Length > 0 && count > 0 ? (offsets, first, sizes) : null;
        }
        return null;
    }

    static bool Intact(Stream s, long at, int size)
    {
        for (long left = size; left >= 5;)
        {
            var h = At(s, at, 5);
            long length = BinaryPrimitives.ReadUInt32BigEndian(h);
            if (length < 1 || length + 4 > left || (h[4] & 0x80) != 0) return false;
            at += length + 4;
            left -= length + 4;
        }
        return true;
    }
}
