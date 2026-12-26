using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace SciRescue.Engine.Carving;

/// <summary>Reads the TIFF tag structure shared by EXIF blocks and camera raw files.</summary>
sealed class Tiff
{
    readonly Func<long, int, byte[]> _read;
    readonly bool _big;

    Tiff(Func<long, int, byte[]> read, bool big) => (_read, _big) = (read, big);

    public readonly record struct Tag(int Id, int Type, long Count, byte[] Raw);

    public static Tiff? Open(Func<long, int, byte[]> read, out long first)
    {
        first = 0;
        var h = read(0, 8);
        if (!(h[0] == 'I' && h[1] == 'I') && !(h[0] == 'M' && h[1] == 'M')) return null;
        var t = new Tiff(read, h[0] == 'M');
        first = t.U32(h, 4);
        return t;
    }

    public ushort U16(byte[] d, int at) => _big ? BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at));
    public uint U32(byte[] d, int at) => _big ? BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));

    static int SizeOf(int type) => type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 => 8, _ => 0 };

    public (List<Tag> Tags, long Next, long End) Directory(long at)
    {
        var tags = new List<Tag>();
        int count = U16(_read(at, 2), 0);
        if (at <= 0 || count is 0 or > 1000) return (tags, 0, 0);
        var raw = _read(at + 2, count * 12 + 4);
        var end = at + 2 + raw.Length;
        for (var i = 0; i < count; i++)
        {
            int id = U16(raw, i * 12), type = U16(raw, i * 12 + 2);
            long n = U32(raw, i * 12 + 4), size = n * SizeOf(type);
            if (size <= 0 || size > 64 << 20) continue;
            if (size <= 4) { tags.Add(new Tag(id, type, n, raw.AsSpan(i * 12 + 8, 4).ToArray())); continue; }
            var where = U32(raw, i * 12 + 8);
            end = Math.Max(end, where + size);
            tags.Add(new Tag(id, type, n, _read(where, (int)Math.Min(size, 1 << 20))));
        }
        return (tags, U32(raw, count * 12), end);
    }

    public long Value(Tag t, int index = 0)
    {
        var size = SizeOf(t.Type);
        if ((index + 1) * size > t.Raw.Length) return 0;
        return t.Type switch { 3 => U16(t.Raw, index * 2), 4 or 13 => U32(t.Raw, index * 4), 1 or 7 => t.Raw[index], _ => 0 };
    }

    public static string Text(Tag t) => Encoding.ASCII.GetString(t.Raw).Split('\0')[0].Trim();

    public static void ReadExif(Probe p, byte[] block)
    {
        try
        {
            if (Open((at, n) => at >= 0 && at + n <= block.Length ? block.AsSpan((int)at, n).ToArray() : new byte[n], out var first) is not { } t) return;
            t.Describe(p, first);
        }
        catch (ArgumentException) { }
    }

    public void Describe(Probe p, long first)
    {
        string make = "", model = "";
        foreach (var tag in Directory(first).Tags)
            switch (tag.Id)
            {
                case 0x10F: make = Text(tag); break;
                case 0x110: model = Text(tag); break;
                case 0x132: p.Taken ??= Date(Text(tag)); break;
                case 0x8769:
                    foreach (var e in Directory(Value(tag)).Tags)
                        if (e.Id == 0x9003 && Date(Text(e)) is { } taken) p.Taken = taken;
                    break;
            }
        var brand = make.Split(' ')[0];
        var name = model.StartsWith(brand, StringComparison.OrdinalIgnoreCase) ? model : $"{brand} {model}";
        if (name.Trim().Length > 0 && name.All(c => c is >= ' ' and < (char)127)) p.Camera = name.Trim();
    }

    static DateTime? Date(string s) =>
        DateTime.TryParseExact(s, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) && d.Year is > 1990 and < 2100 ? d : null;
}
