using GCPad.Services;
using GCPad.UI.Controls;

namespace GCPad.UI;

/// <summary>
/// Two-step pairing wizard.
///
/// Step 1 (baseline, offered when the ignore list is empty): scan the room
/// while the controller stays asleep, then ignore everything found — the
/// neighborhood's earbuds and TVs never clutter a controller search again.
/// The list persists in config.json.
///
/// Step 2 (search): hold SYNC and pick the controller. Ignored devices are
/// hidden (toggleable), Nintendo devices sort first, and pairing a device
/// always removes it from the ignore list.
/// </summary>
public sealed class PairWizardForm : Form
{
    private enum WizardPhase { Baseline, Search }

    private readonly ControllerManager _manager;
    private readonly Label _instructions;
    private readonly ListView _deviceList;
    private readonly PillButton _pairButton;
    private readonly PillButton _ignoreAllButton;
    private readonly PillButton _skipButton;
    private readonly PillButton _rescanNoiseButton;
    private readonly CheckBox _showIgnoredCheck;
    private readonly Label _statusLabel;
    private readonly System.Windows.Forms.Timer _refreshTimer;

    private WizardPhase _phase;

    public ControllerSession? PairedSession { get; private set; }

    public PairWizardForm(ControllerManager manager)
    {
        _manager = manager;

        Text = "Pair New Controller";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(600, 470);
        MinimizeBox = false;
        MaximizeBox = false;

        _instructions = new Label
        {
            Dock = DockStyle.Top,
            Height = 96,
            Padding = new Padding(12, 8, 12, 0),
        };

        _deviceList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
        };
        _deviceList.Columns.Add("Device", 250);
        _deviceList.Columns.Add("Address", 150);
        _deviceList.Columns.Add("Signal", 65);
        _deviceList.Columns.Add("Nintendo", 70);
        _deviceList.SelectedIndexChanged += (_, _) => UpdateButtons();
        _deviceList.DoubleClick += async (_, _) => { if (_phase == WizardPhase.Search) await PairSelectedAsync(); };

