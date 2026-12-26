using System.Text;

namespace SciRescue.Engine.Carving;

static class Documents
{
    const int Block = 256 << 10;

    public static IEnumerable<long> Pdf(Probe p)
    {
        yield return 1024;
        var head = Encoding.Latin1.GetString(p.Bytes(0, 1024));
        var linear = head.IndexOf("/Linearized", StringComparison.Ordinal);
        if (linear > 0 && head.IndexOf("/L ", linear, StringComparison.Ordinal) is > 0 and var l)
        {
            var digits = new string(head[(l + 3)..].TrimStart().TakeWhile(char.IsAsciiDigit).ToArray());
            if (long.TryParse(digits, out var size) && size > 1024)
            {
                yield return size;
                if (p.Bytes(Math.Max(0, size - 1024), 1024).Find("%%EOF"u8) >= 0) { p.Container = true; p.Finish(size); yield break; }
            }
        }
        long at = 0, end = 0;
        var buffer = new byte[Block];
        while (at < 1L << 30)
        {
            yield return at + Block;
            var n = p.Fill(at, buffer);
            if (n < 16) break;
            for (var i = buffer.AsSpan(0, n).IndexOf("%%EOF"u8); i >= 0 && i + 5 <= n; i = buffer.Find("%%EOF"u8, i + 5)) end = at + i + 5;
            if (end > 0)
            {
                yield return end + 4096;
                var next = p.Bytes(end, 4096);
                var gap = next.AsSpan().IndexOfAnyExcept("\r\n \t"u8);
                if (gap < 0 || !(next[gap] is >= (byte)'0' and <= (byte)'9' or (byte)'%') || next.Find(" obj"u8) < 0 && next.Find("xref"u8) < 0)
                {
                    p.Container = true;
                    p.Finish(end + (gap is > 0 and < 3 ? gap : 0));
                    yield break;
                }
                if (end + 5 > at) { at = Math.Max(end, at + n - 8); end = 0; continue; }
            }
            if (Blank(buffer.AsSpan(0, n))) { if (at > 0) p.Cut(at); yield break; }
            at += n - 8;
        }
    }

    static bool Blank(ReadOnlySpan<byte> d) => d.Length > 65536 && d[..65536].IndexOfAnyExcept((byte)0) < 0;

    public static IEnumerable<long> Ole(Probe p)
    {
        yield return 512;
        var h = p.Bytes(0, 512);
        int shift = h.Le16(30);
        if (shift is not (9 or 12)) yield break;
        var sector = 1 << shift;
        long tables = h.Le32(44);
        if (tables is 0 or > 100000) yield break;
        var list = new List<uint>();
        for (var i = 0; i < 109 && list.Count < tables; i++) list.Add(h.Le32(76 + i * 4));
        for (var next = h.Le32(68); next < 0xFFFFFFFA && list.Count < tables;)
        {
            yield return (next + 2L) * sector;
            var more = p.Bytes((next + 1L) * sector, sector);
            for (var i = 0; i < sector / 4 - 1 && list.Count < tables; i++) list.Add(more.Le32(i * 4));
            next = more.Le32(sector - 4);
        }
        long last = 0;
        for (var t = 0; t < list.Count; t++)
        {
            if (list[t] >= 0xFFFFFFFA) continue;
            yield return (list[t] + 2L) * sector;
            var table = p.Bytes((list[t] + 1L) * sector, sector);
            for (var i = sector / 4 - 1; i >= 0; i--)
                if (table.Le32(i * 4) != 0xFFFFFFFF) { last = Math.Max(last, (long)t * sector / 4 + i); break; }
        }
        if (last == 0) yield break;
        var size = (last + 2) * sector;
        yield return size;
        var root = p.Bytes((h.Le32(48) + 1L) * sector, 4096);
        bool Has(string name) => root.Find(Encoding.Unicode.GetBytes(name)) >= 0;
        p.Ext = Has("WordDocument") ? "doc" : Has("Workbook") || Has("Book") ? "xls" : Has("PowerPoint") ? "ppt" : Has("__properties") || Has("__nameid") ? "msg" : Has("Visio") ? "vsd" : "ole";
        p.Container = true;
        p.Finish(size);
        if (!root.Has(0, Encoding.Unicode.GetBytes("Root E"))) p.Cut(size);
    }

