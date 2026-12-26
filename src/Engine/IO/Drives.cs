using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SciRescue.Engine.IO;

public sealed record VolumeInfo(
    string? Letter, string Label, string FileSystem, long Offset, long Length, long Free, bool Readable, bool Mounted);

public sealed record DriveInfoEx(
    int Number, string Path, string Model, string Serial, string Bus, long Length, int SectorSize,
    bool Removable, bool Readable, bool SolidState, bool Trim, bool System, IReadOnlyList<VolumeInfo> Volumes);

public static class Drives
{
    static readonly string[] Buses =
    [
        "", "SCSI", "ATAPI", "ATA", "1394", "SSA", "Fibre", "USB", "RAID", "iSCSI", "SAS", "SATA", "SD", "MMC",
        "Virtual", "Virtual", "Storage Spaces", "NVMe", "SCM", "UFS"
    ];

    public static List<DriveInfoEx> List()
    {
        var letters = LettersByDisk();
        var system = DiskOf(Environment.SystemDirectory);
        var drives = new List<DriveInfoEx>();
        for (var n = 0; n < 48; n++)
            if (Describe(n, letters, system) is { } d)
                drives.Add(d);
        return drives;
    }

    static DriveInfoEx? Describe(int number, ILookup<int, (string Letter, long Offset, long Length)> letters, int system)
    {
        var path = $@"\\.\PhysicalDrive{number}";
        using var h = Native.Open(path, 0);
        if (h.IsInvalid) return null;

        var geometry = Native.Query(h, Native.GetDriveGeometryEx, default, 256);
        if (geometry is null || geometry.Length < 32) return null;
        var sector = BinaryPrimitives.ReadInt32LittleEndian(geometry.AsSpan(20));
        var length = BinaryPrimitives.ReadInt64LittleEndian(geometry.AsSpan(24));
        if (length <= 0) return null;

        var (model, serial, bus, removable) = Identify(h);
        var solid = Property(h, 7) is { Length: >= 9 } seek && seek[8] == 0;
        var trim = Property(h, 8) is { Length: >= 9 } t && t[8] != 0;

        var volumes = new List<VolumeInfo>();
        foreach (var (offset, size, typeName) in Layout(h))
        {
            var letter = letters[number].FirstOrDefault(l => l.Offset == offset).Letter;
            volumes.Add(DescribeVolume(letter, offset, size, typeName));
        }
        foreach (var l in letters[number])
            if (volumes.All(v => v.Letter != l.Letter))
                volumes.Add(DescribeVolume(l.Letter, l.Offset, l.Length, ""));

        using var probe = Native.Open(path, Native.GenericRead);
        return new DriveInfoEx(number, path, model, serial, bus, length, sector, removable, !probe.IsInvalid, solid, trim,
            number == system, volumes.OrderBy(v => v.Offset).ToList());
    }

    static VolumeInfo DescribeVolume(string? letter, long offset, long length, string typeName)
    {
        if (letter is null) return new VolumeInfo(null, "", typeName, offset, length, 0, false, false);
        var info = Native.VolumeInfo(letter + @"\");
        long free = 0;
        if (info is not null)
            try { free = new DriveInfo(letter).TotalFreeSpace; }
            catch (IOException) { }
        using var probe = Native.Open(@"\\.\" + letter, Native.GenericRead);
        return new VolumeInfo(letter, info?.Label ?? "", info?.FileSystem ?? "", offset, length, free, !probe.IsInvalid, info is not null);
    }

    static ILookup<int, (string Letter, long Offset, long Length)> LettersByDisk()
    {
        var found = new List<(int Disk, string Letter, long Offset, long Length)>();
        foreach (var letter in Environment.GetLogicalDrives().Select(d => d.TrimEnd('\\')))
            foreach (var (disk, offset, length) in Extents(@"\\.\" + letter))
                found.Add((disk, letter, offset, length));
        return found.ToLookup(f => f.Disk, f => (f.Letter, f.Offset, f.Length));
    }

    static List<(int Disk, long Offset, long Length)> Extents(string volume)
    {
        var list = new List<(int, long, long)>();
        using var h = Native.Open(volume, 0);
        if (h.IsInvalid || Native.Query(h, Native.VolumeGetDiskExtents, default, 1024) is not { Length: >= 32 } raw) return list;
        var count = BinaryPrimitives.ReadInt32LittleEndian(raw);
        for (var i = 0; i < count && 8 + 24 * (i + 1) <= raw.Length; i++)
        {
            var e = raw.AsSpan(8 + 24 * i);
            list.Add((BinaryPrimitives.ReadInt32LittleEndian(e), BinaryPrimitives.ReadInt64LittleEndian(e[8..]), BinaryPrimitives.ReadInt64LittleEndian(e[16..])));
        }
        return list;
    }

    public static int DiskOf(string anyPath) =>
        Native.VolumeDevicePath(anyPath) is { } volume && Extents(volume) is { Count: > 0 } e ? e[0].Disk : -1;

    public static IReadOnlyList<int> DisksOf(string anyPath) =>
        Native.VolumeDevicePath(anyPath) is { } volume ? Extents(volume).Select(e => e.Disk).Distinct().ToList() : [];

    static byte[]? Property(SafeFileHandle h, int id)
    {
        Span<byte> query = stackalloc byte[12];
        query.Clear();
        BinaryPrimitives.WriteInt32LittleEndian(query, id);
        return Native.Query(h, Native.StorageQueryProperty, query, 1024);
    }

    internal static (string Model, string Serial, string Bus, bool Removable) Identify(SafeFileHandle h)
    {
        if (Property(h, 0) is not { Length: >= 36 } d) return ("", "", "", false);
        string Text(int field)
        {
            var at = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(field));
            if (at <= 0 || at >= d.Length) return "";
            var end = Array.IndexOf(d, (byte)0, at);
            return Encoding.ASCII.GetString(d, at, (end < 0 ? d.Length : end) - at).Trim();
        }
        var bus = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(28));
        var model = string.Join(' ', new[] { Text(12), Text(16) }.Where(s => s.Length > 0));
        return (model, Text(24), bus > 0 && bus < Buses.Length ? Buses[bus] : "", d[10] != 0);
    }

    static IEnumerable<(long Offset, long Length, string Type)> Layout(SafeFileHandle h)
    {
        if (Native.Query(h, Native.GetDriveLayoutEx, default, 48 + 144 * 128) is not { Length: >= 48 } raw) yield break;
        var gpt = BinaryPrimitives.ReadInt32LittleEndian(raw) == 1;
        var count = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(4));
        for (var i = 0; i < count && 48 + 144 * (i + 1) <= raw.Length; i++)
        {
            var e = raw.AsSpan(48 + 144 * i, 144);
            var offset = BinaryPrimitives.ReadInt64LittleEndian(e[8..]);
            var length = BinaryPrimitives.ReadInt64LittleEndian(e[16..]);
            if (length <= 0 || offset <= 0 && !gpt && e[32] == 0) continue;
            yield return (offset, length, gpt ? GptName(new Guid(e.Slice(32, 16))) : "");
        }
    }

    static string GptName(Guid type) => type.ToString() switch
    {
        "c12a7328-f81f-11d2-ba4b-00a0c93ec93b" => "EFI",
        "e3c9e316-0b5c-4db8-817d-f92df00215ae" => "MSR",
        "de94bba4-06d1-4d40-a16a-bfd50179d6ac" => "Recovery",
        "0fc63daf-8483-4772-8e79-3d69d8477de4" => "Linux",
        _ => ""
    };
}
