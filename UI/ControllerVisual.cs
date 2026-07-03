using System.Drawing.Drawing2D;
using System.Drawing.Text;
using GCPad.Protocol;
using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// Live GameCube controller illustration in the classic indigo colorway,
/// drawn in code (no copyrighted assets).
///
/// Layout transcribed 1:1 from the upstream app's illustration, which nails
/// the DOL-003 proportions: bold dark outlines on everything, big lobes that
/// fill the canvas, a light-gray octagon plate under the grooved stick cap,
/// a circular D-pad well with arrow glyphs, a raised ring around A, and a
/// yellow octagon base under the C-stick. Design space = 520×440, matching
/// the reference so coordinates copy straight across.
///
/// Everything animates from real input at 60 FPS: stick caps deflect, buttons
/// pop and glow, trigger bars fill, player LEDs blink while connecting, and
/// the whole controller dims when disconnected.
///
/// All text uses Graphics.DrawString — TextRenderer ignores GDI+ transforms.
/// </summary>
public sealed class ControllerVisual : Control
{
    // ── Palette sampled from the reference illustration ──
    private static readonly Color Outline = Color.FromArgb(22, 20, 42);
    private static readonly Color BodyColor = Color.FromArgb(85, 81, 126);
    private static readonly Color BodyRaised = Color.FromArgb(101, 97, 148);
    private static readonly Color BarColor = Color.FromArgb(46, 43, 82);
    private static readonly Color ChipColor = Color.FromArgb(64, 61, 102);
    private static readonly Color ChipIcon = Color.FromArgb(154, 150, 196);
    private static readonly Color PlateGray = Color.FromArgb(198, 198, 204);
    private static readonly Color CapGray = Color.FromArgb(180, 180, 186);
    private static readonly Color DpadPlate = Color.FromArgb(143, 143, 154);
    private static readonly Color DpadCross = Color.FromArgb(198, 198, 204);
    private static readonly Color DpadArrow = Color.FromArgb(85, 82, 94);
    private static readonly Color ShoulderGray = Color.FromArgb(201, 201, 206);
    private static readonly Color AColor = Color.FromArgb(78, 195, 205);
    private static readonly Color ALetter = Color.FromArgb(31, 58, 85);
    private static readonly Color BColor = Color.FromArgb(223, 59, 65);
    private static readonly Color XyColor = Color.FromArgb(207, 207, 214);
    private static readonly Color CCap = Color.FromArgb(232, 223, 63);
    private static readonly Color COctagon = Color.FromArgb(192, 182, 55);
    private static readonly Color CLetter = Color.FromArgb(94, 88, 20);
    private static readonly Color StartColor = Color.FromArgb(225, 225, 232);
    private static readonly Color LabelGray = Color.FromArgb(201, 201, 206);
    private static readonly Color TickYellow = Color.FromArgb(217, 195, 63);

    private const float DesignW = 520f, DesignH = 440f;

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
    private Color C(Color color) => Drawing.Lerp(color, Theme.Background, _dimT * 0.5f);

    /// <summary>Hardware color with press glow, then dimming.</summary>
    private Color C(Color color, GcButtons button)
        => C(Drawing.Lerp(color, Color.White, Glow(button) * 0.4f));

    private Pen OutlinePen(float width = 2f) => new(C(Outline), width);

