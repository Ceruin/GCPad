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
    private readonly ControllerSession? _existingSession;
    private readonly Label _instructions;
    private readonly ListView _deviceList;
    private readonly PillButton _pairButton;
    private readonly PillButton _ignoreAllButton;
    private readonly PillButton _skipButton;
    private readonly PillButton _rescanNoiseButton;
    private readonly PillButton _clearIgnoredButton;
    private readonly CheckBox _showIgnoredCheck;
    private readonly Label _statusLabel;
    private readonly Panel _pairingPanel;
    private readonly Label _pairingTitle;
    private readonly System.Windows.Forms.Timer _refreshTimer;

    private WizardPhase _phase;

    public ControllerSession? PairedSession { get; private set; }

    public PairWizardForm(ControllerManager manager, ControllerSession? existingSession = null)
    {
        _manager = manager;
        _existingSession = existingSession;

        Text = existingSession == null ? "Pair New Controller" : "Reconnect Saved Controller";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(600, 470);
        MinimizeBox = false;
        MaximizeBox = false;

        _instructions = new Label
        {
            Dock = DockStyle.Top,
            Height = 84,
            Padding = new Padding(12, 8, 12, 0),
            UseMnemonic = false,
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
        // Device column absorbs the leftover width so no blank column shows on the right.
        _deviceList.Resize += (_, _) =>
            _deviceList.Columns[0].Width = Math.Max(150, _deviceList.ClientSize.Width - 285);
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
            Height = 60,
            Padding = new Padding(16, 13, 16, 13),
        };
        var cancelButton = new PillButton { Text = "Cancel", Width = 104, Margin = new Padding(10, 0, 0, 0), DialogResult = DialogResult.Cancel, IconGlyph = "" };
        _pairButton = new PillButton
        {
            Text = existingSession == null ? "Pair" : "Reconnect",
            Width = 106,
            Enabled = false,
            IsAccent = true,
        };
        _pairButton.Click += async (_, _) => await PairSelectedAsync();
        _ignoreAllButton = new PillButton { Text = "Ignore All", Width = 140, IsAccent = true, IconGlyph = "" };
        _ignoreAllButton.Click += (_, _) => IgnoreAllAndContinue();
        _skipButton = new PillButton { Text = "Skip", Width = 86 };
        _skipButton.Click += (_, _) => SetPhase(WizardPhase.Search);
        _rescanNoiseButton = new PillButton { Text = "Re-filter noise", Width = 150, IconGlyph = "" };
        _rescanNoiseButton.Click += (_, _) => SetPhase(WizardPhase.Baseline);
        _clearIgnoredButton = new PillButton { Text = "Clear Ignored", Width = 140, IconGlyph = "" };
        _clearIgnoredButton.Click += (_, _) =>
        {
            _manager.ClearIgnoredDevices();
            RefreshDevices();
        };
        _showIgnoredCheck = new CheckBox { AutoSize = true, Padding = new Padding(0, 8, 12, 0) };
        _showIgnoredCheck.CheckedChanged += (_, _) => RefreshDevices();

        buttonPanel.Controls.Add(cancelButton);
        buttonPanel.Controls.Add(_pairButton);
        buttonPanel.Controls.Add(_ignoreAllButton);
        buttonPanel.Controls.Add(_skipButton);
        buttonPanel.Controls.Add(_rescanNoiseButton);
        buttonPanel.Controls.Add(_clearIgnoredButton);
        buttonPanel.Controls.Add(_showIgnoredCheck);

        // Right-click any device to ignore / unignore it individually.
        var contextMenu = new ContextMenuStrip();
        contextMenu.Opening += (_, e) =>
        {
            contextMenu.Items.Clear();
            if (_deviceList.SelectedItems.Count == 0)
            {
                e.Cancel = true;
                return;
            }
            ulong address = (ulong)_deviceList.SelectedItems[0].Tag!;
            if (_manager.IsIgnored(address))
                contextMenu.Items.Add("Unignore this device", null,
                    (_, _) => { _manager.UnignoreDevice(address); RefreshDevices(); });
            else
                contextMenu.Items.Add("Ignore this device", null,
                    (_, _) => { _manager.IgnoreDevices(new[] { address }); RefreshDevices(); });
        };
        _deviceList.ContextMenuStrip = contextMenu;

        // Pairing-in-progress screen (replaces the device list while connecting;
        // disabling the ListView instead would repaint it system-white in dark mode).
        _pairingPanel = new Panel { Dock = DockStyle.Fill, Visible = false };
        var pairingLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
        };
        pairingLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 38)); // top spacer
        pairingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));    // spinner
        pairingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));    // title
        pairingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));    // hint
        pairingLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 62)); // bottom spacer
        var spinner = new Spinner { Size = new Size(56, 56), Anchor = AnchorStyles.None, Margin = new Padding(0, 0, 0, 14) };
        _pairingTitle = new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Font = new Font("Segoe UI Semibold", 12.5f, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 6),
        };
        var pairingHint = new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Text = "Keep holding SYNC until the player LEDs stop sweeping…",
        };
        pairingLayout.Controls.Add(spinner, 0, 1);
        pairingLayout.Controls.Add(_pairingTitle, 0, 2);
        pairingLayout.Controls.Add(pairingHint, 0, 3);
        _pairingPanel.Controls.Add(pairingLayout);

        Controls.Add(_pairingPanel);
        Controls.Add(_deviceList);
        Controls.Add(_instructions);
        Controls.Add(buttonPanel);
        Controls.Add(_statusLabel);
        CancelButton = cancelButton;

        Theme.Apply(this);
        _statusLabel.ForeColor = Theme.TextMuted;

        // Rebinding skips the noise filter and shows devices hidden by earlier scans.
        _showIgnoredCheck.Checked = existingSession != null;
        SetPhase(existingSession != null || _manager.IgnoredDeviceCount > 0
            ? WizardPhase.Search
            : WizardPhase.Baseline);

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 750 };
        _refreshTimer.Tick += (_, _) => RefreshDevices();
        _refreshTimer.Start();
    }

    private void SetPhase(WizardPhase phase)
    {
        _phase = phase;
        bool baseline = phase == WizardPhase.Baseline;

        _instructions.Text = baseline
            ? "Step 1 of 2 — hide Bluetooth noise (optional)\n\n" +
              "Leave the controller asleep, then click Ignore All.\n" +
              "Future searches will hide everything listed below."
            : _existingSession != null
                ? "Hold SYNC until the LEDs sweep, then select the controller\n" +
                  "to reconnect it to the saved profile and calibration."
                : "Step 2 of 2 — find your controller\n\n" +
                  "Hold SYNC (next to USB-C) until the LEDs sweep,\n" +
                  "then select the controller and click Pair.";

        _ignoreAllButton.Visible = baseline;
        _skipButton.Visible = baseline;
        _pairButton.Visible = !baseline;
        _rescanNoiseButton.Visible = !baseline;
        _clearIgnoredButton.Visible = !baseline;
        _showIgnoredCheck.Visible = !baseline;

        RefreshDevices();
    }

    private void RefreshDevices()
    {
        _manager.Scanner.Start();
        List<DiscoveredDevice> devices = _manager.Scanner.Snapshot();
        if (_existingSession != null)
        {
            HashSet<ulong> otherKnownAddresses = _manager.Sessions
                .Where(session => session != _existingSession)
                .Select(session => session.Profile.AddressValue())
                .ToHashSet();
            devices = devices.Where(device => !otherKnownAddresses.Contains(device.Address)).ToList();
        }

        bool showingIgnoredFallback = false;
        if (_phase == WizardPhase.Search)
        {
            List<DiscoveredDevice> recentDevices = devices
                .Where(d => (DateTime.UtcNow - d.LastSeen).TotalSeconds < 12)
                .ToList();
            devices = _showIgnoredCheck.Checked
                ? recentDevices
                : recentDevices.Where(device => !_manager.IsIgnored(device.Address)).ToList();
            if (devices.Count == 0 && recentDevices.Count > 0)
            {
                devices = recentDevices;
                showingIgnoredFallback = true;
            }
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
        _clearIgnoredButton.Enabled = _manager.IgnoredDeviceCount > 0;
        _statusLabel.Text = _phase == WizardPhase.Baseline
            ? devices.Count == 0
                ? "Listening for nearby devices…"
                : $"{devices.Count} nearby device(s) will be ignored."
            : showingIgnoredFallback
                ? "No new devices found; showing previously ignored devices."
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
        SetPairingInProgress(true, device.Name);

        try
        {
            PairedSession = await _manager.PairNewAsync(device, _existingSession);
        }
        catch (Exception)
        {
            PairedSession = null;
        }

        if (PairedSession != null)
        {
            DialogResult = DialogResult.OK;
            Close();
        }
        else
        {
            SetPairingInProgress(false, null);
            _statusLabel.Text = "Pairing failed — keep holding SYNC until the LEDs sweep, then try again.";
            _refreshTimer.Start();
        }
    }

    /// <summary>Swaps the device list for the spinner screen while connecting.</summary>
    private void SetPairingInProgress(bool pairing, string? deviceName)
    {
        if (pairing)
        {
            string name = string.IsNullOrEmpty(deviceName) ? "controller" : deviceName!;
            _pairingTitle.Text = $"Pairing with {name}…";
            _statusLabel.Text = "";
        }
        _deviceList.Visible = !pairing;
        _pairingPanel.Visible = pairing;
        _pairButton.Enabled = !pairing && _deviceList.SelectedItems.Count > 0;
        _rescanNoiseButton.Enabled = !pairing;
        _clearIgnoredButton.Enabled = !pairing && _manager.IgnoredDeviceCount > 0;
        _showIgnoredCheck.Enabled = !pairing;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refreshTimer.Dispose();
        base.OnFormClosed(e);
    }

    /// <summary>Rotating accent-colored arc — the pairing progress indicator.</summary>
    private sealed class Spinner : Control
    {
        private readonly System.Windows.Forms.Timer _timer;
        private float _angle;

        public Spinner()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
            _timer = new System.Windows.Forms.Timer { Interval = 16 };
            _timer.Tick += (_, _) =>
            {
                _angle = (_angle + 5f) % 360f;
                Invalidate();
            };
            _timer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            using var pen = new Pen(Theme.Accent, 5) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            g.DrawArc(pen, 5, 5, Width - 10, Height - 10, _angle, 270);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
