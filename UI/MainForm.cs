using Microsoft.Win32;
using GCPad.Services;
using GCPad.UI.Controls;

namespace GCPad.UI;

/// <summary>
/// Main window: controller cards on the left, live GameCube controller visual
/// on the right. Everything a controller remembers (nickname, calibration,
/// auto-reconnect) is edited here and saved instantly.
/// </summary>
public sealed class MainForm : Form
{
    private const string StartupRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "GCPad";

    private readonly ControllerManager _manager;
    private readonly ConfigStore _store;

    private readonly FlowLayoutPanel _cardsPanel;
    private readonly Label _emptyHint;
    private readonly Label _detailTitle;
    private readonly Label _detailStatus;
    private readonly ControllerVisual _visual;
    private readonly PillButton _connectButton;
    private readonly PillButton _renameButton;
    private readonly PillButton _calibrateSticksButton;
    private readonly PillButton _calibrateTriggersButton;
    private readonly PillButton _forgetButton;
    private readonly CheckBox _autoReconnectCheck;
    private readonly NumericUpDown _deadzoneInput;
    private readonly NotifyIcon _trayIcon;
    private string? _selectedAddress;
    private bool _exiting;
    private bool _suppressDetailEvents;

    public MainForm(ControllerManager manager, ConfigStore store, bool startMinimized)
    {
        _manager = manager;
        _store = store;

        Text = "GCPad — NSO GameCube Controller Companion";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        ClientSize = new Size(1010, 620);
        MinimumSize = new Size(920, 560);
        StartPosition = FormStartPosition.CenterScreen;

        // ── Top bar ──────────────────────────────────────────────────
        var topBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 66,
            Padding = new Padding(20, 14, 12, 12),
        };
        var pairButton = new PillButton { Text = "Pair New Controller", Width = 200, IsAccent = true, IconGlyph = "" };
        pairButton.Click += (_, _) => ShowPairWizard();
        var mappingButton = new PillButton { Text = "Button Mapping", Width = 168, Margin = new Padding(10, 0, 0, 0), IconGlyph = "" };
        mappingButton.Click += (_, _) =>
        {
            using var dialog = new ButtonMappingForm();
            dialog.ShowDialog(this);
        };
        var startupCheck = new CheckBox
        {
            Text = "Start with Windows",
            AutoSize = true,
            Padding = new Padding(24, 9, 0, 0),
            Checked = IsStartupEnabled(),
        };
        startupCheck.CheckedChanged += (_, _) => SetStartupEnabled(startupCheck.Checked);
        var trayCheck = new CheckBox
        {
            Text = "Close to tray",
            AutoSize = true,
            Padding = new Padding(18, 9, 0, 0),
            Checked = _store.Config.MinimizeToTray,
        };
        trayCheck.CheckedChanged += (_, _) =>
        {
            _store.Config.MinimizeToTray = trayCheck.Checked;
            _store.Save();
        };
        topBar.Controls.Add(pairButton);
        topBar.Controls.Add(mappingButton);
        topBar.Controls.Add(startupCheck);
        topBar.Controls.Add(trayCheck);

