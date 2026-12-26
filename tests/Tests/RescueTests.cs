using System.Security.Cryptography;
using SciRescue.Engine;
using SciRescue.Engine.IO;
using SciRescue.Engine.Recovery;
using SciRescue.Engine.Scanning;

namespace SciRescue.Tests;

static class RescueTests
{
    static string Temp() => Directory.CreateTempSubdirectory("scirescue").FullName;

    static bool Touches(FoundFile f, long at) => f.FirstOffset <= at && at < f.FirstOffset + f.Size;

    public static void FailingDrive(string corpus)
    {
        var (image, files) = CarvingTests.Spread(corpus, 11);
        long[] fatal = [3_000_000, 14_123_456];
        (long, long)[] bad = [(8_000_000 / 4096 * 4096, 8_000_000 / 4096 * 4096 + 8192)];
        var folder = Temp();
        var copy = Path.Combine(folder, "copy.img");
        var drive = new FakeDrive(image, bad, fatal);
        using (var job = FakeDrive.Scan(drive, ScanMode.Rescue, copy))
        {
            Check.That(drive.Drops <= 3, $"dropped {drive.Drops} times for 2 spots");
            Check.That(drive.TimesRead.Values.Max() <= 24, $"one megabyte was read {drive.TimesRead.Values.Max()} times");
            var found = job.Results.Snapshot();
            foreach (var (name, data, at) in files)
            {
                var hurt = fatal.Any(f => f / 262144 * 262144 < at + data.Length && f + 262144 > at) || bad.Any(b => b.Item1 < at + data.Length && b.Item2 > at);
                var hit = found.FirstOrDefault(f => f.FirstOffset == at);
                if (!hurt) Check.That(hit is { Condition: Condition.Good } && hit.Size == data.Length, $"{name}: untouched by the damage but {hit?.Condition.ToString() ?? "missing"}");
                else Console.WriteLine($"  {name} crosses the damage: {hit?.Condition.ToString() ?? "missing"} {hit?.Reason}");
                if (hurt && hit is not null && bad.Concat(fatal.Select(f => (f, f + 1))).Any(b => b.Item1 < at + data.Length && b.Item2 > at)) Check.That(hit.Condition != Condition.Good, $"{name}: has a hole but is called good");
            }
            var status = job.Status();
            Check.Same(8192L + 2 * 262144, status.Bad, "only the bad sectors and the two fatal steps are given up");
            Check.Same(0L, status.Skipped, "nothing stays skipped");
            Check.Same((long)image.Length, job.Map.Total(Coverage.Read) + job.Map.Total(Coverage.Bad), "everything is accounted for");
            foreach (var s in job.Map.Snapshot().Where(s => s.State == Coverage.Read))
            {
                var part = new byte[s.Length];
                job.View!.Read(s.Start, part);
                Check.That(part.AsSpan().SequenceEqual(image.AsSpan((int)s.Start, (int)s.Length)), $"copy matches at {s.Start}");
            }
        }
        Directory.Delete(folder, true);
    }

    public static void DataFirst()
    {
        var data = new byte[320 << 20];
        new Random(4).NextBytes(data.AsSpan(0, 20 << 20));
        new Random(5).NextBytes(data.AsSpan(200 << 20, 40 << 20));
        var drive = new FakeDrive(data);
        var target = new ScanTarget("fake", "", "Fake", data.Length, 512, 0, null, -1);
        var folder = Temp();
        using (var job = new ScanJob(new ScanRequest(target, ScanMode.Rescue, FakeDrive.All, Path.Combine(folder, "copy.img"), false, false, true)) { Fake = drive })
        {
            using var ended = new ManualResetEventSlim();
            job.Ended += ended.Set;
            job.Start();
            Check.That(ended.Wait(60000), "finishes");
            Check.Same((long)data.Length, job.Map.Total(Coverage.Read), "everything is read in the end");
        }
        var order = drive.Big.Select(at => at >> 26).Distinct().ToList();
        Check.That(order.SequenceEqual([3L, 0, 4, 2, 1]), "regions were read in the order " + string.Join(", ", order));
        Directory.Delete(folder, true);
    }

    sealed class SlowDrive(byte[] data, int stopAfter) : Source
    {
        readonly FakeDrive _inner = new(data);
        public Action? Reached;
        int _left = stopAfter;
        public override long Length => _inner.Length;
        public override ReadStatus Read(long offset, Span<byte> buffer, ReadOptions options = ReadOptions.None, List<Extent>? bad = null)
        {
            if (buffer.Length >= 1 << 20 && --_left == 0) Reached?.Invoke();
            return _inner.Read(offset, buffer, options, bad);
        }
        public override void Dispose() { }
    }

