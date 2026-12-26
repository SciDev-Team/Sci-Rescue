using System.Buffers.Binary;
using SciRescue.Engine.IO;

namespace SciRescue.Engine.FileSystems;

static class Partitions
{
    public static List<FileSystem> Find(Source src)
    {
        var found = new List<FileSystem>();
        if (Mount(src, 0, src.Length) is { } whole) return [whole];
        foreach (var (offset, length) in Table(src))
            if (offset < src.Length && Mount(src, offset, Math.Min(length, src.Length - offset)) is { } fs)
                found.Add(fs);
        return found;
    }

    public static FileSystem? Mount(Source src, long offset, long length)
    {
        foreach (var at in new[] { 0L, 6 * 512, 12 * 512, length - 512 })
        {
            if (at < 0 || offset + at + 512 > src.Length) continue;
            if (FromBootSector(src, offset, length, src.ReadBytes(offset + at, 512)) is { } fs) return fs;
        }
        return null;
    }

    public static FileSystem? FromBootSector(Source src, long offset, long length, ReadOnlySpan<byte> boot)
    {
        if (!LooksLikeBoot(boot)) return null;
        try
        {
            return boot.Slice(3, 8) switch
            {
                var s when s.SequenceEqual("EXFAT   "u8) => ExFat.Open(src, offset, length, boot),
                var s when s.SequenceEqual("NTFS    "u8) => Ntfs.Open(src, offset, length, boot),
                _ => Fat.Open(src, offset, length, boot)
            };
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException or DivideByZeroException) { return null; }
    }

    public static bool LooksLikeBoot(ReadOnlySpan<byte> s) =>
        s[510] == 0x55 && s[511] == 0xAA && (s[0] == 0xEB || s[0] == 0xE9) && (s.Slice(3, 8).SequenceEqual("EXFAT   "u8) || s[11] == 0 && s[12] is 2 or 4 or 8 or 16);

    static IEnumerable<(long Offset, long Length)> Table(Source src)
    {
        var mbr = src.ReadBytes(0, 512);
        if (mbr[510] != 0x55 || mbr[511] != 0xAA) mbr = new byte[512];
        var entries = Entries(mbr).ToList();
        if (entries.Count == 0 || entries.Any(e => e.Type == 0xEE))
        {
            var any = false;
            foreach (var p in Gpt(src)) { any = true; yield return p; }
            if (any) yield break;
        }
        foreach (var (type, start, count) in entries)
        {
            if (type is 0x05 or 0x0F or 0x85)
                foreach (var p in Extended(src, start * 512)) yield return p;
            else yield return (start * 512, count * 512);
        }
    }

    static IEnumerable<(byte Type, long Start, long Count)> Entries(byte[] mbr)
    {
        for (var i = 446; i < 510; i += 16)
        {
            var start = BinaryPrimitives.ReadUInt32LittleEndian(mbr.AsSpan(i + 8));
            var count = BinaryPrimitives.ReadUInt32LittleEndian(mbr.AsSpan(i + 12));
            if (mbr[i + 4] != 0 && start != 0 && count != 0) yield return (mbr[i + 4], start, count);
        }
    }

    static IEnumerable<(long, long)> Extended(Source src, long origin)
    {
        var at = origin;
        for (var guard = 0; guard < 64; guard++)
        {
            var ebr = src.ReadBytes(at, 512);
            if (ebr[510] != 0x55 || ebr[511] != 0xAA) yield break;
            long next = 0;
            foreach (var (type, start, count) in Entries(ebr))
            {
                if (type is 0x05 or 0x0F or 0x85) next = origin + start * 512;
                else yield return (at + start * 512, count * 512);
            }
            if (next <= at) yield break;
            at = next;
        }
    }

    static IEnumerable<(long, long)> Gpt(Source src)
    {
        foreach (var sector in new[] { 512, 4096 })
            foreach (var at in new[] { (long)sector, src.Length - sector })
            {
                var h = src.ReadBytes(at, 512);
                if (!h.AsSpan(0, 8).SequenceEqual("EFI PART"u8)) continue;
                var table = BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(72)) * sector;
                var count = Math.Min(BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(80)), 256);
                var size = BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(84));
                if (size is < 128 or > 1024 || count < 0) continue;
                var raw = src.ReadBytes(table, count * size);
                for (var i = 0; i < count; i++)
                {
                    var e = raw.AsMemory(i * size, size);
                    if (e.Span[..16].IndexOfAnyExcept((byte)0) < 0) continue;
                    var first = BinaryPrimitives.ReadInt64LittleEndian(e.Span[32..]);
                    var last = BinaryPrimitives.ReadInt64LittleEndian(e.Span[40..]);
                    if (first > 0 && last >= first) yield return (first * sector, (last - first + 1) * sector);
                }
                yield break;
            }
    }
}