    public static IEnumerable<long> Sqlite(Probe p)
    {
        yield return 100;
        var h = p.Bytes(0, 100);
        long page = h.Be16(16) == 1 ? 65536 : h.Be16(16), count = h.Be32(28);
        if (page < 512 || (page & page - 1) != 0 || count == 0) yield break;
        yield return page * count;
        p.Finish(page * count);
        if (h.Be32(24) != h.Be32(92)) p.Condition = Condition.Partial;
    }

    public static IEnumerable<long> Rtf(Probe p)
    {
        long at = 0;
        var depth = 0;
        var escaped = false;
        var buffer = new byte[Block];
        while (at < 256 << 20)
        {
            yield return at + Block;
            var n = p.Fill(at, buffer);
            for (var i = 0; i < n; i++)
            {
                var b = buffer[i];
                if (escaped) { escaped = false; continue; }
                if (b == '\\') escaped = true;
                else if (b == '{') depth++;
                else if (b == '}' && --depth == 0) { p.Finish(at + i + 1); yield break; }
                else if (b == 0) { p.Cut(at + i); yield break; }
            }
            if (n < Block) break;
            at += n;
        }
        p.Cut(at);
    }

    public static IEnumerable<long> Pst(Probe p)
    {
        yield return 256;
        var h = p.Bytes(0, 256);
        var size = h.Le16(10) >= 23 ? h.Le64(184) : h.Le32(168);
        if (size < 1024 || size > 1L << 40) yield break;
        yield return size;
        p.Container = true;
        p.Finish(size);
    }

    public static IEnumerable<long> Pe(Probe p)
    {
        yield return 4096;
        var h = p.Bytes(0, 4096);
        var pe = h.Le32(60);
        if (pe is < 64 or > 3000 || !h.Has((int)pe, "PE\0\0"u8)) yield break;
        int at = (int)pe, sections = h.Le16(at + 6), optional = h.Le16(at + 20);
        var library = (h.Le16(at + 22) & 0x2000) != 0;
        var table = at + 24 + optional;
        if (sections is 0 or > 96 || table + sections * 40 > h.Length) yield break;
        long end = 0;
        for (var i = 0; i < sections; i++) end = Math.Max(end, (long)h.Le32(table + i * 40 + 16) + h.Le32(table + i * 40 + 20));
        var security = at + 24 + (h.Le16(at + 24) == 0x20B ? 144 : 128);
        if (security + 8 <= table && h.Le32(security) >= end && h.Le32(security + 4) < 1 << 20) end = Math.Max(end, (long)h.Le32(security) + h.Le32(security + 4));
        if (end < 512) yield break;
        p.Ext = library ? "dll" : "exe";
        p.Container = true;
        yield return end;
        p.Finish(end);
    }

    public static string? MarkupName(ReadOnlySpan<byte> s)
    {
        var t = Encoding.Latin1.GetString(s[..Math.Min(s.Length, 512)]);
        if (t.StartsWith("<?xml", StringComparison.Ordinal)) return t.Contains("<svg") ? "svg" : "xml";
        if (t.StartsWith("<svg", StringComparison.Ordinal)) return "svg";
        return t.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) || t.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ? "html" : null;
    }

    public static IEnumerable<long> Text(Probe p) => Until(p, 0);

    public static IEnumerable<long> Cards(Probe p) => Until(p, 32);

    static IEnumerable<long> Until(Probe p, long least)
    {
        long at = 0;
        var buffer = new byte[Block];
        while (at < 256 << 20)
        {
            yield return at + Block;
            var n = p.Fill(at, buffer);
            var stop = buffer.AsSpan(0, n).IndexOfAnyInRange((byte)0, (byte)8);
            if (stop >= 0) { at += stop; break; }
            at += n;
            if (n < Block) break;
        }
        if (at <= Math.Max(least, 64)) yield break;
        p.Container = true;
        p.Finish(at);
    }
}
