using System.Text;

namespace SciRescue.Engine.Carving;

static class IsoMedia
{
    static readonly HashSet<string> TopLevel =
        ["ftyp", "moov", "mdat", "free", "skip", "wide", "meta", "uuid", "moof", "mfra", "sidx", "styp", "pdin", "udta", "pnot", "emsg", "prft", "ssix", "idat", "PICT", "sefd", "mpvd", "thum", "beam", "cust"];

    public static string Name(ReadOnlySpan<byte> s) => Encoding.ASCII.GetString(s.Slice(8, 4)) switch
    {
        "qt  " => "mov",
        "M4A " or "M4B " => "m4a",
        "M4V " or "M4VH" or "M4VP" => "m4v",
        "heic" or "heix" or "mif1" or "msf1" or "hevc" => "heic",
        "avif" or "avis" => "avif",
        "crx " => "cr3",
        var b when b.StartsWith("3g") => "3gp",
        _ => "mp4"
    };

    public static IEnumerable<long> Measure(Probe p)
    {
        long at = 0;
        bool movie = false, data = false, picture = false;
        while (at + 8 <= p.Limit)
        {
            yield return at + 16;
            var h = p.Bytes(at, 16);
            var type = Encoding.Latin1.GetString(h, 4, 4);
            if (!TopLevel.Contains(type)) break;
            long size = h.Be32(0);
            if (size == 1) size = h.Be64(8);
            if (size == 0) { p.Cut(at); yield break; }
            if (size < 8 || at + size < at) break;
            if (type is "moov" or "meta" && size < 256 << 20)
            {
                yield return at + size;
                var body = p.Bytes(at + 8, (int)size - 8);
                if (type == "moov") movie = Describe(p, body);
                else picture = PictureSize(p, body);
            }
            data |= type is "mdat" or "idat";
            at += size;
        }
        if (at < 64) yield break;
        var still = p.Ext is "heic" or "avif";
        p.Finish(at);
        if (p.Condition == Condition.Good && !(still ? picture || movie : movie) || !data && !movie) p.Cut(at);
    }

    static bool Describe(Probe p, byte[] moov)
    {
        var header = moov.Find("mvhd"u8);
        if (header < 0 || header + 32 > moov.Length) return false;
        var wide = moov[header + 4] == 1;
        var scale = moov.Be32(header + (wide ? 24 : 16));
        var length = wide ? moov.Be64(header + 28) : moov.Be32(header + 20);
        if (scale > 0 && length > 0) p.Seconds = (double)length / scale;
        var created = wide ? moov.Be64(header + 8) : moov.Be32(header + 8);
        if (created is > 2_900_000_000 and < 6_000_000_000) p.Taken = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(created).ToLocalTime();

        for (var t = moov.Find("tkhd"u8); t >= 0; t = moov.Find("tkhd"u8, t + 4))
        {
            var size = t + (moov[t + 4] == 1 ? 92 : 80);
            if (size + 8 > moov.Length) break;
            int w = moov.Be16(size), hgt = moov.Be16(size + 4);
            if (w * hgt > p.Width * p.Height) (p.Width, p.Height) = (w, hgt);
        }
        if (p.Width == 0 && p.Ext is "mp4") p.Ext = "m4a";
        return true;
    }

    static bool PictureSize(Probe p, byte[] meta)
    {
        for (var i = meta.Find("ispe"u8); i >= 0 && i + 16 <= meta.Length; i = meta.Find("ispe"u8, i + 4))
        {
            int w = (int)meta.Be32(i + 8), h = (int)meta.Be32(i + 12);
            if ((long)w * h > (long)p.Width * p.Height && w < 100000 && h < 100000) (p.Width, p.Height) = (w, h);
        }
        return meta.Find("iloc"u8) >= 0;
    }
}

static class Matroska
{
    public static IEnumerable<long> Measure(Probe p)
    {
        yield return 4096;
        var h = p.Bytes(0, 4096);
        var (headSize, headLength) = Number(h, 4);
        if (headSize is <= 0 or > 1024) yield break;
        if (DocType(h) == "webm") p.Ext = "webm";
        long at = 4 + headLength + headSize;
        if (!h.Has((int)at, [0x18, 0x53, 0x80, 0x67])) yield break;
        var (size, sizeLength) = Number(h, (int)at + 4);
        at += 4 + sizeLength;
        yield return at + (1 << 20);
        Describe(p, p.Bytes(at, 1 << 20));
        if (size >= 0)
        {
            yield return at + size;
            p.Finish(at + size);
            yield break;
        }
        while (at + 12 <= p.Limit)
        {
            yield return at + 12;
            var e = p.Bytes(at, 12);
            var id = e.Be32(0);
            var idLength = id switch { 0x1F43B675 or 0x114D9B74 or 0x1549A966 or 0x1654AE6B or 0x1C53BB6B or 0x1941A469 or 0x1043A770 or 0x1254C367 => 4, _ => e[0] is 0xEC or 0xBF ? 1 : 0 };
            if (idLength == 0) break;
            var (length, bytes) = Number(e, idLength);
            if (length < 0) { p.Cut(at); yield break; }
            at += idLength + bytes + length;
        }
        p.Finish(at);
    }

