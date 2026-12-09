using GCPad.Services;
using GCPad.UI.Controls;

namespace GCPad.UI;

/// <summary>
/// Pairing dialog: hold SYNC and pick the controller.
///
/// By default only Nintendo devices are listed (manufacturer data or name), which
/// filters the room's phones, earbuds and TVs even when they rotate their random
/// addresses. "Show all devices" lists everything else that is not on the saved
/// hide list; "Hide these" adds the current non-Nintendo rows to that list.
/// </summary>
public sealed class PairWizardForm : Form
{
    private const int RecentSeconds = 12;
    private const int NewRowHighlightMs = 1500;

    private readonly ControllerManager _manager;
    private readonly ControllerSession? _existingSession;
    private readonly ListView _deviceList;
    private readonly PillButton _pairButton;
    private readonly PillButton _hideListedButton;
    private readonly PillButton _clearHiddenButton;
    private readonly CheckBox _showAllCheck;
    private readonly Label _statusLabel;
    private readonly Panel _pairingPanel;
    private readonly Label _pairingTitle;
    private readonly Label _pairingHint;
    private readonly Spinner _spinner;
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly DateTime _openedUtc = DateTime.UtcNow;
    private readonly Dictionary<ulong, DateTime> _firstListedUtc = new();
    private bool _autoSelected;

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

        var instructions = new Label
        {
            Dock = DockStyle.Top,
            Height = 64,
            Padding = new Padding(14, 12, 14, 0),
            UseMnemonic = false,
            Text = existingSession == null
                ? "Hold SYNC (next to USB-C) until the player LEDs sweep.\nYour controller appears below - select it and click Pair."
                : "Hold SYNC until the LEDs sweep, then select the controller\nto reconnect it to the saved profile and calibration.",
        };

