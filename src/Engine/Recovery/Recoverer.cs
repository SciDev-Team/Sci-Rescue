using System.Security.Cryptography;
using System.Text;
using SciRescue.Engine.IO;

namespace SciRescue.Engine.Recovery;

public enum Layout { Original, ByType, ByMonth }

public sealed record RecoverRequest(string Destination, Layout Layout, bool Verify);

public enum Outcome { Saved, SavedWithGaps, Failed }

public sealed record Saved(FoundFile File, string Path, Outcome Outcome, long MissingBytes, string Hash, string? Error);

public sealed record RecoverStatus(bool Running, bool Cancelled, int Done, int Total, long Bytes, long TotalBytes, string Current, int Gaps, int Failed, double Seconds, string? Stop);

public sealed class Recoverer(Source source, IReadOnlyList<FoundFile> files, RecoverRequest request)
{
    const int Block = 1 << 20;

    readonly CancellationTokenSource _stop = new();
    readonly System.Diagnostics.Stopwatch _clock = new();
    readonly long _totalBytes = files.Sum(f => f.Size);
    readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
    long _bytes;
    int _gaps, _failed;
    string _current = "";
    string? _stopReason;
    volatile bool _running;

    public List<Saved> Log { get; } = [];
    public string Destination => request.Destination;
    public event Action? Ended;

    public RecoverStatus Status()
    {
        lock (Log) return new RecoverStatus(_running, _stop.IsCancellationRequested, Log.Count, files.Count, Volatile.Read(ref _bytes), _totalBytes, _current, _gaps, _failed, _clock.Elapsed.TotalSeconds, _stopReason);
    }

    public void Cancel() => _stop.Cancel();

    public void Start()
    {
        _running = true;
        new Thread(Run) { IsBackground = true, Name = "recover" }.Start();
    }

    void Run()
    {
        _clock.Start();
        foreach (var f in files.OrderBy(f => f.FirstOffset))
        {
            if (_stop.IsCancellationRequested || _stopReason is not null) break;
            _current = f.Name;
            var saved = Save(f);
            if (_stop.IsCancellationRequested && saved.Outcome == Outcome.Failed) break;
            lock (Log)
            {
                Log.Add(saved);
                if (saved.Outcome == Outcome.SavedWithGaps) _gaps++;
                if (saved.Outcome == Outcome.Failed) _failed++;
            }
        }
        _clock.Stop();
        _running = false;
        Ended?.Invoke();
    }

    Saved Save(FoundFile f)
    {
        var path = "";
        var before = _bytes;
        try
        {
            path = Choose(f);
            Directory.CreateDirectory(Long(Path.GetDirectoryName(path)!));
            var part = path + ".part";
            long missing = 0;
            string hash;
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                using (var output = new FileStream(Long(part), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.SequentialScan))
                {
                    var buffer = new byte[Block];
                    for (long at = 0; at < f.Size; at += Block)
                    {
                        _stop.Token.ThrowIfCancellationRequested();
                        var piece = buffer.AsSpan(0, (int)Math.Min(Block, f.Size - at));
                        missing += Fill(f, at, piece);
                        output.Write(piece);
                        sha.AppendData(piece);
                        Interlocked.Add(ref _bytes, piece.Length);
                    }
                }
                hash = Convert.ToHexStringLower(sha.GetHashAndReset());
            }
            if (request.Verify && Hash(part) != hash) throw new IOException("verify");
            File.Move(Long(part), Long(path));
            Stamp(path, f);
            return new Saved(f, path, missing > 0 ? Outcome.SavedWithGaps : Outcome.Saved, missing, hash, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException or NotSupportedException)
        {
            Interlocked.Exchange(ref _bytes, before + (e is OperationCanceledException ? 0 : f.Size));
            try { File.Delete(Long(path + ".part")); } catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException) { }
            if (e.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027)) _stopReason = "full";
            else if (!Directory.Exists(request.Destination)) _stopReason = "gone";
            return new Saved(f, path, Outcome.Failed, f.Size, "", e.Message);
        }
    }

    long Fill(FoundFile f, long at, Span<byte> piece)
    {
        var status = Content.Read(source, f, at, piece);
        if (status == ReadStatus.Dropped) status = Content.Read(source, f, at, piece);
        if (status == ReadStatus.Ok) return 0;
        long missing = 0;
        for (var i = 0; i < piece.Length; i += 4096)
        {
            var small = piece.Slice(i, Math.Min(4096, piece.Length - i));
            if (Content.Read(source, f, at + i, small) != ReadStatus.Ok) missing += small.Length;
        }
        return missing;
    }

    static string Hash(string path)
    {
        using var s = new FileStream(Long(path), FileMode.Open, FileAccess.Read, FileShare.Read, Block);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    static void Stamp(string path, FoundFile f)
    {
        try
        {
            if (f.Created is { } c) File.SetCreationTime(Long(path), c);
            if (f.Modified is { } m) File.SetLastWriteTime(Long(path), m);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { }
    }

    string Choose(FoundFile f)
    {
        var folder = request.Layout switch
        {
            Layout.ByMonth => f.Modified is { } m ? $@"{m:yyyy}\{m:yyyy-MM}" : "Undated",
            Layout.ByType => Kind(f),
            _ => f.Origin == Origin.Content ? $@"Found by content\{Kind(f)}" : f.Folder?.Path ?? ""
        };
        var parts = folder.Split('\\', StringSplitOptions.RemoveEmptyEntries).Select(Clean);
        var directory = Path.Combine([request.Destination, .. parts]);
        var name = Clean(f.Name);
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        for (var n = 1; ; n++)
        {
            var path = Path.Combine(directory, n == 1 ? name : $"{stem} ({n}){ext}");
            if (_taken.Contains(path) || File.Exists(Long(path)) || Directory.Exists(Long(path))) continue;
            _taken.Add(path);
            return path;
        }
    }

    static string Kind(FoundFile f) => f.Category switch
    {
        Category.Photo => "Photos", Category.Video => "Videos", Category.Audio => "Audio", Category.Document => "Documents", Category.Archive => "Archives", _ => "Other"
    };

    static readonly HashSet<string> Reserved = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(0, 10).SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })], StringComparer.OrdinalIgnoreCase);

    internal static string Clean(string name)
    {
        var b = new StringBuilder(name.Length);
        foreach (var c in name) b.Append(c < ' ' || "<>:\"/\\|?*".Contains(c) ? '_' : c);
        var s = b.ToString().TrimEnd(' ', '.');
        if (s.Length == 0) return "_";
        if (Reserved.Contains(s.Split('.')[0].TrimEnd())) s = "_" + s;
        if (s.Length <= 180) return s;
        var ext = Path.GetExtension(s);
        return ext.Length < 16 ? s[..(180 - ext.Length)] + ext : s[..180];
    }

    static string Long(string path) => path.StartsWith(@"\\") ? path : @"\\?\" + Path.GetFullPath(path);
}
