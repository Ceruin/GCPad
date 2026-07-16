using GCPad.Services;
using GCPad.UI;

namespace GCPad;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Hidden dev flag: render the controller visual to a PNG and exit.
        // Runs before the single-instance check so it works alongside the app.
        if (args.Length >= 2 && args[0] == "--render-preview")
        {
            ApplicationConfiguration.Initialize();
            Application.SetColorMode(SystemColorMode.System);
            Theme.Initialize();
            RenderPreview(args[1]);
            return;
        }

        // Hidden dev flag: render a standalone dialog to a PNG and exit —
        // for checking layout without a live controller/scan session.
        if (args.Length >= 2 && args[0] == "--render-form")
        {
            ApplicationConfiguration.Initialize();
            Application.SetColorMode(SystemColorMode.System);
            Theme.Initialize();
            RenderForm(args[1], args.Length > 2 ? args[2] : "form.png");
            return;
        }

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

        // Last-resort net: a stray exception from an async event handler must
        // never show the raw "Continue/Quit" crash dialog over a game session.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show(
                $"Something went wrong, but GCPad is still running.\n\nDetails: {e.Exception.Message}",
                "GCPad", MessageBoxButtons.OK, MessageBoxIcon.Warning);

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

    private static void RenderPreview(string path)
    {
        using var visual = new ControllerVisual { Size = new Size(780, 660), BackColor = UI.Theme.Background };
        visual.SetPreviewState(dim: 0f,
            lx: 0.55f, ly: 0.35f, rx: -0.4f, ry: -0.3f, lt: 0.65f, rt: 0.2f,
            pressed: Protocol.GcButtons.A | Protocol.GcButtons.DpadRight);
        using var bmp = new Bitmap(visual.Width, visual.Height);
        visual.DrawToBitmap(bmp, new Rectangle(Point.Empty, visual.Size));
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void RenderForm(string which, string path)
    {
        var store = new ConfigStore();
        store.Load();
        using var manager = new ControllerManager(store);

        using Form form = which switch
        {
            "mapping" => new ButtonMappingForm(),
            "main" => new MainForm(manager, store, startMinimized: false),
            _ => throw new ArgumentException($"Unknown form '{which}'"),
        };
        // DrawToBitmap alone skips layout for AutoSize/FlowLayoutPanel content —
        // showing off-screen forces a real layout+paint pass before capture.
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-4000, -4000);
        form.Show();
        Application.DoEvents();
        Application.DoEvents();
        using var bmp = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        form.Close();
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
