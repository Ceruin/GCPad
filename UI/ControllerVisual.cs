using System.Drawing.Drawing2D;
using System.Drawing.Text;
using GCPad.Protocol;
using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// Live GameCube controller illustration in the classic indigo colorway,
/// drawn in code (no copyrighted assets).
///
/// Two layers, as any sane controller overlay does it:
///  • The SHELL — silhouette as one closed bezier path (right half defined,
///    left half mirrored, so it's perfectly symmetric), gradient-shaded, plus
///    every static recess (stick plate, D-pad well, A ring, C base). Rendered
///    once into a cached bitmap, rebuilt only on resize.
///  • The DYNAMIC layer — stick caps, buttons, trigger fills, LEDs — stamped
///    on top each frame at 60 FPS from live input: caps deflect, buttons pop
///    and glow, bars fill. Disconnection dims everything with a scrim.
///
/// All text uses Graphics.DrawString — TextRenderer ignores GDI+ transforms.
/// </summary>
public sealed class ControllerVisual : Control
{
    // ── Palette (indigo DOL-003) ──
    private static readonly Color Outline = Color.FromArgb(22, 20, 42);
    private static readonly Color BodyColor = Color.FromArgb(85, 81, 126);
    private static readonly Color BodyRaised = Color.FromArgb(103, 99, 150);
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

    // Fixed element anchors (shared by shell bake + dynamic layer).
    private static readonly PointF StickCenter = new(130, 168);
    private const float StickPlateRadius = 76, StickCapRadius = 50;
    private static readonly PointF DpadCenter = new(185, 285);
    private static readonly PointF ACenter = new(425, 158);
    private static readonly PointF CCenter = new(345, 282);
    private const float COctRadius = 46, CCapRadius = 28;

    private static readonly StringFormat Centered = new()
    {
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
    };

    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly Dictionary<GcButtons, float> _pressGlow = new();

    private ControllerSession? _session;
    private Bitmap? _shellCache;
    private Size _shellCacheSize;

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

