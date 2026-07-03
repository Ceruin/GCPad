using GCPad.Services;
using GCPad.UI;

namespace GCPad;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var singleInstance = new Mutex(true, "GCPad-single-instance", out bool isFirst);
        if (!isFirst)
        {
            MessageBox.Show("GCPad is already running — check the system tray.",
                "GCPad", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        Theme.Initialize();

        if (!ViGEmBusPresent(out string? error))
        {
            MessageBox.Show(
                "The ViGEmBus driver is required for Xbox 360 emulation but could not be reached.\n\n" +
                $"Details: {error}\n\n" +
                "Install ViGEmBus_Setup_x64.msi from github.com/nefarius/ViGEmBus/releases and reboot.",
                "GCPad — driver missing", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var store = new ConfigStore();
        store.Load();

        using var manager = new ControllerManager(store);
        manager.Start();

        bool startMinimized = args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
        Application.Run(new MainForm(manager, store, startMinimized));
    }

    private static bool ViGEmBusPresent(out string? error)
    {
        try
        {
            using var probe = new Nefarius.ViGEm.Client.ViGEmClient();
            error = null;
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            return false;
        }
    }
}
