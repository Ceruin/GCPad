using Microsoft.Win32;
using GCPad.Services;

namespace GCPad.UI;

/// <summary>
/// Main window: known controllers on the left, detail + live preview on the
/// right. Everything a controller remembers (nickname, calibration,
/// auto-reconnect) is edited here and saved instantly.
/// </summary>
public sealed class MainForm : Form
{
    private const string StartupRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "GCPad";

    private readonly ControllerManager _manager;
    private readonly ConfigStore _store;

    private readonly ListView _controllerList;
    private readonly Label _detailTitle;
    private readonly Label _detailStatus;
    private readonly PreviewPanel _preview;
    private readonly Button _connectButton;
    private readonly Button _renameButton;
    private readonly Button _calibrateSticksButton;
    private readonly Button _calibrateTriggersButton;
    private readonly Button _forgetButton;
    private readonly CheckBox _autoReconnectCheck;
    private readonly NumericUpDown _deadzoneInput;
    private readonly NotifyIcon _trayIcon;
    private readonly System.Windows.Forms.Timer _previewTimer;
    private bool _exiting;
    private bool _suppressDetailEvents;

    public MainForm(ControllerManager manager, ConfigStore store, bool startMinimized)
    {
        _manager = manager;
        _store = store;

        Text = "GCPad — NSO GameCube Controller Companion";
        ClientSize = new Size(920, 520);
        MinimumSize = new Size(860, 480);
        StartPosition = FormStartPosition.CenterScreen;

        // ── Top bar ──────────────────────────────────────────────────
        var topBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 44,
            Padding = new Padding(8, 7, 8, 0),
        };
        var pairButton = new Button { Text = "Pair New Controller…", Width = 170, Height = 32, Tag = Theme.AccentTag };
        pairButton.Click += (_, _) => ShowPairWizard();
        var startupCheck = new CheckBox
        {
            Text = "Start with Windows",
            AutoSize = true,
            Padding = new Padding(16, 6, 0, 0),
            Checked = IsStartupEnabled(),
        };
        startupCheck.CheckedChanged += (_, _) => SetStartupEnabled(startupCheck.Checked);
        var trayCheck = new CheckBox
        {
            Text = "Close to tray",
            AutoSize = true,
            Padding = new Padding(16, 6, 0, 0),
            Checked = _store.Config.MinimizeToTray,
        };
        trayCheck.CheckedChanged += (_, _) =>
        {
            _store.Config.MinimizeToTray = trayCheck.Checked;
            _store.Save();
        };
        topBar.Controls.Add(pairButton);
        topBar.Controls.Add(startupCheck);
        topBar.Controls.Add(trayCheck);

        // ── Controller list (left) ───────────────────────────────────
        _controllerList = new ListView
        {
            Dock = DockStyle.Left,
            Width = 340,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
        };
        _controllerList.Columns.Add("Controller", 170);
        _controllerList.Columns.Add("Status", 140);
        _controllerList.SelectedIndexChanged += (_, _) => RefreshDetail();