    private static void DrawLabel(Graphics g, string text, float emSize, FontStyle style,
        Color color, RectangleF rect)
    {
        using var font = new Font("Segoe UI", emSize, style);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, rect, Centered);
    }

    private static void FillOutlined(Graphics g, GraphicsPath path, Color fill, float penWidth = 2f)
    {
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);
        using var pen = new Pen(Outline, penWidth);
        g.DrawPath(pen, path);
    }

    private static void FillOutlinedEllipse(Graphics g, Color fill, float cx, float cy, float r,
        float penWidth = 2f)
    {
        using (var brush = new SolidBrush(fill))
            g.FillEllipse(brush, cx - r, cy - r, r * 2, r * 2);
        using var pen = new Pen(Outline, penWidth);
        g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
    }

    // ══════════════════════ Shell (cached) ══════════════════════════

    /// <summary>
    /// The shell silhouette as one closed path. The right half is defined as
    /// bezier segments from the top center; the left half is the mirror image,
    /// so the outline is smooth and perfectly symmetric.
    /// </summary>
    private static GraphicsPath BuildShellPath()
    {
        var start = new PointF(260, 64);
        // (cp1, cp2, end) — each segment continues from the previous end point.
        var rightHalf = new (PointF Cp1, PointF Cp2, PointF End)[]
        {
            (new(298, 62), new(338, 64), new(370, 72)),     // near-flat top plateau
            (new(402, 76), new(450, 94), new(478, 124)),    // shoulder rounds down
            (new(496, 146), new(506, 172), new(506, 205)),  // outer lobe bulge
            (new(506, 244), new(496, 268), new(474, 288)),  // lobe tucks in (waist)
            (new(466, 306), new(464, 332), new(466, 360)),  // grip outer edge
            (new(468, 388), new(442, 404), new(400, 404)),  // wide rounded grip bottom
            (new(382, 404), new(370, 394), new(368, 378)),  // grip inner corner
            (new(362, 356), new(354, 336), new(352, 318)),  // inner edge rises
            (new(342, 308), new(300, 304), new(260, 306)),  // bottom center U
        };

        static PointF Mirror(PointF p) => new(DesignW - p.X, p.Y);

        var path = new GraphicsPath();
        var current = start;
        foreach (var (cp1, cp2, end) in rightHalf)
        {
            path.AddBezier(current, cp1, cp2, end);
            current = end;
        }
        for (int i = rightHalf.Length - 1; i >= 0; i--)
        {
            var target = i == 0 ? start : rightHalf[i - 1].End;
            path.AddBezier(current, Mirror(rightHalf[i].Cp2), Mirror(rightHalf[i].Cp1), Mirror(target));
            current = Mirror(target);
        }
        path.CloseFigure();
        return path;
    }

    private void EnsureShellCache()
    {
        if (_shellCache != null && _shellCacheSize == Size)
            return;
        _shellCache?.Dispose();
        _shellCache = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
        _shellCacheSize = Size;

        using var g = Graphics.FromImage(_shellCache);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.Clear(Color.Transparent);
        ApplyDesignTransform(g);

        // Shoulder buttons peeking out behind the shell's top corners.
        using (var humpBrush = new SolidBrush(ShoulderGray))
        using (var humpPen = new Pen(Outline, 2))
        {
            foreach (var rect in new[]
            {
                new RectangleF(78, 50, 84, 38),
                new RectangleF(358, 50, 84, 38),
            })
            {
                g.FillEllipse(humpBrush, rect.X, rect.Y, rect.Width, rect.Height);
                g.DrawEllipse(humpPen, rect.X, rect.Y, rect.Width, rect.Height);
            }
        }

        // Shell: bezier silhouette with a soft top-light gradient.
        using (var shell = BuildShellPath())
        {
            using (var gradient = new LinearGradientBrush(
                new RectangleF(0, 50, DesignW, DesignH - 50),
                Drawing.Lerp(BodyColor, Color.White, 0.10f),
                Drawing.Lerp(BodyColor, Color.Black, 0.10f),
                LinearGradientMode.Vertical))
                g.FillPath(gradient, shell);
            using var pen = new Pen(Outline, 3);
            g.DrawPath(pen, shell);
        }

        // Static recesses and platforms the dynamic parts sit on.
        using (var plate = Drawing.Polygon(StickCenter, StickPlateRadius, 8, 22.5f))
            FillOutlined(g, plate, PlateGray);
        FillOutlinedEllipse(g, DpadPlate, DpadCenter.X, DpadCenter.Y, 40);
        FillOutlinedEllipse(g, BodyRaised, ACenter.X, ACenter.Y, 56);
        using (var cOct = Drawing.Polygon(CCenter, COctRadius, 8, 22.5f))
            FillOutlined(g, cOct, COctagon);

        DrawLabel(g, "START/PAUSE", 8, FontStyle.Bold, LabelGray,
            new RectangleF(200, 133, 120, 14));
    }

    private void ApplyDesignTransform(Graphics g)
    {
        float scale = Math.Min(Width / DesignW, Height / DesignH);
        g.TranslateTransform((Width - DesignW * scale) / 2f, (Height - DesignH * scale) / 2f);
        g.ScaleTransform(scale, scale);
    }

    // ══════════════════════ Frame paint ═════════════════════════════

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);

        EnsureShellCache();
        g.DrawImageUnscaled(_shellCache!, 0, 0);

        ApplyDesignTransform(g);

        DrawTopRow(g);
        DrawLeftStickCap(g);
        DrawDpadCross(g);
        DrawCenterButtons(g);
        DrawStartButton(g);
        DrawFaceButtons(g);
        DrawCStickCap(g);

        g.ResetTransform();

        // Disconnection scrim: dims shell + dynamics together.
        if (_dimT > 0.02f)
        {
            using var scrim = new SolidBrush(Color.FromArgb((int)(_dimT * 150), Theme.Background));
            g.FillRectangle(scrim, ClientRectangle);
        }

        if (_dimT > 0.5f)
        {
            ApplyDesignTransform(g);
            DrawLabel(g, _session is null
                    ? "Pair a controller to get started"
                    : _session.Status == SessionStatus.Connecting
                        ? "Connecting…"
                        : "Press any button on the controller to wake it",
                9.5f, FontStyle.Regular, Theme.TextMuted,
                new RectangleF(0, DesignH - 24, DesignW, 22));
        }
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
        using (var trackBrush = new SolidBrush(BarColor))
            g.FillPath(trackBrush, track);

        if (fill > 0.01f)
        {
            float w = bounds.Width * fill;
            var fillRect = mirrored
                ? new RectangleF(bounds.Right - w, bounds.Top, w, bounds.Height)
                : new RectangleF(bounds.Left, bounds.Top, w, bounds.Height);
            g.SetClip(track);
            using (var fillBrush = new SolidBrush(Theme.Accent))
                g.FillRectangle(fillBrush, fillRect);
            g.ResetClip();
        }

        using (var tickPen = new Pen(TickYellow, 2))
        {
            g.DrawLine(tickPen, bounds.Left + bounds.Width * 0.16f, bounds.Top + 5,
                bounds.Left + bounds.Width * 0.16f, bounds.Bottom - 5);
            g.DrawLine(tickPen, bounds.Left + bounds.Width * 0.84f, bounds.Top + 5,
                bounds.Left + bounds.Width * 0.84f, bounds.Bottom - 5);
        }

        using var pen = new Pen(Outline, 2);
        g.DrawPath(pen, track);
        DrawLabel(g, label, 10, FontStyle.Bold, Color.White, bounds);
    }

    private void DrawShoulderChip(Graphics g, RectangleF bounds, string label, GcButtons button)
    {
        using var path = Drawing.RoundedRect(bounds, 7);
        FillOutlined(g, path, Drawing.Lerp(BarColor, Theme.Accent, Glow(button)), 1.5f);
        DrawLabel(g, label, 7.5f, FontStyle.Bold,
            Glow(button) > 0.4f ? Theme.AccentText : ChipIcon, bounds);
    }

    private void DrawPlayerLeds(Graphics g)
    {
        bool connecting = _session is { Status: SessionStatus.Connecting };
        int slot = _session?.SlotIndex ?? -1;
        float blink = (float)(Math.Sin(_pulsePhase * 2) + 1) / 2;

        for (int i = 0; i < 4; i++)
        {
            Color color;
            if (i == slot && _session?.Status == SessionStatus.Connected)
                color = Theme.Success;
            else if (i == slot && connecting)
                color = Drawing.Lerp(BarColor, Theme.Success, blink);
            else
                color = BarColor;
            using var brush = new SolidBrush(color);
            g.FillRectangle(brush, 246 + i * 8, 15, 6, 8);
        }
    }

    // ── Dynamic layer ────────────────────────────────────────────────

    private void DrawLeftStickCap(Graphics g)
    {
        float travel = StickPlateRadius - StickCapRadius + 6;
        var cap = new PointF(StickCenter.X + _lx * travel, StickCenter.Y - _ly * travel);

        FillOutlinedEllipse(g, CapGray, cap.X, cap.Y, StickCapRadius);
        using var groovePen = new Pen(Drawing.Lerp(CapGray, Color.Black, 0.35f), 1.8f);
        foreach (float f in new[] { 0.78f, 0.58f, 0.38f, 0.18f })
            g.DrawEllipse(groovePen, cap.X - StickCapRadius * f, cap.Y - StickCapRadius * f,
                StickCapRadius * f * 2, StickCapRadius * f * 2);
    }

    private void DrawDpadCross(Graphics g)
    {
        var center = DpadCenter;
        const float armLength = 23, armWidth = 17;

        foreach (bool outlinePass in new[] { true, false })
        {
            float inflate = outlinePass ? 2f : 0f;
            using var brush = new SolidBrush(outlinePass ? Outline : DpadCross);
            g.FillRectangle(brush, center.X - armWidth / 2 - inflate, center.Y - armLength - armWidth / 2 - inflate,
                armWidth + inflate * 2, armLength * 2 + armWidth + inflate * 2);
            g.FillRectangle(brush, center.X - armLength - armWidth / 2 - inflate, center.Y - armWidth / 2 - inflate,
                armLength * 2 + armWidth + inflate * 2, armWidth + inflate * 2);
        }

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

            const float a = 5f;
            var tip = new PointF(armCx + dx * a, armCy + dy * a);
            var left = new PointF(armCx - dx * a + dy * a, armCy - dy * a + dx * a);
            var right = new PointF(armCx - dx * a - dy * a, armCy - dy * a - dx * a);
            using var arrowBrush = new SolidBrush(DpadArrow);
            g.FillPolygon(arrowBrush, new[] { tip, left, right });
        }

        FillOutlinedEllipse(g, DpadPlate, center.X, center.Y, 4.5f, 1.5f);
    }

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
            FillOutlined(g, path, Drawing.Lerp(ChipColor, Theme.Accent, Glow(button) * 0.9f), 1.5f);
            DrawLabel(g, glyph, 10.5f, FontStyle.Regular,
                Glow(button) > 0.4f ? Theme.AccentText : ChipIcon, rect);
        }
    }

    private void DrawStartButton(Graphics g)
    {
        float pop = Glow(GcButtons.Start) * 2f;
        FillOutlinedEllipse(g, Drawing.Lerp(StartColor, Color.White, Glow(GcButtons.Start) * 0.4f),
            260, 165, 13 + pop);
        if (Glow(GcButtons.Start) > 0.05f)
        {
            using var glowPen = new Pen(Color.FromArgb((int)(Glow(GcButtons.Start) * 150), Color.White), 3);
            g.DrawEllipse(glowPen, 260 - 19, 165 - 19, 38, 38);
        }
    }

    private void DrawFaceButtons(Graphics g)
    {
        DrawRoundButton(g, ACenter, 36, AColor, "A", GcButtons.A, ALetter);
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

        FillOutlinedEllipse(g, Drawing.Lerp(color, Color.White, Glow(button) * 0.4f),
            center.X, center.Y, r);

        if (label != null)
            DrawLabel(g, label, radius * 0.62f, FontStyle.Bold, letterColor,
                new RectangleF(center.X - r, center.Y - r, r * 2, r * 2));
    }

    private void DrawPillButtonShape(Graphics g, PointF center, float width, float height,
        float rotationDeg, string label, GcButtons button)
    {
        g.TranslateTransform(center.X, center.Y);
        g.RotateTransform(rotationDeg);

        var rect = new RectangleF(-width / 2, -height / 2, width, height);
        using (var path = Drawing.RoundedRect(rect, Math.Min(width, height) / 2))
            FillOutlined(g, path, Drawing.Lerp(XyColor, Color.White, Glow(button) * 0.4f));

        // Label rotates with the kidney, like the printed letters on the shell.
        DrawLabel(g, label, 10, FontStyle.Bold,
            Drawing.Lerp(XyColor, Color.Black, 0.6f), rect);

        g.RotateTransform(-rotationDeg);
        g.TranslateTransform(-center.X, -center.Y);
    }

    private void DrawCStickCap(Graphics g)
    {
        float travel = COctRadius - CCapRadius + 5;
        var cap = new PointF(CCenter.X + _rx * travel, CCenter.Y - _ry * travel);

        FillOutlinedEllipse(g, CCap, cap.X, cap.Y, CCapRadius);
        using (var ringPen = new Pen(Drawing.Lerp(CCap, Color.Black, 0.25f), 1.8f))
            g.DrawEllipse(ringPen, cap.X - CCapRadius * 0.66f, cap.Y - CCapRadius * 0.66f,
                CCapRadius * 1.32f, CCapRadius * 1.32f);

        DrawLabel(g, "C", CCapRadius * 0.62f, FontStyle.Bold, CLetter,
            new RectangleF(cap.X - CCapRadius, cap.Y - CCapRadius, CCapRadius * 2, CCapRadius * 2));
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
            _shellCache?.Dispose();
        }
        base.Dispose(disposing);
    }
}