        // ── Controller cards (left) ──────────────────────────────────
        var leftPanel = new Panel
        {
            Dock = DockStyle.Left,
            Width = 294,
            Padding = new Padding(20, 12, 10, 16),
        };
        var listHeader = new Label
        {
            Text = "CONTROLLERS",
            Dock = DockStyle.Top,
            Height = 30,
            Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
        };
        _cardsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
        };
        _emptyHint = new Label
        {
            Text = "No controllers yet.\n\nHold SYNC on the controller and\nclick \"Pair New Controller\".",
            AutoSize = true,
            Padding = new Padding(4, 8, 0, 0),
        };
        leftPanel.Controls.Add(_cardsPanel);
        leftPanel.Controls.Add(listHeader);

        // ── Detail (right) ───────────────────────────────────────────
        var detail = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 12, 20, 16) };

        _detailTitle = new Label
        {
            Dock = DockStyle.Top,
            Height = 36,
            Font = new Font("Segoe UI Semibold", 14.5f, FontStyle.Bold),
        };
        _detailStatus = new Label { Dock = DockStyle.Top, Height = 26 };
        var titleSpacer = new Panel { Dock = DockStyle.Top, Height = 14 };

        var actionsCard = new SectionCard { Header = "Actions", Dock = DockStyle.Top, Height = 152 };

        var actionRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(0, 7, 0, 7) };
        _connectButton = MakeActionButton(actionRow, "Connect", "", 112, (_, _) => ConnectSelected());
        _renameButton = MakeActionButton(actionRow, "Rename", "", 108, (_, _) => RenameSelected());
        _calibrateSticksButton = MakeActionButton(actionRow, "Sticks", "", 100,
            (_, _) => RunDialogOnSelected(s => new StickCalibrationForm(s)));
        _calibrateTriggersButton = MakeActionButton(actionRow, "Triggers", "", 110,
            (_, _) => RunDialogOnSelected(s => new TriggerCalibrationForm(s)));
        _forgetButton = MakeActionButton(actionRow, "Forget", "", 104, (_, _) => ForgetSelected());

        var optionsRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(0, 8, 0, 0) };
        _autoReconnectCheck = new CheckBox { Text = "Reconnect automatically", AutoSize = true, Padding = new Padding(0, 3, 16, 0) };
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

        actionsCard.Controls.Add(optionsRow);
        actionsCard.Controls.Add(actionRow);

        var visualSpacer = new Panel { Dock = DockStyle.Top, Height = 16 };
        _visual = new ControllerVisual { Dock = DockStyle.Fill };

        detail.Controls.Add(_visual);
        detail.Controls.Add(visualSpacer);
        detail.Controls.Add(actionsCard);
        detail.Controls.Add(titleSpacer);
        detail.Controls.Add(_detailStatus);
        detail.Controls.Add(_detailTitle);

        Controls.Add(detail);
        Controls.Add(leftPanel);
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
        listHeader.ForeColor = Theme.TextMuted;
        _detailStatus.ForeColor = Theme.TextMuted;
        _emptyHint.ForeColor = Theme.TextMuted;

        RefreshAll();

        if (startMinimized)
        {
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = false;
        }
    }

    private static PillButton MakeActionButton(FlowLayoutPanel parent, string text, string iconGlyph,
        int width, EventHandler onClick)
    {
        var button = new PillButton { Text = text, IconGlyph = iconGlyph, Width = width, Margin = new Padding(0, 0, 8, 0) };
        button.Click += onClick;
        parent.Controls.Add(button);
        return button;
    }

    private ControllerSession? SelectedSession()
        => _manager.Sessions.FirstOrDefault(s => s.Profile.Address == _selectedAddress);

    private void OnManagerChanged()
    {
        if (IsHandleCreated && !IsDisposed)
            BeginInvoke(RefreshAll);
    }

    private void RefreshAll()
    {
        var sessions = _manager.Sessions;
        if (SelectedSession() is null)
            _selectedAddress = sessions.FirstOrDefault()?.Profile.Address;

        _cardsPanel.SuspendLayout();
        foreach (var old in _cardsPanel.Controls.OfType<ControllerCard>().ToList())
            old.Dispose();
        _cardsPanel.Controls.Clear();

        if (sessions.Count == 0)
        {
            _cardsPanel.Controls.Add(_emptyHint);
        }
        else
        {
            foreach (var session in sessions)
            {
                var card = new ControllerCard(session) { Selected = session.Profile.Address == _selectedAddress };
                card.Click += (_, _) =>
                {
                    _selectedAddress = card.Session.Profile.Address;
                    RefreshAll();
                };
                _cardsPanel.Controls.Add(card);
            }
        }
        _cardsPanel.ResumeLayout();

        RefreshDetail();
    }

    private void RefreshDetail()
    {
        var session = SelectedSession();
        _visual.Bind(session);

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
            _detailTitle.Text = "Welcome to GCPad";
            _detailStatus.Text = "Pair a controller to get started — it only has to be done once.";
            return;
        }

        _detailTitle.Text = session.Profile.Nickname;
        _detailStatus.Text = $"{session.StatusText}    ·    {session.Profile.Address}";
        _detailStatus.ForeColor = session.Status switch
        {
            SessionStatus.Connected => Theme.Success,
            SessionStatus.Connecting => Theme.Warning,
            _ => Theme.TextMuted,
        };

        _suppressDetailEvents = true;
        _autoReconnectCheck.Checked = session.Profile.AutoReconnect;
        _deadzoneInput.Value = (decimal)Math.Clamp(session.Profile.Calibration.StickDeadzone, 0, 0.5);
        _suppressDetailEvents = false;
    }

    private void ShowPairWizard()
    {
        using var wizard = new PairWizardForm(_manager);
        if (wizard.ShowDialog(this) == DialogResult.OK && wizard.PairedSession != null)
        {
            _selectedAddress = wizard.PairedSession.Profile.Address;
            RefreshAll();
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
            ClientSize = new Size(360, 116),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
        };
        var textBox = new TextBox { Text = current, Left = 12, Top = 14, Width = 336 };
        var okButton = new PillButton { Text = "OK", DialogResult = DialogResult.OK, Left = 168, Top = 66, Width = 86, IsAccent = true };
        var cancelButton = new PillButton { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 262, Top = 66, Width = 86 };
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
        base.OnFormClosing(e);
    }
}
