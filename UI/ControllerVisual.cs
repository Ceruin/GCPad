using System.Drawing.Drawing2D;
using GCPad.Protocol;
using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// Live GameCube controller illustration, drawn in code (no copyrighted assets)
/// in the classic indigo colorway: teal A, red B, yellow C-stick, octagon gates.
///
/// Everything animates from real input at 60 FPS: stick caps deflect with your
/// thumbs, buttons pop and glow when pressed, trigger bars fill with the analog
/// pull, player LEDs show the slot, and the whole controller breathes while
/// connecting and dims when disconnected.
/// </summary>
public sealed class ControllerVisual : Control
{
    // ── GameCube identity colors (theme-independent, like the hardware) ──
    private static readonly Color BodyColor = Color.FromArgb(78, 74, 125);
    private static readonly Color BodyEdge = Color.FromArgb(43, 40, 74);
    private static readonly Color GateColor = Color.FromArgb(33, 31, 56);
    private static readonly Color CapColor = Color.FromArgb(195, 195, 206);
    private static readonly Color DpadColor = Color.FromArgb(46, 43, 77);
    private static readonly Color AColor = Color.FromArgb(56, 189, 176);
    private static readonly Color BColor = Color.FromArgb(229, 72, 77);
    private static readonly Color XyColor = Color.FromArgb(216, 216, 226);
    private static readonly Color CColor = Color.FromArgb(242, 206, 58);
    private static readonly Color StartColor = Color.FromArgb(232, 232, 238);

    private const float DesignW = 760f, DesignH = 540f;

    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly Dictionary<GcButtons, float> _pressGlow = new();

    private ControllerSession? _session;

    // Display state, lerped toward live input for smooth motion.
    private float _lx, _ly, _rx, _ry;
    private float _lt, _rt;
    private float _pulsePhase;
    private float _dimT = 1f; // 0 = fully lit (connected), 1 = dimmed (disconnected)

