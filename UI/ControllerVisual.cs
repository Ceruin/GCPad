using System.Drawing.Drawing2D;
using System.Drawing.Text;
using GCPad.Protocol;
using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// Live GameCube controller illustration, drawn in code (no copyrighted assets)
/// in the classic indigo colorway: teal A, red B, yellow C-stick, octagon gates.
///
/// Geometry modeled on the real DOL-003 face: two circular lobes joined by a
/// center bridge, grips dropping below, stick top-left, D-pad low-center-left,
/// A/B/X/Y cluster on the right lobe, C-stick low-center-right.
///
/// Everything animates from real input at 60 FPS: stick caps deflect, buttons
/// pop and glow, trigger bars fill, player LEDs blink while connecting, and
/// the whole controller dims when disconnected.
///
/// All text uses Graphics.DrawString — TextRenderer ignores GDI+ transforms,
/// which misplaces labels once the drawing is scaled.
/// </summary>
public sealed class ControllerVisual : Control
{
    // ── GameCube identity colors (theme-independent, like the hardware) ──
    private static readonly Color BodyColor = Color.FromArgb(82, 78, 132);
    private static readonly Color BodyEdge = Color.FromArgb(45, 42, 78);
    private static readonly Color GateColor = Color.FromArgb(35, 33, 60);
    private static readonly Color CapColor = Color.FromArgb(198, 198, 208);
    private static readonly Color DpadColor = Color.FromArgb(150, 150, 162);
    private static readonly Color AColor = Color.FromArgb(50, 178, 166);
    private static readonly Color BColor = Color.FromArgb(224, 70, 75);
    private static readonly Color XyColor = Color.FromArgb(205, 205, 215);
    private static readonly Color CColor = Color.FromArgb(240, 200, 60);
    private static readonly Color StartColor = Color.FromArgb(225, 225, 232);
    private static readonly Color EngravedColor = Color.FromArgb(60, 56, 100);

    private const float DesignW = 760f, DesignH = 570f;

    private static readonly StringFormat Centered = new()
    {
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
    };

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
    private Color C(Color color) => Drawing.Lerp(color, Theme.Background, _dimT * 0.55f);

    /// <summary>Hardware color with press glow, then dimming.</summary>
    private Color C(Color color, GcButtons button)
        => C(Drawing.Lerp(color, Color.White, Glow(button) * 0.45f));

