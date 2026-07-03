using Windows.UI.ViewManagement;

namespace GCPad.UI;

/// <summary>
/// Centralized palette that follows the Windows light/dark theme and accent color.
/// WinForms' built-in dark mode (Application.SetColorMode) handles the title bar and
/// native control chrome; this supplies matching colors for everything we draw or
/// style ourselves. Initialize once at startup, after SetColorMode.
/// </summary>
public static class Theme
{
    public static bool IsDark { get; private set; }

    public static Color Background { get; private set; }
    public static Color Surface { get; private set; }
    public static Color Card { get; private set; }
    public static Color Text { get; private set; }
    public static Color TextMuted { get; private set; }
    public static Color Border { get; private set; }
    public static Color Hover { get; private set; }
    public static Color Accent { get; private set; }
    public static Color AccentText { get; private set; }
    public static Color Success { get; private set; }
    public static Color Warning { get; private set; }
    public static Color Danger { get; private set; }

    /// <summary>Marker for Control.Tag: style this button in the accent color.</summary>
    public const string AccentTag = "accent";

    public static void Initialize()
    {
#pragma warning disable WFO5001 // SetColorMode/IsDarkModeEnabled are experimental in .NET 10
        IsDark = Application.IsDarkModeEnabled;
#pragma warning restore WFO5001

        try
        {
            var accent = new UISettings().GetColorValue(UIColorType.Accent);
            Accent = Color.FromArgb(accent.A, accent.R, accent.G, accent.B);
        }
        catch (Exception)
        {
            Accent = Color.FromArgb(0, 120, 212); // Windows default blue
        }
        AccentText = Accent.GetBrightness() > 0.55 ? Color.Black : Color.White;

        if (IsDark)
        {
            Background = Color.FromArgb(32, 32, 32);
            Surface = Color.FromArgb(39, 39, 39);
            Card = Color.FromArgb(50, 50, 50);
            Text = Color.FromArgb(240, 240, 240);
            TextMuted = Color.FromArgb(160, 160, 160);
            Border = Color.FromArgb(64, 64, 64);
            Hover = Color.FromArgb(60, 60, 60);
            Success = Color.FromArgb(108, 203, 95);
            Warning = Color.FromArgb(252, 185, 0);
            Danger = Color.FromArgb(255, 138, 128);
        }
        else
        {
            Background = Color.FromArgb(243, 243, 243);
            Surface = Color.White;
            Card = Color.FromArgb(251, 251, 251);
            Text = Color.FromArgb(27, 27, 27);
            TextMuted = Color.FromArgb(96, 96, 96);
            Border = Color.FromArgb(217, 217, 217);
            Hover = Color.FromArgb(234, 234, 234);
            Success = Color.ForestGreen;
            Warning = Color.DarkOrange;
            Danger = Color.Firebrick;
        }
    }

    /// <summary>Applies the palette to a form and every control under it.</summary>
    public static void Apply(Form form)
    {
        form.BackColor = Background;
        form.ForeColor = Text;
        form.Font = new Font("Segoe UI", 9.75f);
        ApplyRecursive(form);
    }

    private static void ApplyRecursive(Control control)
    {
        switch (control)
        {
            case Controls.PillButton or ControllerVisual or Controls.ControllerCard:
                break; // self-theming custom-drawn controls

            case Button button:
                bool isAccent = Equals(button.Tag, AccentTag);
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = isAccent ? Accent : Card;
                button.ForeColor = isAccent ? AccentText : Text;
                button.FlatAppearance.BorderColor = isAccent ? Accent : Border;
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.MouseOverBackColor = isAccent
                    ? ControlPaint.Light(Accent, 0.15f)
                    : Hover;
                break;

            case ListView listView:
                listView.BackColor = Surface;
                listView.ForeColor = Text;
                listView.BorderStyle = BorderStyle.FixedSingle;
                break;

            case TextBox or NumericUpDown:
                control.BackColor = Surface;
                control.ForeColor = Text;
                break;

            case Label or CheckBox:
                control.ForeColor = control.ForeColor == SystemColors.ControlText
                    ? Text
                    : control.ForeColor; // keep intentional colors (warnings, status)
                break;
        }

        foreach (Control child in control.Controls)
            ApplyRecursive(child);
    }
}
