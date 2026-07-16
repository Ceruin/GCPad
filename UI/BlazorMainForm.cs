using Microsoft.AspNetCore.Components.WebView.WindowsForms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using GCPad.Blazor.Components;
using GCPad.Services;
using GCPad.UI.Controls;

namespace GCPad.UI;

/// <summary>
/// Main window: a thin native shell hosting the Blazor UI (sidebar, controller
/// list, tabs, settings) plus everything that has to stay native — the tray
/// icon, close-to-tray behavior, and the Windows startup registry entry.
/// Implements <see cref="IDialogHost"/> so Razor components can open the
/// remaining native dialogs (pairing wizard, calibration wizards, rename
/// prompt) without depending on this class directly.
/// </summary>
public sealed class BlazorMainForm : Form, IDialogHost
{
    private const string StartupRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "GCPad";

    private readonly ControllerManager _manager;
    private readonly ConfigStore _store;
    private readonly NotifyIcon _trayIcon;
    private bool _exiting;

    public BlazorMainForm(ControllerManager manager, ConfigStore store, bool startMinimized)
    {
        _manager = manager;
        _store = store;

        Text = "GCPad — NSO GameCube Controller Companion";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        ClientSize = new Size(1180, 720);
        MinimumSize = new Size(980, 620);
        StartPosition = FormStartPosition.CenterScreen;

        var services = new ServiceCollection();
        services.AddWindowsFormsBlazorWebView();
        services.AddSingleton(manager);
        services.AddSingleton(store);
        services.AddSingleton<IDialogHost>(this);

        var webView = new BlazorWebView
        {
            Dock = DockStyle.Fill,
            HostPage = "wwwroot\\index.html",
            Services = services.BuildServiceProvider(),
        };
        webView.RootComponents.Add<MainPage>("#app");
        Controls.Add(webView);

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

        if (startMinimized)
        {
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = false;
        }
    }

    // ── IDialogHost ────────────────────────────────────────────────

    public async Task<ControllerSession?> ShowPairWizardAsync()
    {
        using var wizard = new PairWizardForm(_manager);
        if (wizard.ShowDialog(this) != DialogResult.OK || wizard.PairedSession is null)
            return null;

        var answer = MessageBox.Show(this,
            "Paired! Calibrate the sticks now? (Takes ~15 seconds and is saved permanently.)",
            "GCPad", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes)
        {
            using var dialog = new StickCalibrationForm(wizard.PairedSession);
            dialog.ShowDialog(this);
        }
        await Task.CompletedTask;
        return wizard.PairedSession;
    }

    public void ShowStickCalibration(ControllerSession session)
    {
        using var dialog = new StickCalibrationForm(session);
        dialog.ShowDialog(this);
    }

    public void ShowTriggerCalibration(ControllerSession session)
    {
        using var dialog = new TriggerCalibrationForm(session);
        dialog.ShowDialog(this);
    }

    public void ShowButtonMapping()
    {
        using var dialog = new ButtonMappingForm();
        dialog.ShowDialog(this);
    }

    public string? PromptRename(string currentName)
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
        var textBox = new TextBox { Text = currentName, Left = 12, Top = 14, Width = 336 };
        var okButton = new PillButton { Text = "OK", DialogResult = DialogResult.OK, Left = 168, Top = 66, Width = 86, IsAccent = true };
        var cancelButton = new PillButton { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 262, Top = 66, Width = 86 };
        dialog.Controls.AddRange(new Control[] { textBox, okButton, cancelButton });
        dialog.AcceptButton = okButton;
        dialog.CancelButton = cancelButton;
        Theme.Apply(dialog);
        textBox.SelectAll();

        return dialog.ShowDialog(this) == DialogResult.OK ? textBox.Text : null;
    }

    public bool ConfirmForget(string nickname)
    {
        var answer = MessageBox.Show(this,
            $"Forget \"{nickname}\"? Its saved calibration will be deleted.",
            "GCPad", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        return answer == DialogResult.Yes;
    }

    public bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey);
        return key?.GetValue(StartupValueName) != null;
    }

    public void SetStartupEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupRegistryKey);
        if (enabled)
            key.SetValue(StartupValueName, $"\"{Application.ExecutablePath}\" --minimized");
        else
            key.DeleteValue(StartupValueName, throwOnMissingValue: false);
        _store.Config.RunAtStartup = enabled;
        _store.Save();
    }

    // ── Tray plumbing ────────────────────────────────────────────────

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
