using Microsoft.AspNetCore.Components.WebView.WindowsForms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using System.Diagnostics;
using GCPad.Blazor.Components;
using GCPad.Services;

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

        Text = "GCPad";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        // Matches --bg in app.css so nothing white flashes while WebView2 spins up.
        BackColor = Color.FromArgb(22, 22, 24);
        ClientSize = new Size(1180, 720);
        MinimumSize = new Size(980, 620);
        StartPosition = FormStartPosition.CenterScreen;

        var services = new ServiceCollection();
        services.AddWindowsFormsBlazorWebView();
        services.AddSingleton(manager);
        services.AddSingleton(store);
        services.AddSingleton<AppUpdater>();
        services.AddSingleton<IDialogHost>(this);

        var webView = new BlazorWebView
        {
            Dock = DockStyle.Fill,
            HostPage = "wwwroot\\index.html",
            Services = services.BuildServiceProvider(),
        };
        webView.BlazorWebViewInitialized += (_, e) => e.WebView.DefaultBackgroundColor = BackColor;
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

    public async Task<ControllerSession?> ShowPairWizardAsync(ControllerSession? existingSession = null)
    {
        using var wizard = new PairWizardForm(_manager, existingSession);
        if (wizard.ShowDialog(this) != DialogResult.OK || wizard.PairedSession is null)
            return null;

        if (existingSession != null)
            return wizard.PairedSession;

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

    public void ApplyUpdate(StagedUpdate update)
    {
        string scriptPath = Path.Combine(Path.GetTempPath(), $"GCPad-update-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(scriptPath, """
            param([int]$ProcessId, [string]$PayloadPath, [string]$StagingRoot, [string]$InstallPath, [string]$ExecutableName)
            $ErrorActionPreference = 'Stop'
            Start-Transcript -Path (Join-Path $env:TEMP 'GCPad-update.log') -Force | Out-Null
            Wait-Process -Id $ProcessId -ErrorAction SilentlyContinue

            # Files stay locked for a while after exit (WebView2 helpers, antivirus scans).
            function Invoke-WithRetry([scriptblock]$Action) {
                for ($attempt = 1; ; $attempt++) {
                    try { & $Action; return }
                    catch { if ($attempt -ge 120) { throw }; Start-Sleep -Milliseconds 500 }
                }
            }

            # Swap the folder's contents, not the folder itself: an open Explorer window
            # or any process using the folder as its working directory blocks a folder move.
            $backupPath = Join-Path $StagingRoot 'previous'
            New-Item -ItemType Directory -Force -Path $backupPath | Out-Null
            $movedOut = @()
            $movedIn = @()
            try {
                # WebView2 keeps its browser profile beside the exe; that is user data, not app files.
                foreach ($item in Get-ChildItem -LiteralPath $InstallPath -Force | Where-Object { $_.Name -notlike '*.WebView2' }) {
                    Invoke-WithRetry { Move-Item -LiteralPath $item.FullName -Destination $backupPath }
                    $movedOut += $item.Name
                }
                foreach ($item in Get-ChildItem -LiteralPath $PayloadPath -Force) {
                    Invoke-WithRetry { Move-Item -LiteralPath $item.FullName -Destination $InstallPath }
                    $movedIn += $item.Name
                }
            }
            catch {
                $failure = $_.Exception.Message
                foreach ($name in $movedIn) {
                    Remove-Item -LiteralPath (Join-Path $InstallPath $name) -Recurse -Force -ErrorAction SilentlyContinue
                }
                foreach ($name in $movedOut) {
                    Move-Item -LiteralPath (Join-Path $backupPath $name) -Destination $InstallPath -Force -ErrorAction SilentlyContinue
                }
                Add-Type -AssemblyName System.Windows.Forms
                [System.Windows.Forms.MessageBox]::Show("GCPad could not finish the update. The previous version was restored.`n`n$failure", "GCPad updater") | Out-Null
                Start-Process -FilePath (Join-Path $InstallPath $ExecutableName) -WorkingDirectory $InstallPath
                exit 1
            }
            Start-Process -FilePath (Join-Path $InstallPath $ExecutableName) -WorkingDirectory $InstallPath
            try { Remove-Item -LiteralPath $StagingRoot -Recurse -Force } catch { }
            """);

        ProcessStartInfo startInfo = new("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            // Inheriting the app's working directory would hold the install folder open.
            WorkingDirectory = Path.GetTempPath(),
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
        startInfo.ArgumentList.Add(update.PayloadPath);
        startInfo.ArgumentList.Add(update.StagingRoot);
        startInfo.ArgumentList.Add(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        startInfo.ArgumentList.Add(Path.GetFileName(Application.ExecutablePath));
        Process.Start(startInfo);
        _exiting = true;
        Close();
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
