using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SciRescue.Engine;
using SciRescue.Engine.IO;
using SciRescue.Engine.Recovery;
using SciRescue.Engine.Scanning;

namespace SciRescue.App;

sealed partial class Bridge
{
    bool _withExisting;

    ScanJob Job => _job ?? throw new Refusal("idle");

    public FoundFile? Find(int id) => _job?.Results.Get(id);

    public Source? Reader => _job?.Preview;

    object Query(JsonElement a)
    {
        var job = Job;
        T[]? Many<T>(string name) where T : struct, Enum => a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Select(x => Enum.Parse<T>(x.GetString()!, true))] : null;
        long? Long(string name) => a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;
        var existing = Flag(a, "existing");
        if (existing != _withExisting || Flag(a, "hideTiny") != _settings.HideTiny) { _withExisting = existing; _settings.HideTiny = Flag(a, "hideTiny"); _countedRevision = -1; }
        var filter = new Filter
        {
            Categories = Many<Category>("categories"),
            Origins = Many<Origin>("origins") ?? (existing ? null : [Origin.Deleted, Origin.Lost, Origin.Content]),
            Conditions = Many<Condition>("conditions"),
            Text = Text(a, "text"), Folder = Text(a, "folder"), RegionStart = Long("from"), RegionEnd = Long("to"),
            HideTiny = _settings.HideTiny, SelectedOnly = Flag(a, "selectedOnly"), Sort = Text(a, "sort") ?? "found", Descending = Flag(a, "descending")
        };
        var revision = job.Results.Revision;
        var order = job.Results.Query(filter);
        _order = order;
        return new { count = order.Length, revision };
    }

    object Page(JsonElement a)
    {
        var results = Job.Results;
        var order = _order;
        int from = Math.Clamp(Number(a, "from"), 0, order.Length), count = Math.Clamp(Number(a, "count"), 0, 600);
        return order.Skip(from).Take(count).Select(results.Get).Select(f => f is null ? null : Row(f, results)).ToArray();
    }

    static object Row(FoundFile f, Results results) => new
    {
        id = f.Id, name = f.Name, ext = f.Ext, type = f.Category, size = f.Size, date = f.Modified, origin = f.Origin, condition = f.Condition,
        folder = f.Origin == Origin.Content ? null : f.Folder?.Path ?? "", w = f.Width, h = f.Height, seconds = f.Seconds, on = results.IsSelected(f.Id)
    };

    object Folders(JsonElement a) => Job.Results.Folders(Flag(a, "existing")).Take(20000).Select(f => new { path = f.Path, count = f.Count }).ToArray();

    object Select(JsonElement a)
    {
        var results = Job.Results;
        var on = Flag(a, "on");
        if (a.TryGetProperty("ids", out var ids)) results.Select(ids.EnumerateArray().Select(i => i.GetInt32()), on);
        else if (Text(a, "scope") == "query") results.Select(_order, on);
        else if (Text(a, "scope") == "none") results.Select(results.Selected().Select(f => f.Id).ToArray(), false);
        else
        {
            int from = Number(a, "from"), to = Number(a, "to");
            results.Select(_order.Skip(Math.Min(from, to)).Take(Math.Abs(to - from) + 1), on);
        }
        return results.Selection;
    }

    FoundFile Need(JsonElement a) => Find(Number(a, "id", -1)) ?? throw new Refusal("gone");

    object Detail(JsonElement a)
    {
        var f = Need(a);
        return new
        {
            file = Row(f, Job.Results), reason = f.Reason, damage = f.Damage, created = f.Created, camera = f.Camera, inline = f.Inline is not null,
            packed = f.CompressionUnit > 0, pieces = f.Extents.Count(e => e.Offset >= 0), extents = f.Extents.Where(e => e.Offset >= 0).Take(400).Select(e => new[] { e.Offset, e.Length }),
            checkable = DeepCheck.Supports(f), read = Readable(f)
        };
    }

    double Readable(FoundFile f)
    {
        if (Job.Request.Mode != ScanMode.Rescue || !Job.Running || f.Extents.Length == 0) return 1;
        long total = 0, read = 0;
        foreach (var e in f.Extents)
        {
            if (e.Offset < 0) continue;
            total += e.Length;
            read += Job.Map.CountRead(e.Offset, e.Offset + e.Length);
        }
        return total == 0 ? 1 : (double)read / total;
    }

    byte[] Head(FoundFile f, long at, int count)
    {
        var data = new byte[Math.Max(0, Math.Min(count, f.Size - at))];
        if (Reader is { } source) Content.Read(source, f, at, data, ReadOptions.DontWait);
        return data;
    }

    object Hex(JsonElement a)
    {
        var f = Need(a);
        var at = Math.Clamp(a.TryGetProperty("at", out var v) ? v.GetInt64() : 0, 0, Math.Max(0, f.Size - 1)) / 16 * 16;
        return new { at, size = f.Size, data = Convert.ToHexString(Head(f, at, 512)) };
    }

    object Preview(JsonElement a)
    {
        var f = Need(a);
        var data = Head(f, 0, 48 << 10);
        var text = data switch
        {
            [0xFF, 0xFE, ..] => Encoding.Unicode.GetString(data, 2, data.Length - 2 & ~1),
            [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2 & ~1),
            [0xEF, 0xBB, 0xBF, ..] => Encoding.UTF8.GetString(data, 3, data.Length - 3),
            _ => Encoding.UTF8.GetString(data)
        };
        var strange = text.Count(c => c == '\uFFFD' || c < ' ' && c is not ('\r' or '\n' or '\t'));
        return new { text = strange > text.Length / 20 ? null : text, more = f.Size > data.Length };
    }

    object? Check(JsonElement a)
    {
        var f = Need(a);
        if (Reader is not { } source) return null;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        return DeepCheck.Run(f, new ContentStream(source, f), 64, limit.Token);
    }

    object Targets()
    {
        var source = Job.Request.Target.Disk;
        return DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network).Select(d => new
        {
            path = Suggest(d.Name), letter = d.Name.TrimEnd('\\'), label = d.VolumeLabel, free = d.AvailableFreeSpace, length = d.TotalSize, fs = d.DriveFormat,
            same = source >= 0 && Drives.DisksOf(d.Name).Contains(source)
        }).OrderBy(d => d.same).ThenByDescending(d => d.free).ToArray();
    }

    static string Suggest(string root)
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return documents.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? Path.Combine(documents, "Rescued files") : Path.Combine(root, "Rescued files");
    }

    object CheckTarget(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return new { ok = false, reason = "path" };
        path = Path.GetFullPath(path);
        var root = Path.GetPathRoot(path)!;
        if (!Directory.Exists(root)) return new { ok = false, reason = "missing" };
        var disk = Job.Request.Target.Disk;
        if (disk >= 0 && Drives.DisksOf(root).Contains(disk)) return new { ok = false, reason = "samedisk" };
        var free = root.StartsWith(@"\\") ? long.MaxValue : new DriveInfo(root).AvailableFreeSpace;
        var need = Job.Results.Selection.Bytes;
        var fat = !root.StartsWith(@"\\") && new DriveInfo(root).DriveFormat.StartsWith("FAT", StringComparison.OrdinalIgnoreCase) && Job.Results.Selected().Any(f => f.Size >= 4L << 30);
        return new { ok = free > need, reason = free > need ? fat ? "fat32" : null : "full", free, need, path };
    }

    Task<object?> PickTarget(JsonElement a)
    {
        using var dialog = new FolderBrowserDialog { UseDescriptionForTitle = true, Description = _settings.Language == "fa" ? "محل ذخیره‌ی فایل‌ها" : "Where to save the files", ShowNewFolderButton = true };
        return dialog.ShowDialog(_window) == DialogResult.OK ? Work(() => CheckTarget(dialog.SelectedPath)) : Task.FromResult<object?>(null);
    }

    async Task<object?> StartRecover(JsonElement a)
    {
        var job = Job;
        if (_recoverer?.Status().Running == true) throw new Refusal("recovering");
        var path = Path.GetFullPath(Text(a, "path")!);
        var layout = Enum.Parse<Layout>(Text(a, "layout")!, true);
        var verify = Flag(a, "verify");
        _recoverer = await Task.Run(() =>
        {
            var disk = job.Request.Target.Disk;
            if (disk >= 0 && Drives.DisksOf(Path.GetPathRoot(path)!).Contains(disk)) throw new Refusal("samedisk");
            Directory.CreateDirectory(path);
            var source = job.Running && job.Request.Mode == ScanMode.Rescue ? job.Preview! : job.View ?? throw new Refusal("gone");
            return new Recoverer(source, job.Results.Selected(), new RecoverRequest(path, layout, verify));
        });
        var run = _recoverer;
        _settings.Layout = layout.ToString();
        _settings.Save();
        run.Ended += () => Task.Run(() =>
        {
            string? report = null;
            try { if (run.Log.Count > 0) report = Report.Write(run, job.Request.Target.Title); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var failed = run.Log.Where(l => l.Outcome != Outcome.Saved).Take(200).Select(l => new { name = l.File.Name, outcome = l.Outcome, missing = l.MissingBytes, error = l.Error }).ToArray();
            _window.BeginInvoke(() =>
            {
                Send("recovered", new { status = run.Status(), path, report = report is not null, problems = failed });
                if (_recoverer == run) { _recoverer = null; _finished = (path, report); }
            });
        });
        run.Start();
        return null;
    }

    (string Path, string? Report)? _finished;

    Task<object?> OpenTarget(JsonElement a)
    {
        if (_finished is not { } done) throw new Refusal("idle");
        var file = Flag(a, "report") && done.Report is not null ? done.Report : done.Path;
        Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        return Task.FromResult<object?>(null);
    }
}
