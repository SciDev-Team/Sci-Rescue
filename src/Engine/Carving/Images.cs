namespace SciRescue.Engine.Carving;

static class Images
{
    const int Block = 256 << 10;
    const int LongestQuiet = 1 << 20;
    const int WipedRun = 16 << 10;

    public static IEnumerable<long> Jpeg(Probe p)
    {
        long at = 2, extra = 0, extraBase = 0;
        var restarts = 0;
        bool framed = false, scanned = false, wiped = false;
        while (true)
        {
            yield return at + 4;
            var h = p.Bytes(at, 4);
            if (h[0] != 0xFF) break;
            if (h[1] == 0xFF) { at++; continue; }
            if (h[1] == 0xD9)
            {
                if (!scanned) yield break;
                at += 2;
                if (extra > 0 && extraBase + extra <= p.Limit)
                {
                    yield return extraBase + extra;
                    if (p.Bytes(at, 65536).Find([0xFF, 0xD8, 0xFF]) >= 0) at = Math.Max(at, extraBase + extra);
                }
                p.Finish(at);
                if (wiped && p.Condition == Condition.Good) (p.Condition, p.Reason) = (Condition.Partial, Reason.Incomplete);
                yield break;
            }
            int marker = h[1], length = h.Be16(2);
            if (marker is < 0xC0 or 0xD8 or 0xC8 or (>= 0xD0 and <= 0xD7) || length < 2) break;
            yield return at + 2 + length;
            var body = p.Bytes(at + 4, length - 2);
            switch (marker)
            {
                case >= 0xC0 and <= 0xCF when marker is not (0xC4 or 0xCC):
                    if (body.Length < 6 || body.Be16(1) == 0 && body.Be16(3) == 0) { if (!framed) yield break; break; }
                    if (!framed) (p.Height, p.Width) = (body.Be16(1), body.Be16(3));
                    framed = true;
                    break;
                case 0xDD when body.Length >= 2:
                    restarts = body.Be16(0);
                    break;
                case 0xE1 when body.Has(0, "Exif\0\0"u8):
                    Carving.Tiff.ReadExif(p, body[6..]);
                    break;
                case 0xE2 when body.Has(0, "MPF\0"u8):
                    extraBase = at + 8;
                    extra = PicturesEnd(body[4..]);
                    break;
            }
            at += 2 + length;
            if (marker != 0xDA) continue;
            if (!framed) yield break;

            scanned = true;
            var buffer = new byte[Block];
            var quiet = 0;
            var expected = 0;
            while (true)
            {
                yield return at + Block;
                var n = p.Fill(at, buffer);
                if (n < 2) { p.Cut(at); yield break; }
                wiped |= HasWipedRun(buffer.AsSpan(0, n));
                var (advance, state) = Entropy(buffer.AsSpan(0, n), restarts > 0, ref expected, ref quiet);
                at += advance;
                if (state == Flow.Broken) { p.Cut(at); yield break; }
                if (state == Flow.Marker) break;
            }
        }
        if (scanned || framed && at > 2048) p.Cut(at);
    }

    static bool HasWipedRun(ReadOnlySpan<byte> d)
    {
        for (var at = WipedRun / 2; at < d.Length; at += WipedRun / 2)
        {
            if (d[at] != 0) continue;
            var before = d[..at].LastIndexOfAnyExcept((byte)0);
            var after = d[at..].IndexOfAnyExcept((byte)0);
            if ((after < 0 ? d.Length : at + after) - before > WipedRun && after >= 0) return true;
        }
        return false;
    }

    enum Flow { More, Marker, Broken }

    /// <summary>Only a few markers may follow an 0xFF byte in compressed pixels, so foreign data gives itself away quickly.</summary>
    static (int Advance, Flow State) Entropy(ReadOnlySpan<byte> d, bool restarts, ref int expected, ref int quiet)
    {
        for (var i = 0; ;)
        {
            var hop = d[i..].IndexOf((byte)0xFF);
            quiet += hop < 0 ? d.Length - i : hop;
            if (quiet > LongestQuiet) return (i, Flow.Broken);
            if (hop < 0) return (d.Length, Flow.More);
            i += hop;
            quiet = 0;
            if (i + 1 >= d.Length) return (i, Flow.More);
            switch (d[i + 1])
            {
                case 0:
                    i += 2;
                    break;
                case 0xFF:
                    i++;
                    break;
                case >= 0xD0 and <= 0xD7:
                    if (!restarts || d[i + 1] - 0xD0 != expected) return (i, Flow.Broken);
                    expected = expected + 1 & 7;
                    i += 2;
                    break;
                case 0xD9 or 0xC4 or 0xDA or 0xDB or 0xDC or 0xDD or 0xFE or (>= 0xE0 and <= 0xEF):
                    return (i, Flow.Marker);
                default:
                    return (i, Flow.Broken);
            }
        }
    }

