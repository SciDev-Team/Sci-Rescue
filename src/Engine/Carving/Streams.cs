namespace SciRescue.Engine.Carving;

static class Streams
{
    public static bool LooksLikeTs(ReadOnlySpan<byte> s) =>
        s.Length >= 377 && s[0] == 0x47 && s[188] == 0x47 && s[376] == 0x47 && (s[3] & 0x30) != 0 && (s[1] & 0x80) == 0;

    public static IEnumerable<long> Ts(Probe p)
    {
        const int packets = 1024;
        long at = 0;
        var buffer = new byte[188 * packets];
        while (true)
        {
            yield return at + buffer.Length;
            var n = p.Fill(at, buffer);
            var i = 0;
            while (i + 188 <= n && buffer[i] == 0x47) i += 188;
            at += i;
            if (i < buffer.Length) break;
        }
        if (at < 188 * 500) yield break;
        p.Container = true;
        p.Finish(at);
    }

    public static IEnumerable<long> Ps(Probe p)
    {
        long at = 0;
        var packs = 0;
        while (true)
        {
            yield return at + 65536 + 16;
            var h = p.Bytes(at, 16);
            if (h[0] != 0 || h[1] != 0 || h[2] != 1) break;
            if (h[3] == 0xB9) { at += 4; break; }
            if (h[3] == 0xBA) { at += (h[4] & 0xC0) == 0x40 ? 14 + (h[13] & 7) : 12; packs++; }
            else if (h[3] >= 0xBB) at += 6 + h.Be16(4);
            else break;
        }
        if (packs < 20) yield break;
        p.Container = true;
        p.Finish(at);
    }

    public static IEnumerable<long> Flv(Probe p)
    {
        yield return 13;
        long at = p.Bytes(0, 13).Be32(5) + 4L;
        if (at > 64) yield break;
        var tags = 0;
        while (true)
        {
            yield return at + 15;
            var h = p.Bytes(at, 11);
            var size = h[1] << 16 | h[2] << 8 | h[3];
            if (h[0] is not (8 or 9 or 18) || size == 0) break;
            yield return at + 15 + size;
            if (p.Bytes(at + 11 + size, 4).Be32(0) != size + 11) { if (tags > 10) p.Cut(at); yield break; }
            p.Seconds = (h[7] << 24 | h[4] << 16 | h[5] << 8 | h[6]) / 1000.0;
            at += 15 + size;
            tags++;
        }
        if (tags > 5) p.Finish(at);
    }

    static readonly byte[] AsfData = [0x36, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11];
    static readonly byte[] AsfFile = [0xA1, 0xDC, 0xAB, 0x8C, 0x47, 0xA9, 0xCF, 0x11];
    static readonly byte[] AsfVideo = [0xC0, 0xEF, 0x19, 0xBC, 0x4D, 0x5B, 0xCF, 0x11];

    public static IEnumerable<long> Asf(Probe p)
    {
        yield return 30;
        var size = p.Bytes(0, 30).Le64(16);
        if (size is < 100 or > 16 << 20) yield break;
        yield return size + 24;
        var head = p.Bytes(0, (int)size);
        if (head.Find(AsfVideo) < 0) p.Ext = "wma";
        var file = head.Find(AsfFile);
        if (file >= 0 && file + 80 < head.Length)
        {
            var declared = head.Le64(file + 40);
            p.Seconds = Math.Max(0, head.Le64(file + 64) / 1e7 - head.Le64(file + 80) / 1000.0);
            if (declared > size && p.Bytes(size, 8).Has(0, AsfData))
            {
                yield return declared;
                p.Finish(declared);
                yield break;
            }
        }
        p.Cut(size);
    }
}
