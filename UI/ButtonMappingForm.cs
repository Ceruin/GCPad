using GCPad.Protocol;
using GCPad.UI.Controls;

namespace GCPad.UI;

/// <summary>
/// Read-only reference showing how every GameCube input maps onto the virtual
/// Xbox 360 pad, grouped into cards the way Dolphin's controller configuration
/// screen groups "Buttons" / "Control Stick" / "Triggers" — translated to this
/// app's flat rounded-card style.
///
/// GCPad intentionally uses one fixed mapping (so Steam and every game see a
/// consistent, predictable Xbox 360 controller) rather than a per-user
/// remapper, so this dialog is informational, not editable.
/// </summary>
public sealed class ButtonMappingForm : Form
{
    // Hardware-accurate accent colors for the four face buttons + C stick;
    // everything else uses a neutral dot, matching the real controller's
    // own color-coding (only A/B/X/Y/C are colored on the hardware).
    private static readonly Color AColor = Color.FromArgb(78, 195, 205);
    private static readonly Color BColor = Color.FromArgb(223, 59, 65);
    private static readonly Color XyColor = Color.FromArgb(207, 207, 214);
    private static readonly Color CColor = Color.FromArgb(232, 223, 63);

    private const int CardWidth = 240;
    private const int CardContentWidth = CardWidth - 32; // minus SectionCard's left+right padding

    public ButtonMappingForm()
    {
        Text = "Button Mapping";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(824, 560);
        MinimizeBox = false;
        MaximizeBox = false;

        var header = new Label
        {
            Text = "How GCPad maps the controller to Xbox 360 input",
            Dock = DockStyle.Top,
            Height = 42,
            Padding = new Padding(20, 16, 20, 0),
            Font = new Font("Segoe UI Semibold", 12f, FontStyle.Bold),
        };
        var subheader = new Label
        {
            Text = "This mapping is fixed, so Steam and every game always see the same Xbox 360 layout.\n" +
                   "Per-button remapping isn't available yet.",
            Dock = DockStyle.Top,
            Height = 44,
            Padding = new Padding(20, 4, 20, 0),
            UseMnemonic = false,
        };

        // FlowLayoutPanel only wraps once it has a bounded width — AutoSize
        // can't supply that (it would need the wrapped result to know its own
        // width first) — so it's given a fixed width sized for 3 cards per
        // row, with height set generously and AutoScroll as the safety net.
        const int cardsPerRow = 3;
        var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(16, 8, 16, 16) };
        var flow = new FlowLayoutPanel
        {
            Location = new Point(0, 0),
            Size = new Size(cardsPerRow * (CardWidth + 12), 440),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
        };

        flow.Controls.Add(BuildCard("Face Buttons", 240, card =>
        {
            AddRow(card, AColor, "A", "A");
            AddRow(card, BColor, "B", "B");
            AddRow(card, XyColor, "X", "X");
            AddRow(card, XyColor, "Y", "Y");
        }));

        flow.Controls.Add(BuildCard("Control Stick", 240, card =>
        {
            AddRow(card, Theme.TextMuted, "Control Stick", "Left Stick");
        }));

        flow.Controls.Add(BuildCard("C Stick", 240, card =>
        {
            AddRow(card, CColor, "C Stick", "Right Stick");
        }));

        flow.Controls.Add(BuildCard("D-Pad", 240, card =>
        {
            AddRow(card, Theme.TextMuted, "Up", "D-Pad Up");
            AddRow(card, Theme.TextMuted, "Down", "D-Pad Down");
            AddRow(card, Theme.TextMuted, "Left", "D-Pad Left");
            AddRow(card, Theme.TextMuted, "Right", "D-Pad Right");
        }));

        flow.Controls.Add(BuildCard("Triggers & Shoulders", 240, card =>
        {
            AddRow(card, Theme.TextMuted, "L (analog)", "Left Trigger");
            AddRow(card, Theme.TextMuted, "R (analog)", "Right Trigger");
            AddRow(card, Theme.TextMuted, "ZL", "Left Bumper");
            AddRow(card, Theme.TextMuted, "Z", "Right Bumper");
            AddRow(card, Theme.TextMuted, "GL / GR", "Unmapped");
        }));

        flow.Controls.Add(BuildCard("System", 240, card =>
        {
            AddRow(card, Theme.TextMuted, "Start", "Start");
            AddRow(card, Theme.TextMuted, "Home", "Left Stick Click");
            AddRow(card, Theme.TextMuted, "Capture", "Back");
            AddRow(card, Theme.TextMuted, "Chat", "Right Stick Click");
        }));

        scroller.Controls.Add(flow);

        var buttonPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 60,
            Padding = new Padding(16, 13, 16, 13),
        };
        var closeButton = new PillButton { Text = "Close", Width = 108, IsAccent = true, DialogResult = DialogResult.OK };
        buttonPanel.Controls.Add(closeButton);

        Controls.Add(scroller);
        Controls.Add(buttonPanel);
        Controls.Add(subheader);
        Controls.Add(header);
        AcceptButton = closeButton;
        CancelButton = closeButton;

        Theme.Apply(this);
        subheader.ForeColor = Theme.TextMuted;
    }

    // Panel.AutoSize can't take width from a Dock=Top child (the child fills
    // whatever width the parent already has, so it reports ~0 back) — cards
    // use a fixed width and a height computed from the row count instead.
    private const int RowHeight = 28;

    private static SectionCard BuildCard(string title, int width, Action<FlowLayoutPanel> addRows)
    {
        var rows = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
        };
        addRows(rows);

        var card = new SectionCard
        {
            Header = title,
            Width = width,
            Height = 56 + rows.Controls.Count * RowHeight,
            Margin = new Padding(0, 0, 12, 12),
        };
        card.Controls.Add(rows);
        return card;
    }

    // Explicit font (not inherited) so PreferredWidth — used to right-align
    // target below — matches what actually renders. Theme.Apply sets the
    // form's font AFTER these are built; relying on inheritance would measure
    // against the stale default font and clip the text at the right edge.
    private static readonly Font RowFont = new("Segoe UI", 9.75f);

    private static void AddRow(FlowLayoutPanel rows, Color dotColor, string gcLabel, string targetLabel)
    {
        var row = new Panel { Size = new Size(CardContentWidth, 26), Margin = new Padding(0, 0, 0, 2) };
        var dot = new Label { Text = "●", AutoSize = true, Location = new Point(0, 4), ForeColor = dotColor, Font = new Font("Segoe UI", 9f) };
        var name = new Label { Text = gcLabel, AutoSize = true, Location = new Point(16, 3), ForeColor = Theme.Text, Font = RowFont };
        var target = new Label
        {
            Text = targetLabel,
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Theme.TextMuted,
            Font = RowFont,
        };
        target.Location = new Point(CardContentWidth - target.PreferredWidth, 3);
        row.Controls.Add(dot);
        row.Controls.Add(name);
        row.Controls.Add(target);
        rows.Controls.Add(row);
    }
}
