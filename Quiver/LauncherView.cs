using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;
using System.ComponentModel;

namespace Quiver;

internal enum LaunchMode { Normal, NewInstance, Admin }

/// <summary>
/// Owner-drawn grid/list of launcher items: collapsible section headers, hover/selection,
/// type-to-filter, keyboard navigation, running-app indicators, drag-to-reorder,
/// wheel scrolling, and drag-and-drop from Explorer to add.
/// </summary>
internal sealed class LauncherView : Control
{
    private readonly record struct Cell(Rectangle Bounds, LauncherItem Item, int Band, int Local);
    private readonly record struct Header(Rectangle Bounds, string Text, string Folder, bool Collapsed, int Count);
    private readonly record struct Band(int Top, int Bottom, string Folder, Rectangle HeaderBounds, bool Collapsed, int Count);

    private readonly List<Cell> cells = new();
    private readonly List<Header> headers = new();
    private readonly List<Band> bands = new();
    private readonly Font headerFont = new("Segoe UI Semibold", 8.25f);
    private readonly Font hintFont = new("Segoe UI", 9.75f);
    private readonly HashSet<string> collapsed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> running = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer autoScroll = new() { Interval = 30 };

    private IReadOnlyList<LauncherSection> sections = Array.Empty<LauncherSection>();
    private Theme theme = Theme.Current();
    private string filter = "";
    private bool grid = true;
    private int contentHeight, scroll, hover = -1, selected = -1, hoverHeader = -1;
    private bool explorerDragActive;

    // internal reorder drag
    private int pressIndex = -1;
    private Point pressPoint, dragPoint;
    private bool reordering;
    private bool dragHappened; // this press turned into a drag, so its release is never a click
    private int dropBand = -1, dropIndex = -1;

    public event Action<LauncherItem, LaunchMode>? LaunchRequested;
    public event Action<LauncherItem, Point>? ItemMenuRequested;                // screen point
    public event Action<string, string, Point>? HeaderMenuRequested;            // section name, folder, screen point
    public event Action<Point>? BackgroundMenuRequested;                        // screen point
    public event Action<string[], string?>? FilesDropped;                       // files, target folder (null = root)
    public event Action<IReadOnlyCollection<string>>? CollapsedChanged;         // section names now collapsed
    public event Action<LauncherItem, string, int>? ItemMoved;                  // item, target folder, index in that section

