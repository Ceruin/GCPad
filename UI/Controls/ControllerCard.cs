using System.ComponentModel;
using GCPad.Services;

namespace GCPad.UI.Controls;

/// <summary>
/// One controller in the left-hand list: rounded card with slot badge,
/// nickname, and a colored status dot. Replaces the spreadsheet-y ListView.
/// </summary>
public sealed class ControllerCard : Control
{
    private bool _hovered;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ControllerSession Session { get; }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected { get; set; }

    public ControllerCard(ControllerSession session)
    {
        Session = session;
        Size = new Size(246, 64);
        Margin = new Padding(0, 0, 0, 8);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);

        var rect = new RectangleF(1, 1, Width - 2.5f, Height - 2.5f);
        using var path = Drawing.RoundedRect(rect, 10);
        using (var brush = new SolidBrush(_hovered && !Selected ? Theme.Hover : Theme.Surface))
            g.FillPath(brush, path);
        using (var pen = new Pen(Selected ? Theme.Accent : Theme.Border, Selected ? 2f : 1f))
            g.DrawPath(pen, path);

        // Slot badge
        var badge = new RectangleF(12, Height / 2f - 11, 30, 22);
        using (var badgePath = Drawing.RoundedRect(badge, 6))
        using (var badgeBrush = new SolidBrush(Selected ? Theme.Accent : Theme.Card))
            g.FillPath(badgeBrush, badgePath);
        TextRenderer.DrawText(g, $"P{Session.SlotIndex + 1}", Font,
            Rectangle.Round(badge), Selected ? Theme.AccentText : Theme.TextMuted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        // Nickname + status
        using var nameFont = new Font(Font, FontStyle.Bold);
        TextRenderer.DrawText(g, Session.Profile.Nickname, nameFont,
            new Point(52, 12), Theme.Text);

        Color statusColor = Session.Status switch
        {
            SessionStatus.Connected => Theme.Success,
            SessionStatus.Connecting => Theme.Warning,
            _ => Theme.TextMuted,
        };
        using (var dotBrush = new SolidBrush(statusColor))
            g.FillEllipse(dotBrush, 54, 38, 8, 8);
        TextRenderer.DrawText(g, Session.Status.ToString(), Font,
            new Point(66, 33), statusColor);
    }
}
