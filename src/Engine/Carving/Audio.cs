namespace SciRescue.Engine.Carving;

static class Audio
{
    const int Block = 256 << 10;

    static readonly int[] Rates1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    static readonly int[] Rates2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
    static readonly int[] Hertz = [44100, 48000, 32000];

    public static int Mp3Frame(ReadOnlySpan<byte> d, int at)
    {
        if (at + 4 > d.Length || d[at] != 0xFF || (d[at + 1] & 0xE6) != 0xE2) return 0;
        int version = d[at + 1] >> 3 & 3, rate = d[at + 2] >> 4, hertz = d[at + 2] >> 2 & 3;
        if (version == 1 || rate is 0 or 15 || hertz == 3) return 0;
        var one = version == 3;
        return (one ? 144000 * Rates1[rate] : 72000 * Rates2[rate]) / (Hertz[hertz] >> (one ? 0 : version == 2 ? 1 : 2)) + (d[at + 2] >> 1 & 1);
    }

    public static int AacFrame(ReadOnlySpan<byte> d) =>
        d.Length >= 7 && d[0] == 0xFF && (d[1] & 0xF6) == 0xF0 && (d[2] >> 2 & 15) < 13 && ((d[3] & 3) << 11 | d[4] << 3 | d[5] >> 5) is > 7 and var n ? n : 0;

    public static IEnumerable<long> Mp3(Probe p)
    {
        yield return 10;
        var h = p.Bytes(0, 10);
        long at = 0;
        var tagged = h.Has(0, "ID3"u8);
        if (tagged)
        {
            if ((h[6] | h[7] | h[8] | h[9]) > 127) yield break;
            at = 10 + (h[6] << 21 | h[7] << 14 | h[8] << 7 | h[9]);
            yield return at + 65536;
            var after = p.Bytes(at, 65536);
            var padding = after.AsSpan().IndexOfAnyExcept((byte)0);
            if (padding > 0) at += padding;
        }
        var buffer = new byte[Block];
        long frames = 0;
        var rate = 44100;
        while (true)
        {
            yield return at + Block;
            var n = p.Fill(at, buffer);
            var i = 0;
            while (i + 1500 < n || n < Block)
            {
                var length = Mp3Frame(buffer.AsSpan(0, n), i);
                if (length == 0) break;
                if (frames++ == 0) rate = Hertz[buffer[i + 2] >> 2 & 3] >> ((buffer[i + 1] >> 3 & 3) switch { 3 => 0, 2 => 1, _ => 2 });
                i += length;
                if (i >= n) break;
            }
            at += i;
            if (i == 0 || i + 1500 < n || n < Block) break;
        }
        if (frames < (tagged ? 8 : 60)) yield break;
        yield return at + 128;
        if (p.Bytes(at, 3).Has(0, "TAG"u8)) at += 128;
        p.Seconds = frames * (rate > 24000 ? 1152.0 : 576) / rate;
        p.Container = true;
        p.Finish(at);
    }

    public static IEnumerable<long> Aac(Probe p)
    {
        long at = 0, frames = 0;
        while (true)
        {
            yield return at + 65536;
            var length = AacFrame(p.Bytes(at, 7));
            if (length == 0) break;
            at += length;
            frames++;
        }
        if (frames < 60) yield break;
        p.Container = true;
        p.Finish(at);
    }

    public static IEnumerable<long> Amr(Probe p)
    {
        yield return 16;
        var wide = p.Bytes(5, 4).Has(0, "-WB\n"u8);
        int[] sizes = wide ? [17, 23, 32, 36, 40, 46, 50, 58, 60, 5] : [12, 13, 15, 17, 19, 20, 26, 31, 5];
        long at = wide ? 9 : 6, frames = 0;
        while (true)
        {
            yield return at + 4096;
            int head = p.Bytes(at, 1)[0], mode = head >> 3 & 15;
            if (at >= p.Limit || (head & 0x83) != 0 || mode >= sizes.Length && mode != 15 || head == 0 && p.Bytes(at, 32).AsSpan().IndexOfAnyExcept((byte)0) < 0) break;
            at += 1 + (mode == 15 ? 0 : sizes[mode]);
            frames++;
        }
        if (frames < 10) yield break;
        p.Seconds = frames * .02;
        p.Finish(at);
    }