    static long PicturesEnd(byte[] mpf)
    {
        long end = 0;
        try
        {
            if (Carving.Tiff.Open((at, n) => at >= 0 && at + n <= mpf.Length ? mpf.AsSpan((int)at, n).ToArray() : new byte[n], out var first) is not { } t) return 0;
            foreach (var tag in t.Directory(first).Tags)
                if (tag.Id == 0xB002)
                    for (var i = 16; i + 16 <= tag.Raw.Length; i += 16)
                        end = Math.Max(end, (long)t.U32(tag.Raw, i + 4) + t.U32(tag.Raw, i + 8));
        }
        catch (ArgumentException) { }
        return end < 128 << 20 ? end : 0;
    }

    public static IEnumerable<long> Png(Probe p)
    {
        long at = 8;
        for (var first = true; ; first = false)
        {
            yield return at + 8;
            var h = p.Bytes(at, 8);
            var length = h.Be32(0);
            if (length > 1 << 30 || !IsName(h.AsSpan(4, 4)) || first && !h.Has(4, "IHDR"u8)) break;
            yield return at + 12 + length;
            uint crc = 0xFFFFFFFF;
            var buffer = new byte[Block];
            for (long done = 0; done < length + 4;)
            {
                var n = Math.Min(p.Fill(at + 4 + done, buffer), (int)Math.Min(Block, length + 4 - done));
                if (n <= 0) break;
                crc = Crc(crc, buffer.AsSpan(0, n));
                done += n;
            }
            if (~crc != p.Bytes(at + 8 + length, 4).Be32(0)) { if (first) yield break; p.Cut(at); yield break; }
            if (first) { var ihdr = p.Bytes(at + 8, 8); (p.Width, p.Height) = ((int)ihdr.Be32(0), (int)ihdr.Be32(4)); }
            at += 12 + length;
            if (h.Has(4, "IEND"u8)) { p.Finish(at); yield break; }
        }
        if (at > 33) p.Cut(at);
    }

