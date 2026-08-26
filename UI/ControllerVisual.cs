using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using GCPad.Protocol;
using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// Live GameCube controller: the shell is the user's artwork (embedded PNG with
/// chroma-keyed transparency and punched holes for every control), and the
/// interactive elements are drawn in layers around it:
///
///   background → button fills (oversized; the holes clip them) → shell image
///   → stick caps (they physically sit above the shell) → dim scrim.
///
/// Hole anchor coordinates were measured from the artwork by blob analysis, so
/// every element lands centered. Design space = the image's own pixel space
/// (1407×1118); everything animates from live input at 60 FPS.
/// </summary>
public sealed class ControllerVisual : Control
{
    // ── Palette ──
    private static readonly Color Outline = Color.FromArgb(22, 20, 42);
    private static readonly Color GateColor = Color.FromArgb(35, 33, 60);
    private static readonly Color BarColor = Color.FromArgb(46, 43, 82);
    private static readonly Color ChipIcon = Color.FromArgb(154, 150, 196);
    private static readonly Color ChipColor = Color.FromArgb(64, 61, 102);
    private static readonly Color CapGray = Color.FromArgb(188, 188, 195);
    private static readonly Color DpadCross = Color.FromArgb(198, 198, 204);
    private static readonly Color DpadArrow = Color.FromArgb(85, 82, 94);
    private static readonly Color AColor = Color.FromArgb(78, 195, 205);
    private static readonly Color ALetter = Color.FromArgb(31, 58, 85);
    private static readonly Color BColor = Color.FromArgb(223, 59, 65);
    private static readonly Color XyColor = Color.FromArgb(207, 207, 214);
    private static readonly Color XyLetter = Color.FromArgb(70, 70, 80);
    private static readonly Color CCap = Color.FromArgb(232, 223, 63);
    private static readonly Color COctagon = Color.FromArgb(150, 140, 40);
    private static readonly Color CLetter = Color.FromArgb(94, 88, 20);
    private static readonly Color StartColor = Color.FromArgb(225, 225, 232);
    private static readonly Color TickYellow = Color.FromArgb(217, 195, 63);

    // ── Design space = shell image pixels + header row above ──
    private const float DesignW = 1407f, DesignH = 1158f;

    /// <summary>Vertical gap between the top strip and the shell artwork.</summary>
    private const float ShellOffsetY = 40f;

    // Hole anchors measured from the artwork (blob centroids).
    private static readonly PointF StickCenter = new(308, 410);   // octagon hole, bbox 262px
    private static readonly PointF DpadCenter = new(479, 721);    // cross hole, bbox ~190px
    private static readonly PointF ACenter = new(1107, 421);      // circle r≈83
    private static readonly PointF BCenter = new(962, 499);       // circle r≈43
    private static readonly PointF StartCenter = new(704, 431);   // circle r≈32
    private static readonly PointF YCenter = new(1074, 286);      // pill 130×77, tilted
    private static readonly PointF XCenter = new(1247, 396);      // pill 71×128, tilted
    private static readonly PointF CCenter = new(911, 722);       // octagon hole, bbox 193px
    private static readonly PointF[] ChipCenters = { new(604, 219), new(704, 219), new(805, 219) };

    private const float StickCapRadius = 95, StickTravel = 42;
    private const float CCapRadius = 72, CTravel = 30;

    private static readonly StringFormat Centered = new()
    {
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
    };

