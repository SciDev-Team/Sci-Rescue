using System.Text;

namespace SciRescue.Engine.Carving;

static class Archives
{
    const int Block = 256 << 10;

    public static IEnumerable<long> Zip(Probe p)
    {
        long at = 0;
        var names = new List<string>();
        var first = "";
        while (true)
        {
            yield return at + 65536;
            var h = p.Bytes(at, 46);
            if (h.Has(0, "PK\x03\x04"u8))
            {
                int flags = h.Le16(6), nameLength = h.Le16(26), extraLength = h.Le16(28);
                long packed = h.Le32(18);
                var name = Encoding.UTF8.GetString(p.Bytes(at + 30, Math.Min(nameLength, 512)));
                if (nameLength is 0 or > 4096) break;
                if (names.Count == 0 && name == "mimetype") first = Encoding.ASCII.GetString(p.Bytes(at + 30 + nameLength + extraLength, (int)Math.Min(packed, 80)));
                if (names.Count < 4000) names.Add(name);
                at += 30 + nameLength + extraLength;
                if (packed == 0xFFFFFFFF) packed = Wide(p.Bytes(at - extraLength, extraLength));
                if ((flags & 8) == 0 || packed > 0)
                {
                    at += packed;
                    if ((flags & 8) == 0) continue;
                    yield return at + 16;
                    if (p.Bytes(at, 4).Has(0, "PK\x07\x08"u8)) at += 16;
                    continue;
                }

                var buffer = new byte[Block];
                var found = false;
                while (!found)
                {
                    yield return at + Block;
                    var n = p.Fill(at, buffer);
                    if (n < 32) break;
                    for (var i = buffer.Find("PK"u8); i >= 0 && i + 16 < n; i = buffer.Find("PK"u8, i + 2))
                        if (buffer.Has(i + 2, [7, 8]) || buffer.Has(i + 2, [3, 4]) || buffer.Has(i + 2, [1, 2]))
                        {
                            at += buffer[i + 2] == 7 ? i + (buffer.Has(i + 16, "PK"u8) ? 16 : 24) : i;
                            found = true;
                            break;
                        }
                    if (!found) at += n - 24;
                }
                if (!found) { p.Cut(at); break; }
            }
            else if (h.Has(0, "PK\x01\x02"u8)) at += 46 + h.Le16(28) + h.Le16(30) + h.Le16(32);
            else if (h.Has(0, "PK\x06\x06"u8)) at += 12 + h.Le64(4);
            else if (h.Has(0, "PK\x06\x07"u8)) at += 20;
            else if (h.Has(0, "PK\x05\x06"u8)) { p.Finish(at + 22 + h.Le16(20)); break; }
            else { if (names.Count > 0) p.Cut(at); break; }
        }
        p.Container = true;
        p.Ext = Kind(names, first);
        if (names.Count == 0) p.Size = 0;
    }

    static long Wide(byte[] extra)
    {
        for (var i = 0; i + 4 <= extra.Length; i += 4 + extra.Le16(i + 2))
            if (extra.Le16(i) == 1 && i + 20 <= extra.Length) return extra.Le64(i + 12);
        return 0;
    }

    static string Kind(List<string> names, string mime)
    {
        bool Any(string prefix) => names.Any(n => n.StartsWith(prefix, StringComparison.Ordinal));
        if (mime.Contains("epub")) return "epub";
        if (mime.Contains("opendocument.text")) return "odt";
        if (mime.Contains("opendocument.spreadsheet")) return "ods";
        if (mime.Contains("opendocument.presentation")) return "odp";
        if (Any("word/")) return "docx";
        if (Any("xl/")) return "xlsx";
        if (Any("ppt/")) return "pptx";
        if (Any("AndroidManifest.xml") || Any("classes.dex")) return "apk";
        return Any("META-INF/MANIFEST.MF") ? "jar" : "zip";
    }

    public static IEnumerable<long> SevenZip(Probe p)
    {
        yield return 32;
        var h = p.Bytes(0, 32);
        long offset = h.Le64(12), size = h.Le64(20);
        if (offset < 0 || size <= 0 || offset > 1L << 42 || size > 1 << 30) yield break;
        yield return 32 + offset + size;
        p.Container = true;
        p.Finish(32 + offset + size);
        if (p.Condition == Condition.Good && p.Bytes(32 + offset, 1)[0] is not (1 or 0x17)) p.Condition = Condition.Damaged;
    }

    public static IEnumerable<long> Rar(Probe p)
    {
        yield return 16;
        var five = p.Bytes(0, 8).Has(6, [1, 0]);
        long at = five ? 8 : 7;
        var blocks = 0;
        while (true)
        {
            yield return at + 65536;
            var h = p.Bytes(at, 64);
            if (five)
            {
                var i = 4;
                var size = Number(h, ref i);
                var body = i;
                var type = Number(h, ref i);
                var flags = Number(h, ref i);
                if (size is <= 0 or > 2 << 20 || type is < 1 or > 5) break;
                if ((flags & 1) != 0) Number(h, ref i);
                var data = (flags & 2) != 0 ? Number(h, ref i) : 0;
                at += body + size + data;
                blocks++;
                if (type == 5) { Done(); yield break; }
            }
            else
            {
                int type = h[2], flags = h.Le16(3), size = h.Le16(5);
                if (type is < 0x73 or > 0x7B || size < 7) break;
                at += size + (type is 0x74 or 0x7A || (flags & 0x8000) != 0 ? h.Le32(7) : 0L);
                if (type is 0x74 && (flags & 0x100) != 0) at += (long)h.Le32(32) << 32;
                blocks++;
                if (type == 0x7B) { Done(); yield break; }
            }
        }
        if (blocks > 1) { p.Container = true; p.Cut(at); }

        void Done() { p.Container = true; p.Finish(at); }
    }

    static long Number(byte[] d, ref int at)
    {
        long v = 0;
        for (var shift = 0; shift < 63 && at < d.Length; shift += 7)
        {
            var b = d[at++];
            v |= (long)(b & 0x7F) << shift;
            if (b < 0x80) return v;
        }
        return -1;
    }
}