    public ControllerVisual()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _animTimer.Tick += (_, _) => Tick();
        _animTimer.Start();
    }

    /// <summary>Points the visual at a session (or null to show nothing).</summary>
    public void Bind(ControllerSession? session) => _session = session;

    private void Tick()
    {
        if (!Visible)
            return;

        _pulsePhase += 0.06f;

        bool connected = _session is { Status: SessionStatus.Connected };
        _dimT = Drawing.Lerp(_dimT, connected ? 0f : 1f, 0.12f);

        if (_session != null)
        {
            var state = _session.LastState;
            var cal = _session.Profile.Calibration;

            float targetLx = (float)cal.ApplyDeadzone(Models.CalibrationData.Normalize(
                state.LeftX, cal.StickLeftCenterX, cal.StickLeftRangeX));
            float targetLy = (float)cal.ApplyDeadzone(Models.CalibrationData.Normalize(
                state.LeftY, cal.StickLeftCenterY, cal.StickLeftRangeY));
            float targetRx = (float)cal.ApplyDeadzone(Models.CalibrationData.Normalize(
                state.RightX, cal.StickRightCenterX, cal.StickRightRangeX));
            float targetRy = (float)cal.ApplyDeadzone(Models.CalibrationData.Normalize(
                state.RightY, cal.StickRightCenterY, cal.StickRightRangeY));

            const float smoothing = 0.55f;
            _lx = Drawing.Lerp(_lx, connected ? targetLx : 0, smoothing);
            _ly = Drawing.Lerp(_ly, connected ? targetLy : 0, smoothing);
            _rx = Drawing.Lerp(_rx, connected ? targetRx : 0, smoothing);
            _ry = Drawing.Lerp(_ry, connected ? targetRy : 0, smoothing);
            _lt = Drawing.Lerp(_lt, connected ? cal.CalibrateTrigger(state.LeftTrigger, true) / 255f : 0, smoothing);
            _rt = Drawing.Lerp(_rt, connected ? cal.CalibrateTrigger(state.RightTrigger, false) / 255f : 0, smoothing);

            // Press glow rises instantly, decays smoothly after release.
            foreach (GcButtons button in Enum.GetValues<GcButtons>())
            {
                if (button == GcButtons.None)
                    continue;
                float current = _pressGlow.GetValueOrDefault(button);
                _pressGlow[button] = connected && state.IsPressed(button)
                    ? 1f
                    : Math.Max(0f, current - 0.09f);
            }
        }

        Invalidate();
    }

    private float Glow(GcButtons button) => _pressGlow.GetValueOrDefault(button);

    /// <summary>Dims a hardware color toward the background when disconnected.</summary>
    private Color C(Color color) => Drawing.Lerp(color, Theme.Background, _dimT * 0.62f);

    /// <summary>Hardware color with press glow, then dimming.</summary>
    private Color C(Color color, GcButtons button)
        => C(Drawing.Lerp(color, Color.White, Glow(button) * 0.45f));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);

        float scale = Math.Min(Width / DesignW, Height / DesignH);
        g.TranslateTransform((Width - DesignW * scale) / 2f, (Height - DesignH * scale) / 2f);
        g.ScaleTransform(scale, scale);

        DrawTriggerBar(g, new RectangleF(70, 26, 230, 26), "L", _lt, mirrored: false);
        DrawTriggerBar(g, new RectangleF(460, 26, 230, 26), "R", _rt, mirrored: true);
        DrawShoulderChip(g, new RectangleF(238, 60, 46, 20), "ZL", GcButtons.ZL);
        DrawShoulderChip(g, new RectangleF(460, 60, 40, 20), "Z", GcButtons.Z);
        DrawShoulderChip(g, new RectangleF(12, 30, 44, 20), "GL", GcButtons.GL);
        DrawShoulderChip(g, new RectangleF(704, 30, 44, 20), "GR", GcButtons.GR);
        DrawPlayerLeds(g);

        DrawBody(g);

        DrawStick(g, new PointF(175, 245), gateRadius: 58, capRadius: 30,
            _lx, _ly, C(CapColor), label: null);
        DrawDpad(g, new PointF(258, 372));
        DrawFaceButtons(g);
        DrawStick(g, new PointF(508, 372), gateRadius: 46, capRadius: 25,
            _rx, _ry, C(CColor, GcButtons.None), label: "C");
        DrawCenterButtons(g);

        if (_dimT > 0.5f)
            DrawOverlayText(g);
    }

    private void DrawBody(Graphics g)
    {
        // Grips + bridge; each drawn twice (inflated dark = outline, then fill).
        // Same-color overlaps merge into one silhouette.
        var shapes = new (RectangleF Rect, float Rotation)[]
        {
            (new RectangleF(90, 120, 175, 330), 8f),    // left grip
            (new RectangleF(495, 120, 175, 330), -8f),  // right grip
            (new RectangleF(220, 130, 320, 230), 0f),   // center bridge
        };

        foreach (bool outlinePass in new[] { true, false })
        {
            using var brush = new SolidBrush(C(outlinePass ? BodyEdge : BodyColor));
            foreach (var (rect, rotation) in shapes)
            {
                var r = rect;
                if (outlinePass)
                    r.Inflate(5, 5);
                var center = new PointF(r.Left + r.Width / 2, r.Top + r.Height / 2);
                g.TranslateTransform(center.X, center.Y);
                g.RotateTransform(rotation);
                if (rect.Width > 250) // bridge is a rounded rect, grips are ellipses
                {
                    using var path = Drawing.RoundedRect(
                        new RectangleF(-r.Width / 2, -r.Height / 2, r.Width, r.Height), 60);
                    g.FillPath(brush, path);
                }
                else
                {
                    g.FillEllipse(brush, -r.Width / 2, -r.Height / 2, r.Width, r.Height);
                }
                g.RotateTransform(-rotation);
                g.TranslateTransform(-center.X, -center.Y);
            }
        }
    }

    private void DrawTriggerBar(Graphics g, RectangleF bounds, string label, float fill, bool mirrored)
    {
        using var track = Drawing.RoundedRect(bounds, bounds.Height / 2);
        using (var trackBrush = new SolidBrush(C(GateColor)))
            g.FillPath(trackBrush, track);

        if (fill > 0.01f)
        {
            float w = bounds.Width * fill;
            var fillRect = mirrored
                ? new RectangleF(bounds.Right - w, bounds.Top, w, bounds.Height)
                : new RectangleF(bounds.Left, bounds.Top, w, bounds.Height);
            using var clip = Drawing.RoundedRect(bounds, bounds.Height / 2);
            g.SetClip(clip);
            using (var fillBrush = new SolidBrush(C(Theme.Accent)))
                g.FillRectangle(fillBrush, fillRect);
            g.ResetClip();
        }

        using var font = new Font("Segoe UI", 11, FontStyle.Bold);
        TextRenderer.DrawText(g, label, font, Rectangle.Round(bounds), C(Color.White),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void DrawShoulderChip(Graphics g, RectangleF bounds, string label, GcButtons button)
    {
        using var path = Drawing.RoundedRect(bounds, 7);
        Color baseColor = Glow(button) > 0 ? Drawing.Lerp(GateColor, Theme.Accent, Glow(button)) : GateColor;
        using (var brush = new SolidBrush(C(baseColor)))
            g.FillPath(brush, path);
        using var font = new Font("Segoe UI", 8, FontStyle.Bold);
        TextRenderer.DrawText(g, label, font, Rectangle.Round(bounds),
            C(Glow(button) > 0.4f ? Theme.AccentText : Color.FromArgb(150, 150, 168)),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void DrawPlayerLeds(Graphics g)
    {
        bool connecting = _session is { Status: SessionStatus.Connecting };
        int slot = _session?.SlotIndex ?? -1;
        float blink = (float)(Math.Sin(_pulsePhase * 2) + 1) / 2;

        for (int i = 0; i < 4; i++)
        {
            var rect = new RectangleF(342 + i * 20, 34, 12, 10);
            Color color;
            if (i == slot && _session?.Status == SessionStatus.Connected)
                color = Theme.Accent;
            else if (i == slot && connecting)
                color = Drawing.Lerp(GateColor, Theme.Accent, blink);
            else
                color = GateColor;
            using var path = Drawing.RoundedRect(rect, 3);
            using var brush = new SolidBrush(C(color));
            g.FillPath(brush, path);
        }
    }

    private void DrawStick(Graphics g, PointF center, float gateRadius, float capRadius,
        float dx, float dy, Color capColor, string? label)
    {
        using (var gate = Drawing.Polygon(center, gateRadius, 8, 22.5f))
        using (var gateBrush = new SolidBrush(C(GateColor)))
            g.FillPath(gateBrush, gate);

        // Screen Y grows down; stick Y grows up.
        float travel = gateRadius - capRadius + 4;
        var cap = new PointF(center.X + dx * travel, center.Y - dy * travel);

        using (var shadowBrush = new SolidBrush(C(BodyEdge)))
            g.FillEllipse(shadowBrush, cap.X - capRadius - 3, cap.Y - capRadius - 3,
                (capRadius + 3) * 2, (capRadius + 3) * 2);
        using (var capBrush = new SolidBrush(capColor))
            g.FillEllipse(capBrush, cap.X - capRadius, cap.Y - capRadius, capRadius * 2, capRadius * 2);
        using (var ringPen = new Pen(Drawing.Lerp(capColor, Color.Black, 0.25f), 2))
            g.DrawEllipse(ringPen, cap.X - capRadius * 0.55f, cap.Y - capRadius * 0.55f,
                capRadius * 1.1f, capRadius * 1.1f);

        if (label != null)
        {
            using var font = new Font("Segoe UI", capRadius * 0.55f, FontStyle.Bold);
            var textRect = new Rectangle((int)(cap.X - capRadius), (int)(cap.Y - capRadius),
                (int)(capRadius * 2), (int)(capRadius * 2));
            TextRenderer.DrawText(g, label, font, textRect,
                C(Drawing.Lerp(CColor, Color.Black, 0.55f)),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    private void DrawDpad(Graphics g, PointF center)
    {
        const float armLength = 30, armWidth = 21;
        var arms = new (GcButtons Button, RectangleF Rect)[]
        {
            (GcButtons.DpadUp, new RectangleF(center.X - armWidth / 2, center.Y - armLength - armWidth / 2, armWidth, armLength)),
            (GcButtons.DpadDown, new RectangleF(center.X - armWidth / 2, center.Y + armWidth / 2, armWidth, armLength)),
            (GcButtons.DpadLeft, new RectangleF(center.X - armLength - armWidth / 2, center.Y - armWidth / 2, armLength, armWidth)),
            (GcButtons.DpadRight, new RectangleF(center.X + armWidth / 2, center.Y - armWidth / 2, armLength, armWidth)),
        };

        using (var hubBrush = new SolidBrush(C(DpadColor)))
            g.FillRectangle(hubBrush, center.X - armWidth / 2, center.Y - armWidth / 2, armWidth, armWidth);

        foreach (var (button, rect) in arms)
        {
            Color color = Drawing.Lerp(DpadColor, Theme.Accent, Glow(button) * 0.9f);
            using var path = Drawing.RoundedRect(rect, 5);
            using var brush = new SolidBrush(C(color));
            g.FillPath(brush, path);
        }
    }

    private void DrawFaceButtons(Graphics g)
    {
        DrawRoundButton(g, new PointF(565, 245), 40, AColor, "A", GcButtons.A, textDark: true);
        DrawRoundButton(g, new PointF(500, 302), 23, BColor, "B", GcButtons.B, textDark: false);

        // X (right of A) and Y (above A): rotated pills, like the hardware's kidneys.
        DrawPillButtonShape(g, new PointF(633, 228), 24, 62, rotationDeg: 78, "X", GcButtons.X);
        DrawPillButtonShape(g, new PointF(548, 172), 62, 24, rotationDeg: -12, "Y", GcButtons.Y);

        DrawRoundButton(g, new PointF(380, 262), 15, StartColor, null, GcButtons.Start, textDark: true);
        using var font = new Font("Segoe UI", 8, FontStyle.Bold);
        TextRenderer.DrawText(g, "START", font, new Point(355, 284), C(Color.FromArgb(180, 180, 200)));
    }

    private void DrawRoundButton(Graphics g, PointF center, float radius, Color color,
        string? label, GcButtons button, bool textDark)
    {
        float pop = Glow(button) * 3f; // subtle press "pop"
        float r = radius + pop;

        if (Glow(button) > 0.05f)
        {
            using var glowPen = new Pen(Color.FromArgb((int)(Glow(button) * 160), Color.White), 3);
            g.DrawEllipse(glowPen, center.X - r - 4, center.Y - r - 4, (r + 4) * 2, (r + 4) * 2);
        }

        using (var edgeBrush = new SolidBrush(C(BodyEdge)))
            g.FillEllipse(edgeBrush, center.X - r - 2.5f, center.Y - r - 2.5f, (r + 2.5f) * 2, (r + 2.5f) * 2);
        using (var brush = new SolidBrush(C(color, button)))
            g.FillEllipse(brush, center.X - r, center.Y - r, r * 2, r * 2);

        if (label != null)
        {
            using var font = new Font("Segoe UI", radius * 0.62f, FontStyle.Bold);
            var rect = new Rectangle((int)(center.X - r), (int)(center.Y - r), (int)(r * 2), (int)(r * 2));
            TextRenderer.DrawText(g, label, font, rect,
                C(textDark ? Drawing.Lerp(color, Color.Black, 0.6f) : Color.White),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    private void DrawPillButtonShape(Graphics g, PointF center, float width, float height,
        float rotationDeg, string label, GcButtons button)
    {
        g.TranslateTransform(center.X, center.Y);
        g.RotateTransform(rotationDeg);

        var rect = new RectangleF(-width / 2, -height / 2, width, height);
        float radius = Math.Min(width, height) / 2;
        var edgeRect = rect;
        edgeRect.Inflate(2.5f, 2.5f);
        using (var edgePath = Drawing.RoundedRect(edgeRect, radius))
        using (var edgeBrush = new SolidBrush(C(BodyEdge)))
            g.FillPath(edgeBrush, edgePath);
        using (var path = Drawing.RoundedRect(rect, radius))
        using (var brush = new SolidBrush(C(XyColor, button)))
            g.FillPath(brush, path);

        g.RotateTransform(-rotationDeg);
        g.TranslateTransform(-center.X, -center.Y);

        using var font = new Font("Segoe UI", 12, FontStyle.Bold);
        var textRect = new Rectangle((int)center.X - 20, (int)center.Y - 12, 40, 24);
        TextRenderer.DrawText(g, label, font, textRect,
            C(Drawing.Lerp(XyColor, Color.Black, 0.6f)),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void DrawCenterButtons(Graphics g)
    {
        var chips = new (GcButtons Button, string Glyph, float X)[]
        {
            (GcButtons.Capture, "▣", 330),
            (GcButtons.Home, "⌂", 366),
            (GcButtons.Chat, "C", 402),
        };
        foreach (var (button, glyph, x) in chips)
        {
            var rect = new RectangleF(x, 160, 28, 28);
            using var path = Drawing.RoundedRect(rect, 8);
            using (var brush = new SolidBrush(C(Drawing.Lerp(GateColor, Theme.Accent, Glow(button) * 0.9f))))
                g.FillPath(brush, path);
            using var font = new Font("Segoe UI", 11);
            TextRenderer.DrawText(g, glyph, font, Rectangle.Round(rect),
                C(Glow(button) > 0.4f ? Theme.AccentText : Color.FromArgb(165, 165, 185)),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    private void DrawOverlayText(Graphics g)
    {
        string text = _session is null
            ? "Pair a controller to get started"
            : _session.Status == SessionStatus.Connecting
                ? "Connecting…"
                : "Press any button on the controller to wake it";
        using var font = new Font("Segoe UI", 12);
        var rect = new Rectangle(0, (int)DesignH - 38, (int)DesignW, 30);
        TextRenderer.DrawText(g, text, font, rect, Theme.TextMuted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _animTimer.Dispose();
        base.Dispose(disposing);
    }
}
