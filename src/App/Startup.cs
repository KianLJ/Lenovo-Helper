using System.Diagnostics;

namespace LenovoHelper;

/// <summary>The sign-in task made by install.ps1. It starts the app with admin rights and no prompt.</summary>
static class Startup
{
    const string TaskName = "LenovoHelper";

    /// <summary>Null when the app isn't installed, so there is no task to switch.</summary>
    public static bool? IsOn()
    {
        var (code, xml) = Run("/query", "/tn", TaskName, "/xml");
        if (code != 0) return null;
        return !xml[xml.IndexOf("<Settings>", StringComparison.Ordinal)..].Contains("<Enabled>false</Enabled>");
    }

    public static bool Set(bool on) => Run("/change", "/tn", TaskName, on ? "/enable" : "/disable").Code == 0;

    static (int Code, string Output) Run(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
        {
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
