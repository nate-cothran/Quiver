using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.ComponentModel;

namespace Quiver;

/// <summary>Rounded Windows 11-style search field with a glyph and an accent underline.</summary>
internal sealed class SearchBox : Control
{
    private readonly TextBox box = new()
    {
        BorderStyle = BorderStyle.None,
        PlaceholderText = "Search apps",
        Font = new Font("Segoe UI", 10.5f),
        TabIndex = 0
    };
    private Theme theme = Theme.Current();

    public event EventHandler? QueryChanged;

    public SearchBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Controls.Add(box);
        box.TextChanged += (_, _) => QueryChanged?.Invoke(this, EventArgs.Empty);
        Cursor = Cursors.IBeam;
        Font = new Font("Segoe UI", 9f);
    }

    public string Query => box.Text;
    private string badge = "";

    /// <summary>Shortcut shown at the right edge of the box (always visible, unlike placeholder text).</summary>
    public void SetBadge(string text)
    {
        badge = text;
        PerformLayout();
        Invalidate();
    }

    private int BadgeWidth => badge.Length == 0 ? 0
        : TextRenderer.MeasureText(badge, Font).Width + this.Px(12);
    public void Clear() => box.Clear();
    public void FocusInput() => box.Focus();

    public void ApplyTheme(Theme t)
    {
        theme = t;
        box.BackColor = t.Surface;
        box.ForeColor = t.Text;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int left = this.Px(36);
        box.Width = Math.Max(10, Width - left - this.Px(10) - BadgeWidth);
        box.Location = new Point(left, (Height - box.Height) / 2);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        box.Focus();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        int radius = this.Px(6);
        Ui.FillRound(g, theme.Surface, r, radius);
        using (var path = Ui.RoundRect(r, radius))
        using (var pen = new Pen(theme.Border))
            g.DrawPath(pen, path);

        // accent underline (focused text field look)
        using (var clip = Ui.RoundRect(r, radius))
        {
            g.SetClip(clip);
            using var accent = new SolidBrush(theme.Accent);
            g.FillRectangle(accent, 0, Height - this.Px(2), Width, this.Px(2));
            g.ResetClip();
        }

        if (badge.Length > 0)
        {
            var b = new Rectangle(Width - BadgeWidth - this.Px(6), 0, BadgeWidth, Height - this.Px(2));
            TextRenderer.DrawText(g, badge, Font, b, theme.SubText,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        TextRenderer.DrawText(g, Glyphs.Search, Glyphs.Font(10f),
            new Rectangle(this.Px(8), 0, this.Px(22), Height), theme.SubText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>Small square glyph button (the settings gear).</summary>
internal sealed class GlyphButton : Control
{
    private Theme theme = Theme.Current();
    private bool hover;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; } = Glyphs.Settings;

    public GlyphButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand;
    }

    public void ApplyTheme(Theme t) { theme = t; Invalidate(); }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (hover) Ui.FillRound(g, theme.Hover, new Rectangle(0, 0, Width - 1, Height - 1), this.Px(6));
        TextRenderer.DrawText(g, Glyph, Glyphs.Font(11f), ClientRectangle, theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}
