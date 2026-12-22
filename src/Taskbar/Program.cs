using System.Diagnostics;
using System.IO.Pipes;

namespace LenovoHelper.Taskbar;

/// <summary>
/// The optional taskbar. It never runs as admin, so neither do programs opened from it. Lenovo Helper starts it and
/// holds one end of a pipe; when that closes for any reason, the bar closes too.
/// </summary>
static class Program
{
    public const string PipeName = "LenovoHelper.Taskbar", ExeName = "LenovoHelperTaskbar";
    /// <summary>Sent by the bar when the person turns it off from its own menu.</summary>
    public const string TurnOff = "off";

    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--watch", var process] && int.TryParse(process, out int id)) { Watch(id); return; }

        using var single = new Mutex(true, @"Local\LenovoHelper.Taskbar", out bool first);
        if (!first) return;
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        // Without Lenovo Helper the Windows taskbar is left alone.
        try { pipe.Connect(5000); }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { return; }

        ApplicationConfiguration.Initialize();
        // The watchdog has to be running before anything is hidden.
        using (Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--watch", Environment.ProcessId.ToString()]))) { }
        using var bar = new BarForm(Theme.Of(Theme.DarkTaskbar()), Pin.Read());
        bar.TurnOffRequested += () =>
        {
            try { pipe.Write(System.Text.Encoding.UTF8.GetBytes(TurnOff + "\n")); }
            catch (IOException) { }
            bar.Close();
        };
        bar.Shown += async (_, _) =>
        {
            bar.Replace();
            var buffer = new byte[64];
            try { while (await pipe.ReadAsync(buffer) > 0) { } }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
            if (!bar.IsDisposed) bar.Close();
        };
        try { Application.Run(bar); }
        finally { WindowsTaskbar.Show(); }
    }

    /// <summary>A second copy of this program that only waits, then makes sure the Windows taskbar is back.</summary>
    static void Watch(int id)
    {
        try
        {
            using var bar = Process.GetProcessById(id);
            bar.WaitForExit();
        }
        catch (ArgumentException) { }
        WindowsTaskbar.Show();
    }
}
