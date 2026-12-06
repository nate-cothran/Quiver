using System;
using System.Collections.Generic;
using System.Drawing;

namespace Quiver;

/// <summary>
/// 48px shell icons (the same ones Explorer shows, without the shortcut arrow),
/// pulled from the system image list and cached per path.
/// </summary>
internal static class IconCache
{
    private static readonly Dictionary<string, Bitmap> cache = new(StringComparer.OrdinalIgnoreCase);
    private static Native.IImageList? imageList;
    private static Bitmap? fallback;

    public static Bitmap Get(string path)
    {
        if (cache.TryGetValue(path, out var bmp)) return bmp;
        bmp = Extract(path) ?? (fallback ??= SystemIcons.Application.ToBitmap());
        cache[path] = bmp;
        return bmp;
    }

    public static void Clear()
    {
        foreach (var b in cache.Values)
            if (!ReferenceEquals(b, fallback)) b.Dispose();
        cache.Clear();
    }

    private static Bitmap? Extract(string path)
    {
        try
        {
            var info = new Native.SHFILEINFO();
            IntPtr ok = Native.SHGetFileInfo(path, 0, ref info,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.SHFILEINFO>(), Native.SHGFI_SYSICONINDEX);
            if (ok == IntPtr.Zero) return null;

            if (imageList == null)
            {
                Guid iid = typeof(Native.IImageList).GUID;
                if (Native.SHGetImageList(Native.SHIL_EXTRALARGE, ref iid, out var list) != 0) return null;
                imageList = list;
            }

            if (imageList.GetIcon(info.iIcon, Native.ILD_TRANSPARENT, out IntPtr hIcon) != 0 || hIcon == IntPtr.Zero)
                return null;
            try
            {
                using var icon = Icon.FromHandle(hIcon);
                return icon.ToBitmap();
            }
            finally { Native.DestroyIcon(hIcon); }
        }
        catch { return null; }
    }
}
