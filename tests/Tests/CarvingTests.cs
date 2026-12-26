using SciRescue.Engine;
using SciRescue.Engine.Recovery;
using SciRescue.Engine.Scanning;

namespace SciRescue.Tests;

static class CarvingTests
{
    static readonly Dictionary<string, string> Aliases = new() { ["vob"] = "mpg", ["tiff"] = "tif" };

    public static (byte[] Image, List<(string Name, byte[] Data, int At)> Files) Spread(string corpus, int seed, Func<string, bool>? pick = null)
    {
        var random = new Random(seed);
        var files = Directory.GetFiles(corpus).Where(f => pick?.Invoke(Path.GetFileName(f)) != false).OrderBy(_ => random.Next()).Select(f => (Name: Path.GetFileName(f), Data: File.ReadAllBytes(f))).ToList();
        var image = new byte[files.Sum(f => (long)f.Data.Length + 40 * 4096)];
        random.NextBytes(image);
        var placed = new List<(string, byte[], int)>();
        var at = 0;
        foreach (var (name, data) in files)
        {
            at += random.Next(1, 20) * 4096;
            data.CopyTo(image, at);
            var end = at + data.Length;
            var next = (end + 4095) / 4096 * 4096;
            image.AsSpan(end, next - end).Clear();
            placed.Add((name, data, at));
            at = next;
        }
        return (image, placed);
    }

    public static void RealFiles(string corpus)
    {
        for (var seed = 1; seed <= 2; seed++)
        {
            var (image, files) = Spread(corpus, seed);
            using var job = FakeDrive.Scan(new FakeDrive(image), ScanMode.Deep);
            var found = job.Results.Snapshot();
            foreach (var (name, data, at) in files)
            {
                var hit = found.FirstOrDefault(f => f.FirstOffset == at);
                if (hit is null) { Check.That(false, $"{name}: not found"); continue; }
                var ext = Path.GetExtension(name)[1..];
                Check.Same(Aliases.GetValueOrDefault(ext, ext), hit.Ext, $"{name}: type");
                Check.Same((long)data.Length, hit.Size, $"{name}: size");
                Check.Same(Condition.Good, hit.Condition, $"{name}: condition ({hit.Reason})");
                if (seed > 1) continue;
                var copy = new byte[hit.Size];
                Content.Read(job.View!, hit, 0, copy);
                Check.That(copy.SequenceEqual(data), $"{name}: bytes");
                Console.WriteLine($"  {name,-16} {hit.Ext,-5} {hit.Width}x{hit.Height} {hit.Seconds:0.0}s {hit.Camera} {hit.Modified:s}");
            }
            var starts = files.Select(f => (long)f.At).ToHashSet();
            foreach (var f in found.Where(f => !starts.Contains(f.FirstOffset))) Check.That(false, $"invented {f.Name} at {f.FirstOffset}, {f.Size} bytes, {f.Condition}");
        }
    }

    public static void Damaged(string corpus)
    {
        var random = new Random(5);
        foreach (var name in new[] { "photo1.jpg", "restart.jpg", "shot.png", "clip.mp4", "plain.zip", "phone.mov" })
        {
            var data = File.ReadAllBytes(Path.Combine(corpus, name));
            var image = new byte[data.Length + (1 << 20)];
            data.CopyTo(image, 8192);
            var half = 8192 + data.Length / 2 / 4096 * 4096;
            random.NextBytes(image.AsSpan(half, 1 << 18));
            if (name is "clip.mp4" or "phone.mov") Array.Clear(image, half, image.Length - half);
            using var job = FakeDrive.Scan(new FakeDrive(image), ScanMode.Deep);
            var hit = job.Results.Snapshot().FirstOrDefault(f => f.FirstOffset == 8192);
            if (name == "plain.zip")
            {
                var deep = DeepCheck.Run(hit!, new ContentStream(job.View!, hit!), 64, default);
                Check.That(deep is { Checked: 3 } && deep.Intact < 3, $"{name}: deep check says {deep}");
                continue;
            }
            Check.That(hit is null || hit.Condition is Condition.Damaged or Condition.Partial, $"{name}: broken in the middle but reported {hit?.Condition}");
        }
    }
}