    private void DrawLabel(Graphics g, string text, float emSize, FontStyle style,
        Color color, RectangleF rect)
    {
        using var font = new Font("Segoe UI", emSize, style);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, rect, Centered);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);

        float scale = Math.Min(Width / DesignW, Height / DesignH);
        g.TranslateTransform((Width - DesignW * scale) / 2f, (Height - DesignH * scale) / 2f);
        g.ScaleTransform(scale, scale);

        DrawTriggerBar(g, new RectangleF(80, 28, 230, 24), "L", _lt, mirrored: false);
        DrawTriggerBar(g, new RectangleF(450, 28, 230, 24), "R", _rt, mirrored: true);
        DrawShoulderChip(g, new RectangleF(20, 30, 46, 20), "GL", GcButtons.GL);
        DrawShoulderChip(g, new RectangleF(694, 30, 46, 20), "GR", GcButtons.GR);
        DrawShoulderChip(g, new RectangleF(258, 60, 46, 20), "ZL", GcButtons.ZL);
        DrawShoulderChip(g, new RectangleF(456, 60, 40, 20), "Z", GcButtons.Z);
        DrawPlayerLeds(g);

        DrawBody(g);

        DrawStick(g, new PointF(245, 240), gateRadius: 64, capRadius: 36,
            _lx, _ly, C(CapColor), grooves: true, label: null);
        DrawDpad(g, new PointF(310, 392));
        DrawStartCluster(g);
        DrawFaceButtons(g);
        DrawStick(g, new PointF(556, 378), gateRadius: 48, capRadius: 27,
            _rx, _ry, C(CColor), grooves: false, label: "C");
        DrawCenterButtons(g);

        if (_dimT > 0.5f)
            DrawLabel(g, _session is null
                    ? "Pair a controller to get started"
                    : _session.Status == SessionStatus.Connecting
                        ? "Connecting…"
                        : "Press any button on the controller to wake it",
                11, FontStyle.Regular, Theme.TextMuted,
                new RectangleF(0, DesignH - 30, DesignW, 24));
    }

    private void DrawBody(Graphics g)
    {
        // Real GC silhouette: two circular lobes + center bridge + two grips
        // dropping below, slightly splayed. Each shape is drawn twice — first
        // inflated in the edge color (outline pass), then filled; same-color
        // overlaps merge into one silhouette.
        foreach (bool outlinePass in new[] { true, false })
        {
            float inflate = outlinePass ? 5f : 0f;
            using var brush = new SolidBrush(C(outlinePass ? BodyEdge : BodyColor));

            g.FillEllipse(brush, 245 - 112 - inflate, 255 - 112 - inflate,
                (112 + inflate) * 2, (112 + inflate) * 2);
            g.FillEllipse(brush, 515 - 112 - inflate, 255 - 112 - inflate,
                (112 + inflate) * 2, (112 + inflate) * 2);

            using (var bridge = Drawing.RoundedRect(
                new RectangleF(240 - inflate, 158 - inflate, 280 + inflate * 2, 190 + inflate * 2), 42))
                g.FillPath(brush, bridge);

            DrawRotatedEllipse(g, brush, new PointF(228, 420), 118 + inflate * 2, 225 + inflate * 2, 9f);
            DrawRotatedEllipse(g, brush, new PointF(532, 420), 118 + inflate * 2, 225 + inflate * 2, -9f);
        }

        // Engraved-style branding on the bridge, like the hardware's logo spot.
        DrawLabel(g, "GCPad", 10.5f, FontStyle.Bold, C(EngravedColor),
            new RectangleF(310, 168, 140, 20));
    }

    private static void DrawRotatedEllipse(Graphics g, Brush brush, PointF center,
        float width, float height, float rotationDeg)
    {
        g.TranslateTransform(center.X, center.Y);
        g.RotateTransform(rotationDeg);
        g.FillEllipse(brush, -width / 2, -height / 2, width, height);
        g.RotateTransform(-rotationDeg);
        g.TranslateTransform(-center.X, -center.Y);
    }

    private void DrawTriggerBar(Graphics g, RectangleF bounds, string label, float fill, bool mirrored)
    {
        using var track = Drawing.RoundedRect(bounds, bounds.Height / 2);
        using (var trackBrush = new SolidBrush(C(GateColor)))
            g.FillPath(trackBrush, track);
        using (var edgePen = new Pen(C(Drawing.Lerp(GateColor, Color.White, 0.18f))))
            g.DrawPath(edgePen, track);

        if (fill > 0.01f)
        {
            float w = bounds.Width * fill;
            var fillRect = mirrored
                ? new RectangleF(bounds.Right - w, bounds.Top, w, bounds.Height)
                : new RectangleF(bounds.Left, bounds.Top, w, bounds.Height);
            g.SetClip(track);
            using (var fillBrush = new SolidBrush(C(Theme.Accent)))
                g.FillRectangle(fillBrush, fillRect);
            g.ResetClip();
        }

        DrawLabel(g, label, 11, FontStyle.Bold, C(Color.White), bounds);
    }

    private void DrawShoulderChip(Graphics g, RectangleF bounds, string label, GcButtons button)
    {
        using var path = Drawing.RoundedRect(bounds, 7);
        Color baseColor = Glow(button) > 0 ? Drawing.Lerp(GateColor, Theme.Accent, Glow(button)) : GateColor;
        using (var brush = new SolidBrush(C(baseColor)))
            g.FillPath(brush, path);
        DrawLabel(g, label, 8, FontStyle.Bold,
            C(Glow(button) > 0.4f ? Theme.AccentText : Color.FromArgb(150, 150, 168)), bounds);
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
        float dx, float dy, Color capColor, bool grooves, string? label)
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

        using var ringPen = new Pen(Drawing.Lerp(capColor, Color.Black, 0.22f), 2);
        if (grooves)
        {
            // Concentric grip grooves, like the real gray cap.
            foreach (float f in new[] { 0.42f, 0.62f, 0.82f })
                g.DrawEllipse(ringPen, cap.X - capRadius * f, cap.Y - capRadius * f,
                    capRadius * f * 2, capRadius * f * 2);
        }
        else
        {
            g.DrawEllipse(ringPen, cap.X - capRadius * 0.6f, cap.Y - capRadius * 0.6f,
                capRadius * 1.2f, capRadius * 1.2f);
        }

        if (label != null)
            DrawLabel(g, label, capRadius * 0.5f, FontStyle.Bold,
                C(Drawing.Lerp(capColor, Color.Black, 0.5f)),
                new RectangleF(cap.X - capRadius, cap.Y - capRadius, capRadius * 2, capRadius * 2));
    }

    private void DrawDpad(Graphics g, PointF center)
    {
        const float armLength = 27, armWidth = 21;
        var arms = new (GcButtons Button, RectangleF Rect)[]
        {
            (GcButtons.DpadUp, new RectangleF(center.X - armWidth / 2, center.Y - armLength - armWidth / 2, armWidth, armLength)),
            (GcButtons.DpadDown, new RectangleF(center.X - armWidth / 2, center.Y + armWidth / 2, armWidth, armLength)),
            (GcButtons.DpadLeft, new RectangleF(center.X - armLength - armWidth / 2, center.Y - armWidth / 2, armLength, armWidth)),
            (GcButtons.DpadRight, new RectangleF(center.X + armWidth / 2, center.Y - armWidth / 2, armLength, armWidth)),
        };

        // Recessed well behind the cross, like the hardware.
        float wellR = armLength + armWidth / 2 + 7;
        using (var wellBrush = new SolidBrush(C(GateColor)))
            g.FillEllipse(wellBrush, center.X - wellR, center.Y - wellR, wellR * 2, wellR * 2);

        using (var hubBrush = new SolidBrush(C(DpadColor)))
            g.FillRectangle(hubBrush, center.X - armWidth / 2, center.Y - armWidth / 2, armWidth, armWidth);

        foreach (var (button, rect) in arms)
        {
            Color color = Drawing.Lerp(DpadColor, Theme.Accent, Glow(button) * 0.9f);
            using var path = Drawing.RoundedRect(rect, 4);
            using var brush = new SolidBrush(C(color));
            g.FillPath(brush, path);
        }
    }

    private void DrawStartCluster(Graphics g)
    {
        DrawLabel(g, "START/PAUSE", 7.5f, FontStyle.Bold, C(EngravedColor),
            new RectangleF(320, 218, 120, 14));
        DrawRoundButton(g, new PointF(380, 252), 15, StartColor, null, GcButtons.Start, textDark: true);
    }

    private void DrawFaceButtons(Graphics g)
    {
        // A dominates the right lobe; B sits low-left; X/Y kidneys hug A's
        // right and top edges, tilted to follow its curve.
        DrawRoundButton(g, new PointF(515, 252), 43, AColor, "A", GcButtons.A, textDark: true);
        DrawRoundButton(g, new PointF(447, 306), 24, BColor, "B", GcButtons.B, textDark: false);
        DrawPillButtonShape(g, new PointF(492, 176), 68, 27, rotationDeg: -18, "Y", GcButtons.Y);
        DrawPillButtonShape(g, new PointF(592, 228), 27, 68, rotationDeg: 18, "X", GcButtons.X);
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
            DrawLabel(g, label, radius * 0.58f, FontStyle.Bold,
                C(textDark ? Drawing.Lerp(color, Color.Black, 0.55f) : Color.White),
                new RectangleF(center.X - r, center.Y - r, r * 2, r * 2));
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

        // Label rotates with the kidney, like the printed letters on the shell.
        DrawLabel(g, label, 12, FontStyle.Bold,
            C(Drawing.Lerp(XyColor, Color.Black, 0.55f)), rect);

        g.RotateTransform(-rotationDeg);
        g.TranslateTransform(-center.X, -center.Y);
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
            var rect = new RectangleF(x, 300, 26, 26);
            using var path = Drawing.RoundedRect(rect, 8);
            using (var brush = new SolidBrush(C(Drawing.Lerp(GateColor, Theme.Accent, Glow(button) * 0.9f))))
                g.FillPath(brush, path);
            DrawLabel(g, glyph, 10, FontStyle.Regular,
                C(Glow(button) > 0.4f ? Theme.AccentText : Color.FromArgb(165, 165, 185)),
                rect);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