        _statusLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 0, 0, 0),
        };

        var buttonPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 46,
            Padding = new Padding(8),
        };
        var cancelButton = new PillButton { Text = "Cancel", Width = 104, DialogResult = DialogResult.Cancel, IconGlyph = "" };
        _pairButton = new PillButton { Text = "Pair", Width = 106, Enabled = false, IsAccent = true, IconGlyph = "" };
        _pairButton.Click += async (_, _) => await PairSelectedAsync();
        _ignoreAllButton = new PillButton { Text = "Ignore All & Continue", Width = 200, IsAccent = true, IconGlyph = "" };
        _ignoreAllButton.Click += (_, _) => IgnoreAllAndContinue();
        _skipButton = new PillButton { Text = "Skip", Width = 86 };
        _skipButton.Click += (_, _) => SetPhase(WizardPhase.Search);
        _rescanNoiseButton = new PillButton { Text = "Re-filter noise", Width = 150, IconGlyph = "" };
        _rescanNoiseButton.Click += (_, _) => SetPhase(WizardPhase.Baseline);
        _showIgnoredCheck = new CheckBox { AutoSize = true, Padding = new Padding(0, 8, 12, 0) };
        _showIgnoredCheck.CheckedChanged += (_, _) => RefreshDevices();

        buttonPanel.Controls.Add(cancelButton);
        buttonPanel.Controls.Add(_pairButton);
        buttonPanel.Controls.Add(_ignoreAllButton);
        buttonPanel.Controls.Add(_skipButton);
        buttonPanel.Controls.Add(_rescanNoiseButton);
        buttonPanel.Controls.Add(_showIgnoredCheck);

        Controls.Add(_deviceList);
        Controls.Add(_instructions);
        Controls.Add(buttonPanel);
        Controls.Add(_statusLabel);
        CancelButton = cancelButton;

        Theme.Apply(this);
        _statusLabel.ForeColor = Theme.TextMuted;

        // First run: offer the noise filter. Later runs: straight to searching.
        SetPhase(_manager.IgnoredDeviceCount == 0 ? WizardPhase.Baseline : WizardPhase.Search);

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 750 };
        _refreshTimer.Tick += (_, _) => RefreshDevices();
        _refreshTimer.Start();
    }

    private void SetPhase(WizardPhase phase)
    {
        _phase = phase;
        bool baseline = phase == WizardPhase.Baseline;

        _instructions.Text = baseline
            ? "Step 1 of 2 — filter out Bluetooth noise (optional)\n\n" +
              "Leave the controller asleep. Everything advertising nearby will appear\n" +
              "below; click \"Ignore All & Continue\" and future searches will hide them.\n" +
              "Nintendo devices are never ignored."
            : "Step 2 of 2 — find your controller\n\n" +
              "1.  Hold the SYNC button on the controller's top edge (next to USB-C)\n" +
              "     until the player LEDs start sweeping.\n" +
              "2.  Select it below (Nintendo devices are bold, at the top) and click Pair.";

        _ignoreAllButton.Visible = baseline;
        _skipButton.Visible = baseline;
        _pairButton.Visible = !baseline;
        _rescanNoiseButton.Visible = !baseline;
        _showIgnoredCheck.Visible = !baseline;

        RefreshDevices();
    }

    private void RefreshDevices()
    {
        var knownAddresses = _manager.Sessions
            .Select(s => s.Profile.AddressValue())
            .ToHashSet();

        var devices = _manager.Scanner.Snapshot()
            .Where(d => !knownAddresses.Contains(d.Address))
            .ToList();

        if (_phase == WizardPhase.Search)
        {
            devices = devices
                .Where(d => (DateTime.UtcNow - d.LastSeen).TotalSeconds < 12)
                .Where(d => _showIgnoredCheck.Checked || !_manager.IsIgnored(d.Address))
                .ToList();
        }

        devices = devices
            .OrderBy(d => d.IsNintendo ? 0 : 1)
            .ThenByDescending(d => d.Rssi)
            .Take(40)
            .ToList();

        ulong? selected = _deviceList.SelectedItems.Count > 0
            ? (ulong)_deviceList.SelectedItems[0].Tag!
            : null;

        _deviceList.BeginUpdate();
        _deviceList.Items.Clear();
        foreach (var device in devices)
        {
            bool ignored = _manager.IsIgnored(device.Address);
            var item = new ListViewItem(string.IsNullOrEmpty(device.Name) ? "(no name)" : device.Name)
            {
                Tag = device.Address,
            };
            item.SubItems.Add(Models.ControllerProfile.FormatAddress(device.Address));
            item.SubItems.Add($"{device.Rssi} dBm");
            item.SubItems.Add(device.IsNintendo ? "✔" : "");
            if (device.IsNintendo)
                item.Font = new Font(_deviceList.Font, FontStyle.Bold);
            if (ignored)
                item.ForeColor = Theme.TextMuted;
            if (device.Address == selected)
                item.Selected = true;
            _deviceList.Items.Add(item);
        }
        _deviceList.EndUpdate();

        _showIgnoredCheck.Text = $"Show ignored ({_manager.IgnoredDeviceCount})";
        _statusLabel.Text = _phase == WizardPhase.Baseline
            ? devices.Count == 0
                ? "Listening for nearby devices…"
                : $"{devices.Count} nearby device(s) will be ignored."
            : devices.Count == 0
                ? "Scanning… hold SYNC on the controller."
                : $"Scanning… {devices.Count} device(s) in range.";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _pairButton.Enabled = _phase == WizardPhase.Search && _deviceList.SelectedItems.Count > 0;
        _ignoreAllButton.Enabled = _deviceList.Items.Count > 0;
    }

    private void IgnoreAllAndContinue()
    {
        var knownAddresses = _manager.Sessions
            .Select(s => s.Profile.AddressValue())
            .ToHashSet();

        // Everything seen so far except known controllers — and never Nintendo
        // devices, in case the controller is already awake.
        var toIgnore = _manager.Scanner.Snapshot()
            .Where(d => !knownAddresses.Contains(d.Address))
            .Where(d => !d.IsNintendo)
            .Select(d => d.Address)
            .ToList();

        _manager.IgnoreDevices(toIgnore);
        SetPhase(WizardPhase.Search);
    }

    private async Task PairSelectedAsync()
    {
        if (_deviceList.SelectedItems.Count == 0)
            return;
        ulong address = (ulong)_deviceList.SelectedItems[0].Tag!;
        var device = _manager.Scanner.Snapshot().FirstOrDefault(d => d.Address == address);
        if (device is null)
            return;

        _refreshTimer.Stop();
        _pairButton.Enabled = false;
        _deviceList.Enabled = false;
        _statusLabel.Text = $"Pairing with {device.Name}…";

        PairedSession = await _manager.PairNewAsync(device);

        if (PairedSession != null)
        {
            DialogResult = DialogResult.OK;
            Close();
        }
        else
        {
            _statusLabel.Text = "Pairing failed — make sure the LEDs are still sweeping, then try again.";
            _deviceList.Enabled = true;
            _refreshTimer.Start();
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refreshTimer.Dispose();
        base.OnFormClosed(e);
    }
}