    public static IEnumerable<long> Flac(Probe p)
    {
        long at = 4, samples = 0;
        var largest = 0;
        while (true)
        {
            yield return at + 38;
            var h = p.Bytes(at, 38);
            var length = h[1] << 16 | h[2] << 8 | h[3];
            var kind = h[0] & 0x7F;
            if (kind > 6 || at == 4 && (kind != 0 || length != 34)) yield break;
            if (kind == 0)
            {
                var rate = h[14] << 12 | h[15] << 4 | h[16] >> 4;
                samples = (h[17] & 15L) << 32 | h.Be32(18);
                largest = h[11] << 16 | h[12] << 8 | h[13];
                if (rate > 0) p.Seconds = (double)samples / rate;
            }
            at += 4 + length;
            if ((h[0] & 0x80) != 0) break;
        }
        var reach = Math.Max(largest * 2, 128 << 10);
        var buffer = new byte[Block + reach];
        long last = at;
        while (true)
        {
            yield return at + buffer.Length;
            var n = p.Fill(at, buffer);
            var i = 0;
            var end = -1;
            while (i + 16 < n && i < Block)
            {
                var hop = buffer.AsSpan(i, n - i - 16).IndexOf((byte)0xFF);
                if (hop < 0) break;
                i += hop;
                if ((buffer[i + 1] & 0xFC) == 0xF8 && FlacHeader(buffer.AsSpan(i, 16))) end = i;
                i++;
            }
            if (end < 0) break;
            last = at + end;
            at = last + 1;
            if (n < buffer.Length) break;
        }
        yield return last + reach;
        var size = FlacFrameEnd(p.Bytes(last, reach), last);
        if (size > 0) p.Finish(last + size);
        else p.Cut(last);
    }

    /// <summary>The checksum of a frame including its own footer is zero, and a file is padded with zeros up to the next sector.</summary>
    static int FlacFrameEnd(byte[] d, long at)
    {
        ushort crc = 0;
        for (var i = 0; i < d.Length; i++)
        {
            crc ^= (ushort)(d[i] << 8);
            for (var k = 0; k < 8; k++) crc = (ushort)((crc & 0x8000) != 0 ? crc << 1 ^ 0x8005 : crc << 1);
            if (crc != 0 || i < 10) continue;
            var pad = (int)((512 - (at + i + 1) % 512) % 512);
            if (d.AsSpan(i + 1, Math.Min(pad, d.Length - i - 1)).IndexOfAnyExcept((byte)0) < 0) return i + 1;
        }
        return 0;
    }

    static bool FlacHeader(ReadOnlySpan<byte> d)
    {
        if ((d[2] >> 4) == 0 || (d[2] & 15) == 15 || (d[3] >> 4) > 10 || (d[3] & 1) != 0) return false;
        int lead = d[4], extra = lead < 0x80 ? 0 : lead < 0xC0 ? -1 : lead < 0xE0 ? 1 : lead < 0xF0 ? 2 : lead < 0xF8 ? 3 : lead < 0xFC ? 4 : lead < 0xFE ? 5 : 6;
        if (extra < 0) return false;
        var size = 5 + extra + ((d[2] >> 4) switch { 6 => 1, 7 => 2, _ => 0 }) + ((d[2] & 15) switch { 12 => 1, 13 or 14 => 2, _ => 0 });
        byte crc = 0;
        foreach (var b in d[..size])
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (byte)((crc & 0x80) != 0 ? crc << 1 ^ 7 : crc << 1);
        }
        return crc == d[size];
    }

    public static IEnumerable<long> Ogg(Probe p)
    {
        long at = 0;
        var pages = 0;
        long granule = 0;
        while (true)
        {
            yield return at + 65536;
            var h = p.Bytes(at, 27 + 255);
            if (!h.Has(0, "OggS"u8) || h[4] != 0) break;
            if (pages == 0)
            {
                var body = p.Bytes(at + 27 + h[26], 8);
                if (body.Has(0, "OpusHead"u8)) p.Ext = "opus";
                else if (body.Has(1, "theora"u8)) p.Ext = "ogv";
            }
            if (h.Le64(6) > 0) granule = h.Le64(6);
            at += 27 + h[26];
            for (var i = 0; i < h[26]; i++) at += h[27 + i];
            pages++;
        }
        if (pages < 3) yield break;
        if (p.Ext == "opus") p.Seconds = granule / 48000.0;
        p.Finish(at);
    }
}
