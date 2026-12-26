using System.Buffers.Binary;
using System.Text;
using SciRescue.Engine.IO;
using SciRescue.Engine.Recovery;

namespace SciRescue.Engine.Scanning;

/// <summary>Windows renames recycled files to $R… and keeps the real name in a matching $I… file.</summary>
static class RecycleBin
{
    public static void Restore(Source src, List<FoundFile> files)
    {
        var notes = files.Where(f => f.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase) && f.Size is >= 24 and <= 4096 && InBin(f.Folder)).ToList();
        if (notes.Count == 0) return;
        var names = new Dictionary<(Folder?, string), string>();
        foreach (var note in notes)
        {
            var d = new byte[note.Size];
            Content.Read(src, note, 0, d);
            if (OriginalPath(d) is { } path) names[(note.Folder, note.Name[2..].ToUpperInvariant())] = path;
        }
        var folders = new HashSet<Folder>();
        foreach (var f in files.ToArray())
        {
            if (InBin(f.Folder) && f.Name.StartsWith("$R", StringComparison.OrdinalIgnoreCase) && names.TryGetValue((f.Folder, f.Name[2..].ToUpperInvariant()), out var path))
            {
                f.Name = path[(path.LastIndexOf('\\') + 1)..];
                f.Folder = Rebuild(Parent(path));
                MarkRecycled(f);
                continue;
            }
            for (var d = f.Folder; d?.Parent is not null; d = d.Parent)
            {
                if (folders.Contains(d)) { MarkRecycled(f); break; }
                if (!InBin(d.Parent) || !d.Name.StartsWith("$R", StringComparison.OrdinalIgnoreCase) || !names.TryGetValue((d.Parent, d.Name[2..].ToUpperInvariant()), out var home)) continue;
                d.Name = home[(home.LastIndexOf('\\') + 1)..];
                d.Parent = Rebuild(Parent(home));
                folders.Add(d);
                MarkRecycled(f);
                break;
            }
        }
        files.RemoveAll(f => notes.Contains(f) || f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) && InBin(f.Folder));
    }

    static void MarkRecycled(FoundFile f)
    {
        if (f.Origin != Origin.Existing) return;
        f.Origin = Origin.Deleted;
        f.Condition = Condition.Good;
    }

    static bool InBin(Folder? f)
    {
        for (var guard = 0; f is not null && guard < 3; f = f.Parent, guard++)
            if (f.Name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static string Parent(string path) => path.LastIndexOf('\\') is > 0 and var i ? path[..i] : "";

    static Folder? Rebuild(string path)
    {
        Folder? f = null;
        foreach (var part in path.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            if (part is not [_, ':']) f = new Folder(part, f);
        return f;
    }

    static string? OriginalPath(byte[] d)
    {
        var version = BinaryPrimitives.ReadInt64LittleEndian(d);
        var text = version switch
        {
            1 when d.Length >= 26 => Encoding.Unicode.GetString(d, 24, d.Length - 24 & ~1),
            2 when d.Length >= 30 => Encoding.Unicode.GetString(d, 28, d.Length - 28 & ~1),
            _ => ""
        };
        text = text.Split('\0')[0];
        return text.Length > 3 && text.Contains('\\') ? text : null;
    }
}
