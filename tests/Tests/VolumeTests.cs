using System.Text;
using SciRescue.Engine;
using SciRescue.Engine.Recovery;
using SciRescue.Engine.Scanning;

namespace SciRescue.Tests;

static class VolumeTests
{
    static byte[] Jpeg(int size, int seed)
    {
        var d = new byte[size];
        new Random(seed).NextBytes(d);
        for (var i = 0; i < size - 1; i++) if (d[i] == 0xFF) d[i + 1] = 0;
        byte[] head = [0xFF, 0xD8, 0xFF, 0xC0, 0, 11, 8, 0, 90, 0, 120, 1, 1, 0x11, 0, 0xFF, 0xDA, 0, 8, 1, 1, 0, 0, 63, 0];
        head.CopyTo(d, 0);
        d[^2] = 0xFF; d[^1] = 0xD9;
        return d;
    }

    static void Expect(ScanJob job, string path, byte[]? content, Origin origin, Condition condition, Reason reason = Reason.None)
    {
        var hit = job.Results.Snapshot().FirstOrDefault(f => ((f.Folder?.Path is { Length: > 0 } p ? p + "\\" : "") + f.Name).Equals(path, StringComparison.OrdinalIgnoreCase));
        if (hit is null) { Check.That(false, $"{path}: missing. Have: {string.Join(" | ", job.Results.Snapshot().Select(f => f.Folder?.Path + "\\" + f.Name))}"); return; }
        Check.Same(origin, hit.Origin, path + ": origin");
        Check.Same(condition, hit.Condition, path + ": condition");
        if (reason != Reason.None) Check.Same(reason, hit.Reason, path + ": reason");
        if (content is null) return;
        var copy = new byte[hit.Size];
        Content.Read(job.View!, hit, 0, copy);
        Check.That(copy.AsSpan().SequenceEqual(content), path + ": bytes");
    }

    public static void ExFat()
    {
        var disk = new ExFatDisk(16 << 20);
        byte[] a = Jpeg(50000, 1), b = Jpeg(90000, 2), c = Jpeg(30000, 3), d = Jpeg(60000, 4), over = Jpeg(60000, 5);
        var dcim = disk.Folder(disk.Root, "DCIM");
        var gone = disk.Folder(disk.Root, "سفر شمال با خانواده تابستان");
        disk.File(dcim, "kept.jpg", a);
        var one = disk.File(dcim, "یک عکس با اسم خیلی طولانی.jpg", b);
        var two = disk.File(dcim, "pieces.jpg", c, [500, 502, 504, 501, 503, 505, 507, 506]);
        var three = disk.File(gone, "inside.jpg", d);
        var four = disk.File(dcim, "overwritten.jpg", d, null, new DateTime(2026, 1, 1));
        disk.Delete(one.Slot, one.Clusters);
        disk.Delete(two.Slot, two.Clusters);
        disk.Delete(three.Slot, three.Clusters);
        disk.DeleteFolder(disk.Root, gone);
        disk.Delete(four.Slot, four.Clusters);
        disk.File(dcim, "newer.jpg", over, four.Clusters);

        using (var job = FakeDrive.Scan(new FakeDrive(disk.Data), ScanMode.Quick))
        {
            Expect(job, "DCIM\\kept.jpg", a, Origin.Existing, Condition.Good);
            Expect(job, "DCIM\\یک عکس با اسم خیلی طولانی.jpg", b, Origin.Deleted, Condition.Good);
            Expect(job, "DCIM\\pieces.jpg", c, Origin.Deleted, Condition.Good);
            Expect(job, "سفر شمال با خانواده تابستان\\inside.jpg", d, Origin.Deleted, Condition.Good);
            Check.Same("TEST (exFAT)", job.Status().Volumes.Single(), "label");
            Check.That(job.Results.Snapshot().All(f => f.Name != "overwritten.jpg"), "a dead entry that points at a live file of the same size is an echo");
        }

        var longer = disk.File(dcim, "partly.jpg", Jpeg(80000, 9), null, new DateTime(2026, 1, 1));
        disk.Delete(longer.Slot, longer.Clusters);
        disk.File(dcim, "small.jpg", Jpeg(4000, 10), [longer.Clusters[7]]);
        using (var job = FakeDrive.Scan(new FakeDrive(disk.Data), ScanMode.Quick))
            Expect(job, "DCIM\\partly.jpg", null, Origin.Deleted, Condition.Partial, Reason.PartlyOverwritten);

        disk.QuickFormat();
        using (var job = FakeDrive.Scan(new FakeDrive(disk.Data), ScanMode.Deep))
        {
            var names = job.Results.Snapshot().Select(f => f.Name).ToHashSet();
            foreach (var n in new[] { "kept.jpg", "یک عکس با اسم خیلی طولانی.jpg", "inside.jpg" }) Check.That(names.Contains(n), $"{n} survives a quick format with its name");
            var kept = job.Results.Snapshot().First(f => f.Name == "kept.jpg");
            Check.Same(Origin.Lost, kept.Origin, "kept.jpg after format");
            Check.Same(1, job.Results.Snapshot().Count(f => f.FirstOffset == kept.FirstOffset), "found by name and by content is one file");
        }
    }