    public static void StopAndContinue(string corpus)
    {
        var (image, files) = CarvingTests.Spread(corpus, 12);
        var folder = Temp();
        var drive = new SlowDrive(image, 4);
        var target = new ScanTarget("fake", "", "Fake", image.Length, 512, 0, null, -1);
        var session = new Session("test", folder);
        int before;
        using (var job = new ScanJob(new ScanRequest(target, ScanMode.Deep, FakeDrive.All, null, false, false)) { Fake = drive })
        {
            using var ended = new ManualResetEventSlim();
            job.Ended += ended.Set;
            drive.Reached = job.Stop;
            job.Start();
            Check.That(ended.Wait(20000), "stops");
            Check.Same(Phase.Stopped, job.Status().Phase, "phase after stop");
            before = job.Results.Snapshot().Count;
            Check.That(before > 0 && before < files.Count, $"{before} of {files.Count} found before the stop");
            session.Save(job);
        }
        var info = Session.List(folder).Single();
        Check.That(!info.Complete && info.Read > 0 && info.Read < info.Total, "the list shows an unfinished scan");

        var loaded = session.Load();
        using (var job = new ScanJob(loaded.Request, loaded.Map, loaded.Elapsed, loaded.Pending) { Fake = new FakeDrive(image) })
        {
            foreach (var f in loaded.Results.Snapshot()) job.Results.Add(f);
            using var ended = new ManualResetEventSlim();
            job.Ended += ended.Set;
            job.Start();
            Check.That(ended.Wait(20000), "finishes");
            var found = job.Results.Snapshot();
            foreach (var (name, data, at) in files)
            {
                var same = found.Where(f => f.FirstOffset == at).ToList();
                Check.Same(1, same.Count, $"{name}: listed once after continuing");
                Check.That(same.Any(f => f.Size == data.Length && f.Condition == Condition.Good), $"{name}: {same.FirstOrDefault()?.Size} of {data.Length}, {same.FirstOrDefault()?.Condition}");
            }
        }
        Directory.Delete(folder, true);
    }

    public static void Saving(string corpus)
    {
        var (image, files) = CarvingTests.Spread(corpus, 13);
        var folder = Temp();
        using var job = FakeDrive.Scan(new FakeDrive(image, [(files[2].At + 4096, files[2].At + 8192)]), ScanMode.Deep);
        var list = job.Results.Snapshot();
        var hostile = new FoundFile { Name = "..\\..\\CON.txt", Ext = "txt", Size = 5, Inline = "hello"u8.ToArray(), Origin = Origin.Deleted, Folder = new Folder("..", new Folder("a:b", null)) };
        list.Add(hostile);
        list.Add(new FoundFile { Name = "..\\..\\CON.txt", Ext = "txt", Size = 5, Inline = "again"u8.ToArray(), Origin = Origin.Deleted, Folder = hostile.Folder });
        var save = new Recoverer(job.View!, list, new RecoverRequest(folder, Layout.Original, true));
        using var ended = new ManualResetEventSlim();
        save.Ended += ended.Set;
        save.Start();
        Check.That(ended.Wait(60000), "finishes");
        Check.Same(list.Count, save.Log.Count, "log rows");
        foreach (var s in save.Log) Check.That(s.Outcome != Outcome.Failed && s.Path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) && File.Exists(s.Path), $"{s.File.Name}: {s.Outcome} {s.Error} {s.Path}");
        Check.Same(1, save.Status().Gaps, "files with gaps");
        Check.Same(4096L, save.Log.Single(s => s.Outcome == Outcome.SavedWithGaps).MissingBytes, "missing bytes");
        foreach (var (name, data, at) in files.Where((_, i) => i != 2))
        {
            var s = save.Log.FirstOrDefault(s => s.File.FirstOffset == at);
            Check.That(s is not null && File.ReadAllBytes(s.Path).AsSpan().SequenceEqual(data), $"{name}: saved bytes");
            Check.Same(Convert.ToHexStringLower(SHA256.HashData(data)), s?.Hash, $"{name}: hash");
        }
        var odd = save.Log.Where(s => s.File.Size == 5).Select(s => s.Path[(folder.Length + 1)..]).ToList();
        Check.That(odd.Distinct().Count() == 2 && odd.All(p => p.StartsWith("a_b\\_\\")), $"hostile names: {string.Join(" | ", odd)}");
        var report = Report.Write(save, "Test drive");
        Check.That(File.ReadAllText(report).Contains("bytes could not be read") && File.Exists(Path.ChangeExtension(report, ".csv")), "report");
        Check.That(!Directory.EnumerateFiles(folder, "*.part", SearchOption.AllDirectories).Any(), "no leftovers");
        Directory.Delete(folder, true);
    }

    public static void VideoFrames(string corpus)
    {
        foreach (var name in new[] { "clip.mp4", "phone.mov", "fast.mp4", "letter.docx" })
        {
            var data = File.ReadAllBytes(Path.Combine(corpus, name));
            var file = new FoundFile { Name = name, Ext = Path.GetExtension(name)[1..], Size = data.Length, Extents = [new Extent(0, data.Length)] };
            var whole = DeepCheck.Run(file, new ContentStream(new FakeDrive(data), file), 64, default);
            Check.That(whole is { Checked: > 4 } && whole.Intact == whole.Checked, $"{name}: intact file gives {whole}");
            if (name == "letter.docx") continue;
            new Random(1).NextBytes(data.AsSpan(data.Length / 2, 100000));
            var hurt = DeepCheck.Run(file, new ContentStream(new FakeDrive(data), file), 64, default);
            Check.That(hurt is not null && hurt.Intact < hurt.Checked && hurt.Intact > hurt.Checked / 3, $"{name}: damaged file gives {hurt}");
        }
    }
}
