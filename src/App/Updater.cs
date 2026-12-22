using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace LenovoHelper;

sealed record Release(Version Version, string Url, string Sha256);

/// <summary>
/// Installs new releases from GitHub. Everything is unpacked inside Program Files, where only admin programs can
/// write, so nothing else can swap a file before it runs as admin. The checksum catches damaged downloads; trust
/// in the release itself rests on the GitHub account.
/// </summary>
static class Updater
{
    const string Repo = "KianLJ/Lenovo-Helper", Asset = "LenovoHelper.zip", Exe = "LenovoHelper.exe";
    const long MaxBytes = 100_000_000;

    static readonly string Target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Lenovo Helper");
    static readonly string Staged = Target + ".new", Backup = Target + ".old";

    public static Version Current { get; } = Trim(typeof(Updater).Assembly.GetName().Version!);
    public static bool IsInstalled => IsRunningFrom(Target);

    static bool IsRunningFrom(string folder) => string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), folder, StringComparison.OrdinalIgnoreCase);
    static Version Trim(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    static HttpClient Client()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LenovoHelper");
        return client;
    }

    /// <summary>The newest release, or null if this version is up to date.</summary>
    public static async Task<Release?> Check()
    {
        using var client = Client();
        return Parse(await client.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"), Current);
    }

    public static Release? Parse(string json, Version current)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version) || (version = Trim(version)) <= current) return null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != Asset) continue;
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            if (url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase) && digest.StartsWith("sha256:"))
                return new Release(version, url, digest["sha256:".Length..]);
        }
        return null;
    }

    /// <summary>Downloads, checks and unpacks a release, ready for <see cref="StartInstall"/>.</summary>
    public static async Task Download(Release release)
    {
        if (Directory.Exists(Staged)) Directory.Delete(Staged, true);
        Directory.CreateDirectory(Staged);
        var zip = Path.Combine(Staged, Asset);
        using (var client = Client())
        using (var response = await client.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is not (> 0 and <= MaxBytes)) throw new InvalidDataException("The update has an unexpected size.");
            await using var file = File.Create(zip);
            await response.Content.CopyToAsync(file);
        }
        await using (var file = File.OpenRead(zip))
            if (!Convert.ToHexString(await SHA256.HashDataAsync(file)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The update didn't match its checksum.");
        ZipFile.ExtractToDirectory(zip, Staged);
        File.Delete(zip);
        if (!Version.TryParse(FileVersionInfo.GetVersionInfo(Path.Combine(Staged, Exe)).FileVersion, out var version) || Trim(version) != release.Version)
            throw new InvalidDataException("The update has the wrong version inside.");
    }

    /// <summary>Starts the new version, which replaces this one as soon as it has quit.</summary>
    public static void StartInstall() => Start(Staged, "--replace", Environment.ProcessId.ToString());

    static Process Start(string folder, params string[] arguments) =>
        Process.Start(new ProcessStartInfo(Path.Combine(folder, Exe), arguments) { WorkingDirectory = folder })!;

    /// <summary>Runs in the new version's temporary folder. Puts the old version back if the new one can't be copied or crashes at once.</summary>
    public static void Replace(int oldProcess)
    {
        if (!IsRunningFrom(Staged)) return;
        try
        {
            using var old = Process.GetProcessById(oldProcess);
            if (!old.WaitForExit(30_000)) return;
        }
        catch (ArgumentException) { }

        if (Swap(Target, Staged, Backup))
        {
            using var started = Start(Target, "--updated");
            const int crashWindowMs = 10_000;
            if (!started.WaitForExit(crashWindowMs) || started.ExitCode == 0) return;
            Restore(Target, Backup);
        }
        Start(Target, "--update-failed", Current.ToString()).Dispose();
    }

    /// <summary>Returns false, with the target as it was, if the copy fails.</summary>
    public static bool Swap(string target, string source, string backup)
    {
        try
        {
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            MoveWhenFree(target, backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        try
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(target, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Restore(target, backup);
            return false;
        }
    }

    public static void Restore(string target, string backup)
    {
        if (Directory.Exists(target)) Directory.Delete(target, true);
        Directory.Move(backup, target);
    }

    // Files can stay locked for a moment after a program quits, for example by a virus scanner.
    static void MoveWhenFree(string from, string to)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { Directory.Move(from, to); return; }
            catch (IOException) when (attempt < 10) { Thread.Sleep(500); }
        }
    }

    /// <summary>Removes what an earlier update left behind.</summary>
    public static void CleanUp()
    {
        if (!IsInstalled) return;
        foreach (var folder in new[] { Staged, Backup })
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