    public static void Ntfs()
    {
        var disk = new NtfsDisk(24 << 20);
        byte[] a = Jpeg(50000, 1), b = Jpeg(300000, 2), c = Jpeg(200000, 3), d = Jpeg(90000, 4);
        var text = Encoding.UTF8.GetBytes("a short note kept inside the record");
        var log = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 20000).Select(i => $"line {i % 97} ok\n")));
        var mixed = new byte[500000];
        new Random(8).NextBytes(mixed.AsSpan(70000, 80000));
        log.AsSpan(0, 60000).CopyTo(mixed);
        log.AsSpan(0, 90000).CopyTo(mixed.AsSpan(400000));

        var docs = disk.Folder(5, "Documents");
        var trip = disk.Folder(docs, "Trip");
        disk.File(docs, "alive.jpg", a);
        var one = disk.File(trip, "beach.jpg", b, 5);
        var split = disk.File(docs, "split.jpg", c, 6, split: true);
        var note = disk.Small(docs, "note.txt", text);
        var packed = disk.Compressed(docs, "packed.log", log);
        var holes = disk.Compressed(docs, "holes.log", mixed);
        var lost = disk.File(docs, "damaged.jpg", d);
        disk.Delete(one.Number, one.Runs);
        disk.Delete(trip);
        disk.Delete(split.Number, split.Runs);
        disk.Delete(note);
        disk.Delete(packed.Number, packed.Runs);
        disk.Delete(holes.Number, holes.Runs);
        disk.Delete(lost.Number, lost.Runs);
        disk.Overwrite(lost.Runs[0].Lcn, Jpeg(20000, 6));

        var bin = disk.Folder(5, "$Recycle.Bin");
        var user = disk.Folder(bin, "S-1-5-21-1");
        disk.File(user, "$RABC123.jpg", c);
        var path = "D:\\Photos\\Nowruz\\عید.jpg\0";
        disk.Small(user, "$IABC123.jpg", [.. BitConverter.GetBytes(2L), .. BitConverter.GetBytes((long)c.Length), .. BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()), .. BitConverter.GetBytes(path.Length), .. Encoding.Unicode.GetBytes(path)]);

        using (var job = FakeDrive.Scan(new FakeDrive(disk.Data), ScanMode.Quick))
        {
            Expect(job, "Documents\\alive.jpg", a, Origin.Existing, Condition.Good);
            Expect(job, "Documents\\Trip\\beach.jpg", b, Origin.Deleted, Condition.Good);
            Expect(job, "Documents\\split.jpg", c, Origin.Deleted, Condition.Good);
            Expect(job, "Documents\\note.txt", text, Origin.Deleted, Condition.Good);
            Expect(job, "Documents\\packed.log", log, Origin.Deleted, Condition.Unknown);
            Expect(job, "Documents\\holes.log", mixed, Origin.Deleted, Condition.Unknown);
            Expect(job, "Documents\\damaged.jpg", null, Origin.Deleted, Condition.Damaged, Reason.PartlyOverwritten);
            Expect(job, "Photos\\Nowruz\\عید.jpg", c, Origin.Deleted, Condition.Good);
            Check.That(job.Results.Snapshot().All(f => !f.Name.StartsWith('$')), "no $ files in the list");
        }

        var moved = new byte[disk.Data.Length + (1 << 20)];
        var shifted = new NtfsDisk(moved.Length, 1 << 20);
        var album = shifted.Folder(5, "Album");
        shifted.File(album, "first.jpg", a);
        shifted.File(album, "second.jpg", b, 4);
        shifted.Data.CopyTo(moved, 0);
        moved.AsSpan(1 << 20, 512).Clear();
        moved.AsSpan(moved.Length - 512).Clear();
        using (var job = FakeDrive.Scan(new FakeDrive(moved), ScanMode.Deep))
        {
            Expect(job, "Album\\first.jpg", a, Origin.Lost, Condition.Good);
            Expect(job, "Album\\second.jpg", b, Origin.Lost, Condition.Good);
        }

        shifted.Data.CopyTo(moved, 0);
        moved.AsSpan(1 << 20, 512).Clear();
        using (var job = FakeDrive.Scan(new FakeDrive(moved), ScanMode.Deep))
            Expect(job, "Album\\second.jpg", b, Origin.Lost, Condition.Good);
    }

    public static void CameraNames()
    {
        foreach (var (name, folder, first) in new[] { ("_MG_4100", false, 'I'), ("_SC01234", false, 'D'), ("_VI_0012", false, 'M'), ("_OPR0007", false, 'G'), ("_CIM", true, 'D'), ("_00CANON", true, '1'), ("_ETTER", false, '_'), ("_MG_test", false, '_'), ("_", false, '_') })
            Check.Same(first, Engine.FileSystems.Fat.FirstLetter(name, folder), name);
    }

    public static void Fat(string image, string expected)
    {
        var data = File.ReadAllBytes(image);
        Verify(data, image, expected);
        for (var i = 0; i + 32 <= data.Length; i += 32)
            if (data[i] == 0xE5 && data[i + 11] is 0x20 or 0x10 && data[i + 8] is (byte)'J' or (byte)'M' or (byte)' ' or (byte)'D') data[i + 20] = data[i + 21] = 0;
        Verify(data, image, expected);
    }

    static void Verify(byte[] data, string image, string expected)
    {
        using var job = FakeDrive.Scan(new FakeDrive(data), ScanMode.Quick);
        foreach (var line in File.ReadAllLines(expected))
        {
            var p = line.Split('\t');
            Expect(job, p[0], File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(image)!, p[1])), Enum.Parse<Origin>(p[2]), Enum.Parse<Condition>(p[3]));
        }
    }
}
