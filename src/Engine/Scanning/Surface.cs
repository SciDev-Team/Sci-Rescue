using SciRescue.Engine.IO;

namespace SciRescue.Engine.Scanning;

/// <summary>The drive divided into equal cells, for the map. Two bytes per cell: state and what was found there.</summary>
public sealed class Surface(long length, int cells = 4800)
{
    public const byte InUse = 0x40;

    readonly byte[] _content = new byte[cells];

    public int Cells => cells;

    int CellOf(long offset) => (int)Math.Clamp(offset / (length / (double)cells), 0, cells - 1);

    public void Paint(FoundFile f)
    {
        var bit = f.Origin == Origin.Existing ? InUse : (byte)(1 << (int)f.Category);
        foreach (var e in f.Extents)
            if (e.Offset >= 0 && e.Length > 0)
                for (int c = CellOf(e.Offset), last = CellOf(e.Offset + e.Length - 1); c <= last; c++)
                    _content[c] |= bit;
    }

    public byte[] Render(ReadMap map)
    {
        var read = new double[cells];
        var bad = new bool[cells];
        var skipped = new bool[cells];
        var width = (double)length / cells;
        foreach (var s in map.Snapshot())
            for (int c = CellOf(s.Start), last = CellOf(s.End - 1); c <= last; c++)
            {
                if (s.State == Coverage.Bad) bad[c] = true;
                else if (s.State == Coverage.Skipped) skipped[c] = true;
                else read[c] += (Math.Min(s.End, (c + 1) * width) - Math.Max(s.Start, c * width)) / width;
            }
        var output = new byte[cells * 2];
        for (var c = 0; c < cells; c++)
        {
            output[c * 2] = bad[c] ? (byte)4 : skipped[c] ? (byte)3 : read[c] > .98 ? (byte)2 : read[c] > 0 ? (byte)1 : (byte)0;
            output[c * 2 + 1] = _content[c];
        }
        return output;
    }
}
