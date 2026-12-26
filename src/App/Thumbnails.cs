using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using SciRescue.Engine.Carving;

namespace SciRescue.App;

/// <summary>Small previews made by the Windows imaging codecs, which also cover HEIC and camera raw when the user has them installed.</summary>
static class Thumbnails
{
    static readonly HashSet<string> Pictures = ["jpg", "jpeg", "jpe", "jfif", "png", "gif", "bmp", "webp", "tif", "tiff", "heic", "heif", "avif", "dng", "cr2", "cr3", "nef", "nrw", "arw", "sr2", "orf", "rw2", "raf", "pef", "srw", "ico", "jxl"];
    static readonly Guid Bgra = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");

    public static byte[]? Make(Stream content, string ext, int size)
    {
        if (!Pictures.Contains(ext)) return null;
        var turn = 1;
        if (ext is "jpg" or "jpeg" or "jpe" or "jfif")
        {
            var head = new byte[Math.Min(content.Length, 128 << 10)];
            content.ReadAtLeast(head, head.Length, false);
            content.Position = 0;
            turn = Facts.Orientation(head);
        }
        try { return Scale(content, size, turn); }
        catch (Exception e) when (e is COMException or ArgumentException or OutOfMemoryException or InvalidCastException or NotSupportedException or FileNotFoundException or OverflowException) { return null; }
    }

    static byte[] Scale(Stream content, int size, int turn)
    {
        var factory = (IFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a"))!)!;
        var release = new List<object> { factory };
        T Keep<T>(T o) where T : class { release.Add(o); return o; }
        try
        {
            var decoder = Keep(factory.CreateDecoderFromStream(new StreamAdapter(content), 0, 0));
            var frame = Keep(decoder.GetFrame(0));
            frame.GetSize(out var w, out var h);
            var scale = Math.Min(1.0, (double)size / Math.Max(w, h));
            uint tw = Math.Max(1, (uint)(w * scale)), th = Math.Max(1, (uint)(h * scale));
            var scaler = Keep(factory.CreateBitmapScaler());
            scaler.Initialize(frame, tw, th, 3);
            var converter = Keep(factory.CreateFormatConverter());
            converter.Initialize((ISource)scaler, in Bgra, 0, 0, 0, 0);

            using var bitmap = new Bitmap((int)tw, (int)th, PixelFormat.Format32bppArgb);
            var bits = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { converter.CopyPixels(0, (uint)bits.Stride, (uint)(bits.Stride * bits.Height), bits.Scan0); }
            finally { bitmap.UnlockBits(bits); }
            bitmap.RotateFlip(turn switch
            {
                2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone, 4 => RotateFlipType.RotateNoneFlipY, 5 => RotateFlipType.Rotate90FlipX,
                6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX, 8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone
            });

            using var flat = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(flat))
            {
                g.Clear(Color.FromArgb(232, 239, 245));
                g.DrawImageUnscaled(bitmap, 0, 0);
            }
            using var output = new MemoryStream();
            using var quality = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 86L) } };
            flat.Save(output, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), quality);
            return output.ToArray();
        }
        finally
        {
            release.Reverse();
            foreach (var o in release) Marshal.ReleaseComObject(o);
        }
    }

    sealed class StreamAdapter(Stream s) : IStream
    {
        public void Read(byte[] buffer, int count, nint read)
        {
            var n = s.ReadAtLeast(buffer.AsSpan(0, count), count, false);
            if (read != 0) Marshal.WriteInt32(read, n);
        }

        public void Seek(long move, int origin, nint position)
        {
            var at = s.Seek(move, (SeekOrigin)origin);
            if (position != 0) Marshal.WriteInt64(position, at);
        }

        public void Stat(out System.Runtime.InteropServices.ComTypes.STATSTG stat, int flag) => stat = new() { type = 2, cbSize = s.Length };
        public void Write(byte[] buffer, int count, nint written) => throw new NotSupportedException();
        public void SetSize(long size) => throw new NotSupportedException();
        public void CopyTo(IStream target, long count, nint read, nint written) => throw new NotSupportedException();
        public void Commit(int flags) { }
        public void Revert() { }
        public void LockRegion(long offset, long count, int type) => throw new NotSupportedException();
        public void UnlockRegion(long offset, long count, int type) => throw new NotSupportedException();
        public void Clone(out IStream copy) => throw new NotSupportedException();
    }

    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFactory
    {
        void CreateDecoderFromFilename();
        IDecoder CreateDecoderFromStream(IStream stream, nint vendor, uint options);
        void CreateDecoderFromFileHandle();
        void CreateComponentInfo();
        void CreateDecoder();
        void CreateEncoder();
        void CreatePalette();
        IConverter CreateFormatConverter();
        IScaler CreateBitmapScaler();
    }

    [ComImport, Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDecoder
    {
        void QueryCapability();
        void Initialize();
        void GetContainerFormat();
        void GetDecoderInfo();
        void CopyPalette();
        void GetMetadataQueryReader();
        void GetPreview();
        void GetColorContexts();
        void GetThumbnail();
        uint GetFrameCount();
        ISource GetFrame(uint index);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISource
    {
        void GetSize(out uint width, out uint height);
    }

    [ComImport, Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IScaler
    {
        void GetSize(out uint width, out uint height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels(nint area, uint stride, uint size, nint pixels);
        void Initialize(ISource source, uint width, uint height, int mode);
    }

    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IConverter
    {
        void GetSize(out uint width, out uint height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels(nint area, uint stride, uint size, nint pixels);
        void Initialize(ISource source, in Guid format, int dither, nint palette, double alpha, int translate);
    }
}
