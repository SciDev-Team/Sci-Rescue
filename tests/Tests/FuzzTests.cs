using System.Diagnostics;
using SciRescue.Engine;
using SciRescue.Engine.Scanning;

namespace SciRescue.Tests;

static class FuzzTests
{
    static byte[] Volume(int kind)
    {
        var content = new byte[60000];
        new Random(kind).NextBytes(content);
        if (kind == 0)
        {
            var e = new ExFatDisk(6 << 20);
            for (var i = 0; i < 6; i++) { var f = e.Folder(e.Root, "folder " + i); e.File(f, "photo.jpg", content); var x = e.File(f, "gone.jpg", content); e.Delete(x.Slot, x.Clusters); }
            return e.Data;
        }
        var n = new NtfsDisk(8 << 20);
        for (var i = 0; i < 6; i++) { var f = n.Folder(5, "folder " + i); n.File(f, "photo.jpg", content, 3); var x = n.File(f, "gone.jpg", content, 2, i % 2 == 0); n.Delete(x.Number, x.Runs); n.Compressed(f, "log.txt", new byte[200000]); }
        return n.Data;
    }

    public static void BrokenVolumes()
    {
        var clean = new[] { Volume(0), Volume(1) };
        long slowest = 0;
        Parallel.For(0, 240, new ParallelOptions { MaxDegreeOfParallelism = 4 }, round =>
        {
            var random = new Random(round);
            var data = (byte[])clean[round % 2].Clone();
            for (var i = 0; i < 1 + round * 4; i++)
            {
                var at = random.Next(5) == 0 ? random.Next(data.Length) : random.Next(200_000);
                if (at is 3 or 510 or 511) continue;
                data[at] = random.Next(3) switch { 0 => 0xFF, 1 => 0, _ => (byte)random.Next(256) };
            }
            var one = Stopwatch.StartNew();
            try
            {
                using var job = FakeDrive.Scan(new FakeDrive(data), round % 3 == 0 ? ScanMode.Quick : ScanMode.Deep);
                foreach (var f in job.Results.Snapshot()) if (f.Extents.Any(e => e.Offset >= 0 && e.Offset + e.Length > data.Length)) throw new InvalidDataException($"{f.Name} points outside the drive");
            }
            catch (Exception e) { lock (clean) Check.That(false, $"round {round}: {e.GetType().Name} {e.Message} {e.StackTrace?.Split('\n').FirstOrDefault()}"); }
            lock (clean) slowest = Math.Max(slowest, one.ElapsedMilliseconds);
        });
        Check.That(slowest < 20000, $"slowest round took {slowest} ms");
        Console.WriteLine($"  240 broken volumes, slowest {slowest} ms");
    }

    public static void ManyFiles()
    {
        var results = new Results();
        var folders = Enumerable.Range(0, 2000).Select(i => new Folder($"folder {i}", new Folder("root", null))).ToArray();
        var random = new Random(1);
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 500_000; i++)
            results.Add(new FoundFile { Name = $"IMG_{i:D6}.jpg", Ext = "jpg", Size = random.Next(1 << 24), Folder = folders[i % 2000], Category = (Category)(i % 6), Extents = [new Extent(i * 65536L, 65536)] });
        var add = watch.ElapsedMilliseconds;
        watch.Restart();
        var all = results.Query(new Filter { Sort = "size", Descending = true });
        var query = watch.ElapsedMilliseconds;
        watch.Restart();
        results.Counts(false, true);
        var count = watch.ElapsedMilliseconds;
        watch.Restart();
        results.Select(all, true);
        Check.Same(500_000, results.Selection.Count, "all selected");
        Console.WriteLine($"  500,000 files: add {add} ms, sort {query} ms, count {count} ms, select {watch.ElapsedMilliseconds} ms");
        Check.That(query < 3000 && count < 1500, "stays responsive");
    }
}
