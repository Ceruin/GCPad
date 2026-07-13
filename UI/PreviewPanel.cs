using GCPad.Models;
using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// Stick-calibration view: two large stick plots showing the live position AND
/// the coverage you've swept so far (an accent-filled polygon of the farthest
/// point reached in each direction — rotate until it hugs the dashed octagon),
/// plus LT/RT bars. Fed by the dialog's timer via <see cref="RefreshFrom"/>.
/// </summary>
public sealed class PreviewPanel : Control
{
    private ControllerSession? _session;

    public PreviewPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        MinimumSize = new Size(420, 260);
    }

    /// <summary>Pulls the latest state from the session and repaints.</summary>
    public void RefreshFrom(ControllerSession session)
    {
        _session = session;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);

        if (_session is null)
            return;

        var state = _session.LastState;
        var cal = _session.Profile.Calibration;

        const int pad = 12;
        const int triggerArea = 66;
        int plotSize = Math.Min((Width - pad * 3) / 2, Height - triggerArea - pad);

        DrawStickPlot(g, new Rectangle(pad, pad, plotSize, plotSize), "Left stick",
            state.LeftX, state.LeftY,
            cal.StickLeftCenterX, cal.StickLeftRangeX, cal.StickLeftCenterY, cal.StickLeftRangeY,
            _session.SnapshotReach(leftStick: true));
        DrawStickPlot(g, new Rectangle(pad * 2 + plotSize, pad, plotSize, plotSize), "Right stick (C)",
            state.RightX, state.RightY,
            cal.StickRightCenterX, cal.StickRightRangeX, cal.StickRightCenterY, cal.StickRightRangeY,
            _session.SnapshotReach(leftStick: false));

        int barY = pad + plotSize + 12;
        int barWidth = Width - pad * 2 - 34;
        DrawTriggerBar(g, new Rectangle(pad + 34, barY, barWidth, 20), "LT",
            state.LeftTrigger, cal.CalibrateTrigger(state.LeftTrigger, isLeft: true));
        DrawTriggerBar(g, new Rectangle(pad + 34, barY + 28, barWidth, 20), "RT",
            state.RightTrigger, cal.CalibrateTrigger(state.RightTrigger, isLeft: false));
    }

    private void DrawStickPlot(Graphics g, Rectangle bounds, string label,
        ushort rawX, ushort rawY, double cx, double rx, double cy, double ry,
        (PointF[] Points, float[] Distances) reach)
    {
        var mid = new PointF(bounds.Left + bounds.Width / 2f, bounds.Top + bounds.Height / 2f);
        float radius = bounds.Width / 2f;

        // Gate: crosshair, outer circle, and the dashed target octagon.
        using (var gridPen = new Pen(Theme.Border))
        {
            g.DrawLine(gridPen, bounds.Left, mid.Y, bounds.Right, mid.Y);
            g.DrawLine(gridPen, mid.X, bounds.Top, mid.X, bounds.Bottom);
            g.DrawEllipse(gridPen, bounds);
        }
        using (var octagonPen = new Pen(Theme.TextMuted) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
        using (var octagon = Drawing.Polygon(mid, radius * 0.95f, 8, 22.5f))
            g.DrawPath(octagonPen, octagon);

        // Coverage polygon: farthest reach per sector, normalized like the dot.
        PointF Project(float rawPx, float rawPy) => new(
            (float)(mid.X + CalibrationData.Normalize(rawPx, cx, rx) * radius),
            (float)(mid.Y - CalibrationData.Normalize(rawPy, cy, ry) * radius));

        var visited = new List<PointF>();
        for (int i = 0; i < reach.Distances.Length; i++)
        {
            if (reach.Distances[i] > 0)
                visited.Add(Project(reach.Points[i].X, reach.Points[i].Y));
        }
        if (visited.Count >= 3)
        {
            using var fill = new SolidBrush(Color.FromArgb(70, Theme.Accent));
            using var edge = new Pen(Color.FromArgb(180, Theme.Accent), 1.6f);
            g.FillPolygon(fill, visited.ToArray());
            g.DrawPolygon(edge, visited.ToArray());
        }
        else
        {
            using var dotBrush = new SolidBrush(Color.FromArgb(180, Theme.Accent));
            foreach (var p in visited)
                g.FillEllipse(dotBrush, p.X - 2.5f, p.Y - 2.5f, 5, 5);
        }

        // Live position.
        var live = Project(rawX, rawY);
        using (var liveBrush = new SolidBrush(Theme.Accent))
            g.FillEllipse(liveBrush, live.X - 6, live.Y - 6, 12, 12);

        TextRenderer.DrawText(g, label, Font,
            new Rectangle(bounds.Left, bounds.Top + 2, bounds.Width, 18), Theme.TextMuted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
    }

    private void DrawTriggerBar(Graphics g, Rectangle bounds, string label, byte raw, int calibrated)
    {
        TextRenderer.DrawText(g, label, Font,
            new Rectangle(bounds.Left - 34, bounds.Top + 2, 30, bounds.Height), Theme.TextMuted,
            TextFormatFlags.Right | TextFormatFlags.NoPrefix);

        using (var track = Drawing.RoundedRect(bounds, bounds.Height / 2f))
        {
            using (var trackBrush = new SolidBrush(Theme.Surface))
                g.FillPath(trackBrush, track);

            g.SetClip(track);
            int rawWidth = (int)(bounds.Width * (raw / 255.0));
            using (var rawBrush = new SolidBrush(Color.FromArgb(120, Theme.Accent)))
                g.FillRectangle(rawBrush, bounds.Left, bounds.Top, rawWidth, bounds.Height);
            g.ResetClip();

            int calX = bounds.Left + (int)(bounds.Width * (calibrated / 255.0));
            using (var calPen = new Pen(Theme.Warning, 2))
                g.DrawLine(calPen, calX, bounds.Top + 1, calX, bounds.Bottom - 1);

            using var borderPen = new Pen(Theme.Border);
            g.DrawPath(borderPen, track);
        }

        // Values live inside the bar so nothing can clip at the panel edge.
        TextRenderer.DrawText(g, $"{raw} → {calibrated}", Font,
            new Rectangle(bounds.Left, bounds.Top + 1, bounds.Width - 10, bounds.Height),
            Theme.Text, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}
