using System.Collections;

namespace SciRescue.Engine.Carving;

static class Signatures
{
    static readonly BitArray Starts = new(65536);

    static Signatures()
    {
        foreach (var pair in new[]
        {
            "\xFF\xD8", "\x89P", "GI", "BM", "RI", "II", "MM", "8B", "\x1A\x45", "ID", "fL", "Og", "#!", "%P", "PK", "Ra", "7z", "\xD0\xCF",
            "SQ", "{\\", "\0\0", "FL", "0&", "MZ", "FU", "<?", "<!", "<h", "<H", "<s", "BE", "!B", "\xFF\xFB", "\xFF\xF3", "\xFF\xFA", "\xFF\xF1", "\xFF\xF9"
        }) Starts[pair[0] | pair[1] << 8] = true;
        for (var b = 0; b < 256; b++) Starts[0x47 | b << 8] = true;
    }

    public static Probe? Detect(IO.Source src, long at, ReadOnlySpan<byte> s)
    {
        if (s[4] == 'f' && s.Slice(4, 4).SequenceEqual("ftyp"u8) && s[0] == 0) return Make(IsoMedia.Name(s), IsoMedia.Measure);
        if (s[4] == 'm' && s.Slice(4, 4).SequenceEqual("moov"u8) && s.Slice(12, 4).SequenceEqual("mvhd"u8)) return Make("mov", IsoMedia.Measure);
        if (!Starts[s[0] | s[1] << 8]) return null;
        switch (s[0])
        {
            case 0xFF when s[1] == 0xD8 && s[2] == 0xFF && s[3] is >= 0xC0 and not 0xFF: return Make("jpg", Images.Jpeg);
            case 0xFF when s[1] is 0xFB or 0xF3 or 0xFA: return Audio.Mp3Frame(s, 0) > 0 ? Make("mp3", Audio.Mp3) : null;
            case 0xFF when s[1] is 0xF1 or 0xF9: return Audio.AacFrame(s) > 0 ? Make("aac", Audio.Aac) : null;
            case 0x89 when s.Slice(1, 7).SequenceEqual("PNG\r\n\x1a\n"u8): return Make("png", Images.Png);
            case (byte)'G' when s[..4].SequenceEqual("GIF8"u8) && s[4] is (byte)'7' or (byte)'9' && s[5] == 'a': return Make("gif", Images.Gif);
            case 0x47: return Streams.LooksLikeTs(s) ? Make("ts", Streams.Ts) : null;
            case (byte)'B' when s[1] == 'M' && s[14] is 12 or 40 or 52 or 56 or 108 or 124 && s[15] == 0 && s[6] == 0 && s[7] == 0: return Make("bmp", Images.Bmp);
            case (byte)'B' when s[..11].SequenceEqual("BEGIN:VCARD"u8): return Make("vcf", Documents.Cards);
            case (byte)'B' when s[..15].SequenceEqual("BEGIN:VCALENDAR"u8): return Make("ics", Documents.Cards);
            case (byte)'R' when s[..4].SequenceEqual("RIFF"u8): return Riff.Name(s) is { } riff ? Make(riff, Riff.Measure) : null;
            case (byte)'R' when s[..6].SequenceEqual("Rar!\x1a\x07"u8): return Make("rar", Archives.Rar);
            case (byte)'I' when s[1] == 'I' && (s[2] == 0x2A && s[3] == 0 || s[2] == 'R' && s[3] is (byte)'O' or (byte)'S' || s[2] == 0x55 && s[3] == 0):
            case (byte)'M' when s[1] == 'M' && s[2] == 0 && s[3] == 0x2A: return Make("tif", Images.Tiff);
            case (byte)'I' when s[..3].SequenceEqual("ID3"u8) && s[3] is >= 2 and <= 4 && s[4] == 0: return Make("mp3", Audio.Mp3);
            case (byte)'8' when s[..4].SequenceEqual("8BPS"u8) && s[4] == 0 && s[5] is 1 or 2: return Make("psd", Images.Psd);
            case 0x1A when s[1] == 0x45 && s[2] == 0xDF && s[3] == 0xA3: return Make("mkv", Matroska.Measure);
            case (byte)'f' when s[..4].SequenceEqual("fLaC"u8): return Make("flac", Audio.Flac);
            case (byte)'O' when s[..4].SequenceEqual("OggS"u8) && s[4] == 0 && (s[5] & 2) != 0: return Make("ogg", Audio.Ogg);
            case (byte)'#' when s[..5].SequenceEqual("#!AMR"u8): return Make("amr", Audio.Amr);
            case (byte)'%' when s[..5].SequenceEqual("%PDF-"u8): return Make("pdf", Documents.Pdf);
            case (byte)'P' when s[2] == 3 && s[3] == 4 && s[4] is > 0 and < 100 && s[5] == 0: return Make("zip", Archives.Zip);
            case (byte)'7' when s[2] == 0xBC && s[3] == 0xAF && s[4] == 0x27 && s[5] == 0x1C: return Make("7z", Archives.SevenZip);
            case 0xD0 when s[2] == 0x11 && s[3] == 0xE0 && s[4] == 0xA1 && s[5] == 0xB1 && s[6] == 0x1A && s[7] == 0xE1: return Make("doc", Documents.Ole);
            case (byte)'S' when s[..16].SequenceEqual("SQLite format 3\0"u8): return Make("db", Documents.Sqlite);
            case (byte)'{' when s[..5].SequenceEqual("{\\rtf"u8): return Make("rtf", Documents.Rtf);
            case (byte)'!' when s[..4].SequenceEqual("!BDN"u8): return Make("pst", Documents.Pst);
            case (byte)'<': return Documents.MarkupName(s) is { } name ? Make(name, Documents.Text) : null;
            case 0 when s[2] == 1 && s[3] == 0xBA && (s[4] & 0xC4) is 0x44 or 0x21: return Make("mpg", Streams.Ps);
            case (byte)'F' when s[..3].SequenceEqual("FLV"u8) && s[3] == 1 && s[5] == 0: return Make("flv", Streams.Flv);
            case (byte)'F' when s[..15].SequenceEqual("FUJIFILMCCD-RAW"u8): return Make("raf", Images.Raf);
            case (byte)'0' when s[2] == 0xB2 && s[3] == 0x75 && s[4] == 0x8E && s[5] == 0x66 && s[6] == 0xCF && s[7] == 0x11: return Make("wmv", Streams.Asf);
            case (byte)'M' when s[1] == 'Z': return Make("exe", Documents.Pe);
            default: return null;
        }

        Probe Make(string ext, Measure m) => new(src, at, ext, m);
    }