    private static readonly Lazy<Image> ShellImage = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("GCPad.Assets.shell.png")
            ?? throw new InvalidOperationException("shell.png resource missing");
        return Image.FromStream(stream);
    });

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

    /// <summary>
    /// When false, skips the GL/L-bar/LEDs/R-bar/GR strip — used when a host
    /// page (the Blazor Overview tab) draws its own live HTML version instead.
    /// </summary>
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ShowTopStrip { get; set; } = true;

    /// <summary>
    /// When true, frames render on a transparent background with no scrim
    /// rectangle or status text — for embedding in a host page that supplies
    /// its own background, banner, and caption (the Blazor Overview tab).
    /// Dimming is applied per-pixel in <see cref="CaptureFramePng"/> instead.
    /// </summary>
    [System.ComponentModel.Browsable(false)]
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool TransparentBackground { get; set; }

    /// <summary>Renders the current frame to PNG bytes — used to stream this
    /// control's output into an <c>&lt;img&gt;</c> element on a Blazor page.</summary>
    public byte[] CaptureFramePng()
    {
        // Graphics.FromImage keeps the alpha channel; Control.DrawToBitmap
        // goes through a GDI HDC and would flatten transparency to black.
        using var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
        using (var g = Graphics.FromImage(bmp))
            RenderFrame(g);

        using var ms = new MemoryStream();
        if (TransparentBackground && _dimT > 0.02f)
        {
            // Dim only the controller's own pixels (RGB scaled, alpha kept) —
            // a scrim rectangle would paint a visible box over the card.
            float k = 1f - _dimT * 0.45f;
            using var dimmed = new Bitmap(bmp.Width, bmp.Height);
            using var dg = Graphics.FromImage(dimmed);
            using var attrs = new System.Drawing.Imaging.ImageAttributes();
            attrs.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(new[]
            {
                new[] { k, 0f, 0f, 0f, 0f },
                new[] { 0f, k, 0f, 0f, 0f },
                new[] { 0f, 0f, k, 0f, 0f },
                new[] { 0f, 0f, 0f, 1f, 0f },
                new[] { 0f, 0f, 0f, 0f, 1f },
            }));
            dg.DrawImage(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height),
                0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, attrs);
            dimmed.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        }
        else
        {
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        }
        return ms.ToArray();
    }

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

    /// <summary>
    /// Glossy radial fill: lighter highlight toward the upper-left (a fixed
    /// light source), darker toward the lower-right — the "3D plastic pop"
    /// on every code-drawn button, matching the reference art's shading.
    /// </summary>
    private static void FillGlossy(Graphics g, GraphicsPath shape, RectangleF bounds, Color baseColor)
    {
        var rect = bounds;
        rect.Inflate(bounds.Width * 0.15f, bounds.Height * 0.15f);
        Color light = Drawing.Lerp(baseColor, Color.White, 0.42f);
        Color dark = Drawing.Lerp(baseColor, Color.Black, 0.22f);
        using var brush = new LinearGradientBrush(rect, light, dark, 55f);
        g.FillPath(brush, shape);
    }

    /// <summary>Soft round highlight blob near the upper-left — the "glossy plastic" specular hit.</summary>
    private static void AddSpecularHighlight(Graphics g, float cx, float cy, float rx, float ry)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(cx - rx, cy - ry, rx * 2, ry * 2);
        using var brush = new PathGradientBrush(path)
        {
            CenterColor = Color.FromArgb(115, Color.White),
            SurroundColors = new[] { Color.FromArgb(0, Color.White) },
        };
        g.FillPath(brush, path);
    }

    private static void FillGlossyEllipse(Graphics g, Color baseColor, float cx, float cy, float r)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(cx - r, cy - r, r * 2, r * 2);
        FillGlossy(g, path, new RectangleF(cx - r, cy - r, r * 2, r * 2), baseColor);
        if (r > 24)
            AddSpecularHighlight(g, cx - r * 0.32f, cy - r * 0.38f, r * 0.42f, r * 0.30f);
    }

    private static void DrawLabel(Graphics g, string text, float emSize, FontStyle style,
        Color color, RectangleF rect)
    {
        using var font = new Font("Segoe UI", emSize, style);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, rect, Centered);
    }

    /// <summary>Draws a Segoe MDL2 Assets icon glyph (Windows' built-in icon font).</summary>
    private static void DrawGlyph(Graphics g, string glyph, float emSize, Color color, RectangleF rect)
    {
        using var font = new Font("Segoe MDL2 Assets", emSize);
        using var brush = new SolidBrush(color);
        g.DrawString(glyph, font, brush, rect, Centered);
    }

    private void ApplyDesignTransform(Graphics g)
    {
        float scale = Math.Min(Width / DesignW, Height / DesignH);
        g.TranslateTransform((Width - DesignW * scale) / 2f, (Height - DesignH * scale) / 2f);
        g.ScaleTransform(scale, scale);
    }

    /// <summary>High-quality downscale of the shell art, cached per control size.</summary>
    private void EnsureShellCache()
    {
        if (_shellCache != null && _shellCacheSize == Size)
            return;
        _shellCache?.Dispose();
        _shellCache = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
        _shellCacheSize = Size;

        using var g = Graphics.FromImage(_shellCache);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);
        ApplyDesignTransform(g);
        g.DrawImage(ShellImage.Value, 0, ShellOffsetY, DesignW, DesignH - ShellOffsetY);
    }

    protected override void OnPaint(PaintEventArgs e) => RenderFrame(e.Graphics);

    private void RenderFrame(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        if (TransparentBackground)
            g.Clear(Color.Transparent);
        else
            g.Clear(Parent?.BackColor ?? Theme.Background);

        EnsureShellCache();

        // Layer 1: fills that show through the shell's punched holes.
        // Everything is oversized — the shell covers the excess. Image-space
        // layers are shifted down to give the top strip breathing room.
        ApplyDesignTransform(g);
        g.TranslateTransform(0, ShellOffsetY);
        DrawUnderLayer(g);

        // Layer 2: the shell artwork (offset baked into the cache).
        g.ResetTransform();
        g.DrawImageUnscaled(_shellCache, 0, 0);

        // Layer 3: parts that physically sit on top of the shell.
        ApplyDesignTransform(g);
        g.TranslateTransform(0, ShellOffsetY);
        DrawStickCap(g, StickCenter, StickCapRadius, StickTravel, _lx, _ly, CapGray, grooves: true, label: null);
        DrawStickCap(g, CCenter, CCapRadius, CTravel, _rx, _ry, CCap, grooves: false, label: "C");

        // Top strip in un-shifted design space — skippable when the host page
        // draws its own live HTML trigger-bar row (the Blazor Overview tab).
        if (ShowTopStrip)
        {
            g.ResetTransform();
            ApplyDesignTransform(g);
            DrawTopRow(g);
        }

        g.ResetTransform();

        // Host pages draw their own banner/caption and get per-pixel dimming
        // in CaptureFramePng — the scrim and text here would double up.
        if (TransparentBackground)
            return;

        // Disconnection scrim: dims the whole composite.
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
                26, FontStyle.Regular, Theme.TextMuted,
                new RectangleF(0, DesignH - 64, DesignW, 56));
        }
    }

    // ── Layer 1: under-shell fills ───────────────────────────────────

    private void DrawUnderLayer(Graphics g)
    {
        // L/R trigger humps peeking above the shell's shoulders (sinking as the
        // analog triggers are pulled), with the ZL/Z buttons riding on top of
        // them like the real hardware's Z.
        DrawTriggerHump(g, new PointF(408, 118), rotationDeg: -17, _lt, GcButtons.L, "ZL", GcButtons.ZL);
        DrawTriggerHump(g, new PointF(1002, 118), rotationDeg: 17, _rt, GcButtons.R, "Z", GcButtons.Z);

        // Dark gate wells behind the stick and C-stick octagon holes.
        FillCircle(g, GateColor, StickCenter, 150);
        FillCircle(g, COctagon, CCenter, 112);

        // Face buttons — oversized circles; the holes give them their outline.
        // Glossy radial fill gives the same 3D "plastic pop" as the reference art.
        FillGlossyEllipse(g, Lit(AColor, GcButtons.A), ACenter.X, ACenter.Y, 95);
        DrawLabel(g, "A", 52, FontStyle.Bold, ALetter, CenteredRect(ACenter, 170));
        FillGlossyEllipse(g, Lit(BColor, GcButtons.B), BCenter.X, BCenter.Y, 55);
        DrawLabel(g, "B", 30, FontStyle.Bold, Color.White, CenteredRect(BCenter, 100));
        FillGlossyEllipse(g, Lit(StartColor, GcButtons.Start), StartCenter.X, StartCenter.Y, 45);

        // X / Y kidney fills (generous rotated pills behind their holes).
        FillGlossyRotatedPill(g, Lit(XyColor, GcButtons.X), XCenter, 100, 165, 15);
        DrawLabel(g, "X", 30, FontStyle.Bold, XyLetter, CenteredRect(XCenter, 90));
        FillGlossyRotatedPill(g, Lit(XyColor, GcButtons.Y), YCenter, 165, 100, -13);
        DrawLabel(g, "Y", 30, FontStyle.Bold, XyLetter, CenteredRect(YCenter, 90));

        // Capture / Home / Chat chips behind the three top holes,
        // with proper icon glyphs (camera, home, chat bubble).
        var chipGlyphs = new (GcButtons Button, string Glyph)[]
        {
            (GcButtons.Capture, ""), (GcButtons.Home, ""), (GcButtons.Chat, ""),
        };
        for (int i = 0; i < 3; i++)
        {
            var (button, glyph) = chipGlyphs[i];
            var chipRect = new RectangleF(ChipCenters[i].X - 50, ChipCenters[i].Y - 50, 100, 100);
            using (var chipBrush = new SolidBrush(Drawing.Lerp(BarColor, Theme.Accent, Glow(button) * 0.9f)))
                g.FillRectangle(chipBrush, chipRect);

            // Hardware-style markings: ● (capture), house (home), C (chat).
            Color mark = Glow(button) > 0.4f ? Theme.AccentText : Color.FromArgb(196, 192, 232);
            switch (i)
            {
                case 0:
                    FillCircle(g, mark, ChipCenters[i], 21);
                    break;
                case 1:
                    DrawGlyph(g, glyph, 34, mark, CenteredRect(ChipCenters[i], 100));
                    break;
                case 2:
                    DrawLabel(g, "C", 30, FontStyle.Bold, mark, CenteredRect(ChipCenters[i], 100));
                    break;
            }
        }

        DrawDpadFill(g);
    }

    /// <summary>
    /// Gray shoulder trigger visible above the shell edge (sinks with analog
    /// pull), with the purple ZL/Z button sitting squarely on top of it — both
    /// flat-colored and boldly outlined so they read clearly at a glance
    /// rather than blending into the shell.
    /// </summary>
    private void DrawTriggerHump(Graphics g, PointF center, float rotationDeg, float pull,
        GcButtons digital, string zLabel, GcButtons zButton)
    {
        float sink = pull * 16 + Glow(digital) * 8;
        var pos = new PointF(center.X, center.Y + sink);

        g.TranslateTransform(pos.X, pos.Y);
        g.RotateTransform(rotationDeg);

        // Trigger body — flat gray, no gradient, so it stays crisp and
        // unmistakably separate from the purple shell around it. Domed on top,
        // straight vertical sides below like the real trigger's flanks.
        var rect = new RectangleF(-130, -54, 260, 108);
        Color fill = Drawing.Lerp(Color.FromArgb(210, 210, 216), Color.FromArgb(150, 150, 158), pull);
        using var body = new GraphicsPath();
        body.AddArc(rect, 180, 180);
        body.AddLine(rect.Right, rect.Y + rect.Height / 2, rect.Right, rect.Bottom + 40);
        body.AddLine(rect.Right, rect.Bottom + 40, rect.Left, rect.Bottom + 40);
        body.AddLine(rect.Left, rect.Bottom + 40, rect.Left, rect.Y + rect.Height / 2);
        body.CloseFigure();
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, body);
        using (var highlight = new Pen(Color.FromArgb(130, Color.White), 5))
            g.DrawArc(highlight, rect.X + 20, rect.Y + 10, rect.Width - 40, rect.Height - 22, 200, 140);

        // ZL/Z sits in front of the trigger, low on its face — clipped to the
        // trigger silhouette so it can never poke past the dome's outline; the
        // shell in the layer above hides its lower half.
        float inner = rotationDeg < 0 ? 1f : -1f;
        float zSink = Glow(zButton) * 8;
        var zRect = new RectangleF(inner * 30 - 59, -26 + zSink, 118, 64);
        Color zFill = Drawing.Lerp(Color.FromArgb(112, 105, 176), Theme.Accent, Glow(zButton) * 0.85f);
        g.SetClip(body, CombineMode.Intersect);
        using (var zPath = Drawing.RoundedRect(zRect, 26))
        {
            using (var brush = new SolidBrush(zFill))
                g.FillPath(brush, zPath);
            using var zPen = new Pen(Outline, 4);
            g.DrawPath(zPen, zPath);
        }
        DrawLabel(g, zLabel, 16, FontStyle.Bold,
            Glow(zButton) > 0.4f ? Theme.AccentText : Color.FromArgb(232, 229, 250), zRect);
        g.ResetClip();

        // Trigger outline drawn last so the Z reads as tucked behind the rim.
        using (var pen = new Pen(Outline, 4))
            g.DrawPath(pen, body);

        g.RotateTransform(-rotationDeg);
        g.TranslateTransform(-pos.X, -pos.Y);
    }

    private Color Lit(Color color, GcButtons button)
        => Drawing.Lerp(color, Color.White, Glow(button) * 0.45f);

    private static RectangleF CenteredRect(PointF center, float size)
        => new(center.X - size / 2, center.Y - size / 2, size, size);

    private static void FillCircle(Graphics g, Color color, PointF center, float radius)
    {
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, center.X - radius, center.Y - radius, radius * 2, radius * 2);
    }

    private static void FillGlossyRotatedPill(Graphics g, Color color, PointF center,
        float width, float height, float rotationDeg)
    {
        g.TranslateTransform(center.X, center.Y);
        g.RotateTransform(rotationDeg);
        var rect = new RectangleF(-width / 2, -height / 2, width, height);
        using (var path = Drawing.RoundedRect(rect, Math.Min(width, height) / 2))
            FillGlossy(g, path, rect, color);
        AddSpecularHighlight(g, -width * 0.18f, -height * 0.28f, width * 0.28f, height * 0.22f);
        g.RotateTransform(-rotationDeg);
        g.TranslateTransform(-center.X, -center.Y);
    }

    private void DrawDpadFill(Graphics g)
    {
        var center = DpadCenter;
        const float armWidth = 74, halfSpan = 110;

        // Cross fill (oversized; the cross-shaped hole shapes it). Flat color —
        // gloss on a small plus-shape just reads as noise, not polish.
        using (var crossBrush = new SolidBrush(DpadCross))
        {
            g.FillRectangle(crossBrush, center.X - armWidth / 2, center.Y - halfSpan, armWidth, halfSpan * 2);
            g.FillRectangle(crossBrush, center.X - halfSpan, center.Y - armWidth / 2, halfSpan * 2, armWidth);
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
            float armCx = center.X + dx * 70;
            float armCy = center.Y + dy * 70;

            if (Glow(button) > 0.05f)
            {
                using var hlBrush = new SolidBrush(Color.FromArgb(
                    (int)(Glow(button) * 180), Theme.Accent));
                g.FillRectangle(hlBrush,
                    armCx - (dx == 0 ? armWidth / 2 : 40),
                    armCy - (dy == 0 ? armWidth / 2 : 40),
                    dx == 0 ? armWidth : 80,
                    dy == 0 ? armWidth : 80);
            }

            // Small triangle pointing outward.
            const float a = 16f;
            var tip = new PointF(armCx + dx * a, armCy + dy * a);
            var left = new PointF(armCx - dx * a + dy * a, armCy - dy * a + dx * a);
            var right = new PointF(armCx - dx * a - dy * a, armCy - dy * a - dx * a);
            using var arrowBrush = new SolidBrush(DpadArrow);
            g.FillPolygon(arrowBrush, new[] { tip, left, right });
        }
    }

    // ── Layer 3: over-shell parts ────────────────────────────────────

    private void DrawStickCap(Graphics g, PointF center, float capRadius, float travel,
        float dx, float dy, Color capColor, bool grooves, string? label)
    {
        // Screen Y grows down; stick Y grows up.
        var cap = new PointF(center.X + dx * travel, center.Y - dy * travel);

        using (var shadow = new SolidBrush(Color.FromArgb(90, Outline)))
            g.FillEllipse(shadow, cap.X - capRadius - 6, cap.Y - capRadius + 2,
                (capRadius + 6) * 2, (capRadius + 4) * 2);
        FillGlossyEllipse(g, capColor, cap.X, cap.Y, capRadius);
        using (var edge = new Pen(Outline, 4))
            g.DrawEllipse(edge, cap.X - capRadius, cap.Y - capRadius, capRadius * 2, capRadius * 2);

        using var groovePen = new Pen(Drawing.Lerp(capColor, Color.Black, 0.32f), 4);
        if (grooves)
        {
            foreach (float f in new[] { 0.78f, 0.56f, 0.34f })
                g.DrawEllipse(groovePen, cap.X - capRadius * f, cap.Y - capRadius * f,
                    capRadius * f * 2, capRadius * f * 2);
        }
        else
        {
            g.DrawEllipse(groovePen, cap.X - capRadius * 0.62f, cap.Y - capRadius * 0.62f,
                capRadius * 1.24f, capRadius * 1.24f);
        }

        if (label != null)
            DrawLabel(g, label, capRadius * 0.55f, FontStyle.Bold, CLetter,
                CenteredRect(cap, capRadius * 2));
    }

    // ── Top strip: GL | L bar | ZL | LEDs | Z | R bar | GR ───────────

    private void DrawTopRow(Graphics g)
    {
        DrawTriggerBar(g, new RectangleF(126, 14, 460, 52), "L", _lt, mirrored: false);
        DrawTriggerBar(g, new RectangleF(821, 14, 460, 52), "R", _rt, mirrored: true);
        DrawShoulderChip(g, new RectangleF(16, 14, 94, 52), "GL", GcButtons.GL);
        DrawShoulderChip(g, new RectangleF(1297, 14, 94, 52), "GR", GcButtons.GR);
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

        using (var tickPen = new Pen(TickYellow, 4))
        {
            g.DrawLine(tickPen, bounds.Left + bounds.Width * 0.16f, bounds.Top + 12,
                bounds.Left + bounds.Width * 0.16f, bounds.Bottom - 12);
            g.DrawLine(tickPen, bounds.Left + bounds.Width * 0.84f, bounds.Top + 12,
                bounds.Left + bounds.Width * 0.84f, bounds.Bottom - 12);
        }

        using var pen = new Pen(Outline, 3);
        g.DrawPath(pen, track);
        DrawLabel(g, label, 22, FontStyle.Bold, Color.White, bounds);
    }

    private void DrawShoulderChip(Graphics g, RectangleF bounds, string label, GcButtons button)
    {
        using var path = Drawing.RoundedRect(bounds, 16);
        using (var brush = new SolidBrush(Drawing.Lerp(BarColor, Theme.Accent, Glow(button))))
            g.FillPath(brush, path);
        using (var pen = new Pen(Outline, 3))
            g.DrawPath(pen, path);
        DrawLabel(g, label, 17, FontStyle.Bold,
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
            g.FillRectangle(brush, 648 + i * 32, 26, 22, 28);
        }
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
