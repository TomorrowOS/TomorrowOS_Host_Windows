using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using TomorrowOS.Setup;

namespace TomorrowOS.Uninstall;

internal static class UninstallService
{
    private const string RunValueName = "TomorrowOSHostWatchdog";
    private const string UninstallKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\TomorrowOSHost";

    public static string ProgramDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TomorrowOSHost");

    public static string LocalAppDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TomorrowOSHost");

    /// <summary>
    /// Finds the folder Setup installed into. launcher.json is preferred so running this file from the
    /// published folder never deletes that folder.
    /// </summary>
    public static string? ResolveInstallDir(string? explicitDir)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitDir)) candidates.Add(explicitDir);

        try
        {
            var launcher = Path.Combine(ProgramDataRoot, "launcher.json");
            if (File.Exists(launcher))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(launcher));
                if (doc.RootElement.TryGetProperty("installDir", out var value) && value.ValueKind == JsonValueKind.String)
                {
                    var saved = value.GetString();
                    if (!string.IsNullOrWhiteSpace(saved)) candidates.Add(saved);
                }
            }
        }
        catch
        {
            // fall through to the other candidates
        }

        var own = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(own)) candidates.Add(own);

        foreach (var candidate in candidates)
        {
            try
            {
                var full = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (full.Length > 3 && File.Exists(Path.Combine(full, "TomorrowOS.Host.exe")))
                {
                    return full;
                }
            }
            catch
            {
                // try the next candidate
            }
        }

        return null;
    }

    public static void WriteStopFlag()
    {
        try
        {
            Directory.CreateDirectory(ProgramDataRoot);
            File.WriteAllText(Path.Combine(ProgramDataRoot, "host.stop"), DateTime.UtcNow.ToString("O"));
        }
        catch
        {
            // the watchdog is stopped by name below as well
        }
    }

    public static void StopTomorrowOsProcesses()
    {
        foreach (var name in new[] { "TomorrowOS.Watchdog", "TomorrowOS.Host", "TomorrowOS-Windows-Setup" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    if (process.Id == Environment.ProcessId) continue;
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(4000);
                }
                catch
                {
                    // already gone
                }
            }
        }
    }

    public static void RemoveAutoStart()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            key?.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch
        {
            // ignore
        }
    }

    public static void RestoreWindowsSettings()
    {
        try
        {
            WindowsSignage.RestoreAll();
        }
        catch
        {
            // a failed restore must not block the uninstall
        }
    }

    public static void RemoveDesktopShortcut()
    {
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };

        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            TryDeleteFile(Path.Combine(folder, "TomorrowOS Host.lnk"));
        }
    }

    public static void RemoveAppsEntry()
    {
        try
        {
            Registry.LocalMachine.DeleteSubKeyTree(UninstallKeyPath, throwOnMissingSubKey: false);
        }
        catch
        {
            // ignore
        }
    }

    public static void RemoveLocalData()
    {
        DeleteDirectoryBestEffort(ProgramDataRoot);
        DeleteDirectoryBestEffort(LocalAppDataRoot);
    }

    public static void DeleteInstallDir(string installDir)
    {
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
        {
            return;
        }

        var fullInstallDir = Path.GetFullPath(installDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var self = Environment.ProcessPath ?? "";
        var manifestFiles = LoadInstallManifest(fullInstallDir);

        if (manifestFiles != null)
        {
            foreach (var rel in manifestFiles)
            {
                var candidate = Path.GetFullPath(Path.Combine(fullInstallDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!candidate.StartsWith(fullInstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.Equals(candidate, self, StringComparison.OrdinalIgnoreCase)) continue;
                TryDeleteFile(candidate);
            }
        }
        else
        {
            // Fallback for older installs without a manifest: remove only known TomorrowOS files/folders
            // so unrelated user files in the same directory are never touched.
            foreach (var file in Directory.EnumerateFiles(fullInstallDir))
            {
                if (string.Equals(file, self, StringComparison.OrdinalIgnoreCase)) continue;
                var name = Path.GetFileName(file);
                if (name.StartsWith("TomorrowOS.", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "createdump.exe", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "WebView2Loader.dll", StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(file);
                }
            }

            foreach (var folder in new[] { "wwwroot", "runtimes" })
            {
                DeleteDirectoryBestEffort(Path.Combine(fullInstallDir, folder));
            }
        }

        RemoveEmptyDirectoriesBottomUp(fullInstallDir);

        // Only remove installDir itself if it is now completely empty.
        try
        {
            Directory.Delete(fullInstallDir, recursive: false);
        }
        catch
        {
            // Non-empty (user files present) or still holding the running uninstaller: leave it intact.
        }
    }

    private static List<string>? LoadInstallManifest(string fullInstallDir)
    {
        try
        {
            var manifestPath = Path.Combine(ProgramDataRoot, "install-manifest.json");
            if (!File.Exists(manifestPath)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (!doc.RootElement.TryGetProperty("installDir", out var dirEl) || dirEl.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var recordedDir = Path.GetFullPath(dirEl.GetString() ?? "")
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.Equals(recordedDir, fullInstallDir, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (!doc.RootElement.TryGetProperty("files", out var filesEl) || filesEl.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var files = new List<string>();
            foreach (var item in filesEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var rel = item.GetString();
                    if (!string.IsNullOrWhiteSpace(rel)) files.Add(rel);
                }
            }

            return files;
        }
        catch
        {
            return null;
        }
    }

    private static void RemoveEmptyDirectoriesBottomUp(string root)
    {
        try
        {
            var dirs = Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
                .OrderByDescending(d => d.Length);
            foreach (var dir in dirs)
            {
                try
                {
                    Directory.Delete(dir, recursive: false);
                }
                catch
                {
                    // Not empty or locked: keep it.
                }
            }
        }
        catch
        {
            // ignore
        }
    }

    private static void DeleteDirectoryBestEffort(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
        {
            TryDeleteFile(file);
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch
        {
            // ignore
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch
        {
            // locked or already removed
        }
    }
}