        // ── Detail (right) ───────────────────────────────────────────
        var detail = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 8) };

        _detailTitle = new Label
        {
            Dock = DockStyle.Top,
            Height = 30,
            Font = new Font(Font.FontFamily, 12, FontStyle.Bold),
        };
        _detailStatus = new Label { Dock = DockStyle.Top, Height = 24 };

        var actionRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(0, 4, 0, 0) };
        _connectButton = MakeActionButton(actionRow, "Connect", 90, (_, _) => ConnectSelected());
        _renameButton = MakeActionButton(actionRow, "Rename…", 90, (_, _) => RenameSelected());
        _calibrateSticksButton = MakeActionButton(actionRow, "Calibrate Sticks…", 130,
            (_, _) => RunDialogOnSelected(s => new StickCalibrationForm(s)));
        _calibrateTriggersButton = MakeActionButton(actionRow, "Calibrate Triggers…", 130,
            (_, _) => RunDialogOnSelected(s => new TriggerCalibrationForm(s)));
        _forgetButton = MakeActionButton(actionRow, "Forget", 80, (_, _) => ForgetSelected());

        var optionsRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(0, 6, 0, 0) };
        _autoReconnectCheck = new CheckBox { Text = "Reconnect automatically", AutoSize = true, Padding = new Padding(0, 3, 12, 0) };
        _autoReconnectCheck.CheckedChanged += (_, _) =>
        {
            if (!_suppressDetailEvents && SelectedSession() is { } session)
                _manager.SetAutoReconnect(session, _autoReconnectCheck.Checked);
        };
        var deadzoneLabel = new Label { Text = "Stick deadzone:", AutoSize = true, Padding = new Padding(0, 6, 4, 0) };
        _deadzoneInput = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 0.5m,
            Increment = 0.01m,
            DecimalPlaces = 2,
            Width = 60,
        };
        _deadzoneInput.ValueChanged += (_, _) =>
        {
            if (!_suppressDetailEvents && SelectedSession() is { } session)
                _manager.SetDeadzone(session, (double)_deadzoneInput.Value);
        };
        optionsRow.Controls.Add(_autoReconnectCheck);
        optionsRow.Controls.Add(deadzoneLabel);
        optionsRow.Controls.Add(_deadzoneInput);

        _preview = new PreviewPanel { Dock = DockStyle.Fill };

        detail.Controls.Add(_preview);
        detail.Controls.Add(optionsRow);
        detail.Controls.Add(actionRow);
        detail.Controls.Add(_detailStatus);
        detail.Controls.Add(_detailTitle);

        Controls.Add(detail);
        Controls.Add(_controllerList);
        Controls.Add(topBar);

        // ── Tray icon ────────────────────────────────────────────────
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Show GCPad", null, (_, _) => RestoreFromTray());
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Exit", null, (_, _) => ExitApp());
        _trayIcon = new NotifyIcon
        {
            Text = "GCPad",
            Icon = Icon ?? SystemIcons.Application,
            ContextMenuStrip = trayMenu,
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();

        _manager.Changed += OnManagerChanged;

        Theme.Apply(this);
        _detailStatus.ForeColor = Theme.TextMuted;

        _previewTimer = new System.Windows.Forms.Timer { Interval = 33 };
        _previewTimer.Tick += (_, _) => TickPreview();
        _previewTimer.Start();

        RefreshList();

        if (startMinimized)
        {
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = false;
        }
    }

    private static Button MakeActionButton(FlowLayoutPanel parent, string text, int width, EventHandler onClick)
    {
        var button = new Button { Text = text, Width = width, Height = 28 };
        button.Click += onClick;
        parent.Controls.Add(button);
        return button;
    }

    private ControllerSession? SelectedSession()
        => _controllerList.SelectedItems.Count > 0
            ? _controllerList.SelectedItems[0].Tag as ControllerSession
            : null;

    private void OnManagerChanged()
    {
        if (IsHandleCreated && !IsDisposed)
            BeginInvoke(RefreshList);
    }

    private void RefreshList()
    {
        var sessions = _manager.Sessions;
        var selected = SelectedSession();

        _controllerList.BeginUpdate();
        _controllerList.Items.Clear();
        foreach (var session in sessions)
        {
            var item = new ListViewItem($"P{session.SlotIndex + 1}  {session.Profile.Nickname}")
            {
                Tag = session,
            };
            item.SubItems.Add(session.Status.ToString());
            item.ForeColor = session.Status == SessionStatus.Connected
                ? Theme.Success
                : session.Status == SessionStatus.Connecting ? Theme.Warning : Theme.TextMuted;
            if (session == selected)
                item.Selected = true;
            _controllerList.Items.Add(item);
        }
        if (_controllerList.SelectedItems.Count == 0 && _controllerList.Items.Count > 0)
            _controllerList.Items[0].Selected = true;
        _controllerList.EndUpdate();

        RefreshDetail();
    }

    private void RefreshDetail()
    {
        var session = SelectedSession();
        bool hasSession = session != null;

        _connectButton.Enabled = hasSession && session!.Status == SessionStatus.Disconnected;
        _renameButton.Enabled = hasSession;
        _forgetButton.Enabled = hasSession;
        _calibrateSticksButton.Enabled = hasSession && session!.Status == SessionStatus.Connected;
        _calibrateTriggersButton.Enabled = hasSession && session!.Status == SessionStatus.Connected;
        _autoReconnectCheck.Enabled = hasSession;
        _deadzoneInput.Enabled = hasSession;

        if (session is null)
        {
            _detailTitle.Text = "No controller paired yet";
            _detailStatus.Text = "Click \"Pair New Controller…\" and hold SYNC on the controller.";
            _preview.ClearState();
            return;
        }

        _detailTitle.Text = session.Profile.Nickname;
        _detailStatus.Text = $"{session.StatusText}    ({session.Profile.Address})";

        _suppressDetailEvents = true;
        _autoReconnectCheck.Checked = session.Profile.AutoReconnect;
        _deadzoneInput.Value = (decimal)Math.Clamp(session.Profile.Calibration.StickDeadzone, 0, 0.5);
        _suppressDetailEvents = false;
    }

    private void TickPreview()
    {
        var session = SelectedSession();
        if (session is { Status: SessionStatus.Connected })
            _preview.UpdateState(session.LastState, session.Profile.Calibration,
                raw: session.IsCalibratingSticks);
        else
            _preview.ClearState();
    }

    private void ShowPairWizard()
    {
        using var wizard = new PairWizardForm(_manager);
        if (wizard.ShowDialog(this) == DialogResult.OK && wizard.PairedSession != null)
        {
            RefreshList();
            // Fresh controller: offer calibration right away so it never ships uncalibrated.
            var answer = MessageBox.Show(this,
                "Paired! Calibrate the sticks now? (Takes ~15 seconds and is saved permanently.)",
                "GCPad", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes)
                using (var dialog = new StickCalibrationForm(wizard.PairedSession))
                    dialog.ShowDialog(this);
        }
    }

    private void ConnectSelected()
    {
        if (SelectedSession() is { } session)
            _ = session.ConnectAsync(Windows.Devices.Bluetooth.BluetoothAddressType.Public);
    }

    private void RenameSelected()
    {
        if (SelectedSession() is not { } session)
            return;
        string? name = PromptForName(session.Profile.Nickname);
        if (!string.IsNullOrWhiteSpace(name))
            _manager.Rename(session, name);
    }

    private string? PromptForName(string current)
    {
        using var dialog = new Form
        {
            Text = "Rename Controller",
            ClientSize = new Size(360, 110),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
        };
        var textBox = new TextBox { Text = current, Left = 12, Top = 14, Width = 336 };
        var okButton = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 190, Top = 66, Width = 75 };
        var cancelButton = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 273, Top = 66, Width = 75 };
        dialog.Controls.AddRange(new Control[] { textBox, okButton, cancelButton });
        dialog.AcceptButton = okButton;
        dialog.CancelButton = cancelButton;
        Theme.Apply(dialog);
        textBox.SelectAll();

        return dialog.ShowDialog(this) == DialogResult.OK ? textBox.Text : null;
    }

    private void RunDialogOnSelected(Func<ControllerSession, Form> factory)
    {
        if (SelectedSession() is not { Status: SessionStatus.Connected } session)
            return;
        using var dialog = factory(session);
        dialog.ShowDialog(this);
    }

    private void ForgetSelected()
    {
        if (SelectedSession() is not { } session)
            return;
        var answer = MessageBox.Show(this,
            $"Forget \"{session.Profile.Nickname}\"? Its saved calibration will be deleted.",
            "GCPad", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer == DialogResult.Yes)
            _manager.Forget(session);
    }

    // ── Startup / tray plumbing ──────────────────────────────────────

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey);
        return key?.GetValue(StartupValueName) != null;
    }

    private void SetStartupEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupRegistryKey);
        if (enabled)
            key.SetValue(StartupValueName, $"\"{Application.ExecutablePath}\" --minimized");
        else
            key.DeleteValue(StartupValueName, throwOnMissingValue: false);
        _store.Config.RunAtStartup = enabled;
        _store.Save();
    }

    private void RestoreFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitApp()
    {
        _exiting = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && _store.Config.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            ShowInTaskbar = false;
            return;
        }
        _trayIcon.Visible = false;
        _previewTimer.Dispose();
        base.OnFormClosing(e);
    }
}
