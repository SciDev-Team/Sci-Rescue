namespace SciRescue.Engine.Carving;

public static class Facts
{
    /// <summary>EXIF orientation of a JPEG, 1 to 8. The decoder does not apply it by itself.</summary>
    public static int Orientation(byte[] head)
    {
        try
        {
            for (var at = 2; at + 10 < head.Length && head[at] == 0xFF && head[at + 1] != 0xDA; at += 2 + head.Be16(at + 2))
            {
                if (head[at + 1] != 0xE1 || !head.Has(at + 4, "Exif\0\0"u8)) continue;
                var block = head.AsSpan(at + 10, Math.Min(head.Be16(at + 2) - 8, head.Length - at - 10)).ToArray();
                if (Tiff.Open((o, n) => o >= 0 && o + n <= block.Length ? block.AsSpan((int)o, n).ToArray() : new byte[n], out var first) is not { } t) return 1;
                foreach (var tag in t.Directory(first).Tags)
                    if (tag.Id == 0x112) return t.Value(tag) is >= 1 and <= 8 and var v ? (int)v : 1;
                return 1;
            }
        }
        catch (ArgumentException) { }
        return 1;
    }
}
