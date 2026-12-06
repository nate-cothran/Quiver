using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Quiver;

/// <summary>
/// The popup. Stays resident after the first launch: clicking the pinned taskbar icon
/// starts a second Quiver.exe that just signals this one to toggle, so it appears instantly.
/// </summary>
internal sealed class LauncherForm : Form
{
    private readonly EventWaitHandle showSignal;
    private readonly SearchBox search = new();
    private readonly GlyphButton gear = new() { Glyph = Glyphs.Settings };
    private readonly LauncherView view = new();
    private readonly System.Windows.Forms.Timer reloadTimer = new() { Interval = 300 };
    private readonly System.Windows.Forms.Timer fadeTimer = new() { Interval = 15 };
    private readonly System.Windows.Forms.Timer runningTimer = new() { Interval = 1500 };
    private const int HotkeyId = 0x5156; // "QV"

    private AppSettings settings = AppSettings.Load();
    private Theme theme = Theme.Current();
    private FileSystemWatcher? watcher;
    private IReadOnlyList<LauncherSection> sections = Array.Empty<LauncherSection>();
    private DateTime lastHiddenUtc = DateTime.MinValue;
    private Point anchor;
    private bool modalOpen;
    private bool hotkeyInUse;
    private Dictionary<string, RunningApps.Target> runningTargets = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, IntPtr> runningWindows = new(StringComparer.OrdinalIgnoreCase);

    public LauncherForm(EventWaitHandle showSignal)
    {
        this.showSignal = showSignal;

        Text = "Quiver";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = true;   // lets you pin it, and makes a taskbar click toggle it closed
        TopMost = true;
        KeyPreview = true;
        AllowTransparency = true; // fade-in without a handle recreate on first show
        AutoScaleMode = AutoScaleMode.None; // layout is DPI-scaled by hand (Ui.Px)
        Font = new Font("Segoe UI", 9f);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        Controls.Add(search);
        Controls.Add(gear);
        Controls.Add(view);

        search.QueryChanged += (_, _) => view.Filter = search.Query;
        gear.Click += (_, _) => ShowMainMenu(gear.PointToScreen(new Point(0, gear.Height)));
        view.LaunchRequested += LaunchItem;
        view.ItemMenuRequested += ShowItemMenu;
        view.BackgroundMenuRequested += ShowMainMenu;
        view.FilesDropped += OnFilesDropped;
        view.HeaderMenuRequested += ShowHeaderMenu;
        view.ItemMoved += OnItemMoved;
        runningTimer.Tick += (_, _) => { if (Visible) RefreshRunning(); };
        view.CollapsedChanged += names =>
        {
            settings.CollapsedSections = new List<string>(names);
            settings.Save(); // popup keeps its size while open; it re-fits next time it opens
        };

        reloadTimer.Tick += (_, _) => { reloadTimer.Stop(); Reload(); };
        fadeTimer.Tick += (_, _) =>
        {
            Opacity = Math.Min(1.0, Opacity + 0.2);
            if (Opacity >= 1.0) fadeTimer.Stop();
        };
    }

