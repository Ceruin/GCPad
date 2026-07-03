using GCPad.Models;
using GCPad.Protocol;

namespace GCPad.UI;

/// <summary>
/// Live input visualization: both sticks (calibrated position in the circle),
/// trigger bars (raw fill, calibrated tick), and lit button chips.
/// Fed by a UI timer polling the session's last state — no per-report events.
/// </summary>
public sealed class PreviewPanel : Control
{
    private static readonly (GcButtons Button, string Label)[] ButtonChips =
    {
        (GcButtons.A, "A"), (GcButtons.B, "B"), (GcButtons.X, "X"), (GcButtons.Y, "Y"),
        (GcButtons.Z, "Z"), (GcButtons.ZL, "ZL"), (GcButtons.L, "L"), (GcButtons.R, "R"),
        (GcButtons.Start, "St"), (GcButtons.Home, "Hm"), (GcButtons.Capture, "Cp"),
        (GcButtons.Chat, "Ch"), (GcButtons.GL, "GL"), (GcButtons.GR, "GR"),
        (GcButtons.DpadUp, "▲"), (GcButtons.DpadDown, "▼"),
        (GcButtons.DpadLeft, "◀"), (GcButtons.DpadRight, "▶"),
    };

    private GcInputState _state;
    private CalibrationData _cal = new();
    private bool _raw;
    private bool _hasData;

    public PreviewPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        MinimumSize = new Size(360, 210);
    }

    /// <summary>Pushes the latest state; raw=true bypasses deadzone (calibration view).</summary>
    public void UpdateState(GcInputState state, CalibrationData calibration, bool raw)
    {
        _state = state;
        _cal = calibration;
        _raw = raw;
        _hasData = true;
        Invalidate();
    }

    public void ClearState()
    {
        _hasData = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        if (!_hasData)
        {
            TextRenderer.DrawText(g, "No input — controller disconnected", Font,
                ClientRectangle, Theme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        int stickDiameter = Math.Min(120, Height - 90);
        DrawStick(g, new Rectangle(10, 10, stickDiameter, stickDiameter),
            _state.LeftX, _state.LeftY,
            _cal.StickLeftCenterX, _cal.StickLeftRangeX, _cal.StickLeftCenterY, _cal.StickLeftRangeY,
            "L stick");
        DrawStick(g, new Rectangle(20 + stickDiameter, 10, stickDiameter, stickDiameter),
            _state.RightX, _state.RightY,
            _cal.StickRightCenterX, _cal.StickRightRangeX, _cal.StickRightCenterY, _cal.StickRightRangeY,
            "R stick");

        int barX = 40 + stickDiameter * 2;
        DrawTrigger(g, new Rectangle(barX, 14, Math.Max(60, Width - barX - 14), 22),
            _state.LeftTrigger, _cal.CalibrateTrigger(_state.LeftTrigger, true), "LT");
        DrawTrigger(g, new Rectangle(barX, 46, Math.Max(60, Width - barX - 14), 22),
            _state.RightTrigger, _cal.CalibrateTrigger(_state.RightTrigger, false), "RT");

        DrawButtons(g, new Rectangle(10, stickDiameter + 22, Width - 20, Height - stickDiameter - 30));
    }

    private void DrawStick(Graphics g, Rectangle bounds, ushort rawX, ushort rawY,
        double cx, double rx, double cy, double ry, string label)
    {
        using var borderPen = new Pen(Theme.TextMuted);
        using var gridPen = new Pen(Theme.Border);
        g.DrawEllipse(borderPen, bounds);
        var mid = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        g.DrawLine(gridPen, bounds.Left, mid.Y, bounds.Right, mid.Y);
        g.DrawLine(gridPen, mid.X, bounds.Top, mid.X, bounds.Bottom);

        double nx = CalibrationData.Normalize(rawX, cx, rx);
        double ny = CalibrationData.Normalize(rawY, cy, ry);
        if (!_raw)
        {
            nx = _cal.ApplyDeadzone(nx);
            ny = _cal.ApplyDeadzone(ny);
        }

        // Screen Y grows downward; stick Y grows upward.
        float px = (float)(mid.X + nx * bounds.Width / 2);
        float py = (float)(mid.Y - ny * bounds.Height / 2);
        using var dotBrush = new SolidBrush(Theme.Accent);
        g.FillEllipse(dotBrush, px - 5, py - 5, 10, 10);

        TextRenderer.DrawText(g, label, Font,
            new Point(bounds.Left + bounds.Width / 2 - 20, bounds.Bottom + 2), Theme.TextMuted);
    }

    private void DrawTrigger(Graphics g, Rectangle bounds, byte raw, int calibrated, string label)
    {
        TextRenderer.DrawText(g, label, Font, new Point(bounds.Left - 26, bounds.Top + 3), Theme.TextMuted);
        using var borderPen = new Pen(Theme.Border);
        g.DrawRectangle(borderPen, bounds);

        int rawWidth = (int)(bounds.Width * (raw / 255.0));
        using (var rawBrush = new SolidBrush(Color.FromArgb(120, Theme.Accent)))
            g.FillRectangle(rawBrush, bounds.Left + 1, bounds.Top + 1, rawWidth, bounds.Height - 2);

        int calX = bounds.Left + (int)(bounds.Width * (calibrated / 255.0));
        using (var calPen = new Pen(Theme.Warning, 2))
            g.DrawLine(calPen, calX, bounds.Top, calX, bounds.Bottom);

        TextRenderer.DrawText(g, $"{raw} → {calibrated}", Font,
            new Point(bounds.Right + 4, bounds.Top + 3), Theme.TextMuted);
    }

    private void DrawButtons(Graphics g, Rectangle bounds)
    {
        const int chipWidth = 34, chipHeight = 22, gap = 4;
        using var chipBrush = new SolidBrush(Theme.Card);
        using var pressedBrush = new SolidBrush(Theme.Accent);
        using var borderPen = new Pen(Theme.Border);
        int x = bounds.Left, y = bounds.Top;
        foreach (var (button, label) in ButtonChips)
        {
            if (x + chipWidth > bounds.Right)
            {
                x = bounds.Left;
                y += chipHeight + gap;
            }
            var chip = new Rectangle(x, y, chipWidth, chipHeight);
            bool pressed = _state.IsPressed(button);
            g.FillRectangle(pressed ? pressedBrush : chipBrush, chip);
            g.DrawRectangle(borderPen, chip);
            TextRenderer.DrawText(g, label, Font, chip,
                pressed ? Theme.AccentText : Theme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            x += chipWidth + gap;
        }
    }
}