    static bool IsName(ReadOnlySpan<byte> d)
    {
        foreach (var b in d)
            if (b is not (>= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z')) return false;
        return true;
    }

    static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
        return c;
    })];

    internal static uint Crc(uint crc, ReadOnlySpan<byte> d)
    {
        foreach (var b in d) crc = CrcTable[(byte)(crc ^ b)] ^ crc >> 8;
        return crc;
    }

    public static IEnumerable<long> Gif(Probe p)
    {
        yield return 13;
        var h = p.Bytes(0, 13);
        (p.Width, p.Height) = (h.Le16(6), h.Le16(8));
        long at = 13 + ((h[10] & 0x80) != 0 ? 3 << (h[10] & 7) + 1 : 0);
        var images = 0;
        while (true)
        {
            yield return at + 10;
            var b = p.Bytes(at, 10);
            if (b[0] == 0x3B && images > 0) { p.Finish(at + 1); yield break; }
            if (b[0] == 0x21) at += 2;
            else if (b[0] == 0x2C) { at += 10 + ((b[9] & 0x80) != 0 ? 3 << (b[9] & 7) + 1 : 0) + 1; images++; }
            else break;
            while (true)
            {
                yield return at + 256;
                int size = p.Bytes(at, 1)[0];
                at += size + 1;
                if (size == 0 || at >= p.Limit) break;
            }
        }
        if (images > 0) p.Cut(at);
    }

    public static IEnumerable<long> Bmp(Probe p)
    {
        yield return 54;
        var h = p.Bytes(0, 54);
        long size = h.Le32(2), pixels = h.Le32(10);
        int width = (int)h.Le32(18), height = Math.Abs((int)h.Le32(22)), depth = h.Le16(28);
        if (h[14] == 12 || width is <= 0 or > 60000 || height is <= 0 or > 60000 || depth is not (1 or 4 or 8 or 16 or 24 or 32) || pixels < 26) yield break;
        var raw = pixels + ((long)width * depth + 31) / 32 * 4 * height;
        if (h.Le32(30) is 0 or 3) size = raw;
        if (size < 60) yield break;
        (p.Width, p.Height) = (width, height);
        yield return size;
        p.Finish(size);
    }

    public static IEnumerable<long> Tiff(Probe p)
    {
        yield return 1 << 20;
        if (Carving.Tiff.Open(p.Bytes, out var first) is not { } t || first < 8 || first > p.Limit) yield break;
        long end = 8;
        var queue = new Queue<long>([first]);
        var seen = new HashSet<long>();
        int directories = 0;
        var dng = false;
        while (queue.Count > 0 && seen.Count < 64)
        {
            var at = queue.Dequeue();
            if (at <= 0 || at >= p.Limit || !seen.Add(at)) continue;
            yield return at + 65536;
            var (tags, next, stop) = t.Directory(at);
            if (tags.Count == 0) continue;
            yield return stop;
            (tags, next, stop) = t.Directory(at);
            directories++;
            end = Math.Max(end, stop);
            queue.Enqueue(next);
            foreach (var (offsets, counts) in new[] { (0x111, 0x117), (0x144, 0x145), (0x201, 0x202) })
            {
                var o = tags.FirstOrDefault(x => x.Id == offsets);
                var c = tags.FirstOrDefault(x => x.Id == counts);
                if (o.Raw is null || c.Raw is null) continue;
                for (var i = 0; i < Math.Min(o.Count, c.Count) && i < 1 << 18; i++) end = Math.Max(end, t.Value(o, i) + t.Value(c, i));
            }
            foreach (var tag in tags)
            {
                if (tag.Id is 0x14A or 0x8769 or 0x8825) for (var i = 0; i < Math.Min(tag.Count, 16); i++) queue.Enqueue(t.Value(tag, i));
                if (tag.Id == 0xC612) dng = true;
                if (tag.Id == 0x100) p.Width = Math.Max(p.Width, (int)t.Value(tag));
                if (tag.Id == 0x101) p.Height = Math.Max(p.Height, (int)t.Value(tag));
            }
        }
        if (directories == 0 || end < 256) yield break;
        t.Describe(p, first);
        var make = p.Camera ?? "";
        p.Ext = dng ? "dng" : p.Bytes(8, 2).Has(0, "CR"u8) ? "cr2" : p.Bytes(0, 4)[2] == 'R' ? "orf" : p.Bytes(0, 4)[2] == 0x55 ? "rw2"
            : make.StartsWith("NIKON", StringComparison.OrdinalIgnoreCase) ? "nef" : make.StartsWith("SONY", StringComparison.OrdinalIgnoreCase) ? "arw"
            : make.StartsWith("PENTAX", StringComparison.OrdinalIgnoreCase) ? "pef" : make.StartsWith("SAMSUNG", StringComparison.OrdinalIgnoreCase) ? "srw" : "tif";
        yield return end;
        p.Finish(end);
    }

    public static IEnumerable<long> Raf(Probe p)
    {
        yield return 160;
        var h = p.Bytes(0, 160);
        var end = Math.Max(Math.Max((long)h.Be32(84) + h.Be32(88), (long)h.Be32(92) + h.Be32(96)), (long)h.Be32(100) + h.Be32(104));
        if (end < 4096 || end > 512 << 20) yield break;
        yield return end;
        p.Finish(end);
    }

    public static IEnumerable<long> Psd(Probe p)
    {
        yield return 30;
        var h = p.Bytes(0, 26);
        var wide = h[5] == 2;
        long channels = h.Be16(12), rows = h.Be32(14), columns = h.Be32(18), depth = h.Be16(22);
        if (channels is 0 or > 56 || rows is 0 or > 300000 || columns is 0 or > 300000 || depth is not (1 or 8 or 16 or 32)) yield break;
        (p.Width, p.Height) = ((int)columns, (int)rows);
        long at = 26;
        for (var section = 0; section < 3; section++)
        {
            yield return at + 8;
            var size = p.Bytes(at, 8);
            at += section == 2 && wide ? 8 + size.Be64(0) : 4 + size.Be32(0);
            if (at < 0 || at > p.Limit) { p.Cut(p.Limit); yield break; }
        }
        yield return at + 2;
        int packing = p.Bytes(at, 2).Be16(0);
        at += 2;
        if (packing == 1)
        {
            var width = wide ? 4 : 2;
            var table = channels * rows * width;
            yield return at + table;
            var sizes = p.Bytes(at, (int)table);
            at += table;
            for (var i = 0; i < sizes.Length; i += width) at += wide ? sizes.Be32(i) : sizes.Be16(i);
        }
        else at += (columns * depth + 7) / 8 * rows * channels;
        yield return at;
        p.Ext = wide ? "psb" : "psd";
        p.Finish(at);
    }
}
