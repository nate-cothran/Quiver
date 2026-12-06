using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Quiver;

/// <summary>
/// Mirrors the launcher into the taskbar jump list (right-click the pinned icon).
/// Root items become "Tasks"; each subfolder becomes its own category.
/// Every entry points back at Quiver.exe --launch "path", so .lnk, .url, and
/// anything else launch the same way they do from the popup.
/// </summary>
internal static class JumpListBuilder
{
    private const string LaunchSwitch = "--launch";

    public static void Update(IReadOnlyList<LauncherSection> sections)
    {
        Native.ICustomDestinationList? list = null;
        try
        {
            string exe = Environment.ProcessPath ?? "";
            if (exe.Length == 0) return;

            list = (Native.ICustomDestinationList)new Native.CDestinationList();
            Guid iidArray = typeof(Native.IObjectArray).GUID;
            if (list.BeginList(out _, ref iidArray, out object removedObj) < 0) return;

            var removed = ReadRemovedArguments(removedObj as Native.IObjectArray);
            Native.Release(removedObj);

            // Named sections → custom categories (Windows shows these above Tasks).
            foreach (var section in sections.Where(s => s.Name.Length > 0))
            {
                var col = BuildCollection(exe, section.Items, removed);
                if (col == null) continue;
                list.AppendCategory(section.Name, (Native.IObjectArray)col); // ignore per-category failure
                Native.Release(col);
            }

            // Root items → Tasks.
            var root = sections.FirstOrDefault(s => s.Name.Length == 0);
            if (root != null)
            {
                var tasks = BuildCollection(exe, root.Items, null);
                if (tasks != null)
                {
                    list.AddUserTasks((Native.IObjectArray)tasks);
                    Native.Release(tasks);
                }
            }

            list.CommitList();
        }
        catch
        {
            try { list?.AbortList(); } catch { }
        }
        finally { Native.Release(list); }
    }

    public static void Clear()
    {
        Native.ICustomDestinationList? list = null;
        try
        {
            list = (Native.ICustomDestinationList)new Native.CDestinationList();
            list.DeleteList(null);
        }
        catch { }
        finally { Native.Release(list); }
    }

    /// <summary>Parses "--launch &lt;path&gt;" from a command line. Returns the path or null.</summary>
    public static string? ParseLaunchArgs(string[] args)
    {
        if (args.Length >= 2 && args[0].Equals(LaunchSwitch, StringComparison.OrdinalIgnoreCase))
            return args[1];
        return null;
    }

    private static Native.IObjectCollection? BuildCollection(string exe, IReadOnlyList<LauncherItem> items, HashSet<string>? removed)
    {
        if (items.Count == 0) return null;
        var col = (Native.IObjectCollection)new Native.CEnumerableObjectCollection();
        int added = 0;
        foreach (var item in items)
        {
            string args = $"{LaunchSwitch} \"{item.Path}\"";
            if (removed != null && removed.Contains(args)) continue; // user removed it from the jump list
            var link = MakeLink(exe, args, item);
            if (link == null) continue;
            col.AddObject(link);
            added++;
        }
        if (added == 0) { Native.Release(col); return null; }
        return col;
    }

    private static Native.IShellLinkW? MakeLink(string exe, string args, LauncherItem item)
    {
        try
        {
            var link = (Native.IShellLinkW)new Native.CShellLink();
            link.SetPath(exe);
            link.SetArguments(args);
            var (iconPath, iconIndex) = ResolveIcon(item.Path, exe);
            link.SetIconLocation(iconPath, iconIndex);
            link.SetDescription(item.Name);

            var store = (Native.IPropertyStore)link;
            var key = Native.PKEY_Title;
            var pv = new Native.PropVariant { vt = Native.VT_LPWSTR, p = Marshal.StringToCoTaskMemUni(item.Name) };
            try
            {
                store.SetValue(ref key, ref pv);
                store.Commit();
            }
            finally { Native.PropVariantClear(ref pv); }
            return link;
        }
        catch { return null; }
    }

    /// <summary>Best icon source for a jump list entry: the shortcut's icon, its target, or Quiver itself.</summary>
    private static (string path, int index) ResolveIcon(string itemPath, string fallbackExe)
    {
        string ext = Path.GetExtension(itemPath).ToLowerInvariant();
        if (ext == ".lnk")
        {
            var info = ShellLinks.Read(itemPath);
            if (info != null)
            {
                if (info.IconPath.Length > 0 && File.Exists(info.IconPath)) return (info.IconPath, info.IconIndex);
                if (info.Target.Length > 0 && File.Exists(info.Target)) return (info.Target, 0);
            }
        }
        else if (ext is ".exe" or ".ico")
        {
            return (itemPath, 0);
        }
        return (fallbackExe, 0);
    }

    private static HashSet<string> ReadRemovedArguments(Native.IObjectArray? removed)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (removed == null) return set;
        try
        {
            removed.GetCount(out uint count);
            Guid iidLink = typeof(Native.IShellLinkW).GUID;
            for (uint i = 0; i < count; i++)
            {
                removed.GetAt(i, ref iidLink, out object obj);
                if (obj is Native.IShellLinkW link)
                {
                    var sb = new StringBuilder(1024);
                    link.GetArguments(sb, sb.Capacity);
                    set.Add(sb.ToString());
                }
                Native.Release(obj);
            }
        }
        catch { }
        return set;
    }
}