    private void DrawLabel(Graphics g, string text, float emSize, FontStyle style,
        Color color, RectangleF rect)
    {
        using var font = new Font("Segoe UI", emSize, style);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, rect, Centered);
    }

    private void FillOutlined(Graphics g, GraphicsPath path, Color fill, float penWidth = 2f)
    {
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);
        using var pen = OutlinePen(penWidth);
        g.DrawPath(pen, path);
    }

    private void FillOutlinedEllipse(Graphics g, Color fill, float cx, float cy, float r,
        float penWidth = 2f)
    {
        using (var brush = new SolidBrush(fill))
            g.FillEllipse(brush, cx - r, cy - r, r * 2, r * 2);
        using var pen = OutlinePen(penWidth);
        g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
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

        DrawTopRow(g);
        DrawShoulderHumps(g);
        DrawBody(g);

        DrawLeftStick(g);
        DrawDpad(g, new PointF(185, 285));
        DrawCenterButtons(g);
        DrawStartCluster(g);
        DrawFaceButtons(g);
        DrawCStick(g);

        if (_dimT > 0.5f)
            DrawLabel(g, _session is null
                    ? "Pair a controller to get started"
                    : _session.Status == SessionStatus.Connecting
                        ? "Connecting…"
                        : "Press any button on the controller to wake it",
                9.5f, FontStyle.Regular, Theme.TextMuted,
                new RectangleF(0, DesignH - 28, DesignW, 22));
    }

    // ── Top row: GL | L bar | ZL | LEDs | Z | R bar | GR ─────────────

    private void DrawTopRow(Graphics g)
    {
        DrawTriggerBar(g, new RectangleF(46, 8, 158, 22), "L", _lt, mirrored: false);
        DrawTriggerBar(g, new RectangleF(314, 8, 158, 22), "R", _rt, mirrored: true);
        DrawShoulderChip(g, new RectangleF(6, 8, 34, 22), "GL", GcButtons.GL);
        DrawShoulderChip(g, new RectangleF(210, 8, 32, 22), "ZL", GcButtons.ZL);
        DrawShoulderChip(g, new RectangleF(278, 8, 30, 22), "Z", GcButtons.Z);
        DrawShoulderChip(g, new RectangleF(479, 8, 34, 22), "GR", GcButtons.GR);
        DrawPlayerLeds(g);
    }

    private void DrawTriggerBar(Graphics g, RectangleF bounds, string label, float fill, bool mirrored)
    {
        using var track = Drawing.RoundedRect(bounds, bounds.Height / 2);
        using (var trackBrush = new SolidBrush(C(BarColor)))
            g.FillPath(trackBrush, track);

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

        // Decorative yellow ticks near the ends, like the reference bars.
        using (var tickPen = new Pen(C(TickYellow), 2))
        {
            g.DrawLine(tickPen, bounds.Left + bounds.Width * 0.16f, bounds.Top + 5,
                bounds.Left + bounds.Width * 0.16f, bounds.Bottom - 5);
            g.DrawLine(tickPen, bounds.Left + bounds.Width * 0.84f, bounds.Top + 5,
                bounds.Left + bounds.Width * 0.84f, bounds.Bottom - 5);
        }

        using var pen = OutlinePen();
        g.DrawPath(pen, track);
        DrawLabel(g, label, 10, FontStyle.Bold, C(Color.White), bounds);
    }

    private void DrawShoulderChip(Graphics g, RectangleF bounds, string label, GcButtons button)
    {
        using var path = Drawing.RoundedRect(bounds, 7);
        Color baseColor = Glow(button) > 0 ? Drawing.Lerp(BarColor, Theme.Accent, Glow(button)) : BarColor;
        FillOutlined(g, path, C(baseColor), 1.5f);
        DrawLabel(g, label, 7.5f, FontStyle.Bold,
            C(Glow(button) > 0.4f ? Theme.AccentText : ChipIcon), bounds);
    }

    private void DrawPlayerLeds(Graphics g)
    {
        bool connecting = _session is { Status: SessionStatus.Connecting };
        int slot = _session?.SlotIndex ?? -1;
        float blink = (float)(Math.Sin(_pulsePhase * 2) + 1) / 2;

        for (int i = 0; i < 4; i++)
        {
            var rect = new RectangleF(246 + i * 8, 15, 6, 8);
            Color color;
            if (i == slot && _session?.Status == SessionStatus.Connected)
                color = Theme.Success;
            else if (i == slot && connecting)
                color = Drawing.Lerp(BarColor, Theme.Success, blink);
            else
                color = BarColor;
            using var brush = new SolidBrush(C(color));
            g.FillRectangle(brush, rect.X, rect.Y, rect.Width, rect.Height);
        }
    }

    // ── Body ─────────────────────────────────────────────────────────

    private void DrawShoulderHumps(Graphics g)
    {
        // Gray shoulder buttons peeking above the shell, mostly hidden by it.
        using var brush = new SolidBrush(C(ShoulderGray));
        using var pen = OutlinePen();
        foreach (var rect in new[]
        {
            new RectangleF(60, 52, 80, 36),
            new RectangleF(380, 52, 80, 36),
        })
        {
            g.FillEllipse(brush, rect.X, rect.Y, rect.Width, rect.Height);
            g.DrawEllipse(pen, rect.X, rect.Y, rect.Width, rect.Height);
        }
    }

    private void DrawBody(Graphics g)
    {
        // Two big lobes + bridge + drop grips; outline pass (inflated, dark)
        // then fill pass — same-color overlaps merge into one silhouette.
        foreach (bool outlinePass in new[] { true, false })
        {
            float inflate = outlinePass ? 3f : 0f;
            using var brush = new SolidBrush(C(outlinePass ? Outline : BodyColor));

            g.FillEllipse(brush, 130 - 115 - inflate, 185 - 115 - inflate,
                (115 + inflate) * 2, (115 + inflate) * 2);
            g.FillEllipse(brush, 390 - 115 - inflate, 185 - 115 - inflate,
                (115 + inflate) * 2, (115 + inflate) * 2);

            using (var bridge = Drawing.RoundedRect(
                new RectangleF(115 - inflate, 60 - inflate, 290 + inflate * 2, 272 + inflate * 2), 58))
                g.FillPath(brush, bridge);

            DrawRotatedEllipse(g, brush, new PointF(94, 315), 128 + inflate * 2, 172 + inflate * 2, 6f);
            DrawRotatedEllipse(g, brush, new PointF(426, 315), 128 + inflate * 2, 172 + inflate * 2, -6f);
        }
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

    // ── Left stick: light-gray octagon plate + grooved cap ───────────

    private void DrawLeftStick(Graphics g)
    {
        var center = new PointF(130, 168);
        const float plateRadius = 76, capRadius = 50;

        using (var plate = Drawing.Polygon(center, plateRadius, 8, 22.5f))
            FillOutlined(g, plate, C(PlateGray));

        float travel = plateRadius - capRadius + 6;
        var cap = new PointF(center.X + _lx * travel, center.Y - _ly * travel);

        FillOutlinedEllipse(g, C(CapGray), cap.X, cap.Y, capRadius);
        using var groovePen = new Pen(C(Drawing.Lerp(CapGray, Color.Black, 0.35f)), 1.8f);
        foreach (float f in new[] { 0.78f, 0.58f, 0.38f, 0.18f })
            g.DrawEllipse(groovePen, cap.X - capRadius * f, cap.Y - capRadius * f,
                capRadius * f * 2, capRadius * f * 2);
    }

    // ── D-pad: gray circular well, cross with arrow glyphs ───────────

    private void DrawDpad(Graphics g, PointF center)
    {
        const float armLength = 23, armWidth = 17;

        FillOutlinedEllipse(g, C(DpadPlate), center.X, center.Y, armLength + armWidth / 2 + 8);

        // Cross silhouette: outline pass then fill, so it reads as one piece.
        foreach (bool outlinePass in new[] { true, false })
        {
            float inflate = outlinePass ? 2f : 0f;
            using var brush = new SolidBrush(C(outlinePass ? Outline : DpadCross));
            g.FillRectangle(brush, center.X - armWidth / 2 - inflate, center.Y - armLength - armWidth / 2 - inflate,
                armWidth + inflate * 2, armLength * 2 + armWidth + inflate * 2);
            g.FillRectangle(brush, center.X - armLength - armWidth / 2 - inflate, center.Y - armWidth / 2 - inflate,
                armLength * 2 + armWidth + inflate * 2, armWidth + inflate * 2);
        }

        // Pressed-arm highlight + arrow glyphs.
        var arms = new (GcButtons Button, float Dx, float Dy)[]
        {
            (GcButtons.DpadUp, 0, -1),
            (GcButtons.DpadDown, 0, 1),
            (GcButtons.DpadLeft, -1, 0),
            (GcButtons.DpadRight, 1, 0),
        };
        foreach (var (button, dx, dy) in arms)
        {
            float armCx = center.X + dx * (armWidth / 2 + armLength / 2);
            float armCy = center.Y + dy * (armWidth / 2 + armLength / 2);

            if (Glow(button) > 0.05f)
            {
                using var hlBrush = new SolidBrush(Color.FromArgb(
                    (int)(Glow(button) * 160), Theme.Accent));
                g.FillRectangle(hlBrush,
                    armCx - (dx == 0 ? armWidth / 2 : armLength / 2),
                    armCy - (dy == 0 ? armWidth / 2 : armLength / 2),
                    dx == 0 ? armWidth : armLength,
                    dy == 0 ? armWidth : armLength);
            }

            // Small triangle pointing outward.
            const float a = 5f;
            var tip = new PointF(armCx + dx * a, armCy + dy * a);
            var left = new PointF(armCx - dx * a + dy * a, armCy - dy * a + dx * a);
            var right = new PointF(armCx - dx * a - dy * a, armCy - dy * a - dx * a);
            using var arrowBrush = new SolidBrush(C(DpadArrow));
            g.FillPolygon(arrowBrush, new[] { tip, left, right });
        }

        FillOutlinedEllipse(g, C(DpadPlate), center.X, center.Y, 4.5f, 1.5f);
    }

    // ── Center: Capture/Home/Chat chips + START ──────────────────────

    private void DrawCenterButtons(Graphics g)
    {
        var chips = new (GcButtons Button, string Glyph, float X)[]
        {
            (GcButtons.Capture, "▣", 226),
            (GcButtons.Home, "⌂", 260),
            (GcButtons.Chat, "C", 294),
        };
        foreach (var (button, glyph, x) in chips)
        {
            var rect = new RectangleF(x - 14, 74, 28, 28);
            using var path = Drawing.RoundedRect(rect, 9);
            FillOutlined(g, path, C(Drawing.Lerp(ChipColor, Theme.Accent, Glow(button) * 0.9f)), 1.5f);
            DrawLabel(g, glyph, 10.5f, FontStyle.Regular,
                C(Glow(button) > 0.4f ? Theme.AccentText : ChipIcon), rect);
        }
    }

    private void DrawStartCluster(Graphics g)
    {
        DrawLabel(g, "START/PAUSE", 8, FontStyle.Bold, C(LabelGray),
            new RectangleF(200, 133, 120, 14));

        float pop = Glow(GcButtons.Start) * 2f;
        FillOutlinedEllipse(g, C(StartColor, GcButtons.Start), 260, 165, 13 + pop);
        if (Glow(GcButtons.Start) > 0.05f)
        {
            using var glowPen = new Pen(Color.FromArgb((int)(Glow(GcButtons.Start) * 150), Color.White), 3);
            g.DrawEllipse(glowPen, 260 - 19, 165 - 19, 38, 38);
        }
    }

    // ── Right cluster: A on raised ring, B, X/Y kidneys, C-stick ─────

    private void DrawFaceButtons(Graphics g)
    {
        var aCenter = new PointF(425, 158);

        FillOutlinedEllipse(g, C(BodyRaised), aCenter.X, aCenter.Y, 56);
        DrawRoundButton(g, aCenter, 36, AColor, "A", GcButtons.A, ALetter);
        DrawRoundButton(g, new PointF(363, 196), 18, BColor, "B", GcButtons.B, Color.White);

        DrawPillButtonShape(g, new PointF(408, 98), 60, 25, rotationDeg: -15, "Y", GcButtons.Y);
        DrawPillButtonShape(g, new PointF(483, 152), 25, 60, rotationDeg: 15, "X", GcButtons.X);
    }

    private void DrawRoundButton(Graphics g, PointF center, float radius, Color color,
        string? label, GcButtons button, Color letterColor)
    {
        float pop = Glow(button) * 2.5f;
        float r = radius + pop;

        if (Glow(button) > 0.05f)
        {
            using var glowPen = new Pen(Color.FromArgb((int)(Glow(button) * 160), Color.White), 3);
            g.DrawEllipse(glowPen, center.X - r - 4, center.Y - r - 4, (r + 4) * 2, (r + 4) * 2);
        }

        FillOutlinedEllipse(g, C(color, button), center.X, center.Y, r);

        if (label != null)
            DrawLabel(g, label, radius * 0.62f, FontStyle.Bold, C(letterColor),
                new RectangleF(center.X - r, center.Y - r, r * 2, r * 2));
    }

    private void DrawPillButtonShape(Graphics g, PointF center, float width, float height,
        float rotationDeg, string label, GcButtons button)
    {
        g.TranslateTransform(center.X, center.Y);
        g.RotateTransform(rotationDeg);

        var rect = new RectangleF(-width / 2, -height / 2, width, height);
        using (var path = Drawing.RoundedRect(rect, Math.Min(width, height) / 2))
            FillOutlined(g, path, C(XyColor, button));

        // Label rotates with the kidney, like the printed letters on the shell.
        DrawLabel(g, label, 10, FontStyle.Bold,
            C(Drawing.Lerp(XyColor, Color.Black, 0.6f)), rect);

        g.RotateTransform(-rotationDeg);
        g.TranslateTransform(-center.X, -center.Y);
    }

    private void DrawCStick(Graphics g)
    {
        var center = new PointF(345, 282);
        const float octRadius = 46, capRadius = 28;

        using (var octagon = Drawing.Polygon(center, octRadius, 8, 22.5f))
            FillOutlined(g, octagon, C(COctagon));

        float travel = octRadius - capRadius + 5;
        var cap = new PointF(center.X + _rx * travel, center.Y - _ry * travel);

        FillOutlinedEllipse(g, C(CCap), cap.X, cap.Y, capRadius);
        using (var ringPen = new Pen(C(Drawing.Lerp(CCap, Color.Black, 0.25f)), 1.8f))
            g.DrawEllipse(ringPen, cap.X - capRadius * 0.66f, cap.Y - capRadius * 0.66f,
                capRadius * 1.32f, capRadius * 1.32f);

        DrawLabel(g, "C", capRadius * 0.62f, FontStyle.Bold, C(CLetter),
            new RectangleF(cap.X - capRadius, cap.Y - capRadius, capRadius * 2, capRadius * 2));
    }

    /// <summary>
    /// Forces animation state for off-screen rendering (--render-preview).
    /// Lets the drawing be checked without a physical controller connected.
    /// </summary>
    internal void SetPreviewState(float dim, float lx, float ly, float rx, float ry,
        float lt, float rt, GcButtons pressed)
    {
        _animTimer.Stop();
        _dimT = dim;
        _lx = lx; _ly = ly; _rx = rx; _ry = ry;
        _lt = lt; _rt = rt;
        foreach (GcButtons button in Enum.GetValues<GcButtons>())
        {
            if (button != GcButtons.None)
                _pressGlow[button] = (pressed & button) != 0 ? 1f : 0f;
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
