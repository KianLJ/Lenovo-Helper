using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using LenovoHelper.Taskbar;

namespace LenovoHelper;

/// <summary>
/// Starts the taskbar program without admin rights and keeps a pipe open to it. Closing the pipe closes the bar. The
/// bar can only send short, fixed words, because any program of this user could connect in its place.
/// </summary>
sealed class TaskbarHost(SynchronizationContext ui, Action? launch = null, string pipeName = Taskbar.Program.PipeName) : IDisposable
{
    const int StartMs = 15_000, StopMs = 5000;

    readonly Action _launch = launch ?? Launch;
    NamedPipeServerStream? _pipe;

    /// <summary>The person turned the bar off from its own menu.</summary>
    public event Action? TurnedOff;
    /// <summary>The bar never started, or stopped by itself.</summary>
    public event Action<string>? Failed;

    public bool Running => _pipe is not null;

    /// <summary>Returns what stops the bar from starting, or null.</summary>
    public string? Start()
    {
        if (Running) return null;
        if (WindowsTaskbar.HidesItself) return "Turn off \"Automatically hide the taskbar\" in Windows Settings first";
        try
        {
            var access = new PipeSecurity();
            access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            access.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
            _pipe = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, access);
            _launch();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Close();
            return $"The taskbar couldn't start: {e.Message}";
        }
        _ = Listen(_pipe);
        return null;
    }

    // Explorer passes the request to the desktop's own process, which has no admin rights, so the bar gets none either.
    static void Launch()
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var _ = Process.Start(explorer, $"\"{Path.Combine(AppContext.BaseDirectory, Taskbar.Program.ExeName + ".exe")}\"");
    }

    async Task Listen(NamedPipeServerStream pipe)
    {
        string? problem = "The taskbar didn't start.";
        try
        {
            using (var timeout = new CancellationTokenSource(StartMs)) await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            problem = "The taskbar stopped, so the Windows one is back.";
            // A fixed size keeps a stray program from sending an endless line.
            var buffer = new byte[64];
            for (int length; (length = await pipe.ReadAsync(buffer).ConfigureAwait(false)) > 0;)
                if (System.Text.Encoding.UTF8.GetString(buffer, 0, length).Trim() == Taskbar.Program.TurnOff) { problem = null; break; }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        ui.Post(_ =>
        {
            // Replaced or already closed means it was stopped on purpose.
            if (_pipe != pipe) return;
            Close();
            // The bar and its watchdog do this too, but both could have been killed.
            WindowsTaskbar.Show();
            if (problem is null) TurnedOff?.Invoke();
            else Failed?.Invoke(problem);
        }, null);
    }

    void Close()
    {
        _pipe?.Dispose();
        _pipe = null;
    }

    /// <summary>Waits for the bar to be gone, because an update can't replace a running program.</summary>
    public void Stop()
    {
        if (!Running) return;
        Close();
        var clock = Stopwatch.StartNew();
        foreach (var bar in Process.GetProcessesByName(Taskbar.Program.ExeName))
            using (bar)
                try { bar.WaitForExit((int)Math.Max(0, StopMs - clock.ElapsedMilliseconds)); }
                catch (System.ComponentModel.Win32Exception) { }
        WindowsTaskbar.Show();
    }

    public void Dispose() => Stop();
}
