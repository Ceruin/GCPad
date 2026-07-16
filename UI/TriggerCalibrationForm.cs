using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// Five-step trigger wizard (base → left bump → left full → right bump → right full).
/// Peaks are captured between steps so press-and-release works; results persist
/// to the controller's profile on completion.
/// </summary>
public sealed class TriggerCalibrationForm : Form
{
    private static readonly string[] StepText =
    {
        "", // step 0 unused
        "Step 1 of 5:  Release BOTH triggers completely, then click Continue.",
        "Step 2 of 5:  Squeeze the LEFT trigger up to the spring bump (don't click past it),\nrelease, then click Continue.",
        "Step 3 of 5:  Press the LEFT trigger ALL the way down past the click,\nrelease, then click Continue.",
        "Step 4 of 5:  Squeeze the RIGHT trigger up to the spring bump (don't click past it),\nrelease, then click Continue.",
        "Step 5 of 5:  Press the RIGHT trigger ALL the way down past the click,\nrelease, then click Finish.",
    };

    private readonly ControllerSession _session;
    private readonly Label _stepLabel;
    private readonly Label _liveLabel;
    private readonly Label _warningLabel;
    private readonly Button _continueButton;
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private bool _finished;

    public TriggerCalibrationForm(ControllerSession session)
    {
        _session = session;

        Text = $"Calibrate Triggers — {session.Profile.Nickname}";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(520, 240);
        MinimizeBox = false;
        MaximizeBox = false;

        _stepLabel = new Label
        {
            Dock = DockStyle.Top,
            Height = 60,
            Padding = new Padding(12, 10, 12, 0),
            Font = new Font(Font, FontStyle.Bold),
        };
        _liveLabel = new Label
        {
            Dock = DockStyle.Top,
            Height = 30,
            Padding = new Padding(12, 4, 12, 0),
        };
        _warningLabel = new Label
        {
            Dock = DockStyle.Top,
            Height = 46,
            Padding = new Padding(12, 4, 12, 0),
            ForeColor = Theme.Danger,
        };

        var buttonPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 60,
            Padding = new Padding(16, 13, 16, 13),
        };
        _continueButton = new Controls.PillButton { Text = "Continue", Width = 126, IsAccent = true, IconGlyph = "" };
        _continueButton.Click += (_, _) => Advance();
        var cancelButton = new Controls.PillButton { Text = "Cancel", Width = 108, Margin = new Padding(10, 0, 0, 0), DialogResult = DialogResult.Cancel, IconGlyph = "" };
        buttonPanel.Controls.Add(_continueButton);
        buttonPanel.Controls.Add(cancelButton);

        Controls.Add(_warningLabel);
        Controls.Add(_liveLabel);
        Controls.Add(_stepLabel);
        Controls.Add(buttonPanel);
        CancelButton = cancelButton;

        Theme.Apply(this);
        _liveLabel.ForeColor = Theme.TextMuted;

        _session.StartTriggerWizard();
        UpdateStep();

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 50 };
        _refreshTimer.Tick += (_, _) => _liveLabel.Text =
            $"Live raw values —  LT: {_session.LastState.LeftTrigger}   RT: {_session.LastState.RightTrigger}" +
            $"   (peaks this step:  LT {_session.TriggerPeakLeft}  RT {_session.TriggerPeakRight})";
        _refreshTimer.Start();
    }

    private void Advance()
    {
        string? warning = _session.AdvanceTriggerWizard();
        if (warning != null)
        {
            _warningLabel.Text = warning;
            return;
        }
        _warningLabel.Text = "";

        if (_session.TriggerWizardStep == 0)
        {
            _finished = true;
            DialogResult = DialogResult.OK;
            Close();
            return;
        }
        UpdateStep();
    }

    private void UpdateStep()
    {
        int step = Math.Clamp(_session.TriggerWizardStep, 1, StepText.Length - 1);
        _stepLabel.Text = StepText[step];
        _continueButton.Text = step == 5 ? "Finish" : "Continue";
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refreshTimer.Dispose();
        if (!_finished)
            _session.CancelCalibration();
        base.OnFormClosed(e);
    }
}