    // ------------------------------------------------------------------ lifecycle
    public void Start(bool showNow)
    {
        _ = Handle; // create the window so cross-thread BeginInvoke works while hidden
        ApplyTheme();
        Reload();
        StartWatcher();
        StartSignalListener();
        RegisterHotkey();
        if (showNow) ShowAt(Cursor.Position);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= 0x00020000; // WS_MINIMIZEBOX: lets a taskbar-button click "minimize" (= hide) us
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int pref = Native.DWMWCP_ROUND;
        try { Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int)); } catch { }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_SYSCOMMAND && ((int)m.WParam & 0xFFF0) == Native.SC_MINIMIZE)
        {
            HidePopup();
            return;
        }
        if (m.Msg == Native.WM_HOTKEY && (int)m.WParam == HotkeyId)
        {
            OnHotkey();
            return;
        }
        base.WndProc(ref m);
    }

    private void StartSignalListener()
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                showSignal.WaitOne();
                try { BeginInvoke(new Action(OnSignal)); }
                catch { return; } // form disposed → app exiting
            }
        })
        { IsBackground = true, Name = "Quiver.Signal" };
        t.Start();
    }

    /// <summary>Another Quiver.exe was launched (taskbar click). Toggle.</summary>
    private void OnSignal()
    {
        if (Visible) { HidePopup(); return; }
        // The same click that deactivated (and hid) us also launches a new instance; ignore that echo.
        if ((DateTime.UtcNow - lastHiddenUtc).TotalMilliseconds < 400) return;
        ShowAt(Cursor.Position);
    }

    // ------------------------------------------------------------------ global hotkey
    private void RegisterHotkey()
    {
        Native.UnregisterHotKey(Handle, HotkeyId);
        hotkeyInUse = false;
        var hk = Hotkey.Lookup(settings.Hotkey);
        if (hk != null)
        {
            if (Native.RegisterHotKey(Handle, HotkeyId, hk.Value.Mods | Native.MOD_NOREPEAT, hk.Value.Vk))
            {
                search.SetBadge(settings.Hotkey);
                return;
            }
            hotkeyInUse = true; // another app already owns this combination
        }
        search.SetBadge("");
    }

    /// <summary>Hotkey pressed: open centred above the taskbar on the monitor the mouse is on (or close).</summary>
    private void OnHotkey()
    {
        if (Visible) { HidePopup(); return; }
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        ShowAt(new Point(wa.Left + wa.Width / 2, wa.Bottom - 1));
    }

    // ------------------------------------------------------------------ show / hide
    private void ShowAt(Point at)
    {
        anchor = at;
        theme = Theme.Current();
        ApplyTheme();
        search.Clear();
        view.ResetView();
        RefreshRunning();
        Reposition();

        Opacity = 0;
        Show();
        Native.SetForegroundWindow(Handle);
        Activate();
        search.FocusInput();
        fadeTimer.Start();
        runningTimer.Start();
    }

    private void HidePopup()
    {
        if (!Visible) return;
        fadeTimer.Stop();
        runningTimer.Stop();
        view.CancelReorder();
        Hide();
        lastHiddenUtc = DateTime.UtcNow;
        search.Clear();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 etc. just hides; only "Exit Quiver" / Windows shutdown really ends the process.
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HidePopup();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!modalOpen) HidePopup();
    }

    /// <summary>Sizes the popup to its content and parks it just above the taskbar, near the click.</summary>
    private void Reposition()
    {
        var screen = Screen.FromPoint(anchor);
        var wa = screen.WorkingArea;
        var bounds = screen.Bounds;
        int gap = this.Px(10), b = 1;

        int viewWidth = view.PreferredContentWidth(settings.IsGrid, settings.Columns);
        int chromeTop = b + this.Px(12) + this.Px(36) + this.Px(6);
        int full = view.MeasureFullHeight(viewWidth);
        int w = viewWidth + b * 2;
        int h = Math.Clamp(chromeTop + full + b, this.Px(200), (int)(wa.Height * 0.75));
        Size = new Size(w, h);
        LayoutChrome();

        int x = anchor.X - w / 2, y;
        if (wa.Bottom < bounds.Bottom) y = wa.Bottom - h - gap;                     // taskbar at bottom
        else if (wa.Top > bounds.Top) y = wa.Top + gap;                             // taskbar at top
        else if (wa.Left > bounds.Left) { x = wa.Left + gap; y = anchor.Y - h / 2; } // left
        else if (wa.Right < bounds.Right) { x = wa.Right - w - gap; y = anchor.Y - h / 2; } // right
        else y = wa.Bottom - h - gap;                                               // auto-hide taskbar

        x = Math.Clamp(x, wa.Left + gap, Math.Max(wa.Left + gap, wa.Right - w - gap));
        y = Math.Clamp(y, wa.Top + gap, Math.Max(wa.Top + gap, wa.Bottom - h - gap));
        Location = new Point(x, y);
    }

    private void LayoutChrome()
    {
        int b = 1, pad = this.Px(12), bar = this.Px(36);
        gear.Bounds = new Rectangle(ClientSize.Width - b - pad - bar, b + pad, bar, bar);
        search.Bounds = new Rectangle(b + pad, b + pad, gear.Left - this.Px(8) - (b + pad), bar);
        int top = b + pad + bar + this.Px(6);
        view.Bounds = new Rectangle(b, top, ClientSize.Width - b * 2, ClientSize.Height - top - b);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (Visible) Reposition();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private void ApplyTheme()
    {
        BackColor = theme.Back;
        search.ApplyTheme(theme);
        gear.ApplyTheme(theme);
        view.ApplyTheme(theme);
        view.SetMode(settings.IsGrid);
        view.SetCollapsed(settings.CollapsedSections ?? new List<string>());
        Invalidate();
    }

    // ------------------------------------------------------------------ keyboard
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                if (view.IsReordering) view.CancelReorder();
                else if (search.Query.Length > 0) search.Clear();
                else HidePopup();
                return true;

            case Keys.Up: case Keys.Down: case Keys.PageUp: case Keys.PageDown:
                view.MoveSelection(keyData);
                return true;

            case Keys.Left: case Keys.Right:
                if (settings.IsGrid) { view.MoveSelection(keyData); return true; }
                break;

            case Keys.Enter:
                if (view.SelectedItem is { } item) LaunchItem(item, LaunchMode.Normal);
                return true;
            case Keys.Shift | Keys.Enter:
                if (view.SelectedItem is { } itemNew) LaunchItem(itemNew, LaunchMode.NewInstance);
                return true;
            case Keys.Control | Keys.Shift | Keys.Enter:
                if (view.SelectedItem is { } itemAdmin) LaunchItem(itemAdmin, LaunchMode.Admin);
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ------------------------------------------------------------------ actions
    private void LaunchItem(LauncherItem item, LaunchMode mode)
    {
        // Already open? Bring it forward instead of starting another copy (Shift+click forces a new one).
        if (mode == LaunchMode.Normal && runningWindows.TryGetValue(item.Path, out var hwnd) && Native.IsWindowVisible(hwnd))
        {
            RunningApps.Activate(hwnd); // do this while we still own the foreground
            HidePopup();
            return;
        }

        HidePopup();
        string? error = ShellActions.Launch(item.Path, mode == LaunchMode.Admin);
        if (error != null) MessageBox.Show(error, "Quiver", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void OnFilesDropped(string[] files, string? folder)
    {
        var failures = ShellActions.AddItems(files, folder ?? settings.ShortcutsFolder);
        Reload();
        if (failures.Count > 0) ShowModalMessage("Some items couldn't be added:\n\n" + string.Join("\n", failures));
    }

    private void Reload()
    {
        try { sections = ShortcutStore.Load(settings.ShortcutsFolder, settings.OrderFor); }
        catch (Exception ex)
        {
            sections = Array.Empty<LauncherSection>();
            System.Diagnostics.Debug.WriteLine(ex);
        }

        IconCache.Clear();
        foreach (var s in sections)
            foreach (var i in s.Items) IconCache.Get(i.Path); // warm the cache so the popup paints instantly

        view.SetSections(sections);
        runningTargets = RunningApps.ResolveTargets(sections);
        if (Visible) RefreshRunning();
        if (settings.UpdateJumpList) JumpListBuilder.Update(sections);
        if (Visible) Reposition();
    }

    private void RefreshRunning()
    {
        try { runningWindows = RunningApps.Find(runningTargets); }
        catch { runningWindows = new(StringComparer.OrdinalIgnoreCase); }
        view.SetRunning(runningWindows.Keys);
    }

    // ------------------------------------------------------------------ reorder
    /// <summary>Drag-to-reorder finished: save the new order, moving the file if it changed sections.</summary>
    private void OnItemMoved(LauncherItem item, string targetFolder, int index)
    {
        string sourceFolder = Path.GetDirectoryName(item.Path)!;
        string fileName = Path.GetFileName(item.Path);
        bool sameFolder = SamePath(sourceFolder, targetFolder);

        var target = sections.FirstOrDefault(s => SamePath(s.FolderPath, targetFolder));
        var names = target?.Items.Select(i => Path.GetFileName(i.Path)).ToList() ?? new List<string>();

        if (sameFolder)
        {
            int from = names.FindIndex(n => n.Equals(fileName, StringComparison.OrdinalIgnoreCase));
            if (from < 0) return;
            if (index == from || index == from + 1) return; // dropped where it already was
            names.RemoveAt(from);
            if (from < index) index--;
        }
        else
        {
            try
            {
                string dest = ShortcutStore.UniquePath(Path.Combine(targetFolder, fileName));
                File.Move(item.Path, dest);
                if (settings.Order.TryGetValue(settings.SectionKey(sourceFolder), out var old))
                    old.RemoveAll(n => n.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                fileName = Path.GetFileName(dest);
            }
            catch (Exception ex)
            {
                ShowModalMessage($"Couldn't move \"{item.Name}\".\n\n{ex.Message}");
                return;
            }
        }

        names.Insert(Math.Clamp(index, 0, names.Count), fileName);
        settings.Order[settings.SectionKey(targetFolder)] = names;
        settings.Save();
        Reload();
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private void StartWatcher()
    {
        watcher?.Dispose();
        watcher = null;
        try
        {
            Directory.CreateDirectory(settings.ShortcutsFolder);
            watcher = new FileSystemWatcher(settings.ShortcutsFolder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                SynchronizingObject = this
            };
            FileSystemEventHandler changed = (_, _) => { reloadTimer.Stop(); reloadTimer.Start(); };
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Changed += changed;
            watcher.Renamed += (_, _) => { reloadTimer.Stop(); reloadTimer.Start(); };
            watcher.EnableRaisingEvents = true;
        }
        catch { /* folder on an unavailable drive, etc. — manual Refresh still works */ }
    }

    // ------------------------------------------------------------------ menus
    private ContextMenuStrip NewMenu() => new()
    {
        Renderer = new ThemedMenuRenderer(theme),
        ShowImageMargin = true,
        Font = new Font("Segoe UI", 9f)
    };

    private void ShowItemMenu(LauncherItem item, Point screen)
    {
        var menu = NewMenu();
        var bold = new Font("Segoe UI Semibold", 9f);
        if (runningWindows.ContainsKey(item.Path))
        {
            menu.Items.Add(new ToolStripMenuItem("Switch to", null, (_, _) => LaunchItem(item, LaunchMode.Normal)) { Font = bold });
            menu.Items.Add("Open new window", null, (_, _) => LaunchItem(item, LaunchMode.NewInstance));
        }
        else
        {
            menu.Items.Add(new ToolStripMenuItem("Open", null, (_, _) => LaunchItem(item, LaunchMode.Normal)) { Font = bold });
        }
        menu.Items.Add("Run as administrator", null, (_, _) => LaunchItem(item, LaunchMode.Admin));
        menu.Items.Add("Open file location", null, (_, _) => { HidePopup(); ShellActions.OpenLocation(item.Path); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Remove from Quiver", null, (_, _) =>
        {
            if (!ShellActions.Recycle(item.Path)) ShowModalMessage($"Couldn't remove \"{item.Name}\".");
            Reload();
        });
        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        menu.Show(screen);
    }

    private void ShowHeaderMenu(string sectionName, string folder, Point screen)
    {
        var menu = NewMenu();
        string key = settings.SectionKey(folder);
        menu.Items.Add(new ToolStripMenuItem("Sort A–Z", null, (_, _) =>
        {
            settings.Order.Remove(key);
            settings.Save();
            Reload();
        }) { Enabled = settings.Order.ContainsKey(key) });
        menu.Items.Add("Open this folder", null, (_, _) => { HidePopup(); ShellActions.OpenFolder(folder); });
        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        menu.Show(screen);
    }

    private void ShowMainMenu(Point screen)
    {
        var menu = NewMenu();

        menu.Items.Add("Open shortcuts folder", null, (_, _) => { HidePopup(); ShellActions.OpenFolder(settings.ShortcutsFolder); });
        menu.Items.Add("Import desktop shortcuts…", null, (_, _) => ImportFromDesktop());
        menu.Items.Add("Change shortcuts folder…", null, (_, _) => ChangeFolder());
        menu.Items.Add(new ToolStripSeparator());

        var gridItem = new ToolStripMenuItem("Grid view", null, (_, _) => SetView("grid")) { Checked = settings.IsGrid };
        var listItem = new ToolStripMenuItem("List view", null, (_, _) => SetView("list")) { Checked = !settings.IsGrid };
        menu.Items.Add(gridItem);
        menu.Items.Add(listItem);

        var cols = new ToolStripMenuItem("Columns") { Enabled = settings.IsGrid };
        for (int c = 3; c <= 6; c++)
        {
            int n = c;
            cols.DropDownItems.Add(new ToolStripMenuItem(n.ToString(), null, (_, _) =>
            {
                settings.Columns = n; settings.Save(); Reposition();
            }) { Checked = settings.Columns == n });
        }
        if (cols.DropDown is ToolStripDropDownMenu dd) dd.Renderer = menu.Renderer;
        menu.Items.Add(cols);
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add(new ToolStripMenuItem("Show in taskbar jump list", null, (_, _) =>
        {
            settings.UpdateJumpList = !settings.UpdateJumpList;
            settings.Save();
            if (settings.UpdateJumpList) JumpListBuilder.Update(sections); else JumpListBuilder.Clear();
        }) { Checked = settings.UpdateJumpList });

        var hotkeyMenu = new ToolStripMenuItem(hotkeyInUse ? $"Global hotkey ({settings.Hotkey} is in use)" : "Global hotkey");
        foreach (var label in Hotkey.Choices.Select(c => c.Label).Append(Hotkey.Off))
        {
            string choice = label;
            hotkeyMenu.DropDownItems.Add(new ToolStripMenuItem(choice, null, (_, _) =>
            {
                settings.Hotkey = choice;
                settings.Save();
                RegisterHotkey();
                if (hotkeyInUse) ShowModalMessage($"{choice} is already used by another app. Pick a different one.");
            }) { Checked = settings.Hotkey.Equals(choice, StringComparison.OrdinalIgnoreCase) });
        }
        if (hotkeyMenu.DropDown is ToolStripDropDownMenu hkdd) hkdd.Renderer = menu.Renderer;
        menu.Items.Add(hotkeyMenu);

        menu.Items.Add(new ToolStripMenuItem("Start with Windows", null, (_, _) => Startup.Set(!Startup.IsEnabled))
        { Checked = Startup.IsEnabled });

        menu.Items.Add("Refresh", null, (_, _) => Reload());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit Quiver", null, (_, _) => ExitApp());

        menu.Closed += (_, _) => BeginInvoke(new Action(menu.Dispose));
        menu.Show(screen);
    }

    private void SetView(string mode)
    {
        settings.View = mode;
        settings.Save();
        view.SetMode(settings.IsGrid);
        Reposition();
    }

    private void ImportFromDesktop()
    {
        RunModal(() =>
        {
            using var dlg = new ImportDialog(theme, ShellActions.DesktopShortcuts(), settings.ShortcutsFolder);
            if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Selected.Count > 0)
            {
                var failures = ShellActions.AddItems(dlg.Selected, settings.ShortcutsFolder);
                Reload();
                if (failures.Count > 0)
                    MessageBox.Show(this, "Some items couldn't be imported:\n\n" + string.Join("\n", failures), "Quiver");
            }
        });
    }

    private void ChangeFolder()
    {
        RunModal(() =>
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = "Choose the folder Quiver reads shortcuts from (subfolders become sections)",
                UseDescriptionForTitle = true,
                SelectedPath = settings.ShortcutsFolder,
                ShowNewFolderButton = true
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                settings.ShortcutsFolder = dlg.SelectedPath;
                settings.Save();
                StartWatcher();
                Reload();
            }
        });
    }

    private void ShowModalMessage(string text) =>
        RunModal(() => MessageBox.Show(this, text, "Quiver", MessageBoxButtons.OK, MessageBoxIcon.Information));

    /// <summary>Keeps the popup open while a dialog has focus.</summary>
    private void RunModal(Action action)
    {
        modalOpen = true;
        try { action(); }
        finally
        {
            modalOpen = false;
            if (Visible) { Activate(); search.FocusInput(); }
        }
    }

    private void ExitApp()
    {
        watcher?.Dispose();
        Native.UnregisterHotKey(Handle, HotkeyId);
        HidePopup();
        Application.Exit();
    }
}