    static readonly Dictionary<string, Func<byte[], bool>> Heads = Build();

    static Dictionary<string, Func<byte[], bool>> Build()
    {
        var map = new Dictionary<string, Func<byte[], bool>>(StringComparer.OrdinalIgnoreCase);
        void Add(string list, Func<byte[], bool> test)
        {
            foreach (var e in list.Split(' ')) map[e] = test;
        }
        static bool Zip(byte[] d) => d.Has(0, "PK\x03\x04"u8) || d.Has(0, "PK\x05\x06"u8);
        static bool Ole(byte[] d) => d[0] == 0xD0 && d[1] == 0xCF && d[2] == 0x11 && d[3] == 0xE0;
        Add("jpg jpeg jpe jfif", d => d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF);
        Add("png", d => d.Has(1, "PNG\r\n"u8));
        Add("gif", d => d.Has(0, "GIF8"u8));
        Add("bmp", d => d.Has(0, "BM"u8));
        Add("webp", d => d.Has(0, "RIFF"u8) && d.Has(8, "WEBP"u8));
        Add("wav avi", d => d.Has(0, "RIFF"u8) || d.Has(0, "RF64"u8));
        Add("tif tiff dng cr2 nef nrw arw sr2 pef srw", d => d.Has(0, "II*\0"u8) || d.Has(0, "MM\0*"u8));
        Add("heic heif avif mp4 m4v m4a m4b 3gp 3g2 cr3 insv", d => d.Has(4, "ftyp"u8));
        Add("mov", d => d.Has(4, "ftyp"u8) || d.Has(4, "moov"u8) || d.Has(4, "mdat"u8) || d.Has(4, "wide"u8) || d.Has(4, "free"u8) || d.Has(4, "skip"u8));
        Add("mkv webm mka", d => d[0] == 0x1A && d[1] == 0x45 && d[2] == 0xDF && d[3] == 0xA3);
        Add("mp3", d => d.Has(0, "ID3"u8) || d[0] == 0xFF && (d[1] & 0xE0) == 0xE0 || d.AsSpan(0, 16).IndexOfAnyExcept((byte)0) < 0);
        Add("flac", d => d.Has(0, "fLaC"u8) || d.Has(0, "ID3"u8));
        Add("ogg oga opus ogv", d => d.Has(0, "OggS"u8));
        Add("amr", d => d.Has(0, "#!AMR"u8));
        Add("pdf", d => d.Find("%PDF-"u8) >= 0);
        Add("zip docx xlsx pptx xlsm docm pptm apk xapk apks jar war odt ods odp epub aab", Zip);
        Add("doc xls ppt msg msi pps", d => Ole(d) || Zip(d) || d.Has(0, "{\\rtf"u8) || d.Has(0, "<"u8));
        Add("rar", d => d.Has(0, "Rar!"u8));
        Add("7z", d => d.Has(0, "7z"u8) && d[2] == 0xBC);
        Add("psd psb", d => d.Has(0, "8BPS"u8));
        Add("rtf", d => d.Has(0, "{\\rtf"u8));
        Add("wmv wma asf", d => d[0] == 0x30 && d[1] == 0x26 && d[2] == 0xB2);
        Add("flv", d => d.Has(0, "FLV"u8));
        Add("exe dll", d => d.Has(0, "MZ"u8));
        Add("mpg mpeg vob", d => d[0] == 0 && d[1] == 0 && d[2] == 1);
        Add("gz tgz", d => d[0] == 0x1F && d[1] == 0x8B);
        Add("crypt14 crypt15 crypt12", d => d.AsSpan(0, 64).IndexOfAnyExcept((byte)0) >= 0);
        return map;
    }

    public static bool Knows(string ext) => Heads.ContainsKey(ext);

    /// <summary>null when the format has no recognisable header.</summary>
    public static bool? Matches(string ext, ReadOnlySpan<byte> head)
    {
        if (!Heads.TryGetValue(ext, out var test)) return null;
        var d = head.Length >= 64 ? head.ToArray() : [.. head, .. new byte[64 - head.Length]];
        return test(d);
    }
}
