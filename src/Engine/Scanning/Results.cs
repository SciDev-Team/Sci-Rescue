namespace SciRescue.Engine.Scanning;

public sealed record Filter
{
    public Category[]? Categories { get; init; }
    public Origin[]? Origins { get; init; }
    public Condition[]? Conditions { get; init; }
    public string? Text { get; init; }
    public string? Folder { get; init; }
    public long? RegionStart { get; init; }
    public long? RegionEnd { get; init; }
    public bool HideTiny { get; init; }
    public bool SelectedOnly { get; init; }
    public string Sort { get; init; } = "found";
    public bool Descending { get; init; }
}

public sealed record Tally(int Count, long Bytes);

public sealed class Results
{
    readonly Lock _gate = new();
    readonly List<FoundFile> _files = [];
    readonly HashSet<int> _hidden = [];
    readonly HashSet<int> _selected = [];
    readonly HashSet<(long, long, string)> _keys = [];
    readonly Dictionary<long, FoundFile> _byStart = [];
    long _selectedBytes;

    public int Revision { get; private set; }
    public event Action<FoundFile>? Added;

    public bool Add(FoundFile f)
    {
        lock (_gate)
        {
            if (!_keys.Add((f.FirstOffset, f.Size, f.Name))) return false;
            f.Id = _files.Count;
            _files.Add(f);
            if (f.FirstOffset >= 0) _byStart.TryAdd(f.FirstOffset, f);
            Revision++;
        }
        Added?.Invoke(f);
        return true;
    }

    public FoundFile? At(long offset)
    {
        lock (_gate) return _byStart.GetValueOrDefault(offset);
    }

    public void Hide(Func<FoundFile, bool> which)
    {
        lock (_gate)
        {
            foreach (var f in _files)
                if (!_hidden.Contains(f.Id) && which(f))
                {
                    _hidden.Add(f.Id);
                    _keys.Remove((f.FirstOffset, f.Size, f.Name));
                    if (_byStart.GetValueOrDefault(f.FirstOffset) == f) _byStart.Remove(f.FirstOffset);
                    if (_selected.Remove(f.Id)) _selectedBytes -= f.Size;
                }
            Revision++;
        }
    }

    public void Touch()
    {
        lock (_gate) Revision++;
    }

    public FoundFile? Get(int id)
    {
        lock (_gate) return id >= 0 && id < _files.Count && !_hidden.Contains(id) ? _files[id] : null;
    }

    public List<FoundFile> Snapshot()
    {
        lock (_gate) return [.. _files.Where(f => !_hidden.Contains(f.Id))];
    }

    public (Dictionary<Category, Tally> Categories, int Existing, int Total) Counts(bool withExisting, bool hideTiny)
    {
        var count = new int[6];
        var bytes = new long[6];
        int existing = 0, total = 0;
        foreach (var f in Snapshot())
        {
            if (f.Origin == Origin.Existing) existing++;
            if (f.Origin == Origin.Existing && !withExisting || hideTiny && Tiny(f)) continue;
            total++;
            count[(int)f.Category]++;
            bytes[(int)f.Category] += f.Size;
        }
        return (Enum.GetValues<Category>().ToDictionary(c => c, c => new Tally(count[(int)c], bytes[(int)c])), existing, total);
    }

    static bool Tiny(FoundFile f) => f.Category == Category.Photo && (f.Width > 0 ? f.Width < 200 && f.Height < 200 : f.Size < 6144);

    public int[] Query(Filter q)
    {
        var text = q.Text?.Trim();
        var folder = q.Folder;
        HashSet<int> selected;
        lock (_gate) selected = q.SelectedOnly ? [.. _selected] : [];
        var hits = Snapshot().Where(f =>
            (q.Categories is not { Length: > 0 } c || c.Contains(f.Category))
            && (q.Origins is not { Length: > 0 } o || o.Contains(f.Origin))
            && (q.Conditions is not { Length: > 0 } s || s.Contains(f.Condition))
            && (!q.HideTiny || !Tiny(f))
            && (!q.SelectedOnly || selected.Contains(f.Id))
            && (string.IsNullOrEmpty(text) || f.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || f.Folder is { } d && d.Path.Contains(text, StringComparison.OrdinalIgnoreCase))
            && (folder is null || Inside(f, folder))
            && (q.RegionStart is not { } from || q.RegionEnd is not { } to || f.Extents.Any(e => e.Offset < to && e.Offset + e.Length > from && e.Offset >= 0)));

        IOrderedEnumerable<FoundFile> By<T>(Func<FoundFile, T> key, IComparer<T>? how = null) => q.Descending ? hits.OrderByDescending(key, how) : hits.OrderBy(key, how);
        var sorted = q.Sort switch
        {
            "name" => By(f => f.Name, StringComparer.OrdinalIgnoreCase),
            "size" => By(f => f.Size),
            "date" => By(f => f.Modified ?? DateTime.MinValue),
            "type" => By(f => f.Ext, StringComparer.Ordinal),
            "folder" => By(f => f.Folder?.Path ?? "", StringComparer.OrdinalIgnoreCase),
            "condition" => By(f => f.Condition == Condition.Unknown ? 9 : (int)f.Condition),
            _ => By(f => f.Id)
        };
        return [.. sorted.ThenBy(f => f.Id).Select(f => f.Id)];
    }

    static bool Inside(FoundFile f, string folder)
    {
        if (f.Origin == Origin.Content) return folder == ContentFolder;
        var path = f.Folder?.Path ?? "";
        return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || folder.Length == 0 || path[folder.Length] == '\\');
    }

    public const string ContentFolder = ":content";

    public List<(string Path, int Count)> Folders(bool withExisting)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Snapshot())
        {
            if (f.Origin == Origin.Existing && !withExisting) continue;
            var path = f.Origin == Origin.Content ? ContentFolder : f.Folder?.Path ?? "";
            for (var at = path; ; at = at[..at.LastIndexOf('\\')])
            {
                counts[at] = counts.GetValueOrDefault(at) + 1;
                if (!at.Contains('\\')) break;
            }
        }
        return [.. counts.OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase).Select(c => (c.Key, c.Value))];
    }

    public void Select(IEnumerable<int> ids, bool on)
    {
        lock (_gate)
            foreach (var id in ids)
            {
                if (id < 0 || id >= _files.Count || _hidden.Contains(id)) continue;
                if (on ? _selected.Add(id) : _selected.Remove(id)) _selectedBytes += on ? _files[id].Size : -_files[id].Size;
            }
    }

    public bool IsSelected(int id)
    {
        lock (_gate) return _selected.Contains(id);
    }

    public Tally Selection
    {
        get { lock (_gate) return new Tally(_selected.Count, _selectedBytes); }
    }

    public List<FoundFile> Selected()
    {
        lock (_gate) return [.. _selected.Select(id => _files[id])];
    }
}