    public LauncherView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false); // keep keyboard focus in the search box
        AllowDrop = true;
        Font = new Font("Segoe UI", 9f);
        autoScroll.Tick += (_, _) => AutoScrollTick();
    }

    // ---------------- metrics ----------------
    private int Pad => this.Px(10);
    private int TileW => this.Px(86);
    private int TileH => this.Px(84);
    private int RowH => this.Px(36);
    private int HeaderH => this.Px(28);
    private int SectionGap => this.Px(6);

    public int PreferredContentWidth(bool gridMode, int columns) =>
        gridMode ? Pad * 2 + columns * TileW : this.Px(320);

    /// <summary>Unfiltered content height for a given width (used to size the popup).</summary>
    public int MeasureFullHeight(int width)
    {
        string saved = filter;
        int savedWidth = Width;
        filter = "";
        Width = width;
        Relayout();
        int h = contentHeight;
        filter = saved;
        Width = savedWidth;
        Relayout();
        return h;
    }

    // ---------------- state ----------------
    public void ApplyTheme(Theme t) { theme = t; Invalidate(); }

    public void SetCollapsed(IEnumerable<string> names)
    {
        collapsed.Clear();
        foreach (var n in names) collapsed.Add(n);
        Relayout();
        Invalidate();
    }

    private void ToggleSection(string name)
    {
        if (!collapsed.Remove(name)) collapsed.Add(name);
        hover = -1;
        selected = -1;
        Relayout();
        Invalidate();
        CollapsedChanged?.Invoke(collapsed.ToList());
    }

    public void SetMode(bool gridMode) { grid = gridMode; Relayout(); Invalidate(); }

    public void SetSections(IReadOnlyList<LauncherSection> data)
    {
        CancelReorder();
        sections = data;
        Relayout();
        if (selected >= cells.Count) selected = cells.Count - 1;
        Invalidate();
    }

    /// <summary>Item paths whose app currently has a window open.</summary>
    public void SetRunning(IEnumerable<string> itemPaths)
    {
        var next = new HashSet<string>(itemPaths, StringComparer.OrdinalIgnoreCase);
        if (next.SetEquals(running)) return;
        running.Clear();
        running.UnionWith(next);
        Invalidate();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Filter
    {
        get => filter;
        set
        {
            CancelReorder();
            filter = value?.Trim() ?? "";
            scroll = 0;
            hover = -1;
            Relayout();
            selected = filter.Length > 0 && cells.Count > 0 ? 0 : -1;
            Invalidate();
        }
    }

    public void ResetView()
    {
        CancelReorder();
        scroll = 0; hover = -1; selected = -1;
        Invalidate();
    }

    public LauncherItem? SelectedItem => selected >= 0 && selected < cells.Count ? cells[selected].Item : null;

    public bool IsReordering => reordering;

    // ---------------- layout ----------------
    private void Relayout()
    {
        cells.Clear(); headers.Clear(); bands.Clear();
        int pad = Pad, y = pad, w = Math.Max(Width, 1);
        string[] tokens = filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        int cols = Math.Max(1, (w - pad * 2) / TileW);
        int gridLeft = pad + Math.Max(0, (w - pad * 2 - cols * TileW) / 2);

        foreach (var section in sections)
        {
            var items = section.Items.Where(i => Matches(i, tokens)).ToList();
            if (items.Count == 0) continue;

            // Collapsed sections stay collapsed while browsing, but search always looks inside them.
            bool isCollapsed = section.Name.Length > 0 && tokens.Length == 0 && collapsed.Contains(section.Name);
            int bandIndex = bands.Count;

            int top = y;
            var headerRect = Rectangle.Empty;
            if (section.Name.Length > 0)
            {
                headerRect = new Rectangle(pad, y, w - pad * 2, HeaderH);
                headers.Add(new Header(headerRect, section.Name, section.FolderPath, isCollapsed, items.Count));
                y += HeaderH;
            }

            if (!isCollapsed)
            {
                if (grid)
                {
                    for (int i = 0; i < items.Count; i++)
                        cells.Add(new Cell(new Rectangle(gridLeft + (i % cols) * TileW, y + (i / cols) * TileH, TileW, TileH), items[i], bandIndex, i));
                    y += (items.Count + cols - 1) / cols * TileH;
                }
                else
                {
                    for (int i = 0; i < items.Count; i++)
                        cells.Add(new Cell(new Rectangle(pad, y + i * RowH, w - pad * 2, RowH), items[i], bandIndex, i));
                    y += items.Count * RowH;
                }
            }

            y += SectionGap;
            bands.Add(new Band(top, y, section.FolderPath, headerRect, isCollapsed, items.Count));
        }

        contentHeight = bands.Count == 0 ? this.Px(120) : y - SectionGap + pad;
        ClampScroll();
    }

    private static bool Matches(LauncherItem item, string[] tokens)
    {
        foreach (var t in tokens)
            if (item.Name.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0 &&
                item.Section.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
        return true;
    }

    private void ClampScroll() => scroll = Math.Clamp(scroll, 0, Math.Max(0, contentHeight - Height));

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Relayout();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Relayout();
    }

    // ---------------- painting ----------------
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        if (bands.Count == 0)
        {
            string msg = filter.Length > 0
                ? "No matches"
                : "Drag apps or shortcuts here\nor use ⚙ › Import desktop shortcuts";
            TextRenderer.DrawText(g, msg, hintFont, ClientRectangle, theme.SubText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            if (explorerDragActive) DrawDropOutline(g);
            return;
        }

        bool searching = filter.Length > 0;
        for (int hi = 0; hi < headers.Count; hi++)
        {
            var h = headers[hi];
            var r = Offset(h.Bounds);
            if (!r.IntersectsWith(ClientRectangle)) continue;

            if (hi == hoverHeader && !searching && !reordering)
                Ui.FillRound(g, theme.Hover, Rectangle.Inflate(r, 0, -this.Px(2)), this.Px(5));

            var chevron = new Rectangle(r.X + this.Px(4), r.Y, this.Px(16), r.Height);
            if (!searching)
                TextRenderer.DrawText(g, h.Collapsed ? Glyphs.ChevronRight : Glyphs.ChevronDown, Glyphs.Font(7f), chevron,
                    theme.SubText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            string label = h.Collapsed ? $"{h.Text}  ·  {h.Count}" : h.Text;
            var text = new Rectangle(chevron.Right + this.Px(4), r.Y, r.Right - chevron.Right - this.Px(8), r.Height);
            TextRenderer.DrawText(g, label, headerFont, text, h.Collapsed ? theme.Text : theme.SubText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var r = Offset(cell.Bounds);
            if (!r.IntersectsWith(ClientRectangle)) continue;

            bool isDragSource = reordering && i == pressIndex;
            var bg = Rectangle.Inflate(r, -this.Px(2), -this.Px(2));
            if (!reordering)
            {
                if (i == selected) Ui.FillRound(g, theme.Selected, bg, this.Px(6));
                else if (i == hover) Ui.FillRound(g, theme.Hover, bg, this.Px(6));
            }

            var icon = IconCache.Get(cell.Item.Path);
            bool isRunning = running.Contains(cell.Item.Path);
            const TextFormatFlags common = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            var textColor = isDragSource ? theme.SubText : theme.Text;

            if (grid)
            {
                int isz = this.Px(32);
                int ix = r.X + (r.Width - isz) / 2, iy = r.Y + this.Px(10);
                DrawIcon(g, icon, new Rectangle(ix, iy, isz, isz), isDragSource ? 0.35f : 1f);
                if (isRunning)
                    Ui.FillRound(g, theme.Accent, new Rectangle(r.X + (r.Width - this.Px(10)) / 2, iy + isz + this.Px(2), this.Px(10), this.Px(3)), this.Px(2));
                var label = new Rectangle(r.X + this.Px(4), iy + isz + this.Px(7), r.Width - this.Px(8), r.Bottom - (iy + isz + this.Px(7)) - this.Px(3));
                TextRenderer.DrawText(g, cell.Item.Name, Font, label, textColor,
                    common | TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);
            }
            else
            {
                int isz = this.Px(24);
                int ix = r.X + this.Px(12), iy = r.Y + (r.Height - isz) / 2;
                if (i == selected && !reordering)
                {
                    var bar = new Rectangle(bg.X, bg.Y + bg.Height / 4, this.Px(3), bg.Height / 2);
                    Ui.FillRound(g, theme.Accent, bar, this.Px(2));
                }
                DrawIcon(g, icon, new Rectangle(ix, iy, isz, isz), isDragSource ? 0.35f : 1f);
                int rightEdge = r.Right - this.Px(8);
                if (isRunning)
                {
                    int d = this.Px(6);
                    using var brush = new SolidBrush(theme.Accent);
                    g.FillEllipse(brush, r.Right - this.Px(14) - d / 2, r.Y + (r.Height - d) / 2, d, d);
                    rightEdge -= this.Px(14);
                }
                var label = new Rectangle(ix + isz + this.Px(12), r.Y, rightEdge - (ix + isz + this.Px(12)), r.Height);
                TextRenderer.DrawText(g, cell.Item.Name, Font, label, textColor,
                    common | TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }

        if (reordering) DrawReorderFeedback(g);

        // overlay scrollbar
        if (contentHeight > Height)
        {
            int track = Height - this.Px(8);
            int thumb = Math.Max(this.Px(28), track * Height / contentHeight);
            int y = this.Px(4) + (track - thumb) * scroll / Math.Max(1, contentHeight - Height);
            Ui.FillRound(g, Color.FromArgb(110, theme.SubText), new Rectangle(Width - this.Px(7), y, this.Px(3), thumb), this.Px(2));
        }

        if (explorerDragActive) DrawDropOutline(g);
    }

    private static void DrawIcon(Graphics g, Image icon, Rectangle dest, float alpha)
    {
        if (alpha >= 1f) { g.DrawImage(icon, dest); return; }
        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
        g.DrawImage(icon, dest, 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, attrs);
    }

    private void DrawReorderFeedback(Graphics g)
    {
        if (dropBand >= 0 && dropBand < bands.Count)
        {
            var band = bands[dropBand];
            int t = this.Px(3);
            if (band.Collapsed)
            {
                using var pen = new Pen(theme.Accent, this.Px(2));
                using var path = Ui.RoundRect(Rectangle.Inflate(Offset(band.HeaderBounds), -this.Px(1), -this.Px(2)), this.Px(5));
                g.DrawPath(pen, path);
            }
            else
            {
                var bandCells = cells.Where(c => c.Band == dropBand).OrderBy(c => c.Local).ToList();
                if (bandCells.Count > 0)
                {
                    bool atEnd = dropIndex >= bandCells.Count;
                    var c = Offset(bandCells[Math.Min(dropIndex, bandCells.Count - 1)].Bounds);
                    Rectangle caret = grid
                        ? new Rectangle((atEnd ? c.Right : c.Left) - t / 2, c.Top + this.Px(8), t, c.Height - this.Px(16))
                        : new Rectangle(c.Left + this.Px(8), (atEnd ? c.Bottom : c.Top) - t / 2, c.Width - this.Px(16), t);
                    Ui.FillRound(g, theme.Accent, caret, this.Px(2));
                }
            }
        }

        // ghost of the dragged icon under the cursor
        if (pressIndex >= 0 && pressIndex < cells.Count)
        {
            int isz = this.Px(32);
            DrawIcon(g, IconCache.Get(cells[pressIndex].Item.Path),
                new Rectangle(dragPoint.X - isz / 2, dragPoint.Y - isz / 2, isz, isz), 0.8f);
        }
    }

    private void DrawDropOutline(Graphics g)
    {
        using var pen = new Pen(theme.Accent, this.Px(2)) { DashStyle = DashStyle.Dash };
        using var path = Ui.RoundRect(Rectangle.Inflate(ClientRectangle, -this.Px(6), -this.Px(6)), this.Px(8));
        g.DrawPath(pen, path);
    }

    private Rectangle Offset(Rectangle r) => new(r.X, r.Y - scroll, r.Width, r.Height);

    // ---------------- mouse ----------------
    private int HitTest(Point p)
    {
        var pt = new Point(p.X, p.Y + scroll);
        for (int i = 0; i < cells.Count; i++)
            if (Rectangle.Inflate(cells[i].Bounds, -this.Px(2), -this.Px(2)).Contains(pt)) return i;
        return -1;
    }

    private int HitTestHeader(Point p)
    {
        if (filter.Length > 0) return -1; // headers aren't toggleable while searching
        var pt = new Point(p.X, p.Y + scroll);
        for (int i = 0; i < headers.Count; i++)
            if (headers[i].Bounds.Contains(pt)) return i;
        return -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        int hit = HitTest(e.Location);
        // Reordering only makes sense on the full list, not on search results.
        pressIndex = hit >= 0 && filter.Length == 0 ? hit : -1;
        pressPoint = e.Location;
        dragHappened = false;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (pressIndex >= 0 && (MouseButtons & MouseButtons.Left) != 0)
        {
            if (!reordering)
            {
                var drag = SystemInformation.DragSize;
                if (Math.Abs(e.X - pressPoint.X) > drag.Width || Math.Abs(e.Y - pressPoint.Y) > drag.Height)
                {
                    reordering = true;
                    dragHappened = true;
                    hover = -1; hoverHeader = -1;
                    Capture = true;
                    Cursor = Cursors.SizeAll;
                    autoScroll.Start();
                }
            }
            if (reordering)
            {
                dragPoint = e.Location;
                ComputeDrop();
                Invalidate();
                return;
            }
        }

        int hit = HitTest(e.Location);
        int hh = hit >= 0 ? -1 : HitTestHeader(e.Location);
        if (hit != hover || hh != hoverHeader) { hover = hit; hoverHeader = hh; Invalidate(); }
        Cursor = hit >= 0 || hh >= 0 ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (reordering) return;
        if (hover != -1 || hoverHeader != -1) { hover = -1; hoverHeader = -1; Invalidate(); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        if (reordering && e.Button == MouseButtons.Left)
        {
            var item = cells[pressIndex].Item;
            int band = dropBand, index = dropIndex;
            EndReorder();
            if (band >= 0 && band < bands.Count) ItemMoved?.Invoke(item, bands[band].Folder, index);
            return;
        }
        pressIndex = -1;
        if (e.Button == MouseButtons.Left && dragHappened) { dragHappened = false; return; }

        int hit = HitTest(e.Location);
        int header = hit < 0 ? HitTestHeader(e.Location) : -1;

        if (e.Button == MouseButtons.Left)
        {
            if (header >= 0) { ToggleSection(headers[header].Text); return; }
            if (hit >= 0)
            {
                var mods = ModifierKeys;
                var mode = (mods & (Keys.Control | Keys.Shift)) == (Keys.Control | Keys.Shift) ? LaunchMode.Admin
                         : (mods & Keys.Shift) != 0 ? LaunchMode.NewInstance
                         : LaunchMode.Normal;
                LaunchRequested?.Invoke(cells[hit].Item, mode);
            }
        }
        else if (e.Button == MouseButtons.Middle && hit >= 0)
        {
            LaunchRequested?.Invoke(cells[hit].Item, LaunchMode.NewInstance);
        }
        else if (e.Button == MouseButtons.Right)
        {
            var screen = PointToScreen(e.Location);
            if (hit >= 0)
            {
                selected = hit; Invalidate();
                ItemMenuRequested?.Invoke(cells[hit].Item, screen);
            }
            else if (header >= 0) HeaderMenuRequested?.Invoke(headers[header].Text, headers[header].Folder, screen);
            else BackgroundMenuRequested?.Invoke(screen);
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        // Capture taken away while the button is still held (focus loss mid-drag) → abandon.
        // A normal release is handled by OnMouseUp, whatever order WinForms raises these in.
        if (reordering && !Capture && (MouseButtons & MouseButtons.Left) != 0) CancelReorder();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollBy(-e.Delta * this.Px(60) / 120);
        if (reordering) { ComputeDrop(); Invalidate(); return; }
        int hit = HitTest(e.Location);
        if (hit != hover) hover = hit;
    }

    public void ScrollBy(int dy)
    {
        int old = scroll;
        scroll += dy;
        ClampScroll();
        if (scroll != old) Invalidate();
    }

    // ---------------- reorder ----------------
    private void ComputeDrop()
    {
        dropBand = -1; dropIndex = -1;
        if (bands.Count == 0) return;

        int y = dragPoint.Y + scroll;
        int b = bands.FindIndex(x => y >= x.Top && y < x.Bottom);
        if (b < 0) b = y < bands[0].Top ? 0 : bands.Count - 1;
        var band = bands[b];
        dropBand = b;

        if (band.Collapsed) { dropIndex = band.Count; return; } // append to the collapsed section

        var pt = new Point(dragPoint.X, y);
        int best = -1;
        long bestDist = long.MaxValue;
        for (int i = 0; i < cells.Count; i++)
        {
            if (cells[i].Band != b) continue;
            var c = cells[i].Bounds;
            long dx = pt.X - (c.Left + c.Width / 2), dy = pt.Y - (c.Top + c.Height / 2);
            long d = dx * dx + dy * dy;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        if (best < 0) { dropIndex = 0; return; }

        var cell = cells[best].Bounds;
        bool after = grid
            ? pt.X > cell.Left + cell.Width / 2 || pt.Y > cell.Bottom
            : pt.Y > cell.Top + cell.Height / 2;
        dropIndex = cells[best].Local + (after ? 1 : 0);
    }

    private void AutoScrollTick()
    {
        if (!reordering) { autoScroll.Stop(); return; }
        int edge = this.Px(28), speed = this.Px(12);
        int dy = dragPoint.Y < edge ? -speed : dragPoint.Y > Height - edge ? speed : 0;
        if (dy == 0) return;
        int old = scroll;
        ScrollBy(dy);
        if (scroll != old) { ComputeDrop(); Invalidate(); }
    }

    private void EndReorder()
    {
        reordering = false;
        pressIndex = -1;
        dropBand = dropIndex = -1;
        autoScroll.Stop();
        if (Capture) Capture = false;
        Cursor = Cursors.Default;
        Invalidate();
    }

    /// <summary>Abandons an in-progress drag (Esc, focus loss, data reload).</summary>
    public void CancelReorder()
    {
        if (!reordering) { pressIndex = -1; return; }
        EndReorder();
    }

    // ---------------- keyboard ----------------
    public void MoveSelection(Keys key)
    {
        if (cells.Count == 0) return;
        if (selected < 0)
        {
            selected = 0;
        }
        else
        {
            var cur = cells[selected].Bounds;
            switch (key)
            {
                case Keys.Right: selected = Math.Min(cells.Count - 1, selected + 1); break;
                case Keys.Left: selected = Math.Max(0, selected - 1); break;
                case Keys.Down: selected = Vertical(cur, down: true) ?? selected; break;
                case Keys.Up: selected = Vertical(cur, down: false) ?? selected; break;
                case Keys.PageDown: selected = Paged(cur, Height); break;
                case Keys.PageUp: selected = Paged(cur, -Height); break;
                case Keys.Home: selected = 0; break;
                case Keys.End: selected = cells.Count - 1; break;
            }
        }
        EnsureVisible(selected);
        Invalidate();
    }

    /// <summary>Nearest cell in the next/previous row by horizontal center (works across sections).</summary>
    private int? Vertical(Rectangle cur, bool down)
    {
        int? rowTop = null;
        foreach (var c in cells)
        {
            int t = c.Bounds.Top;
            if (down ? t > cur.Top : t < cur.Top)
                if (rowTop == null || (down ? t < rowTop : t > rowTop)) rowTop = t;
        }
        if (rowTop == null) return null;

        int cx = cur.Left + cur.Width / 2, best = -1, bestDist = int.MaxValue;
        for (int i = 0; i < cells.Count; i++)
        {
            if (cells[i].Bounds.Top != rowTop) continue;
            int d = Math.Abs(cells[i].Bounds.Left + cells[i].Bounds.Width / 2 - cx);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    private int Paged(Rectangle cur, int dy)
    {
        int target = cur.Top + dy, best = selected, bestDist = int.MaxValue;
        for (int i = 0; i < cells.Count; i++)
        {
            int d = Math.Abs(cells[i].Bounds.Top - target) + Math.Abs(cells[i].Bounds.Left - cur.Left) / 4;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    private void EnsureVisible(int index)
    {
        if (index < 0 || index >= cells.Count) return;
        var r = cells[index].Bounds;
        int margin = this.Px(6);
        int headerRoom = headers.Any(h => h.Bounds.Bottom == r.Top) ? HeaderH : 0;
        if (r.Top - headerRoom - margin < scroll) scroll = r.Top - headerRoom - margin;
        else if (r.Bottom + margin > scroll + Height) scroll = r.Bottom + margin - Height;
        ClampScroll();
    }

    // ---------------- drag & drop from Explorer ----------------
    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        bool files = e.Data?.GetDataPresent(DataFormats.FileDrop) == true;
        e.Effect = files ? DragDropEffects.Copy : DragDropEffects.None;
        if (files) { explorerDragActive = true; Invalidate(); }
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        explorerDragActive = false; Invalidate();
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        explorerDragActive = false; Invalidate();
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        var pt = PointToClient(new Point(e.X, e.Y));
        int y = pt.Y + scroll;
        string? folder = null;
        foreach (var b in bands)
            if (y >= b.Top && y < b.Bottom) { folder = b.Folder; break; }
        FilesDropped?.Invoke(files, folder);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { headerFont.Dispose(); hintFont.Dispose(); autoScroll.Dispose(); }
        base.Dispose(disposing);
    }
}
