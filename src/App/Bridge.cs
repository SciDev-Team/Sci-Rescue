using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Web.WebView2.Core;
using SciRescue.Engine;
using SciRescue.Engine.IO;
using SciRescue.Engine.Recovery;
using SciRescue.Engine.Scanning;

namespace SciRescue.App;

sealed class Refusal(string code) : Exception(code);

sealed partial class Bridge
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    static readonly string SessionFolder = Path.Combine(Program.DataFolder, "sessions");

    readonly MainWindow _window;
    readonly CoreWebView2 _view;
    readonly Settings _settings;
    readonly System.Windows.Forms.Timer _ticker = new() { Interval = 250 };
    readonly Dictionary<string, Func<JsonElement, Task<object?>>> _commands;
    readonly Lock _saving = new();

    ScanJob? _job;
    Session? _session;
    Recoverer? _recoverer;
    int[] _order = [];
    int _countedRevision = -1;
    long _lastSave = Stopwatch.GetTimestamp();
    string _lastMap = "", _drives = "";
    bool _counting, _lastRunning;
    object? _counts, _sentCounts;

    public Bridge(MainWindow window, CoreWebView2 view, Settings settings)
    {
        _window = window;
        _view = view;
        _settings = settings;
        _commands = new()
        {
            ["init"] = Init, ["drives"] = _ => Work(ListDrives), ["settings"] = SaveSettings, ["elevate"] = Elevate,
            ["window"] = WindowCommand, ["close"] = Close,
            ["image.pick"] = PickImage, ["mirror.pick"] = PickMirror, ["mirror.suggest"] = a => Work(() => SuggestMirror(a)),
            ["scan.start"] = StartScan, ["scan.deepen"] = _ => Work(Deepen), ["scan.control"] = Control, ["scan.leave"] = _ => Work(Leave),
            ["session.open"] = a => Work(() => OpenSession(Text(a, "id")!)), ["session.continue"] = _ => Work(ContinueSession), ["session.delete"] = a => Work(() => DeleteSession(Text(a, "id")!)),
            ["files.query"] = a => Work(() => Query(a)), ["files.page"] = a => Work(() => Page(a)), ["files.folders"] = a => Work(() => Folders(a)),
            ["files.select"] = a => Work(() => Select(a)), ["files.detail"] = a => Work(() => Detail(a)), ["files.hex"] = a => Work(() => Hex(a)),
            ["files.text"] = a => Work(() => Preview(a)), ["files.check"] = a => Work(() => Check(a)),
            ["recover.targets"] = _ => Work(Targets), ["recover.check"] = a => Work(() => CheckTarget(Text(a, "path"))), ["recover.pick"] = PickTarget,
            ["recover.start"] = StartRecover, ["recover.cancel"] = _ => { _recoverer?.Cancel(); return Task.FromResult<object?>(null); },
            ["recover.open"] = OpenTarget, ["open"] = OpenLink, ["update.check"] = CheckUpdate, ["update.install"] = InstallUpdate
        };
        _ticker.Tick += (_, _) => Tick();
        _ticker.Start();
    }

    public bool Busy => _job is { Running: true } || _recoverer?.Status().Running == true;
    public bool CloseConfirmed { get; private set; }

    static string? Text(JsonElement a, string name) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool Flag(JsonElement a, string name) => a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    static int Number(JsonElement a, string name, int otherwise = 0) => a.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : otherwise;

    static Task<object?> Work(Func<object?> body) => Task.Run(body);

    public async void Receive(string message)
    {
        var id = 0;
        try
        {
            using var document = JsonDocument.Parse(message);
            var m = document.RootElement;
            id = m.GetProperty("id").GetInt32();
            var args = m.TryGetProperty("args", out var a) ? a.Clone() : default;
            if (!_commands.TryGetValue(m.GetProperty("cmd").GetString()!, out var run)) throw new Refusal("unknown");
            Post(new { id, result = await run(args) });
        }
        catch (Exception e)
        {
            Post(new { id, error = e is Refusal ? e.Message : e is UnauthorizedAccessException ? "access" : "failed", detail = e.Message });
        }
    }

    void Send(string name, object? data) => Post(new { @event = name, data });

    void Post(object message)
    {
        if (_window.IsDisposed) return;
        if (_window.InvokeRequired) { _window.BeginInvoke(() => Post(message)); return; }
        try { _view.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json)); }
        catch (InvalidOperationException) { }
    }

    Task<object?> Init(JsonElement _) => Task.FromResult<object?>(new
    {
        version = typeof(Program).Assembly.GetName().Version!.ToString(3), admin = Program.IsAdmin, settings = _settings, cells = _job?.Surface.Cells ?? 4800,
        sessions = Session.List(SessionFolder), maximized = _window.WindowState == FormWindowState.Maximized
    });

    Task<object?> SaveSettings(JsonElement a)
    {
        foreach (var p in a.EnumerateObject())
            switch (p.Name)
            {
                case "language": _settings.Language = p.Value.GetString() == "fa" ? "fa" : "en"; break;
                case "theme": _settings.Theme = p.Value.GetString() == "light" ? "light" : "dark"; _window.ApplyTheme(_settings.Theme); break;
                case "view": _settings.View = p.Value.GetString() == "list" ? "list" : "grid"; break;
                case "tile": _settings.Tile = Math.Clamp(p.Value.GetInt32(), 104, 280); break;
                case "hideTiny": _settings.HideTiny = p.Value.GetBoolean(); break;
                case "checkUpdates": _settings.CheckUpdates = p.Value.GetBoolean(); break;
                case "layout": _settings.Layout = p.Value.GetString() ?? "Original"; break;
            }
        _settings.Save();
        return Task.FromResult<object?>(null);
    }

    Task<object?> Elevate(JsonElement _)
    {
        if (!Program.RestartAsAdmin()) throw new Refusal("declined");
        CloseConfirmed = true;
        _window.BeginInvoke(_window.Close);
        return Task.FromResult<object?>(null);
    }

    Task<object?> WindowCommand(JsonElement a)
    {
        switch (Text(a, "action"))
        {
            case "minimize": _window.WindowState = FormWindowState.Minimized; break;
            case "maximize": _window.WindowState = _window.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
            case "close": _window.BeginInvoke(_window.Close); break;
        }
        return Task.FromResult<object?>(null);
    }

    Task<object?> Close(JsonElement _)
    {
        CloseConfirmed = true;
        _window.BeginInvoke(_window.Close);
        return Task.FromResult<object?>(null);
    }

    public void AskToClose() => Send("closing", new { recovering = _recoverer?.Status().Running == true });

    public void WindowChanged(bool maximized) => Send("window", new { maximized });

    public void Shutdown()
    {
        _ticker.Stop();
        _recoverer?.Cancel();
        if (_job is not { } job) return;
        job.Stop();
        for (var i = 0; i < 40 && job.Running; i++) Thread.Sleep(50);
        SaveSession();
        job.Dispose();
    }

    static readonly Dictionary<string, string> Links = new()
    {
        ["dev"] = "https://scidev.dev", ["ir"] = "https://scidev.ir", ["telegram"] = "https://t.me/SciDevTeam",
        ["ebrahim"] = "https://github.com/ebrahimhaghighat77", ["team"] = "https://github.com/SciDev-Team",
        ["source"] = Updater.Repository, ["releases"] = Updater.Repository + "/releases", ["license"] = Updater.Repository + "/blob/main/LICENSE",
        ["fconnect"] = "https://github.com/ebrahimhaghighat77/FConnect", ["linkswitch"] = "https://github.com/ebrahimhaghighat77/LinkSwitch",
        ["routepick"] = "https://github.com/ebrahimhaghighat77/RoutePick", ["netbraid"] = "https://github.com/ebrahimhaghighat77/NetBraid",
        ["meowtunes"] = "https://github.com/SciDev-Team/MeowTunesPresence"
    };

    Task<object?> OpenLink(JsonElement a)
    {
        if (!Links.TryGetValue(Text(a, "link") ?? "", out var url)) throw new Refusal("unknown");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return Task.FromResult<object?>(null);
    }

    Release? _release;

    async Task<object?> CheckUpdate(JsonElement _)
    {
        _release = await Updater.Check();
        return new { version = _release.Version, newer = _release.Newer, notes = _release.Notes, size = _release.Size, ready = _release is { Url: not null, Sha256: not null }, drive = Path.GetPathRoot(Environment.ProcessPath)?.TrimEnd('\\') };
    }

    async Task<object?> InstallUpdate(JsonElement _)
    {
        if (Busy) throw new Refusal("busy");
        var release = _release ?? throw new Refusal("nofile");
        var shown = -1;
        await Updater.Install(release, f =>
        {
            if ((int)(f * 100) == shown) return;
            shown = (int)(f * 100);
            Send("update", new { share = f });
        });
        CloseConfirmed = true;
        _window.BeginInvoke(_window.Close);
        return null;
    }

    object ListDrives() => Drives.List().Select(d => new
    {
        id = d.Number, model = d.Model, bus = d.Bus, length = d.Length, removable = d.Removable, readable = d.Readable, solid = d.SolidState, trim = d.Trim, system = d.System,
        volumes = d.Volumes.Select(v => new { letter = v.Letter, label = v.Label, fs = v.FileSystem, offset = v.Offset, length = v.Length, free = v.Free, readable = v.Readable, mounted = v.Mounted })
    }).ToArray();

    Task<object?> PickImage(JsonElement _)
    {
        using var dialog = new OpenFileDialog { Filter = "Disk images|*.img;*.dd;*.bin;*.raw;*.iso;*.vhd|All files|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(_window) != DialogResult.OK) return Task.FromResult<object?>(null);
        return Task.FromResult<object?>(new { path = dialog.FileName, name = Path.GetFileName(dialog.FileName), length = new FileInfo(dialog.FileName).Length });
    }

    object? SuggestMirror(JsonElement a)
    {
        int disk = Number(a, "disk", -1);
        var need = a.GetProperty("length").GetInt64();
        var best = DriveInfo.GetDrives().Where(d => d is { IsReady: true, DriveType: DriveType.Fixed, DriveFormat: "NTFS" or "ReFS" } && !Drives.DisksOf(d.Name).Contains(disk))
            .OrderByDescending(d => d.AvailableFreeSpace).FirstOrDefault();
        return best is null ? null : MirrorAnswer(Path.Combine(best.Name, "Sci Rescue", $"copy {DateTime.Now:yyyy-MM-dd HH.mm}.img"), need);
    }

    static object MirrorAnswer(string path, long need)
    {
        var free = new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;
        return new { path, free, enough = free > need };
    }

    Task<object?> PickMirror(JsonElement a)
    {
        int disk = Number(a, "disk", -1);
        using var dialog = new SaveFileDialog { Filter = "Disk image|*.img", FileName = $"copy {DateTime.Now:yyyy-MM-dd HH.mm}.img", OverwritePrompt = true };
        if (dialog.ShowDialog(_window) != DialogResult.OK) return Task.FromResult<object?>(null);
        if (disk >= 0 && Drives.DisksOf(dialog.FileName).Contains(disk)) throw new Refusal("samedisk");
        return Task.FromResult<object?>(MirrorAnswer(dialog.FileName, a.GetProperty("length").GetInt64()));
    }

    async Task<object?> StartScan(JsonElement a)
    {
        var request = await Task.Run(() => BuildRequest(a));
        await Task.Run(Leave);
        _session = new Session(DateTime.Now.ToString("yyyyMMdd-HHmmss"), SessionFolder);
        Attach(new ScanJob(request));
        _job!.Start();
        return Describe(_job);
    }

    object Deepen()
    {
        var request = (_job ?? throw new Refusal("idle")).Request with { Mode = ScanMode.Deep, FreeSpaceOnly = true };
        Leave();
        if (_session is { } old) old.Delete();
        _session = new Session(DateTime.Now.ToString("yyyyMMdd-HHmmss"), SessionFolder);
        Attach(new ScanJob(request));
        _job!.Start();
        return Describe(_job);
    }

    ScanRequest BuildRequest(JsonElement a)
    {
        ScanTarget target;
        if (Text(a, "image") is { } image)
            target = new ScanTarget("image", image, Path.GetFileName(image), new FileInfo(image).Length, 512, 0, null, -1);
        else
        {
            var drive = Drives.List().FirstOrDefault(d => d.Number == Number(a, "disk", -1)) ?? throw new Refusal("gone");
            var volume = a.TryGetProperty("offset", out var o) && o.ValueKind == JsonValueKind.Number ? drive.Volumes.FirstOrDefault(v => v.Offset == o.GetInt64()) ?? throw new Refusal("gone") : null;
            target = Target(drive, volume);
        }
        var mirror = Text(a, "mirror");
        if (mirror is not null)
        {
            if (target.Disk >= 0 && Drives.DisksOf(mirror).Contains(target.Disk)) throw new Refusal("samedisk");
            Directory.CreateDirectory(Path.GetDirectoryName(mirror)!);
            if (File.Exists(mirror)) File.Delete(mirror);
        }
        var types = a.GetProperty("types").EnumerateArray().Select(t => Enum.Parse<Category>(t.GetString()!, true)).ToArray();
        return new ScanRequest(target, Enum.Parse<ScanMode>(Text(a, "mode")!, true), types, mirror, Flag(a, "gentle"), Flag(a, "freeOnly"), Flag(a, "fromEnd"));
    }

    static ScanTarget Target(DriveInfoEx drive, VolumeInfo? volume)
    {
        if (volume is null)
        {
            if (!drive.Readable) throw new UnauthorizedAccessException();
            return new ScanTarget("disk", drive.Path, drive.Model, drive.Length, drive.SectorSize, 0, new DriveIdentity(drive.Model, drive.Serial, drive.Length, "", 0), drive.Number);
        }
        var title = volume.Letter is null ? $"{drive.Model}, {volume.FileSystem}" : volume.Label.Length > 0 ? $"{volume.Label} ({volume.Letter})" : $"{drive.Model} ({volume.Letter})";
        if (volume.Letter is not null)
        {
            if (!volume.Readable) throw new UnauthorizedAccessException();
            var path = @"\\.\" + volume.Letter;
            var length = DeviceSource.QueryLength(path) is > 0 and var n ? n : volume.Length;
            return new ScanTarget("volume", path, title, length, drive.SectorSize, 0, new DriveIdentity(drive.Model, drive.Serial, length, volume.Letter, volume.Offset), drive.Number);
        }
        if (!drive.Readable) throw new UnauthorizedAccessException();
        return new ScanTarget("disk", drive.Path, title, volume.Length, drive.SectorSize, volume.Offset, new DriveIdentity(drive.Model, drive.Serial, drive.Length, "", 0), drive.Number);
    }

    void Attach(ScanJob job)
    {
        _job = job;
        _order = [];
        _countedRevision = -1;
        _counts = _sentCounts = null;
        _lastMap = "";
        _lastRunning = true;
        job.Ended += () => Task.Run(() => { if (ReferenceEquals(job, _job)) SaveSession(); });
    }

    object Describe(ScanJob job)
    {
        var t = job.Request.Target;
        return new
        {
            title = t.Title, length = t.Length, kind = t.Kind, disk = t.Disk, mode = job.Request.Mode, mirror = job.Request.MirrorPath, freeOnly = job.Request.FreeSpaceOnly,
            types = job.Request.Categories, cells = job.Surface.Cells, id = _session?.Id
        };
    }

    async Task<object?> Control(JsonElement a)
    {
        var job = _job ?? throw new Refusal("idle");
        switch (Text(a, "action"))
        {
            case "pause": job.Pause(); await Task.Run(SaveSession); break;
            case "resume": job.Resume(); break;
            case "stop": job.Stop(); break;
        }
        return null;
    }

    object? Leave()
    {
        if (_job is not { } job) return Session.List(SessionFolder);
        if (_recoverer?.Status().Running == true) throw new Refusal("recovering");
        job.Stop();
        for (var i = 0; i < 100 && job.Running; i++) Thread.Sleep(50);
        SaveSession();
        _job = null;
        job.Dispose();
        return Session.List(SessionFolder);
    }

    void SaveSession()
    {
        lock (_saving)
        {
            _lastSave = Stopwatch.GetTimestamp();
            if (_job is not { } job || _session is not { } session) return;
            try { session.Save(job); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    object OpenSession(string id)
    {
        if (id.Any(c => !char.IsAsciiDigit(c) && c != '-')) throw new Refusal("unknown");
        Leave();
        var session = new Session(id, SessionFolder);
        var job = session.Load();
        var complete = Session.List(SessionFolder).First(s => s.Id == id).Complete;
        string? problem = null;
        try { job.OpenFinished(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = e is UnauthorizedAccessException ? "access" : "gone"; }
        _session = session;
        Attach(job);
        return new { scan = Describe(job), complete, problem };
    }

    object? ContinueSession()
    {
        var old = _job ?? throw new Refusal("idle");
        var next = new ScanJob(old.Request, new ReadMap(old.Map.Length, old.Map.Snapshot()), old.Elapsed, old.Pending);
        foreach (var f in old.Results.Snapshot()) next.Results.Add(f);
        old.Dispose();
        Attach(next);
        next.Start();
        return Describe(next);
    }

    object DeleteSession(string id)
    {
        if (id.Any(c => !char.IsAsciiDigit(c) && c != '-')) throw new Refusal("unknown");
        new Session(id, SessionFolder).Delete();
        return Session.List(SessionFolder);
    }

    void Tick()
    {
        if (_recoverer is { } r) Send("recover", r.Status());
        if (_job is not { } job) { WatchDrives(); return; }
        var running = job.Running;
        if (!running && !_lastRunning && job.Results.Revision == _countedRevision && ReferenceEquals(_counts, _sentCounts)) return;
        _lastRunning = running;
        var map = Convert.ToBase64String(job.Surface.Render(job.Map));
        Send("scan", new { status = job.Status(), revision = job.Results.Revision, map = map == _lastMap ? null : map, counts = ReferenceEquals(_counts, _sentCounts) ? null : _counts });
        _lastMap = map;
        _sentCounts = _counts;
        Recount(job);
        if (running && Stopwatch.GetElapsedTime(_lastSave) > TimeSpan.FromSeconds(45)) { _lastSave = Stopwatch.GetTimestamp(); Task.Run(SaveSession); }
    }

    int _driveTick;

    void WatchDrives()
    {
        if (++_driveTick % 8 != 0) return;
        Task.Run(() =>
        {
            var shape = string.Join('|', Drives.List().Select(d => $"{d.Number}{d.Serial}{d.Length}" + string.Concat(d.Volumes.Select(v => $"{v.Letter}{v.Label}{v.FileSystem}{v.Offset}{v.Mounted}"))));
            if (shape == _drives) return;
            _drives = shape;
            Send("drives", ListDrives());
        });
    }

    void Recount(ScanJob job)
    {
        if (_counting || job.Results.Revision == _countedRevision) return;
        _counting = true;
        Task.Run(() =>
        {
            var revision = job.Results.Revision;
            var began = Stopwatch.GetTimestamp();
            var withHidden = job.Results.Counts(_withExisting, _settings.HideTiny);
            _counts = new { categories = withHidden.Categories, existing = withHidden.Existing, total = withHidden.Total };
            _countedRevision = revision;
            Thread.Sleep((int)Math.Clamp(Stopwatch.GetElapsedTime(began).TotalMilliseconds * 4, 200, 4000));
            _counting = false;
        });
    }
}
