using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Quiver;

internal sealed record LauncherItem(string Name, string Path, string Section);

internal sealed record LauncherSection(string Name, string FolderPath, IReadOnlyList<LauncherItem> Items);

/// <summary>Persisted user settings (%APPDATA%\Quiver\settings.json).</summary>
internal sealed class AppSettings
{
    public string ShortcutsFolder { get; set; } = DefaultShortcutsFolder;
    public string View { get; set; } = "grid";      // "grid" | "list"
    public int Columns { get; set; } = 4;           // grid columns
    public bool UpdateJumpList { get; set; } = true;
    public List<string> CollapsedSections { get; set; } = new();
    public string Hotkey { get; set; } = Quiver.Hotkey.Default;

    /// <summary>
    /// Custom item order per section, set by drag-to-reorder. Key: the section folder's path
    /// relative to the shortcuts folder ("" for the top section). Value: file names in order.
    /// Sections without an entry fall back to natural file-name order.
    /// </summary>
    public Dictionary<string, List<string>> Order { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string SectionKey(string folderPath)
    {
        string rel = Path.GetRelativePath(ShortcutsFolder, folderPath);
        return rel == "." ? "" : rel;
    }

    public IReadOnlyList<string>? OrderFor(string folderPath) =>
        Order.TryGetValue(SectionKey(folderPath), out var list) ? list : null;

    public bool IsGrid => !string.Equals(View, "list", StringComparison.OrdinalIgnoreCase);

    public static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Quiver");

    public static string DefaultShortcutsFolder => Path.Combine(DataFolder, "Shortcuts");

    private static string FilePath => Path.Combine(DataFolder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                if (s != null)
                {
                    if (string.IsNullOrWhiteSpace(s.ShortcutsFolder)) s.ShortcutsFolder = DefaultShortcutsFolder;
                    s.Columns = Math.Clamp(s.Columns, 2, 8);
                    s.Order = new Dictionary<string, List<string>>(s.Order ?? new(), StringComparer.OrdinalIgnoreCase);
                    s.CollapsedSections ??= new();
                    s.Hotkey ??= Quiver.Hotkey.Default;
                    return s;
                }
            }
        }
        catch { /* fall back to defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* non-fatal */ }
    }
}

/// <summary>
/// Reads the shortcuts folder. Files in the root become the top (unnamed) section;
/// each subfolder becomes a named section. A leading "1 - ", "02." etc. on a file or
/// folder name controls ordering and is hidden from the display name.
/// </summary>
internal static class ShortcutStore
{
    private static readonly Regex OrderPrefix = new(@"^\d+\s*[-._)]\s*", RegexOptions.Compiled);
    private static readonly Regex ShortcutSuffix = new(@"\s+-\s+Shortcut(\s\(\d+\))?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static IReadOnlyList<LauncherSection> Load(string root, Func<string, IReadOnlyList<string>?>? orderFor = null)
    {
        Directory.CreateDirectory(root);
        var sections = new List<LauncherSection>
        {
            new("", root, ReadItems(root, "", orderFor?.Invoke(root)))
        };

        foreach (var dir in Directory.GetDirectories(root)
                     .Where(IsVisible)
                     .OrderBy(d => Path.GetFileName(d), NaturalComparer.Instance))
        {
            string name = CleanName(Path.GetFileName(dir));
            sections.Add(new LauncherSection(name, dir, ReadItems(dir, name, orderFor?.Invoke(dir))));
        }
        return sections;
    }

    private static List<LauncherItem> ReadItems(string dir, string section, IReadOnlyList<string>? order)
    {
        var files = Directory.GetFiles(dir)
            .Where(f => IsVisible(f) && !Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => Path.GetFileName(f), NaturalComparer.Instance)
            .ToList();

        if (order is { Count: > 0 })
        {
            // Saved order first; anything new (not in the saved list) follows in name order.
            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < order.Count; i++) rank.TryAdd(order[i], i);
            files = files
                .Select((f, i) => (f, key: rank.TryGetValue(Path.GetFileName(f), out int r) ? r : order.Count + i))
                .OrderBy(x => x.key)
                .Select(x => x.f)
                .ToList();
        }

        return files.Select(f => new LauncherItem(CleanName(Path.GetFileNameWithoutExtension(f)), f, section)).ToList();
    }

    private static bool IsVisible(string path)
    {
        try { return (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) == 0; }
        catch { return false; }
    }

    public static string CleanName(string raw)
    {
        string s = ShortcutSuffix.Replace(raw, "");
        s = OrderPrefix.Replace(s, "");
        return s.Length == 0 ? raw : s;
    }

    /// <summary>"Name.lnk" → "Name (2).lnk" if taken.</summary>
    public static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!;
        string stem = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}

/// <summary>Explorer-style ordering ("2 - B" before "10 - A").</summary>
internal sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();
    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        try { return Native.StrCmpLogicalW(x, y); }
        catch { return string.Compare(x, y, StringComparison.OrdinalIgnoreCase); }
    }
}

/// <summary>The global hotkey choices offered in the ⚙ menu.</summary>
internal static class Hotkey
{
    public const string Default = "Ctrl+Alt+Space";
    public const string Off = "Off";

    // (label, modifiers, virtual key)
    public static readonly (string Label, uint Mods, uint Vk)[] Choices =
    {
        ("Ctrl+Alt+Space", Native.MOD_CONTROL | Native.MOD_ALT, 0x20),
        ("Ctrl+Shift+Space", Native.MOD_CONTROL | Native.MOD_SHIFT, 0x20),
        ("Ctrl+Alt+Q", Native.MOD_CONTROL | Native.MOD_ALT, 0x51),
        ("Alt+`", Native.MOD_ALT, 0xC0),
    };

    public static (uint Mods, uint Vk)? Lookup(string label)
    {
        foreach (var c in Choices)
            if (c.Label.Equals(label, StringComparison.OrdinalIgnoreCase)) return (c.Mods, c.Vk);
        return null;
    }
}