    static string DocType(byte[] h)
    {
        var i = h.Find([0x42, 0x82]);
        if (i < 0 || i + 3 >= h.Length) return "";
        var n = h[i + 2] & 0x7F;
        return n is > 0 and < 16 ? Encoding.ASCII.GetString(h, i + 3, n) : "";
    }

    static void Describe(Probe p, byte[] d)
    {
        double scale = 1_000_000;
        var info = d.Find([0x15, 0x49, 0xA9, 0x66]);
        if (info < 0) return;
        var part = d.AsSpan(info, Math.Min(512, d.Length - info)).ToArray();
        var s = part.Find([0x2A, 0xD7, 0xB1, 0x83]);
        if (s >= 0 && s + 7 <= part.Length) scale = part[s + 4] << 16 | part[s + 5] << 8 | part[s + 6];
        var t = part.Find([0x44, 0x89]);
        if (t >= 0 && t + 11 <= part.Length)
        {
            var value = part[t + 2] == 0x88 ? BitConverter.Int64BitsToDouble(part.Be64(t + 3)) : part[t + 2] == 0x84 ? BitConverter.Int32BitsToSingle((int)part.Be32(t + 3)) : 0;
            var seconds = value * scale / 1e9;
            if (seconds is > 0 and < 1e6) p.Seconds = seconds;
        }
        var w = d.Find([0xB0, 0x82]);
        if (w >= 0 && w + 8 <= d.Length && d[w + 4] == 0xBA && d[w + 5] == 0x82) (p.Width, p.Height) = (d.Be16(w + 2), d.Be16(w + 6));
    }

    static (long Value, int Length) Number(byte[] d, int at)
    {
        if (at >= d.Length || d[at] == 0) return (-1, 1);
        var length = 1;
        for (var mask = 0x80; (d[at] & mask) == 0; mask >>= 1) length++;
        if (at + length > d.Length) return (-1, length);
        long v = d[at] & (0xFF >> length);
        var unknown = v == 0xFF >> length;
        for (var i = 1; i < length; i++) { v = v << 8 | d[at + i]; unknown &= d[at + i] == 0xFF; }
        return (unknown ? -1 : v, length);
    }
}

static class Riff
{
    public static string? Name(ReadOnlySpan<byte> s) => Encoding.ASCII.GetString(s.Slice(8, 4)) switch
    {
        "WAVE" => "wav", "AVI " => "avi", "WEBP" => "webp", var t when t.StartsWith("CDR") => "cdr", _ => null
    };

    public static IEnumerable<long> Measure(Probe p)
    {
        yield return 96;
        var h = p.Bytes(0, 96);
        var size = 8 + (h.Le32(4) + 1L & ~1L);
        if (size < 44 && p.Ext != "webp" || size < 20) yield break;
        switch (p.Ext)
        {
            case "avi" when h.Has(24, "avih"u8):
                (p.Width, p.Height) = ((int)h.Le32(64), (int)h.Le32(68));
                p.Seconds = h.Le32(32) / 1e6 * h.Le32(48);
                break;
            case "wav" when h.Has(12, "fmt "u8) && h.Le32(28) > 0:
                p.Seconds = (double)size / h.Le32(28);
                break;
            case "webp" when h.Has(12, "VP8X"u8):
                (p.Width, p.Height) = (1 + (h[24] | h[25] << 8 | h[26] << 16), 1 + (h[27] | h[28] << 8 | h[29] << 16));
                break;
            case "webp" when h.Has(12, "VP8 "u8):
                (p.Width, p.Height) = (h.Le16(26) & 0x3FFF, h.Le16(28) & 0x3FFF);
                break;
        }
        yield return size;
        while (p.Ext == "avi" && size + 12 <= p.Limit)
        {
            yield return size + 12;
            var next = p.Bytes(size, 12);
            if (!next.Has(0, "RIFF"u8) || !next.Has(8, "AVIX"u8)) break;
            size += 8 + (next.Le32(4) + 1L & ~1L);
            yield return size;
        }
        p.Container = p.Ext == "avi";
        p.Finish(size);
    }
}
