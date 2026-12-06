using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Quiver;

/// <summary>
/// Works out which launcher items already have a window open, so a click can switch to it
/// instead of starting a second copy. Matching is by the executable the shortcut points at.
/// </summary>
internal static class RunningApps
{
    /// <summary>What to look for: a full exe path, or (for Squirrel-style "Update.exe --processStart X.exe") just a file name.</summary>
    internal readonly record struct Target(string? FullPath, string? FileName);

    private static readonly Regex ProcessStart =
        new(@"--processStart(?:AndWait)?\s+""?([^""\s]+\.exe)""?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Resolves each item to the exe it launches. Items that aren't apps (.url, documents, Store apps) are skipped.</summary>
    public static Dictionary<string, Target> ResolveTargets(IEnumerable<LauncherSection> sections)
    {
        var map = new Dictionary<string, Target>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in sections)
        foreach (var item in section.Items)
        {
            string ext = Path.GetExtension(item.Path).ToLowerInvariant();
            if (ext == ".exe")
            {
                map[item.Path] = new Target(Path.GetFullPath(item.Path), null);
            }
            else if (ext == ".lnk")
            {
                var info = ShellLinks.Read(item.Path);
                if (info == null || !info.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;

                if (Path.GetFileName(info.Target).Equals("Update.exe", StringComparison.OrdinalIgnoreCase) &&
                    ProcessStart.Match(info.Arguments) is { Success: true } m)
                    map[item.Path] = new Target(null, m.Groups[1].Value);
                else
                    map[item.Path] = new Target(info.Target, null);
            }
        }
        return map;
    }

    /// <summary>Item path → the app's most recently used top-level window, for items that are running.</summary>
    public static Dictionary<string, IntPtr> Find(Dictionary<string, Target> targets)
    {
        var result = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        if (targets.Count == 0) return result;

        var byPath = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
        var pidPaths = new Dictionary<uint, string?>();
        uint self = (uint)Environment.ProcessId;

        // EnumWindows walks top-down in z-order, so the first window per app is its most recent one.
        Native.EnumWindows((hwnd, _) =>
        {
            if (!IsAppWindow(hwnd)) return true;
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == self) return true;
            if (!pidPaths.TryGetValue(pid, out var path)) pidPaths[pid] = path = ImagePath(pid);
            if (path == null) return true;
            byPath.TryAdd(path, hwnd);
            byName.TryAdd(Path.GetFileName(path), hwnd);
            return true;
        }, IntPtr.Zero);

        foreach (var (itemPath, target) in targets)
        {
            if (target.FullPath != null && byPath.TryGetValue(target.FullPath, out var h)) result[itemPath] = h;
            else if (target.FileName != null && byName.TryGetValue(target.FileName, out h)) result[itemPath] = h;
        }
        return result;
    }

    /// <summary>Brings a window to the front, restoring it if minimized.</summary>
    public static void Activate(IntPtr hwnd)
    {
        if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        Native.SetForegroundWindow(hwnd);
    }

    /// <summary>Roughly "would this window get a taskbar button?"</summary>
    private static bool IsAppWindow(IntPtr hwnd)
    {
        if (!Native.IsWindowVisible(hwnd)) return false;
        if (Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero) return false;
        long exStyle = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
        if ((exStyle & Native.WS_EX_TOOLWINDOW) != 0) return false;
        if (Native.GetWindowTextLength(hwnd) == 0) return false;
        // Cloaked = suspended UWP frames, windows on other virtual desktops, etc.
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        return true;
    }

    private static string? ImagePath(uint pid)
    {
        IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return Native.QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { Native.CloseHandle(h); }
    }
}
