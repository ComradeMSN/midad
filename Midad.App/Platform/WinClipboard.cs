using System.Runtime.InteropServices;
using SkiaSharp;

namespace Midad.Platform;

/// <summary>
/// Reads pictures from the Windows clipboard directly: a screenshot (PNG or bitmap data) or image
/// files copied in Explorer (Ctrl+C on a file). Avalonia's own clipboard only sees some of these.
/// </summary>
public static class WinClipboard
{
    private const uint CF_DIB = 8, CF_HDROP = 15, CF_DIBV5 = 17;

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr h);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr drop, uint index, System.Text.StringBuilder? file, uint size);

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"];

    /// <summary>The picture on the clipboard, or null (and a reason) when there is none.</summary>
    public static SKBitmap? ReadImage(out string? why)
    {
        why = null;
        if (!OperatingSystem.IsWindows()) { why = "Only on Windows"; return null; }
        var open = false;
        for (var i = 0; i < 10 && !(open = OpenClipboard(IntPtr.Zero)); i++) Thread.Sleep(20);
        if (!open) { why = "The clipboard is busy, try again"; return null; }
        try
        {
            // 1. Files copied in Explorer
            if (IsClipboardFormatAvailable(CF_HDROP))
            {
                var h = GetClipboardData(CF_HDROP);
                var n = DragQueryFile(h, 0xFFFFFFFF, null, 0);
                for (uint i = 0; i < n; i++)
                {
                    var sb = new System.Text.StringBuilder(1024);
                    DragQueryFile(h, i, sb, (uint)sb.Capacity);
                    var path = sb.ToString();
                    if (!ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant())) continue;
                    var bmp = SKBitmap.Decode(path);
                    if (bmp != null) return bmp;
                }
                why = "The copied file is not a picture Midad can read (PNG, JPG, BMP, GIF, WEBP)";
                return null;
            }
            // 2. PNG (screenshots, browsers): keeps transparency
            var png = RegisterClipboardFormat("PNG");
            if (IsClipboardFormatAvailable(png) && Bytes(png) is { } pb && SKBitmap.Decode(pb) is { } fromPng) return fromPng;
            // 3. Plain bitmap data
            foreach (var f in new[] { CF_DIBV5, CF_DIB })
                if (IsClipboardFormatAvailable(f) && Bytes(f) is { } dib && FromDib(dib) is { } fromDib) return fromDib;
            why = "There is no picture on the clipboard";
            return null;
        }
        finally { CloseClipboard(); }
    }

    private static byte[]? Bytes(uint format)
    {
        var h = GetClipboardData(format);
        if (h == IntPtr.Zero) return null;
        var p = GlobalLock(h);
        if (p == IntPtr.Zero) return null;
        try
        {
            var size = (int)GlobalSize(h).ToUInt64();
            var b = new byte[size];
            Marshal.Copy(p, b, 0, size);
            return b;
        }
        finally { GlobalUnlock(h); }
    }

    /// <summary>Bitmap data without a file header: rebuilt as 32-bit pixels (or handed to the BMP decoder).</summary>
    private static SKBitmap? FromDib(byte[] dib)
    {
        if (dib.Length < 40) return null;
        var headerSize = BitConverter.ToInt32(dib, 0);
        var w = BitConverter.ToInt32(dib, 4);
        var hRaw = BitConverter.ToInt32(dib, 8);
        var bpp = BitConverter.ToUInt16(dib, 14);
        var compression = BitConverter.ToUInt32(dib, 16);
        var h = Math.Abs(hRaw);
        var bottomUp = hRaw > 0;
        if (w <= 0 || h <= 0) return null;
        if (bpp == 32 && (compression == 0 || compression == 3))
        {
            var offset = headerSize + (compression == 3 && headerSize == 40 ? 12 : 0);
            if (offset + w * h * 4 > dib.Length) return null;
            var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            var dst = bmp.GetPixelSpan();
            var anyAlpha = false;
            for (var i = 0; i < w * h; i++) if (dib[offset + i * 4 + 3] != 0) { anyAlpha = true; break; }
            var buf = new byte[w * h * 4];
            for (var y = 0; y < h; y++)
            {
                var src = offset + (bottomUp ? h - 1 - y : y) * w * 4;
                Buffer.BlockCopy(dib, src, buf, y * w * 4, w * 4);
            }
            if (!anyAlpha) for (var i = 3; i < buf.Length; i += 4) buf[i] = 255; // no alpha channel: fully opaque
            Marshal.Copy(buf, 0, bmp.GetPixels(), buf.Length);
            bmp.NotifyPixelsChanged();
            return bmp;
        }
        // Anything else (24-bit, palettes): add a file header and let the BMP decoder read it.
        var colors = BitConverter.ToInt32(dib, 32);
        if (bpp <= 8 && colors == 0) colors = 1 << bpp;
        var dataOffset = 14 + headerSize + colors * 4 + (compression == 3 && headerSize == 40 ? 12 : 0);
        var file = new byte[14 + dib.Length];
        file[0] = (byte)'B'; file[1] = (byte)'M';
        BitConverter.GetBytes(file.Length).CopyTo(file, 2);
        BitConverter.GetBytes(dataOffset).CopyTo(file, 10);
        dib.CopyTo(file, 14);
        return SKBitmap.Decode(file);
    }
}
