using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// New-controller pairing wizard. The scanner already runs continuously; this
/// dialog just surfaces live results (Nintendo devices first) and pairs the
/// selected one. Pairing is one-time — afterwards the controller reconnects
/// automatically whenever it wakes.
/// </summary>
public sealed class PairWizardForm : Form
{
    private readonly ControllerManager _manager;
    private readonly ListView _deviceList;
    private readonly Button _pairButton;
    private readonly Label _statusLabel;
    private readonly System.Windows.Forms.Timer _refreshTimer;

    public ControllerSession? PairedSession { get; private set; }

    public PairWizardForm(ControllerManager manager)
    {
        _manager = manager;

        Text = "Pair New Controller";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(560, 420);
        MinimizeBox = false;
        MaximizeBox = false;

        var instructions = new Label
        {
            Text = "1.  Hold the SYNC button on the controller's top edge (next to USB-C)\n" +
                   "     until the player LEDs start sweeping.\n" +
                   "2.  Wait for it to appear below — Nintendo devices are listed first.\n" +
                   "3.  Select it and click Pair.",
            Dock = DockStyle.Top,
            Height = 84,
            Padding = new Padding(10, 8, 10, 0),
        };

        _deviceList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
        };
        _deviceList.Columns.Add("Device", 240);
        _deviceList.Columns.Add("Address", 150);
        _deviceList.Columns.Add("Signal", 60);
        _deviceList.Columns.Add("Nintendo", 70);
        _deviceList.SelectedIndexChanged += (_, _) => UpdateButtons();
        _deviceList.DoubleClick += async (_, _) => await PairSelectedAsync();

        _statusLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 0, 0),
            Text = "Scanning…",
        };

        var buttonPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 42,
            Padding = new Padding(6),
        };
        _pairButton = new Controls.PillButton { Text = "Pair", Width = 110, Enabled = false, IsAccent = true, IconGlyph = "" };
        _pairButton.Click += async (_, _) => await PairSelectedAsync();
        var cancelButton = new Controls.PillButton { Text = "Cancel", Width = 108, DialogResult = DialogResult.Cancel, IconGlyph = "" };
        buttonPanel.Controls.Add(_pairButton);
        buttonPanel.Controls.Add(cancelButton);

        Controls.Add(_deviceList);
        Controls.Add(instructions);
        Controls.Add(buttonPanel);
        Controls.Add(_statusLabel);
        CancelButton = cancelButton;

        Theme.Apply(this);
        _statusLabel.ForeColor = Theme.TextMuted;

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 750 };
        _refreshTimer.Tick += (_, _) => RefreshDevices();
        _refreshTimer.Start();
    }

    private void RefreshDevices()
    {
        var knownAddresses = _manager.Sessions
            .Select(s => s.Profile.AddressValue())
            .ToHashSet();

        var devices = _manager.Scanner.Snapshot()
            .Where(d => !knownAddresses.Contains(d.Address))
            .Where(d => (DateTime.UtcNow - d.LastSeen).TotalSeconds < 12)
            .OrderBy(d => d.IsNintendo ? 0 : 1)
            .ThenByDescending(d => d.Rssi)
            .Take(30)
            .ToList();

        ulong? selected = _deviceList.SelectedItems.Count > 0
            ? (ulong)_deviceList.SelectedItems[0].Tag!
            : null;

        _deviceList.BeginUpdate();
        _deviceList.Items.Clear();
        foreach (var device in devices)
        {
            var item = new ListViewItem(string.IsNullOrEmpty(device.Name) ? "(no name)" : device.Name)
            {
                Tag = device.Address,
            };
            item.SubItems.Add(Models.ControllerProfile.FormatAddress(device.Address));
            item.SubItems.Add($"{device.Rssi} dBm");
            item.SubItems.Add(device.IsNintendo ? "✔" : "");
            if (device.IsNintendo)
                item.Font = new Font(_deviceList.Font, FontStyle.Bold);
            if (device.Address == selected)
                item.Selected = true;
            _deviceList.Items.Add(item);
        }
        _deviceList.EndUpdate();

        _statusLabel.Text = devices.Count == 0
            ? "Scanning… hold SYNC on the controller."
            : $"Scanning… {devices.Count} device(s) in range.";
        UpdateButtons();
    }

    private void UpdateButtons()
        => _pairButton.Enabled = _deviceList.SelectedItems.Count > 0;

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
