using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Midad.Platform;

/// <summary>
/// Makes Windows Explorer show the map picture as the thumbnail of .midad files (like Paint.NET),
/// for this Windows user only. The handler is copied out of the build folder first, so Explorer
/// never locks the files a rebuild needs. Runs at start-up; does nothing when already set.
/// </summary>
public static class ThumbnailRegistration
{
    private const string Clsid = "{7B1C4E52-3D8A-4F0B-9C61-5A2E8D9F1B47}";
    private const string ThumbnailHandlerKey = "{e357fccd-a995-4576-b01f-234630154e96}";

    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int eventId, uint flags, IntPtr a, IntPtr b);

    public static void Ensure()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var src = Path.Combine(AppContext.BaseDirectory, "thumbs");
            var dll = Path.Combine(src, "Midad.Thumbs.dll");
            if (!File.Exists(dll)) return;
            var stamp = $"{File.GetLastWriteTimeUtc(dll).Ticks:x}-{new FileInfo(dll).Length:x}";
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Midad", "Thumbs");
            var dest = Path.Combine(root, stamp);
            if (!File.Exists(Path.Combine(dest, "Midad.Thumbs.comhost.dll")))
            {
                Directory.CreateDirectory(dest);
                foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(dest, Path.GetRelativePath(src, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(f, to, true);
                }
            }
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Midad.exe");
            var changed = false;
            changed |= SetValue($@"Software\Classes\CLSID\{Clsid}", null, "Midad map thumbnails");
            changed |= SetValue($@"Software\Classes\CLSID\{Clsid}\InprocServer32", null, Path.Combine(dest, "Midad.Thumbs.comhost.dll"));
            changed |= SetValue($@"Software\Classes\CLSID\{Clsid}\InprocServer32", "ThreadingModel", "Apartment");
            changed |= SetValue(@"Software\Classes\.midad", null, "Midad.Map");
            changed |= SetValue($@"Software\Classes\.midad\ShellEx\{ThumbnailHandlerKey}", null, Clsid);
            changed |= SetValue(@"Software\Classes\Midad.Map", null, "Midad map");
            changed |= SetValue(@"Software\Classes\Midad.Map\DefaultIcon", null, $"\"{exe}\",0");
            changed |= SetValue(@"Software\Classes\Midad.Map\shell\open\command", null, $"\"{exe}\" \"%1\"");
            if (changed) SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
            // old copies of the handler (from earlier builds), unless Explorer still has them open
            foreach (var old in Directory.GetDirectories(root))
                if (!string.Equals(old, dest, StringComparison.OrdinalIgnoreCase))
                    try { Directory.Delete(old, true); } catch { }
        }
        catch { /* thumbnails are a nicety: never stop Midad from starting */ }
    }

    private static bool SetValue(string key, string? name, string value)
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var k = Registry.CurrentUser.CreateSubKey(key);
        if (k.GetValue(name) as string == value) return false;
        k.SetValue(name ?? "", value);
        return true;
    }
}
