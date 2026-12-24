using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Octelyo.App.Services;

/// <summary>
/// Extracts local application icons from executable paths without any network requests
/// or external dependencies (pure Win32 Shell/GDI P/Invoke on Windows, safe fallback elsewhere).
/// Results are cached in memory per path (including negative caching for missing binaries).
/// </summary>
public static class AppIconService
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiSmallIcon = 0x000000001;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const int DibRgbColors = 0;
    private const uint BiRgb = 0;

    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Bitmap? GetIcon(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return null;
        if (!OperatingSystem.IsWindows()) return null;

        return Cache.GetOrAdd(executablePath, path =>
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                if (!File.Exists(path)) return null;
                return ExtractWindowsIconBitmap(path);
            }
            catch
            {
                return null;
            }
        });
    }

    [SupportedOSPlatform("windows")]
    private static WriteableBitmap? ExtractWindowsIconBitmap(string path)
    {
        var shfi = new ShFileInfo();
        var res = SHGetFileInfoW(path, 0, ref shfi, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiIcon | ShgfiLargeIcon);
        if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
        {
            res = SHGetFileInfoW(path, 0, ref shfi, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiIcon | ShgfiSmallIcon);
            if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
            {
                return null;
            }
        }

        try
        {
            if (!GetIconInfo(shfi.hIcon, out var iconInfo))
            {
                return null;
            }

            try
            {
                var hdc = GetDC(IntPtr.Zero);
                if (hdc == IntPtr.Zero) return null;
                try
                {
                    var bmp = new GdiBitmap();
                    if (iconInfo.hbmColor == IntPtr.Zero || GetObjectW(iconInfo.hbmColor, Marshal.SizeOf<GdiBitmap>(), ref bmp) == 0)
                    {
                        return null;
                    }

                    var width = bmp.bmWidth;
                    var height = Math.Abs(bmp.bmHeight);
                    if (width is <= 0 or > 128 || height is <= 0 or > 128)
                    {
                        return null;
                    }

                    var bi = new BitmapInfoHeader
                    {
                        biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                        biWidth = width,
                        biHeight = -height, // top-down
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = BiRgb
                    };

                    var pixels = new byte[width * height * 4];
                    var lines = GetDIBits(hdc, iconInfo.hbmColor, 0, (uint)height, pixels, ref bi, DibRgbColors);
                    if (lines == 0) return null;

                    var writable = new WriteableBitmap(
                        new PixelSize(width, height),
                        new Vector(96, 96),
                        PixelFormat.Bgra8888,
                        AlphaFormat.Unpremul);

                    using (var locked = writable.Lock())
                    {
                        var dstStride = locked.RowBytes;
                        var srcStride = width * 4;
                        for (var y = 0; y < height; y++)
                        {
                            Marshal.Copy(pixels, y * srcStride, locked.Address + y * dstStride, srcStride);
                        }
                    }

                    return writable;
                }
                finally
                {
                    _ = ReleaseDC(IntPtr.Zero, hdc);
                }
            }
            finally
            {
                if (iconInfo.hbmColor != IntPtr.Zero) _ = DeleteObject(iconInfo.hbmColor);
                if (iconInfo.hbmMask != IntPtr.Zero) _ = DeleteObject(iconInfo.hbmMask);
            }
        }
        finally
        {
            _ = DestroyIcon(shfi.hIcon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiBitmap
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(string pszPath, uint dwFileAttributes, ref ShFileInfo psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(IntPtr hIcon, out IconInfo piconinfo);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern int GetObjectW(IntPtr h, int c, ref GdiBitmap pv);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BitmapInfoHeader lpbmi, uint usage);
}
