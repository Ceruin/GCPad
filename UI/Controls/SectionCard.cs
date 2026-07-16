using System.ComponentModel;

namespace GCPad.UI.Controls;

/// <summary>
/// Rounded, bordered content group with a header — the modern equivalent of a
/// Win32 GroupBox, used to visually cluster related controls (Dolphin's
/// "Buttons" / "Control Stick" / "Triggers" boxes, translated to this app's
/// flat rounded-card style). Add children normally via Controls.Add; the
/// header reserves the top of the card via Padding, so Dock-based children
/// lay out correctly beneath it.
/// </summary>
public sealed class SectionCard : Panel
{
    private string _header = "";

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Header
    {
        get => _header;
        set { _header = value; Invalidate(); }
    }

    public SectionCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Padding = new Padding(16, 40, 16, 16);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);

        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Drawing.RoundedRect(rect, 12);
        using (var brush = new SolidBrush(Theme.Surface))
            g.FillPath(brush, path);
        using (var pen = new Pen(Theme.Border))
            g.DrawPath(pen, path);

        if (!string.IsNullOrEmpty(_header))
        {
            using var font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);
            using var brush = new SolidBrush(Theme.TextMuted);
            g.DrawString(_header.ToUpperInvariant(), font, brush, 16, 13);
        }
    }
}