        var filterBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            Padding = new Padding(10, 6, 10, 4),
            WrapContents = false,
        };
        _showAllCheck = new CheckBox { Text = "Show all devices", AutoSize = true, Margin = new Padding(4, 9, 16, 0) };
        _showAllCheck.CheckedChanged += (_, _) => RefreshDevices();
        _hideListedButton = new PillButton { Text = "Hide these", Width = 120, IconGlyph = "", Margin = new Padding(0, 0, 8, 0) };
        _hideListedButton.Click += (_, _) => HideListedDevices();
        _clearHiddenButton = new PillButton { Text = "Unhide all", Width = 140, IconGlyph = "", Margin = new Padding(0) };
        _clearHiddenButton.Click += (_, _) =>
        {
            _manager.ClearIgnoredDevices();
            RefreshDevices();
        };
        filterBar.Controls.Add(_showAllCheck);
        filterBar.Controls.Add(_hideListedButton);
        filterBar.Controls.Add(_clearHiddenButton);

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
        _deviceList.Columns.Add("Signal", 80);
        _deviceList.Columns.Add("Type", 85);
        // Device column absorbs the leftover width so no blank column shows on the right.
        _deviceList.Resize += (_, _) =>
            _deviceList.Columns[0].Width = Math.Max(150, _deviceList.ClientSize.Width - 315);
        _deviceList.SelectedIndexChanged += (_, _) => UpdateButtons();
        _deviceList.DoubleClick += async (_, _) => await PairSelectedAsync();

        // Right-click any device to hide / unhide it individually.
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
                contextMenu.Items.Add("Unhide this device", null,
                    (_, _) => { _manager.UnignoreDevice(address); RefreshDevices(); });
            else
                contextMenu.Items.Add("Hide this device", null,
                    (_, _) => { _manager.IgnoreDevices(new[] { address }); RefreshDevices(); });
        };
        _deviceList.ContextMenuStrip = contextMenu;

        _statusLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 28,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(14, 0, 0, 0),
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
            Width = 120,
            Enabled = false,
            IsAccent = true,
        };
        _pairButton.Click += async (_, _) => await PairSelectedAsync();
        buttonPanel.Controls.Add(cancelButton);
        buttonPanel.Controls.Add(_pairButton);

        // Pairing-in-progress screen (replaces the device list while connecting;
        // disabling the ListView instead would repaint it system-white in dark mode).
        _pairingPanel = new Panel { Dock = DockStyle.Fill, Visible = false };
        var pairingLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
        };
        pairingLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        pairingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pairingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pairingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pairingLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        _spinner = new Spinner { Size = new Size(56, 56), Anchor = AnchorStyles.None, Margin = new Padding(0, 0, 0, 14) };
        _pairingTitle = new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Font = new Font("Segoe UI Semibold", 12.5f, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 6),
        };
        _pairingHint = new Label { AutoSize = true, Anchor = AnchorStyles.None };
        pairingLayout.Controls.Add(_spinner, 0, 1);
        pairingLayout.Controls.Add(_pairingTitle, 0, 2);
        pairingLayout.Controls.Add(_pairingHint, 0, 3);
        _pairingPanel.Controls.Add(pairingLayout);

        Controls.Add(_pairingPanel);
        Controls.Add(_deviceList);
        Controls.Add(filterBar);
        Controls.Add(instructions);
        Controls.Add(buttonPanel);
        Controls.Add(_statusLabel);
        CancelButton = cancelButton;

        Theme.Apply(this);
        _statusLabel.ForeColor = Theme.TextMuted;
        _pairingHint.ForeColor = Theme.TextMuted;

        RefreshDevices();
        _refreshTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _refreshTimer.Tick += (_, _) => RefreshDevices();
        _refreshTimer.Start();
    }

    private bool ShowAll => _showAllCheck.Checked;

    private List<DiscoveredDevice> VisibleDevices()
    {
        HashSet<ulong> otherKnownAddresses = _manager.Sessions
            .Where(session => session != _existingSession)
            .Select(session => session.Profile.AddressValue())
            .ToHashSet();

        return _manager.Scanner.Snapshot()
            .Where(d => (DateTime.UtcNow - d.LastSeen).TotalSeconds < RecentSeconds)
            .Where(d => !otherKnownAddresses.Contains(d.Address))
            .Where(d => d.IsNintendo || (ShowAll && !_manager.IsIgnored(d.Address)))
            .OrderBy(d => d.IsNintendo ? 0 : 1)
            .ThenByDescending(d => d.Rssi)
            .Take(40)
            .ToList();
    }

    private void RefreshDevices()
    {
        _manager.Scanner.Start();
        List<DiscoveredDevice> devices = VisibleDevices();
        DateTime now = DateTime.UtcNow;
        bool animate = _manager.UiAnimations;

        ulong? selected = _deviceList.SelectedItems.Count > 0
            ? (ulong)_deviceList.SelectedItems[0].Tag!
            : null;

        // The first controller to show up is almost always the one being paired.
        DiscoveredDevice? firstController = devices.FirstOrDefault(d => d.IsNintendo);
        if (selected is null && !_autoSelected && firstController != null)
        {
            selected = firstController.Address;
            _autoSelected = true;
        }

        _deviceList.BeginUpdate();
        _deviceList.Items.Clear();
        foreach (var device in devices)
        {
            if (!_firstListedUtc.ContainsKey(device.Address))
                _firstListedUtc[device.Address] = now;

            var item = new ListViewItem(string.IsNullOrEmpty(device.Name) ? "Unnamed device" : device.Name)
            {
                Tag = device.Address,
            };
            item.SubItems.Add(Models.ControllerProfile.FormatAddress(device.Address));
            item.SubItems.Add(SignalBars(device.Rssi));
            item.SubItems.Add(device.IsNintendo ? "Controller" : "");
            if (device.IsNintendo)
            {
                item.Font = new Font(_deviceList.Font, FontStyle.Bold);
                bool justFound = (now - _firstListedUtc[device.Address]).TotalMilliseconds < NewRowHighlightMs;
                if (animate && justFound)
                    item.BackColor = Blend(Theme.Accent, _deviceList.BackColor, 0.35f);
            }
            else
            {
                item.ForeColor = Theme.TextMuted;
            }
            if (device.Address == selected)
                item.Selected = true;
            _deviceList.Items.Add(item);
        }
        _deviceList.EndUpdate();

        int hiddenCount = _manager.IgnoredDeviceCount;
        _hideListedButton.Visible = ShowAll;
        _hideListedButton.Enabled = devices.Any(d => !d.IsNintendo);
        _clearHiddenButton.Visible = hiddenCount > 0;
        _clearHiddenButton.Text = $"Unhide all ({hiddenCount})";

        int controllers = devices.Count(d => d.IsNintendo);
        bool waitedAWhile = (now - _openedUtc).TotalSeconds > 10;
        _statusLabel.ForeColor = controllers > 0 ? Theme.Success : Theme.TextMuted;
        _statusLabel.Text = controllers > 0
            ? controllers == 1 ? "Controller found - click Pair." : $"{controllers} controllers found - pick yours and click Pair."
            : !ShowAll && waitedAWhile
                ? "No controller yet. Keep holding SYNC, or tick Show all devices if yours is not listed."
                : "Searching... hold SYNC on the controller.";
        UpdateButtons();
    }

    private static string SignalBars(short rssi)
    {
        int bars = rssi >= -60 ? 4 : rssi >= -70 ? 3 : rssi >= -80 ? 2 : 1;
        return new string('▮', bars) + new string('▯', 4 - bars);
    }

    private static Color Blend(Color a, Color b, float amountOfA)
        => Color.FromArgb(
            (int)(a.R * amountOfA + b.R * (1 - amountOfA)),
            (int)(a.G * amountOfA + b.G * (1 - amountOfA)),
            (int)(a.B * amountOfA + b.B * (1 - amountOfA)));

    private void UpdateButtons()
    {
        _pairButton.Enabled = _deviceList.SelectedItems.Count > 0 && !_pairingPanel.Visible;
    }

    private void HideListedDevices()
    {
        // Nintendo devices are never hidden, in case the controller is already awake.
        var toHide = VisibleDevices()
            .Where(d => !d.IsNintendo)
            .Select(d => d.Address)
            .ToList();
        _manager.IgnoreDevices(toHide);
        RefreshDevices();
    }

    private async Task PairSelectedAsync()
    {
        if (_deviceList.SelectedItems.Count == 0 || _pairingPanel.Visible)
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
            await ShowPairedAsync();
            DialogResult = DialogResult.OK;
            Close();
        }
        else
        {
            SetPairingInProgress(false, null);
            _statusLabel.ForeColor = Theme.Danger;
            _statusLabel.Text = "Pairing failed - keep holding SYNC until the LEDs sweep, then try again.";
            _refreshTimer.Start();
        }
    }

    /// <summary>A short success beat so the dialog does not just vanish.</summary>
    private async Task ShowPairedAsync()
    {
        if (!_manager.UiAnimations)
            return;
        _spinner.ShowDone();
        _pairingTitle.ForeColor = Theme.Success;
        _pairingTitle.Text = "Paired!";
        _pairingHint.Text = "Your controller is ready as an Xbox 360 pad.";
        await Task.Delay(650);
    }

    /// <summary>Swaps the device list for the spinner screen while connecting.</summary>
    private void SetPairingInProgress(bool pairing, string? deviceName)
    {
        if (pairing)
        {
            string name = string.IsNullOrEmpty(deviceName) ? "controller" : deviceName!;
            _pairingTitle.ForeColor = Theme.Text;
            _pairingTitle.Text = $"Pairing with {name}...";
            _pairingHint.Text = "Keep holding SYNC until the player LEDs stop sweeping...";
            _statusLabel.Text = "";
        }
        _deviceList.Visible = !pairing;
        _pairingPanel.Visible = pairing;
        _showAllCheck.Enabled = !pairing;
        _hideListedButton.Enabled = !pairing;
        _clearHiddenButton.Enabled = !pairing;
        UpdateButtons();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refreshTimer.Dispose();
        base.OnFormClosed(e);
    }

    /// <summary>Rotating accent arc while pairing; pops into a check mark on success.</summary>
    private sealed class Spinner : Control
    {
        private readonly System.Windows.Forms.Timer _timer;
        private float _angle;
        private bool _done;
        private int _doneFrames;

        public Spinner()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
            _timer = new System.Windows.Forms.Timer { Interval = 16 };
            _timer.Tick += (_, _) =>
            {
                if (_done)
                    _doneFrames++;
                else
                    _angle = (_angle + 5f) % 360f;
                Invalidate();
            };
            _timer.Start();
        }

        public void ShowDone()
        {
            _done = true;
            _doneFrames = 0;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            if (!_done)
            {
                using var pen = new Pen(Theme.Accent, 5) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
                g.DrawArc(pen, 5, 5, Width - 10, Height - 10, _angle, 270);
                return;
            }

            // Ease-out-back pop: overshoots to ~110% then settles, over ~12 frames.
            float t = Math.Min(1f, _doneFrames / 12f);
            float c = 1.7f;
            float scale = 1 + (c + 1) * MathF.Pow(t - 1, 3) + c * MathF.Pow(t - 1, 2);
            float size = (Width - 10) * scale;
            float x = (Width - size) / 2, y = (Height - size) / 2;
            using var fill = new SolidBrush(Theme.Success);
            g.FillEllipse(fill, x, y, size, size);
            using var tick = new Pen(Color.White, 4.5f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
            float cx = Width / 2f, cy = Height / 2f, s = size / 56f;
            g.DrawLines(tick, new[]
            {
                new PointF(cx - 11 * s, cy + 1 * s),
                new PointF(cx - 3 * s, cy + 9 * s),
                new PointF(cx + 12 * s, cy - 8 * s),
            });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
