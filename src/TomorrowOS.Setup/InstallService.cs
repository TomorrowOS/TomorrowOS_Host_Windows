using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace TomorrowOS.Setup;

internal readonly record struct InstallResult(bool Ok, string Message);

internal static class InstallService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static bool HasSilentSwitch(string[] args) =>
        args.Any(arg => arg.Equals("/silent", StringComparison.OrdinalIgnoreCase));

    public static InstallRequest FromArgs(string[] args)
    {
        string Value(string name)
        {
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            }

            return "";
        }

        var builtinFlag = args.Any(arg => arg.Equals("/builtin", StringComparison.OrdinalIgnoreCase));
        var app = Value("/app");
        var installDir = Value("/dir");
        return new InstallRequest
        {
            InstallDir = string.IsNullOrWhiteSpace(installDir) ? DefaultInstallDir : installDir,
            RuntimeUrl = Value("/runtime"),
            AppSourceUrl = app,
            UseBuiltinApp = builtinFlag || string.IsNullOrWhiteSpace(app),
            AppName = string.IsNullOrWhiteSpace(Value("/name")) ? "TomorrowOS" : Value("/name"),
            LogoUrl = Value("/logo"),
            SupportText = Value("/support"),
            PairingHeadline = Value("/pairingHeadline"),
            PairingInstructions = Value("/pairingInstructions"),
            CmsEndpoint = CleanCms(Value("/cms")),
            Orientation = string.IsNullOrWhiteSpace(Value("/orientation")) ? "landscape" : Value("/orientation"),
            DisplayIndex = int.TryParse(Value("/display"), out var display) ? Math.Max(0, display) : 0,
            ContentFit = string.IsNullOrWhiteSpace(Value("/fit")) ? "cover" : Value("/fit"),
            Passcode = Value("/passcode"),
            AutoStart = !args.Any(arg => arg.Equals("/noautostart", StringComparison.OrdinalIgnoreCase))
        };
    }

    public static InstallResult ApplySavedSignage()
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "TomorrowOSHost",
                "launcher.json");
            if (!File.Exists(path))
            {
                return new InstallResult(false, "No saved launcher configuration was found.");
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            bool Flag(string name, bool fallback)
            {
                if (!root.TryGetProperty(name, out var value)) return fallback;
                return value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => fallback
                };
            }

            var request = new InstallRequest
            {
                Role = root.TryGetProperty("role", out var role) && role.ValueKind == JsonValueKind.String ? role.GetString() ?? "dedicated" : "dedicated",
                TimeZone = root.TryGetProperty("timeZone", out var zone) && zone.ValueKind == JsonValueKind.String ? zone.GetString() ?? "" : "",
                MaintenanceWindow = root.TryGetProperty("maintenanceWindow", out var window) && window.ValueKind == JsonValueKind.String ? window.GetString() ?? "" : "",
                AutoStart = Flag("autoStart", true),
                StartWatchdog = Flag("startWatchdog", true),
                HideNotifications = Flag("hideNotifications", true),
                DisableScreensaver = Flag("disableScreensaver", false),
                PreventDisplayOff = Flag("preventDisplayOff", false),
                DisableSleep = Flag("disableSleep", false),
                DisableHibernate = Flag("disableHibernate", false),
                DisableGameOverlays = Flag("disableGameOverlays", false),
                ConfigureWindowsUpdate = Flag("configureWindowsUpdate", false)
            };
            WindowsSignage.Apply(request, null);
            if (!string.Equals(request.Role, "shared", StringComparison.OrdinalIgnoreCase))
            {
                WindowsSignage.TryApplyTimeZone(request.TimeZone);
            }

            return new InstallResult(true, "Windows signage settings were applied.");
        }
        catch (Exception ex)
        {
            return new InstallResult(false, ex.Message);
        }
    }

    public static InstallResult Install(InstallRequest request)
    {
        try
        {
            InstallCore(request, launch: true, log: null);
            return new InstallResult(true, "TomorrowOS Host will start with this Windows user and keep the saved runtime and application.");
        }
        catch (Exception ex)
        {
            return new InstallResult(false, ex.Message);
        }
    }

    public static void InstallCore(InstallRequest request, bool launch, Action<string, string>? log)
    {
        Validate(request);
        var source = PublishedFolder();
        var installDir = string.IsNullOrWhiteSpace(request.InstallDir) ? DefaultInstallDir : request.InstallDir.Trim();
        request.InstallDir = installDir;
        log?.Invoke("Copying TomorrowOS Host to " + installDir, "info");
        var installedFiles = CopyPublishedFolder(source, installDir);
        log?.Invoke("Writing launcher configuration", "info");
        WriteLauncher(request);
        WriteBuiltinConfig(installDir, request);
        WriteInstallManifest(installDir, installedFiles);
        WindowsSignage.Apply(request, log);
        RegisterStartup(request, log);
        RegisterUninstallEntry(request, log);

        if (launch)
        {
            Launch(request);
        }
    }

    public static void FinalizeAndLaunch(InstallRequest request)
    {
        request.CmsEndpoint = CleanCms(request.CmsEndpoint);
        Validate(request);
        WriteLauncher(request);
        WriteBuiltinConfig(request.InstallDir, request);
        if (!string.Equals(request.Role, "shared", StringComparison.OrdinalIgnoreCase))
        {
            WindowsSignage.TryApplyTimeZone(request.TimeZone);
        }

        if (request.ConfigureWindowsUpdate)
        {
            WindowsSignage.ApplyWindowsUpdate(request.MaintenanceWindow);
        }

        if (request.CreateDesktopShortcut)
        {
            TryCreateDesktopShortcut(Path.Combine(request.InstallDir, "TomorrowOS.Host.exe"));
        }

        Launch(request);
    }

    private static void RegisterUninstallEntry(InstallRequest request, Action<string, string>? log)
    {
        var uninstaller = Path.Combine(request.InstallDir, "TomorrowOS.Uninstall.exe");
        if (!File.Exists(uninstaller))
        {
            log?.Invoke("TomorrowOS.Uninstall.exe was not found, so no Apps & features entry was added", "warn");
            return;
        }

        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\TomorrowOSHost");
            key?.SetValue("DisplayName", "TomorrowOS Host");
            key?.SetValue("DisplayVersion", "1.0.0");
            key?.SetValue("Publisher", "TomorrowOS");
            key?.SetValue("InstallLocation", request.InstallDir);
            key?.SetValue("DisplayIcon", Path.Combine(request.InstallDir, "TomorrowOS.Host.exe"));
            key?.SetValue("UninstallString", "\"" + uninstaller + "\"");
            key?.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key?.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            log?.Invoke("Added TomorrowOS Host to Apps & features", "ok");
        }
        catch (Exception ex)
        {
            log?.Invoke("Could not add the Apps & features entry: " + ex.Message, "warn");
        }
    }

    private static void RegisterStartup(InstallRequest request, Action<string, string>? log)
    {
        var watchdog = Path.Combine(request.InstallDir, "TomorrowOS.Watchdog.exe");
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (request.AutoStart)
        {
            if (!File.Exists(watchdog))
            {
                throw new InvalidOperationException("TomorrowOS.Watchdog.exe was not found in " + request.InstallDir);
            }

            key?.SetValue("TomorrowOSHostWatchdog", "\"" + watchdog + "\"");
            log?.Invoke("Registered startup for TomorrowOS.Watchdog.exe", "ok");
            return;
        }

        key?.DeleteValue("TomorrowOSHostWatchdog", throwOnMissingValue: false);
        log?.Invoke("Removed startup registration", "info");
    }

    public const string DefaultInstallDir = @"C:\Program Files\TomorrowOS Host";

    /// <summary>
    /// The files to install. In the shareable TomorrowOS-Windows-Setup.exe they are packed inside the exe and
    /// extracted to a temporary folder next to AppContext.BaseDirectory\payload. The other locations let a
    /// build\windows folder be run directly while developing.
    /// </summary>
    public static string PublishedFolder()
    {
        var exeFolder = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "";
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "payload"),
            Path.Combine(exeFolder, "payload"),
            Path.Combine(exeFolder, "..", "payload"),
            exeFolder
        };

        foreach (var candidate in candidates)
        {
            try
            {
                var full = Path.GetFullPath(candidate);
                if (File.Exists(Path.Combine(full, "TomorrowOS.Host.exe")))
                {
                    return full;
                }
            }
            catch
            {
                // try the next location
            }
        }

        return Path.Combine(AppContext.BaseDirectory, "payload");
    }

    private static void Launch(InstallRequest request)
    {
        var folder = request.InstallDir;
        var fileName = request.StartWatchdog
            ? Path.Combine(folder, "TomorrowOS.Watchdog.exe")
            : Path.Combine(folder, "TomorrowOS.Host.exe");
        if (!File.Exists(fileName))
        {
            throw new InvalidOperationException(Path.GetFileName(fileName) + " was not found in " + folder);
        }

        foreach (var name in new[] { "TomorrowOS.Host", "TomorrowOS.Watchdog" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* the new watchdog starts a clean host */ }
            }
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = folder,
            UseShellExecute = true
        });
    }

    private static void Validate(InstallRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.RuntimeUrl) && !IsHttp(request.RuntimeUrl))
        {
            throw new InvalidOperationException("Runtime address must start with http:// or https://.");
        }

        if (!request.UseBuiltinApp && !IsHttp(request.AppSourceUrl))
        {
            throw new InvalidOperationException("Application source must start with http:// or https://, or choose the built-in player.");
        }

        if (!string.IsNullOrWhiteSpace(request.CmsEndpoint) && !IsHttp(request.CmsEndpoint))
        {
            throw new InvalidOperationException("CMS address must start with http:// or https://.");
        }
    }

    private static void WriteLauncher(InstallRequest request)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TomorrowOSHost");
        Directory.CreateDirectory(root);
        var payload = new
        {
            configured = true,
            runtimeUrl = request.RuntimeUrl.Trim(),
            appSourceUrl = request.UseBuiltinApp ? "" : request.AppSourceUrl.Trim(),
            useBuiltinApp = request.UseBuiltinApp || string.IsNullOrWhiteSpace(request.AppSourceUrl),
            appName = string.IsNullOrWhiteSpace(request.AppName) ? "TomorrowOS" : request.AppName.Trim(),
            logoUrl = request.LogoUrl.Trim(),
            supportText = request.SupportText.Trim(),
            pairingHeadline = request.PairingHeadline.Trim(),
            pairingInstructions = request.PairingInstructions.Trim(),
            cmsEndpoint = CleanCms(request.CmsEndpoint),
            installDir = request.InstallDir,
            orientation = request.Orientation,
            displayIndex = request.DisplayIndex,
            contentFit = request.ContentFit,
            setupType = request.SetupType,
            role = request.Role,
            maintenancePasscodeHash = string.IsNullOrEmpty(request.Passcode)
                ? ""
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("tomorrowos:" + request.Passcode))),
            timeZone = request.TimeZone,
            maintenanceWindow = request.MaintenanceWindow,
            autoStart = request.AutoStart,
            startWatchdog = request.StartWatchdog,
            hideNotifications = request.HideNotifications,
            disableScreensaver = request.DisableScreensaver,
            preventDisplayOff = request.PreventDisplayOff,
            disableSleep = request.DisableSleep,
            disableHibernate = request.DisableHibernate,
            hideCursorDuringPlayback = request.HideCursorDuringPlayback,
            hideTaskbarDuringPlayback = request.HideTaskbarDuringPlayback,
            disableGameOverlays = request.DisableGameOverlays,
            configureWindowsUpdate = request.ConfigureWindowsUpdate,
            configuredAt = DateTime.UtcNow.ToString("O")
        };
        File.WriteAllText(Path.Combine(root, "launcher.json"), JsonSerializer.Serialize(payload, JsonOptions));
        GrantUsersModify(root);
        TryDelete(Path.Combine(root, "host.stop"));
        TryDelete(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TomorrowOSHost", "host.stop"));
    }

    /// <summary>
    /// Setup runs elevated, so everything it creates under ProgramData is read-only for a normal
    /// (non-elevated) Host. Grant Users Modify so the Host can write heartbeat/stop/launcher/storage.
    /// </summary>
    private static void GrantUsersModify(string root)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "icacls.exe",
                Arguments = $"\"{root}\" /grant *S-1-5-32-545:(OI)(CI)M /T /C /Q",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p == null) return;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit(30000);
        }
        catch
        {
            // best effort
        }
    }

    private static void WriteBuiltinConfig(string installDir, InstallRequest request)
    {
        var builtin = Path.Combine(installDir, "wwwroot", "builtin");
        if (!File.Exists(Path.Combine(builtin, "index.html")))
        {
            return;
        }

        var cms = CleanCms(request.CmsEndpoint).Replace("\\", "\\\\").Replace("\"", "\\\"");
        var orientation = (string.IsNullOrWhiteSpace(request.Orientation) ? "landscape" : request.Orientation).Replace("\"", "");
        var fit = (string.IsNullOrWhiteSpace(request.ContentFit) ? "cover" : request.ContentFit).Replace("\"", "");
        File.WriteAllText(
            Path.Combine(builtin, "config.js"),
            "window.TOMORROWOS_CONFIG = {\n" +
            $"  cmsEndpoint: \"{cms}\",\n" +
            $"  orientation: \"{orientation}\",\n" +
            $"  contentFit: \"{fit}\",\n" +
            $"  displayIndex: {Math.Max(0, request.DisplayIndex)}\n" +
            "};\n");
    }

    private static List<string> CopyPublishedFolder(string source, string destination)
    {
        var copied = new List<string>();
        var sourceFull = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var destFull = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(sourceFull, destFull, StringComparison.OrdinalIgnoreCase))
        {
            return copied;
        }

        if (destFull.StartsWith(sourceFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Install location cannot be inside the folder that contains Setup.");
        }

        if (!File.Exists(Path.Combine(sourceFull, "TomorrowOS.Host.exe")))
        {
            throw new InvalidOperationException(
                "The TomorrowOS Host files were not found inside Setup. Build the shareable installer with build.ps1 and run TomorrowOS-Windows-Setup.exe.");
        }

        try
        {
            Directory.CreateDirectory(destFull);
            foreach (var dir in Directory.EnumerateDirectories(sourceFull, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(destFull, Path.GetRelativePath(sourceFull, dir)));
            }

            foreach (var file in Directory.EnumerateFiles(sourceFull, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(sourceFull, file);
                var target = Path.Combine(destFull, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
                copied.Add(rel.Replace('\\', '/'));
            }
        }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                "Access denied writing to \"" + destFull + "\". Run TomorrowOS-Windows-Setup.exe as administrator, or choose a folder you can write to.");
        }

        return copied;
    }

    private static void WriteInstallManifest(string installDir, List<string> installedFiles)
    {
        try
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "TomorrowOSHost");
            Directory.CreateDirectory(root);

            var files = new HashSet<string>(installedFiles, StringComparer.OrdinalIgnoreCase);
            if (File.Exists(Path.Combine(installDir, "wwwroot", "builtin", "config.js")))
            {
                files.Add("wwwroot/builtin/config.js");
            }

            var payload = new
            {
                installDir = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                files = files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray()
            };

            File.WriteAllText(
                Path.Combine(root, "install-manifest.json"),
                JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // best effort; Uninstall still has a safe fallback
        }
    }

    private static void TryCreateDesktopShortcut(string hostExe)
    {
        if (!File.Exists(hostExe))
        {
            return;
        }

        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(Path.Combine(desktop, "TomorrowOS Host.lnk"));
            shortcut.TargetPath = hostExe;
            shortcut.WorkingDirectory = Path.GetDirectoryName(hostExe);
            shortcut.Save();
        }
        catch
        {
            // A missing shortcut does not undo the installation.
        }
    }

    private static string CleanCms(string value)
    {
        var text = value.Trim();
        if (text.Equals("https://", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("http://", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("https:", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("http:", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        return text;
    }

    private static bool IsHttp(string value)
    {
        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
               !string.IsNullOrWhiteSpace(uri.Host);
    }

    private static void TryDelete(string path)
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
