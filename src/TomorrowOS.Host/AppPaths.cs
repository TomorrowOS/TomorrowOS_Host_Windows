namespace TomorrowOS.Host;

internal static class AppPaths
{
    public static string ProgramDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TomorrowOSHost");

    public static string StorageRoot => Path.Combine(ProgramDataRoot, "storage");

    public static string PackagesRoot => Path.Combine(ProgramDataRoot, "packages");

    public static string LauncherFile => Path.Combine(ProgramDataRoot, "launcher.json");

    public static string HeartbeatFile => Path.Combine(ProgramDataRoot, "host.heartbeat");

    public static string StopFlagFile => Path.Combine(ProgramDataRoot, "host.stop");

    public static string WebViewFolder => Path.Combine(ProgramDataRoot, "webview2");

    public static string WwwRoot => Path.Combine(AppContext.BaseDirectory, "wwwroot");

    public static string LogDirectory
    {
        get
        {
            var path = Path.Combine(ProgramDataRoot, "logs");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(ProgramDataRoot);
        Directory.CreateDirectory(StorageRoot);
        Directory.CreateDirectory(PackagesRoot);
        Directory.CreateDirectory(Path.Combine(StorageRoot, "downloads", "tomorrowos", "staging"));
        Directory.CreateDirectory(Path.Combine(StorageRoot, "downloads", "tomorrowos", "guest"));
        Directory.CreateDirectory(LogDirectory);
    }

    /// <summary>
    /// Per-user stop flag. Always writable, even when ProgramData files were created by an
    /// elevated installer and the Host is running without administrator rights.
    /// </summary>
    public static string UserStopFlagFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TomorrowOSHost", "host.stop");

    public static void WriteStopFlag()
    {
        var stamp = DateTime.UtcNow.ToString("O");
        var written = false;
        try
        {
            EnsureDirectories();
            File.WriteAllText(StopFlagFile, stamp);
            written = true;
        }
        catch
        {
            // Not writable (non-elevated Host, files owned by the elevated installer).
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(UserStopFlagFile)!);
            File.WriteAllText(UserStopFlagFile, stamp);
            written = true;
        }
        catch
        {
            // ignore
        }

        if (!written)
        {
            throw new IOException("Could not write the stop flag.");
        }
    }

    public static void ClearStopFlags()
    {
        foreach (var path in new[] { StopFlagFile, UserStopFlagFile })
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // ignore
            }
        }
    }
}
