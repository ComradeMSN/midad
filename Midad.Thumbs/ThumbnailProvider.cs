using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using SkiaSharp;

namespace Midad.Thumbs;

[ComImport, Guid("e357fccd-a995-4576-b01f-234630154e96"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IThumbnailProvider
{
    void GetThumbnail(uint cx, out IntPtr phbmp, out uint pdwAlpha);
}

[ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IInitializeWithStream
{
    void Initialize(IStream pstm, uint grfMode);
}

/// <summary>Shows the picture saved inside a .midad file (thumbnail.png) as its Explorer thumbnail.</summary>
[ComVisible(true)]
[Guid(ClassId)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class ThumbnailProvider : IThumbnailProvider, IInitializeWithStream
{
    public const string ClassId = "7B1C4E52-3D8A-4F0B-9C61-5A2E8D9F1B47";
    private IStream? _stream;

    public void Initialize(IStream pstm, uint grfMode) => _stream = pstm;

    public void GetThumbnail(uint cx, out IntPtr phbmp, out uint pdwAlpha)
    {
        phbmp = IntPtr.Zero;
        pdwAlpha = 2; // WTSAT_ARGB
        if (_stream == null) throw new COMException("Not initialised", unchecked((int)0x80004005));
        using var s = new ComStream(_stream);
        using var zip = new ZipArchive(s, ZipArchiveMode.Read);
        var entry = zip.GetEntry("thumbnail.png") ?? throw new COMException("No thumbnail", unchecked((int)0x80004005));
        using var ms = new MemoryStream();
        using (var es = entry.Open()) es.CopyTo(ms);
        using var src = SKBitmap.Decode(ms.ToArray()) ?? throw new COMException("Bad thumbnail", unchecked((int)0x80004005));
        var k = Math.Min(1f, cx / (float)Math.Max(src.Width, src.Height));
        int w = Math.Max(1, (int)Math.Round(src.Width * k)), h = Math.Max(1, (int)Math.Round(src.Height * k));
        using var scaled = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(scaled))
        {
            c.Clear(SKColors.Transparent);
            using var img = SKImage.FromBitmap(src);
            c.DrawImage(img, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        phbmp = ToHBitmap(scaled);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    private static IntPtr ToHBitmap(SKBitmap bmp)
    {
        var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = bmp.Width, biHeight = -bmp.Height, biPlanes = 1, biBitCount = 32 };
        var h = CreateDIBSection(IntPtr.Zero, ref bi, 0, out var bits, IntPtr.Zero, 0);
        if (h == IntPtr.Zero) throw new COMException("No bitmap", unchecked((int)0x8007000E));
        var px = bmp.GetPixelSpan();
        unsafe { px.CopyTo(new Span<byte>((void*)bits, px.Length)); }
        return h;
    }

    /// <summary>The file as Explorer hands it over (a COM stream), readable by ZipArchive.</summary>
    private sealed class ComStream(IStream s) : Stream
    {
        private long _pos;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length { get { s.Stat(out var st, 1); return st.cbSize; } }
        public override long Position { get => _pos; set => Seek(value, SeekOrigin.Begin); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var tmp = offset == 0 ? buffer : new byte[count];
            var p = Marshal.AllocCoTaskMem(4);
            try
            {
                s.Read(tmp, count, p);
                var n = Marshal.ReadInt32(p);
                if (offset != 0) Buffer.BlockCopy(tmp, 0, buffer, offset, n);
                _pos += n;
                return n;
            }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var p = Marshal.AllocCoTaskMem(8);
            try
            {
                s.Seek(offset, (int)origin, p);
                _pos = Marshal.ReadInt64(p);
                return _pos;
            }
            finally { Marshal.FreeCoTaskMem(p); }
        }
    }
}
