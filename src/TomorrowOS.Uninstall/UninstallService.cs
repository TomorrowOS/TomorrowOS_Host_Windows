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

        var self = Environment.ProcessPath ?? "";
        foreach (var file in Directory.GetFiles(installDir, "*", SearchOption.AllDirectories))
        {
            if (string.Equals(file, self, StringComparison.OrdinalIgnoreCase)) continue;
            TryDeleteFile(file);
        }

        try
        {
            Directory.Delete(installDir, recursive: true);
        }
        catch
        {
            // leftover empty folders are harmless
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
