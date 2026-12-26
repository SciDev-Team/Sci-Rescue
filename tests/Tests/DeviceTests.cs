using System.Diagnostics;
using SciRescue.Engine.IO;

namespace SciRescue.Tests;

/// <summary>Uses a mounted ISO as a real Windows device that can be pulled out and plugged back in, without administrator rights.</summary>
static class DeviceTests
{
    static string Shell(string command)
    {
        using var p = Process.Start(new ProcessStartInfo("powershell", ["-NoProfile", "-Command", command]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var text = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return text;
    }

    static void WriteIsoHeader(byte[] d)
    {
        d.AsSpan(0, 20 * 2048).Clear();
        void Both(int at, int value, int size)
        {
            for (var i = 0; i < size; i++) d[at + i] = d[at + size * 2 - 1 - i] = (byte)(value >> i * 8);
        }
        var p = 16 * 2048;
        d[p] = 1;
        "CD001\u0001"u8.CopyTo(d.AsSpan(p + 1));
        d.AsSpan(p + 8, 64).Fill((byte)' ');
        Both(p + 80, d.Length / 2048, 4);
        Both(p + 120, 1, 2);
        Both(p + 124, 1, 2);
        Both(p + 128, 2048, 2);
        foreach (var at in new[] { p + 156, 19 * 2048, 19 * 2048 + 34 })
        {
            d[at] = 34;
            Both(at + 2, 19, 4);
            Both(at + 10, 2048, 4);
            d[at + 25] = 2;
            Both(at + 28, 1, 2);
            d[at + 32] = 1;
        }
        d[19 * 2048 + 34 + 33] = 1;
        d[17 * 2048] = 255;
        "CD001\u0001"u8.CopyTo(d.AsSpan(17 * 2048 + 1));
    }

    public static void PullAndReplug()
    {
        var iso = Path.Combine(Directory.CreateTempSubdirectory("scirescue").FullName, "device.iso");
        var data = new byte[24 << 20];
        new Random(2).NextBytes(data);
        WriteIsoHeader(data);
        File.WriteAllBytes(iso, data);
        string Mount() => Shell($"(Mount-DiskImage -ImagePath '{iso}' -PassThru | Get-DiskImage).DevicePath");
        var path = Mount();
        try
        {
            Check.That(path.StartsWith(@"\\.\"), "mounted as " + path);
            using var stop = new CancellationTokenSource();
            using var device = new DeviceSource(path, new DriveIdentity("", "", data.Length, "", 0), 2048, stop.Token);
            var changes = new List<bool>();
            device.ConnectionChanged += changes.Add;

            var odd = new byte[70001];
            Check.Same(ReadStatus.Ok, device.Read(12345, odd), "unaligned read");
            Check.That(odd.AsSpan().SequenceEqual(data.AsSpan(12345, odd.Length)), "unaligned bytes");
            var tail = new byte[5000];
            Check.Same(ReadStatus.Damaged, device.Read(data.Length - 3000, tail), "read past the end");
            Check.That(tail.AsSpan(0, 3000).SequenceEqual(data.AsSpan(data.Length - 3000)), "last bytes");

            Shell($"Dismount-DiskImage -ImagePath '{iso}'");
            Check.Same(ReadStatus.Dropped, device.Read(1 << 20, new byte[4096], ReadOptions.DontWait), "preview does not wait for a missing drive");
            Check.That(!device.Connected, "knows it is gone");
            var waiting = Task.Run(() => device.Read(1 << 20, new byte[1 << 20]));
            Check.That(!waiting.Wait(2500), "the scan waits");
            path = Mount();
            Check.That(waiting.Wait(15000) && waiting.Result == ReadStatus.Dropped, "the scan hears that the read was cut off");
            var again = new byte[1 << 20];
            Check.Same(ReadStatus.Ok, device.Read(3 << 20, again), "reads again after coming back");
            Check.That(again.AsSpan().SequenceEqual(data.AsSpan(3 << 20, again.Length)), "same bytes after coming back");
            Check.That(changes is [false, true], $"events: {string.Join(", ", changes)}");

            Shell($"Dismount-DiskImage -ImagePath '{iso}'");
            var last = Task.Run(() => { try { device.Read(0, new byte[4096]); return "read"; } catch (OperationCanceledException) { return "stopped"; } });
            Thread.Sleep(600);
            stop.Cancel();
            Check.That(last.Wait(8000) && last.Result == "stopped", "stop works while the drive is away");
        }
        finally
        {
            Shell($"Dismount-DiskImage -ImagePath '{iso}'");
            File.Delete(iso);
        }
    }

    public static void Listing()
    {
        var drives = Drives.List();
        Check.That(drives.Count > 0 && drives.All(d => d.Length > 0 && d.SectorSize >= 512), "drives have a size");
        Check.Same(1, drives.Count(d => d.System), "one system drive");
        Check.That(Drives.DiskOf(Environment.SystemDirectory) == drives.Single(d => d.System).Number, "system disk number");
        foreach (var d in drives) Console.WriteLine($"  {d.Number} {d.Model} {d.Bus} {d.Length >> 30} GB ssd={d.SolidState} trim={d.Trim} parts={d.Volumes.Count}");
    }
}
