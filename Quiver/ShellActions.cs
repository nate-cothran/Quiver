using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Quiver;

/// <summary>Launching, adding and removing shortcuts. UI-free: callers show errors.</summary>
internal static class ShellActions
{
    /// <summary>Launches a shortcut or file. Returns null on success, or an error message.</summary>
    public static string? Launch(string path, bool asAdmin)
    {
        try
        {
            var psi = new ProcessStartInfo(path) { UseShellExecute = true };
            if (asAdmin) psi.Verb = "runas";
            using var _ = Process.Start(psi);
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return null; // user cancelled the UAC prompt
        }
        catch (Exception ex)
        {
            return $"Couldn't open \"{Path.GetFileNameWithoutExtension(path)}\".\n\n{ex.Message}";
        }
    }

    /// <summary>Opens Explorer with the shortcut's target selected (or the shortcut itself).</summary>
    public static void OpenLocation(string path)
    {
        string select = path;
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var info = ShellLinks.Read(path);
            if (info != null && (File.Exists(info.Target) || Directory.Exists(info.Target)))
                select = info.Target;
        }
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{select}\"") { UseShellExecute = true })?.Dispose(); }
        catch { /* ignore */ }
    }

    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose(); }
        catch { /* ignore */ }
    }

    /// <summary>
    /// Adds dropped/imported items to a folder. Shortcuts (.lnk/.url/.appref-ms) are copied;
    /// anything else (an .exe, a document, a folder) gets a new .lnk pointing at it.
    /// Returns the list of failures (empty on full success).
    /// </summary>
    public static List<string> AddItems(IEnumerable<string> paths, string folder)
    {
        var failures = new List<string>();
        Directory.CreateDirectory(folder);
        string folderFull = Path.GetFullPath(folder).TrimEnd('\\') + "\\";

        foreach (var p in paths)
        {
            try
            {
                string full = Path.GetFullPath(p);
                if (full.StartsWith(folderFull, StringComparison.OrdinalIgnoreCase)) continue; // already here

                string ext = Path.GetExtension(full).ToLowerInvariant();
                if (ext is ".lnk" or ".url" or ".appref-ms")
                {
                    File.Copy(full, ShortcutStore.UniquePath(Path.Combine(folder, Path.GetFileName(full))));
                }
                else
                {
                    string name = Directory.Exists(full)
                        ? new DirectoryInfo(full).Name
                        : Path.GetFileNameWithoutExtension(full);
                    ShellLinks.Create(full, ShortcutStore.UniquePath(Path.Combine(folder, name + ".lnk")));
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(p)}: {ex.Message}");
            }
        }
        return failures;
    }

    /// <summary>Moves a launcher entry to the Recycle Bin (never touches the app itself).</summary>
    public static bool Recycle(string path)
    {
        var op = new Native.SHFILEOPSTRUCT
        {
            wFunc = Native.FO_DELETE,
            pFrom = path + '\0', // marshaller adds the second terminating null
            fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMATION | Native.FOF_SILENT | Native.FOF_NOERRORUI)
        };
        return Native.SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    /// <summary>Shortcuts sitting on the user's and the public desktop.</summary>
    public static IReadOnlyList<string> DesktopShortcuts()
    {
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };
        var exts = new[] { ".lnk", ".url", ".appref-ms" };
        return folders
            .Where(f => !string.IsNullOrEmpty(f) && Directory.Exists(f))
            .SelectMany(f => Directory.GetFiles(f))
            .Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => Path.GetFileName(f), NaturalComparer.Instance)
            .ToList();
    }
}

/// <summary>"Start with Windows" via the per-user Run key (starts hidden so the first click is instant).</summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Quiver";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey);
                return k?.GetValue(ValueName) is string;
            }
            catch { return false; }
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) k.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --background");
            else k.DeleteValue(ValueName, false);
        }
        catch { /* ignore */ }
    }
}
