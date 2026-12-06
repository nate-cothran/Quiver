using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Quiver;

/// <summary>Pick which desktop shortcuts to copy into Quiver (desktop copies are left alone).</summary>
internal sealed class ImportDialog : Form
{
    private readonly CheckedListBox list = new() { CheckOnClick = true, IntegralHeight = false, BorderStyle = BorderStyle.None };
    private readonly List<string> paths;

    public List<string> Selected { get; } = new();

    public ImportDialog(Theme theme, IReadOnlyList<string> shortcuts, string targetFolder)
    {
        Text = "Import desktop shortcuts";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Font = new Font("Segoe UI", 9.75f);
        ClientSize = new Size(380, 460);
        BackColor = theme.Back;
        ForeColor = theme.Text;

        // Skip anything already imported (same file name in the target folder tree).
        var existing = Directory.Exists(targetFolder)
            ? new HashSet<string>(Directory.GetFiles(targetFolder, "*", SearchOption.AllDirectories).Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        paths = shortcuts.Where(p => !existing.Contains(Path.GetFileName(p))).ToList();

        var intro = new Label
        {
            Text = paths.Count == 0
                ? "Everything on your desktop is already in Quiver."
                : "Choose shortcuts to copy into Quiver. Your desktop isn't changed — delete the originals yourself once you're happy.",
            AutoSize = false, Location = new Point(16, 12), Size = new Size(348, 44), ForeColor = theme.SubText
        };

        list.Location = new Point(16, 62);
        list.Size = new Size(348, 330);
        list.BackColor = theme.Surface;
        list.ForeColor = theme.Text;
        foreach (var p in paths) list.Items.Add(ShortcutStore.CleanName(Path.GetFileNameWithoutExtension(p)));

        var all = MakeButton("Select all", theme, new Point(16, 410));
        all.Click += (_, _) =>
        {
            bool check = list.CheckedItems.Count < list.Items.Count;
            for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, check);
        };
        var ok = MakeButton("Import", theme, new Point(180, 410));
        ok.DialogResult = DialogResult.OK;
        ok.Enabled = paths.Count > 0;
        var cancel = MakeButton("Cancel", theme, new Point(274, 410));
        cancel.DialogResult = DialogResult.Cancel;

        AcceptButton = ok;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { intro, list, all, ok, cancel });

        FormClosing += (_, _) =>
        {
            if (DialogResult != DialogResult.OK) return;
            foreach (int i in list.CheckedIndices) Selected.Add(paths[i]);
        };
    }

    private static Button MakeButton(string text, Theme theme, Point location) => new()
    {
        Text = text,
        Location = location,
        Size = new Size(text == "Select all" ? 90 : 90, 32),
        FlatStyle = FlatStyle.Flat,
        BackColor = theme.Surface,
        ForeColor = theme.Text,
        FlatAppearance = { BorderColor = theme.Border, MouseOverBackColor = theme.Hover }
    };
}
