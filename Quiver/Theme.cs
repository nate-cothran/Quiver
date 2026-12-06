using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Quiver;

/// <summary>Light/dark palette that follows the Windows app theme and accent color.</summary>
internal sealed class Theme
{
    public bool Dark { get; private init; }
    public Color Back { get; private init; }
    public Color Surface { get; private init; }
    public Color Hover { get; private init; }
    public Color Selected { get; private init; }
    public Color Text { get; private init; }
    public Color SubText { get; private init; }
    public Color Border { get; private init; }
    public Color Accent { get; private init; }

    public static Theme Current()
    {
        bool light = true;
        Color accent = Color.FromArgb(0, 95, 184);
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (k?.GetValue("AppsUseLightTheme") is int v) light = v != 0;
        }
        catch { }
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (k?.GetValue("AccentColor") is int a) // stored as 0xAABBGGRR
                accent = Color.FromArgb(a & 0xFF, (a >> 8) & 0xFF, (a >> 16) & 0xFF);
        }
        catch { }

        return light
            ? new Theme
            {
                Dark = false,
                Back = Color.FromArgb(249, 249, 249),
                Surface = Color.White,
                Hover = Color.FromArgb(234, 234, 234),
                Selected = Color.FromArgb(224, 224, 224),
                Text = Color.FromArgb(26, 26, 26),
                SubText = Color.FromArgb(96, 96, 96),
                Border = Color.FromArgb(222, 222, 222),
                Accent = accent
            }
            : new Theme
            {
                Dark = true,
                Back = Color.FromArgb(32, 32, 32),
                Surface = Color.FromArgb(45, 45, 45),
                Hover = Color.FromArgb(50, 50, 50),
                Selected = Color.FromArgb(61, 61, 61),
                Text = Color.FromArgb(243, 243, 243),
                SubText = Color.FromArgb(160, 160, 160),
                Border = Color.FromArgb(58, 58, 58),
                Accent = Lighten(accent, 0.35f)
            };
    }

    private static Color Lighten(Color c, float amt) => Color.FromArgb(
        c.R + (int)((255 - c.R) * amt), c.G + (int)((255 - c.G) * amt), c.B + (int)((255 - c.B) * amt));
}

internal static class Ui
{
    /// <summary>Scales a 96-dpi pixel value to the control's current DPI.</summary>
    public static int Px(this Control c, int value) => (int)Math.Round(value * c.DeviceDpi / 96.0);

    public static GraphicsPath RoundRect(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRound(Graphics g, Color color, Rectangle r, int radius)
    {
        using var path = RoundRect(r, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }
}

/// <summary>Segoe Fluent Icons (Win 11) with a Segoe MDL2 Assets fallback.</summary>
internal static class Glyphs
{
    public const string Search = "\uE721";
    public const string Settings = "\uE713";
    public const string Check = "\uE73E";
    public const string ChevronDown = "\uE70D";
    public const string ChevronRight = "\uE76C";

    private static string? family;
    private static readonly Dictionary<float, Font> fonts = new();

    public static Font Font(float size)
    {
        family ??= Installed("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        if (!fonts.TryGetValue(size, out var f))
            fonts[size] = f = new Font(family, size, GraphicsUnit.Point);
        return f;
    }

    private static bool Installed(string name)
    {
        try
        {
            using var f = new Font(name, 10f);
            return f.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}

/// <summary>Context-menu renderer that matches the popup's theme.</summary>
internal sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
{
    private readonly Theme theme;

    public ThemedMenuRenderer(Theme theme) : base(new Colors(theme))
    {
        this.theme = theme;
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? theme.Text : theme.SubText;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = theme.Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, Glyphs.Check, Glyphs.Font(8f), e.ImageRectangle,
            theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private sealed class Colors : ProfessionalColorTable
    {
        private readonly Theme t;
        public Colors(Theme t) { this.t = t; UseSystemColors = false; }
        public override Color ToolStripDropDownBackground => t.Surface;
        public override Color ImageMarginGradientBegin => t.Surface;
        public override Color ImageMarginGradientMiddle => t.Surface;
        public override Color ImageMarginGradientEnd => t.Surface;
        public override Color MenuBorder => t.Border;
        public override Color MenuItemBorder => t.Hover;
        public override Color MenuItemSelected => t.Hover;
        public override Color MenuItemSelectedGradientBegin => t.Hover;
        public override Color MenuItemSelectedGradientEnd => t.Hover;
        public override Color MenuItemPressedGradientBegin => t.Selected;
        public override Color MenuItemPressedGradientEnd => t.Selected;
        public override Color SeparatorDark => t.Border;
        public override Color SeparatorLight => t.Surface;
        public override Color CheckBackground => t.Surface;
        public override Color CheckSelectedBackground => t.Hover;
        public override Color CheckPressedBackground => t.Hover;
        public override Color ButtonSelectedBorder => t.Hover;
    }
}
