using System.Runtime.InteropServices;
using LenovoHelper;
using LenovoHelper.Hardware;

static class Program
{
    [DllImport("user32")] static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--replace", var process] && int.TryParse(process, out int id)) { Updater.Replace(id); return; }

        using var single = new Mutex(true, @"Local\LenovoHelper", out bool first);
        if (!first)
        {
            const nint everyWindow = 0xFFFF;
            PostMessageW(everyWindow, TrayApp.ShowMessage, 0, 0);
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        using var laptop = new LenovoLaptop();
        using var app = new TrayApp(laptop, new Settings(Settings.DefaultPath));
        app.ReportUpdate(args);
        Application.Run(app);
    }
}
