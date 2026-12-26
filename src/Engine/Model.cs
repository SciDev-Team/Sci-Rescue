using System.Text.Json.Serialization;

namespace SciRescue.Engine;

public enum Category : byte { Photo, Video, Audio, Document, Archive, Other }

public enum Origin : byte { Deleted, Lost, Content, Existing }

public enum Condition : byte { Unknown, Good, Partial, Damaged }

public enum Reason : byte { None, Overwritten, PartlyOverwritten, Unreadable, Incomplete, HeaderMismatch, Guessed, Encrypted, Empty }

/// <summary>Offset -1 marks a sparse run that reads as zeros.</summary>
public readonly record struct Extent(long Offset, long Length);

public sealed class Folder(string name, Folder? parent)
{
    public string Name { get; set; } = name;
    public Folder? Parent { get; set; } = parent;

    [JsonIgnore]
    public string Path
    {
        get
        {
            var parts = new List<string>();
            var seen = 0;
            for (var f = this; f is not null && seen++ < 128; f = f.Parent)
                if (f.Name.Length > 0) parts.Add(f.Name);
            parts.Reverse();
            return string.Join('\\', parts);
        }
    }
}

public sealed class FoundFile
{
    public int Id;
    public required string Name;
    public Folder? Folder;
    public required string Ext;
    public Category Category;
    public Origin Origin;
    public Condition Condition;
    public Reason Reason;
    public long Size;
    public DateTime? Modified;
    public DateTime? Created;
    public Extent[] Extents = [];
    public byte[]? Inline;
    public int CompressionUnit;
    public int Width, Height;
    public double Seconds;
    public string? Camera;
    public float Damage;

    /// <summary>The whole structure was walked, not just the first bytes.</summary>
    public bool Walked;

    public long FirstOffset => Extents.Length > 0 ? Extents[0].Offset : -1;
}

public static class FileTypes
{
    static readonly Dictionary<string, Category> Map = Build();

    static Dictionary<string, Category> Build()
    {
        var map = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
        void Add(Category c, string list)
        {
            foreach (var e in list.Split(' ')) map[e] = c;
        }
        Add(Category.Photo, "jpg jpeg jpe jfif png gif bmp webp heic heif avif tif tiff dng cr2 cr3 crw nef nrw arw sr2 orf rw2 raf pef srw psd psb svg ico raw jxl jp2 ai eps xcf cdr");
        Add(Category.Video, "mp4 m4v mov 3gp 3g2 mkv webm avi wmv asf mpg mpeg vob ts mts m2ts flv f4v ogv rm rmvb dav insv lrv mxf");
        Add(Category.Audio, "mp3 m4a m4b aac wav flac ogg oga opus wma amr ape aiff aif mid midi mka awb caf ac3 dts");
        Add(Category.Document, "pdf doc docx dot dotx xls xlsx xlsm xlsb ppt pptx pps ppsx odt ods odp rtf txt md csv tsv epub mobi azw3 djvu xps html htm mht xml json vcf vcard ics msg eml pst ost tex log srt one pages numbers key vsd vsdx pub wps");
        Add(Category.Archive, "zip rar 7z gz tgz tar bz2 xz zst iso img cab apk xapk apks aab jar war dmg wim vhd vhdx bak");
        return map;
    }

    public static Category Of(string ext) => Map.GetValueOrDefault(ext, Category.Other);

    public static string ExtOf(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && name.Length - dot is > 1 and <= 12 ? name[(dot + 1)..].ToLowerInvariant() : "";
    }
}
