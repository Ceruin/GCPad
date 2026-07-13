using System.ComponentModel;

namespace GCPad.UI.Controls;

/// <summary>
/// Rounded "pill" button with an animated hover/press transition — the modern
/// counterpart of the stock flat Button. Set <see cref="IsAccent"/> for the
/// primary action (Windows accent color).
/// </summary>
public sealed class PillButton : Button
{
    private readonly System.Windows.Forms.Timer _animTimer;
    private float _hoverT;   // 0 = rest, 1 = hovered
    private bool _hovered;
    private bool _pressed;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsAccent { get; set; }

    /// <summary>Optional Segoe MDL2 Assets glyph drawn before the text (e.g. "").</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? IconGlyph { get; set; }

    public PillButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        Height = 34;

        _animTimer = new System.Windows.Forms.Timer { Interval = 15 };
        _animTimer.Tick += (_, _) =>
        {
            float target = _hovered ? 1f : 0f;
            _hoverT = Drawing.Lerp(_hoverT, target, 0.35f);
            if (Math.Abs(_hoverT - target) < 0.02f)
            {
                _hoverT = target;
                _animTimer.Stop();
            }
            Invalidate();
        };
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        _animTimer.Start();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        _animTimer.Start();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _pressed = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Background);

        Color rest = IsAccent ? Theme.Accent : Theme.Card;
        Color hover = IsAccent ? Drawing.Lerp(Theme.Accent, Color.White, 0.18f) : Theme.Hover;
        Color fill = Drawing.Lerp(rest, hover, _hoverT);
        if (_pressed)
            fill = Drawing.Lerp(fill, Color.Black, 0.15f);
        Color text = IsAccent ? Theme.AccentText : Theme.Text;
        if (!Enabled)
        {
            fill = Drawing.Lerp(Theme.Card, Theme.Background, 0.4f);
            text = Theme.TextMuted;
        }

        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Drawing.RoundedRect(rect, (Height - 1) / 2f);
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);
        if (!IsAccent)
        {
            using var pen = new Pen(Theme.Border);
            g.DrawPath(pen, path);
        }

        if (string.IsNullOrEmpty(IconGlyph))
        {
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix);
        }
        else
        {
            // Icon + text centered together as one group.
            using var iconFont = new Font("Segoe MDL2 Assets", Font.Size);
            var iconSize = TextRenderer.MeasureText(g, IconGlyph, iconFont, Size,
                TextFormatFlags.NoPadding);
            var textSize = TextRenderer.MeasureText(g, Text, Font, Size,
                TextFormatFlags.NoPadding);
            const int gap = 6;
            int groupWidth = iconSize.Width + (textSize.Width > 0 ? gap + textSize.Width : 0);
            int x = (Width - groupWidth) / 2;

            TextRenderer.DrawText(g, IconGlyph, iconFont,
                new Rectangle(x, 0, iconSize.Width, Height), text,
                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
            if (textSize.Width > 0)
                TextRenderer.DrawText(g, Text, Font,
                    new Rectangle(x + iconSize.Width + gap, 0, textSize.Width, Height), text,
                    TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _animTimer.Dispose();
        base.Dispose(disposing);
    }
}
