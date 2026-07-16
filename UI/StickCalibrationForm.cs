using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// Stick calibration: capture starts when the dialog opens; the user sweeps both
/// sticks to their edges a few times and finishes. Results persist to the
/// controller's profile immediately — never redone unless the user wants to.
/// </summary>
public sealed class StickCalibrationForm : Form
{
    private readonly ControllerSession _session;
    private readonly PreviewPanel _preview;
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private bool _finished;

    public StickCalibrationForm(ControllerSession session)
    {
        _session = session;

        Text = $"Calibrate Sticks — {session.Profile.Nickname}";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(640, 500);
        MinimizeBox = false;
        MaximizeBox = false;

        var instructions = new Label
        {
            Text = "Slowly rotate BOTH sticks around their full outer edge 3–4 times.\n" +
                   "The purple shape shows your coverage — sweep until it fills the dashed octagon,\n" +
                   "then let the sticks snap back to center and click Save.",
            Dock = DockStyle.Top,
            Height = 66,
            Padding = new Padding(10, 8, 10, 0),
            UseMnemonic = false,
        };

        _preview = new PreviewPanel { Dock = DockStyle.Fill };

        var buttonPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 60,
            Padding = new Padding(16, 13, 16, 13),
        };
        var saveButton = new Controls.PillButton { Text = "Save Calibration", Width = 168, IsAccent = true, IconGlyph = "" };
        saveButton.Click += (_, _) =>
        {
            _session.FinishStickCalibration();
            _finished = true;
            DialogResult = DialogResult.OK;
            Close();
        };
        var cancelButton = new Controls.PillButton { Text = "Cancel", Width = 108, Margin = new Padding(10, 0, 0, 0), DialogResult = DialogResult.Cancel, IconGlyph = "" };
        buttonPanel.Controls.Add(saveButton);
        buttonPanel.Controls.Add(cancelButton);

        Controls.Add(_preview);
        Controls.Add(instructions);
        Controls.Add(buttonPanel);
        CancelButton = cancelButton;

        Theme.Apply(this);

        _session.StartStickCalibration();

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 33 };
        _refreshTimer.Tick += (_, _) => _preview.RefreshFrom(_session);
        _refreshTimer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refreshTimer.Dispose();
        if (!_finished)
            _session.CancelCalibration();
        base.OnFormClosed(e);
    }
}
