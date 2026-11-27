using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TomorrowOS.Setup;

/// <summary>
/// Applies the Prepare Windows choices the same way TomorrowOS Windows Setup does.
/// Backups live under ProgramData\TomorrowOSHost so a later unchecked option can be undone.
/// </summary>
internal static class WindowsSignage
{
    private const uint SpiSetScreenSaveActive = 0x0011;
    private const uint SpiSetScreenSaveTimeout = 0x000F;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendWinIniChange = 0x02;

    private static readonly string BackupRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "TomorrowOSHost");

    public static void Apply(InstallRequest request, Action<string, string>? log)
    {
        Directory.CreateDirectory(BackupRoot);

        if (request.DisableScreensaver)
        {
            log?.Invoke(request.DisableSleep
                ? "Disabling Windows screen saver…"
                : "Disabling screen saver overlay and keeping idle sleep…", "info");
            ApplyDisableScreensaver(preserveIdleSleep: !request.DisableSleep);
        }
        else
        {
            log?.Invoke("Leaving Windows screen saver enabled…", "info");
            RestoreScreensaver();
        }

        if (request.PreventDisplayOff)
        {
            log?.Invoke("Preventing automatic screen turn-off…", "info");
            ApplyPreventDisplayOff();
        }
        else
        {
            log?.Invoke("Restoring Windows screen turn-off…", "info");
            RestoreDisplayOff();
        }

        if (request.DisableSleep)
        {
            log?.Invoke("Disabling Windows sleep…", "info");
            ApplyDisableSleep();
        }
        else
        {
            log?.Invoke("Restoring Windows sleep…", "info");
            RestoreSleep();
        }

        if (request.DisableHibernate)
        {
            log?.Invoke("Disabling Windows hibernation…", "info");
            ApplyDisableHibernate();
        }
        else
        {
            log?.Invoke("Restoring Windows hibernation…", "info");
            RestoreHibernate();
        }

        if (request.DisableGameOverlays)
        {
            log?.Invoke("Disabling fullscreen game overlays…", "info");
            ApplyDisableGameOverlays();
        }
        else
        {
            log?.Invoke("Restoring fullscreen game overlays…", "info");
            RestoreGameOverlays();
        }

        if (request.HideNotifications)
        {
            log?.Invoke("Hiding Windows notifications…", "info");
            ApplyHideNotifications();
        }
        else
        {
            log?.Invoke("Restoring Windows notifications…", "info");
            RestoreNotifications();
        }

        if (request.ConfigureWindowsUpdate)
        {
            log?.Invoke("Configuring the Windows Update maintenance window…", "info");
            ApplyWindowsUpdate(request.MaintenanceWindow);
        }
        else
        {
            log?.Invoke("Restoring Windows Update settings…", "info");
            RestoreWindowsUpdate();
        }
    }

    /// <summary>Undoes every Prepare Windows change using the values saved before Setup applied them.</summary>
    public static void RestoreAll()
    {
        RestoreScreensaver();
        RestoreDisplayOff();
        RestoreSleep();
        RestoreHibernate();
        RestoreGameOverlays();
        RestoreNotifications();
        RestoreWindowsUpdate();
    }

    public static bool TryApplyTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return false;
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            if (string.Equals(TimeZoneInfo.Local.Id, timeZoneId, StringComparison.OrdinalIgnoreCase)) return true;
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "tzutil.exe",
                Arguments = "/s \"" + timeZoneId.Replace("\"", "") + "\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process == null) return false;
            process.WaitForExit(15000);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyDisableScreensaver(bool preserveIdleSleep)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop");
            key?.SetValue("SCRNSAVE.EXE", "", RegistryValueKind.String);
            key?.SetValue("ScreenSaverIsSecure", "0", RegistryValueKind.String);
            if (preserveIdleSleep)
            {
                key?.SetValue("ScreenSaveActive", "1", RegistryValueKind.String);
            }
            else
            {
                key?.SetValue("ScreenSaveActive", "0", RegistryValueKind.String);
                key?.SetValue("ScreenSaveTimeOut", "0", RegistryValueKind.String);
            }
        }
        catch { /* SystemParametersInfo still applies for this session */ }

        var flags = SpifUpdateIniFile | SpifSendWinIniChange;
        if (preserveIdleSleep)
        {
            Native.SystemParametersInfo(SpiSetScreenSaveActive, 1, IntPtr.Zero, flags);
        }
        else
        {
            Native.SystemParametersInfo(SpiSetScreenSaveTimeout, 0, IntPtr.Zero, flags);
            Native.SystemParametersInfo(SpiSetScreenSaveActive, 0, IntPtr.Zero, flags);
        }
    }

    private static void RestoreScreensaver()
    {
        var flags = SpifUpdateIniFile | SpifSendWinIniChange;
        var timeoutSec = 60;
        var scr = Path.Combine(Environment.SystemDirectory, "scrnsave.scr");
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop");
            if (key != null)
            {
                var existingTimeout = key.GetValue("ScreenSaveTimeOut") as string;
                if (int.TryParse(existingTimeout, out var parsed) && parsed > 0) timeoutSec = parsed;
                key.SetValue("ScreenSaveActive", "1", RegistryValueKind.String);
                key.SetValue("ScreenSaveTimeOut", timeoutSec.ToString(), RegistryValueKind.String);
                key.SetValue("SCRNSAVE.EXE", scr, RegistryValueKind.String);
            }
        }
        catch { /* session apply still runs */ }

        Native.SystemParametersInfo(SpiSetScreenSaveTimeout, (uint)timeoutSec, IntPtr.Zero, flags);
        Native.SystemParametersInfo(SpiSetScreenSaveActive, 1, IntPtr.Zero, flags);
    }

    private static void ApplyPreventDisplayOff()
    {
        SaveDisplayBackup();
        SetDisplayTimeouts(0, 0);
    }

    private static void RestoreDisplayOff()
    {
        var path = Path.Combine(BackupRoot, "display-off-backup.json");
        if (!File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var ac = ReadSec(doc.RootElement, "videoAcSec");
            var dc = ReadSec(doc.RootElement, "videoDcSec");
            if (ac <= 0 && dc <= 0) return;
            if (ac <= 0) ac = dc;
            if (dc <= 0) dc = ac;
            SetDisplayTimeouts(ac, dc);
        }
        catch { /* leave the current plan */ }
    }

    private static void SaveDisplayBackup()
    {
        var path = Path.Combine(BackupRoot, "display-off-backup.json");
        if (File.Exists(path))
        {
            try
            {
                using var existing = JsonDocument.Parse(File.ReadAllText(path));
                if (ReadSec(existing.RootElement, "videoAcSec") > 0 || ReadSec(existing.RootElement, "videoDcSec") > 0) return;
            }
            catch { /* rewrite */ }
        }

        var ac = QueryPowerSeconds("SUB_VIDEO", "VIDEOIDLE", ac: true);
        var dc = QueryPowerSeconds("SUB_VIDEO", "VIDEOIDLE", ac: false);
        if (ac is null && dc is null) return;
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            videoAcSec = ac ?? dc ?? 0,
            videoDcSec = dc ?? ac ?? 0
        }));
    }

    private static void SetDisplayTimeouts(int ac, int dc)
    {
        RunPowerCfg("/SETACVALUEINDEX", "SCHEME_CURRENT", "SUB_VIDEO", "VIDEOIDLE", ac.ToString());
        RunPowerCfg("/SETDCVALUEINDEX", "SCHEME_CURRENT", "SUB_VIDEO", "VIDEOIDLE", dc.ToString());
        RunPowerCfg("/SETACTIVE", "SCHEME_CURRENT");
    }

    private static void ApplyDisableSleep()
    {
        SaveSleepBackup();
        SetSleepTimeouts(0, 0, 0, 0);
    }

    private static void RestoreSleep()
    {
        var path = Path.Combine(BackupRoot, "sleep-timeout-backup.json");
        var standbyAc = 0;
        var standbyDc = 0;
        var unattendAc = 0;
        var unattendDc = 0;
        if (File.Exists(path))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                standbyAc = ReadSec(doc.RootElement, "standbyAcSec");
                standbyDc = ReadSec(doc.RootElement, "standbyDcSec");
                unattendAc = ReadSec(doc.RootElement, "unattendAcSec");
                unattendDc = ReadSec(doc.RootElement, "unattendDcSec");
            }
            catch { /* query live values below */ }
        }

        if (standbyAc <= 0) standbyAc = QueryPowerSeconds("SUB_SLEEP", "STANDBYIDLE", true) ?? 0;
        if (standbyDc <= 0) standbyDc = QueryPowerSeconds("SUB_SLEEP", "STANDBYIDLE", false) ?? 0;
        if (unattendAc <= 0) unattendAc = QueryPowerSeconds("SUB_SLEEP", "UNATTENDSLEEP", true) ?? standbyAc;
        if (unattendDc <= 0) unattendDc = QueryPowerSeconds("SUB_SLEEP", "UNATTENDSLEEP", false) ?? standbyDc;
        if (standbyAc > 0 || standbyDc > 0) SetSleepTimeouts(standbyAc, standbyDc, unattendAc, unattendDc);
    }

    private static void SaveSleepBackup()
    {
        var path = Path.Combine(BackupRoot, "sleep-timeout-backup.json");
        if (File.Exists(path)) return;
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            standbyAcSec = QueryPowerSeconds("SUB_SLEEP", "STANDBYIDLE", true) ?? 0,
            standbyDcSec = QueryPowerSeconds("SUB_SLEEP", "STANDBYIDLE", false) ?? 0,
            unattendAcSec = QueryPowerSeconds("SUB_SLEEP", "UNATTENDSLEEP", true) ?? 0,
            unattendDcSec = QueryPowerSeconds("SUB_SLEEP", "UNATTENDSLEEP", false) ?? 0
        }));
    }

    private static void SetSleepTimeouts(int standbyAc, int standbyDc, int unattendAc, int unattendDc)
    {
        RunPowerCfg("/SETACVALUEINDEX", "SCHEME_CURRENT", "SUB_SLEEP", "STANDBYIDLE", standbyAc.ToString());
        RunPowerCfg("/SETDCVALUEINDEX", "SCHEME_CURRENT", "SUB_SLEEP", "STANDBYIDLE", standbyDc.ToString());
        RunPowerCfg("/SETACVALUEINDEX", "SCHEME_CURRENT", "SUB_SLEEP", "UNATTENDSLEEP", unattendAc.ToString());
        RunPowerCfg("/SETDCVALUEINDEX", "SCHEME_CURRENT", "SUB_SLEEP", "UNATTENDSLEEP", unattendDc.ToString());
        RunPowerCfg("/SETACTIVE", "SCHEME_CURRENT");
    }

    private static void ApplyDisableHibernate()
    {
        SaveHibernateBackup();
        CapturePowerCfg("/hibernate", "off");
        RunPowerCfg("/SETACVALUEINDEX", "SCHEME_CURRENT", "SUB_SLEEP", "HIBERNATEIDLE", "0");
        RunPowerCfg("/SETDCVALUEINDEX", "SCHEME_CURRENT", "SUB_SLEEP", "HIBERNATEIDLE", "0");
        RunPowerCfg("/SETACTIVE", "SCHEME_CURRENT");
    }

    private static void RestoreHibernate()
    {
        var path = Path.Combine(BackupRoot, "hibernate-backup.json");
        if (!File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var enabled = doc.RootElement.TryGetProperty("hibernateEnabled", out var el) && el.ValueKind == JsonValueKind.True;
            CapturePowerCfg("/hibernate", enabled ? "on" : "off");
            if (enabled)
            {
                RunPowerCfg("/SETACVALUEINDEX", "SCHEME_CURRENT", "SUB_SLEEP", "HIBERNATEIDLE", ReadSec(doc.RootElement, "hibernateAcSec").ToString());
                RunPowerCfg("/SETDCVALUEINDEX", "SCHEME_CURRENT", "SUB_SLEEP", "HIBERNATEIDLE", ReadSec(doc.RootElement, "hibernateDcSec").ToString());
                RunPowerCfg("/SETACTIVE", "SCHEME_CURRENT");
            }
        }
        catch { /* leave hibernation as it is */ }
    }

    private static void SaveHibernateBackup()
    {
        var path = Path.Combine(BackupRoot, "hibernate-backup.json");
        if (File.Exists(path)) return;
        var output = CapturePowerCfg("/a");
        var enabled = output.Contains("Hibernate", StringComparison.OrdinalIgnoreCase) &&
                      !output.Contains("has not been enabled", StringComparison.OrdinalIgnoreCase);
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            hibernateEnabled = enabled,
            hibernateAcSec = QueryPowerSeconds("SUB_SLEEP", "HIBERNATEIDLE", true) ?? 0,
            hibernateDcSec = QueryPowerSeconds("SUB_SLEEP", "HIBERNATEIDLE", false) ?? 0
        }));
    }

    private static readonly (string SubKey, string Name)[] GameOverlayKeys =
    {
        (@"System\GameConfigStore", "GameDVR_Enabled"),
        (@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled"),
        (@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled"),
        (@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "GameBarEnabled"),
        (@"Software\Microsoft\GameBar", "AutoGameModeEnabled"),
        (@"Software\Microsoft\GameBar", "AllowAutoGameMode"),
        (@"Software\Microsoft\GameBar", "UseNexusForGameBarEnabled"),
        (@"Software\Microsoft\GameBar", "ShowStartupPanel")
    };

    private static void ApplyDisableGameOverlays()
    {
        SaveGameOverlayBackup();
        foreach (var (subKey, name) in GameOverlayKeys)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(subKey);
                key?.SetValue(name, 0, RegistryValueKind.DWord);
            }
            catch { /* runtime topmost still covers the player */ }
        }

        try
        {
            using var policy = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\GameDVR");
            policy?.SetValue("AllowGameDVR", 0, RegistryValueKind.DWord);
        }
        catch { /* HKLM needs the administrator Setup already requests */ }

        foreach (var name in new[] { "GameBar", "XboxGameBar", "XboxGamingOverlay" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            }
        }
    }

    private static void RestoreGameOverlays()
    {
        var path = Path.Combine(BackupRoot, "game-overlay-backup.json");
        if (!File.Exists(path))
        {
            foreach (var (subKey, name) in GameOverlayKeys)
            {
                try
                {
                    using var key = Registry.CurrentUser.CreateSubKey(subKey);
                    key?.SetValue(name, 1, RegistryValueKind.DWord);
                }
                catch { /* ignore */ }
            }
        }
        else
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var (subKey, name) in GameOverlayKeys)
                {
                    if (!doc.RootElement.TryGetProperty(subKey + "|" + name, out var value) || value.ValueKind == JsonValueKind.Null) continue;
                    using var key = Registry.CurrentUser.CreateSubKey(subKey);
                    key?.SetValue(name, value.GetInt32(), RegistryValueKind.DWord);
                }
            }
            catch { /* ignore */ }
        }

        try
        {
            using var policy = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\GameDVR");
            policy?.SetValue("AllowGameDVR", 1, RegistryValueKind.DWord);
        }
        catch { /* ignore */ }
    }

    private static void SaveGameOverlayBackup()
    {
        var path = Path.Combine(BackupRoot, "game-overlay-backup.json");
        if (File.Exists(path)) return;
        var snapshot = new Dictionary<string, int?>();
        foreach (var (subKey, name) in GameOverlayKeys)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(subKey);
                snapshot[subKey + "|" + name] = key?.GetValue(name) is int i ? i : null;
            }
            catch
            {
                snapshot[subKey + "|" + name] = null;
            }
        }

        File.WriteAllText(path, JsonSerializer.Serialize(snapshot));
    }

    private static void ApplyHideNotifications()
    {
        try
        {
            using var tips = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager");
            tips?.SetValue("SubscribedContent-338389Enabled", 0, RegistryValueKind.DWord);
            tips?.SetValue("SoftLandingEnabled", 0, RegistryValueKind.DWord);
            using var toasts = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings");
            toasts?.SetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED", 0, RegistryValueKind.DWord);
        }
        catch { /* ignore */ }
    }

    private static void RestoreNotifications()
    {
        try
        {
            using var toasts = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings");
            toasts?.SetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED", 1, RegistryValueKind.DWord);
        }
        catch { /* ignore */ }
    }

    private const string UpdateUxKey = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
    private const string UpdateAuKey = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";

    public static void ApplyWindowsUpdate(string? maintenanceWindow)
    {
        if (!TryParseWindow(maintenanceWindow, out var start, out var end))
        {
            start = 120;
            end = 240;
        }

        try
        {
            using var ux = Registry.LocalMachine.CreateSubKey(UpdateUxKey);
            ux?.SetValue("ActiveHoursStart", end, RegistryValueKind.DWord);
            ux?.SetValue("ActiveHoursEnd", start, RegistryValueKind.DWord);
            ux?.SetValue("SmartActiveHours", 0, RegistryValueKind.DWord);
            ux?.SetValue("IsActiveHoursEnabled", 1, RegistryValueKind.DWord);
            using var au = Registry.LocalMachine.CreateSubKey(UpdateAuKey);
            au?.SetValue("AUOptions", 4, RegistryValueKind.DWord);
            au?.SetValue("ScheduledInstallDay", 0, RegistryValueKind.DWord);
            au?.SetValue("ScheduledInstallTime", start / 60, RegistryValueKind.DWord);
            au?.SetValue("NoAutoRebootWithLoggedOnUsers", 1, RegistryValueKind.DWord);
        }
        catch { /* HKLM is available because Setup requests administrator */ }
    }

    private static void RestoreWindowsUpdate()
    {
        try
        {
            Registry.LocalMachine.DeleteSubKeyTree(UpdateAuKey, throwOnMissingSubKey: false);
        }
        catch { /* leave the policy if Windows refuses the delete */ }
    }

    private static bool TryParseWindow(string? input, out int startMinutes, out int endMinutes)
    {
        startMinutes = 0;
        endMinutes = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;
        var normalized = input.Replace('\u2013', '-').Replace('\u2014', '-');
        var parts = normalized.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        return TryParseTime(parts[0], out startMinutes) && TryParseTime(parts[1], out endMinutes) && startMinutes != endMinutes;
    }

    private static bool TryParseTime(string text, out int minutes)
    {
        minutes = 0;
        if (TimeSpan.TryParse(text.Trim(), out var span) && span.TotalMinutes is >= 0 and < 1440)
        {
            minutes = (int)span.TotalMinutes;
            return true;
        }

        var match = Regex.Match(text.Trim(), @"^(\d{1,2}):(\d{2})$");
        if (!match.Success) return false;
        var hours = int.Parse(match.Groups[1].Value);
        var mins = int.Parse(match.Groups[2].Value);
        if (hours is < 0 or > 23 || mins is < 0 or > 59) return false;
        minutes = hours * 60 + mins;
        return true;
    }

    private static int ReadSec(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.TryGetInt32(out var value) ? Math.Max(0, value) : 0;

    private static int? QueryPowerSeconds(string subgroup, string setting, bool ac)
    {
        var output = CapturePowerCfg("/query", "SCHEME_CURRENT", subgroup, setting);
        if (string.IsNullOrWhiteSpace(output)) return null;
        string[] markers = ac
            ? ["Current AC Power Setting Index:", "当前 AC 电源设置索引:", "当前交流电源设置索引:"]
            : ["Current DC Power Setting Index:", "当前 DC 电源设置索引:", "当前直流电源设置索引:"];
        var index = -1;
        foreach (var marker in markers)
        {
            index = output.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index >= 0) break;
        }

        if (index < 0)
        {
            var keys = ac ? new[] { "AC Power Setting", "交流电源" } : new[] { "DC Power Setting", "直流电源" };
            foreach (var line in output.Split('\n'))
            {
                if (!keys.Any(key => line.Contains(key, StringComparison.OrdinalIgnoreCase))) continue;
                var match = Regex.Match(line, @"0x([0-9a-fA-F]+)");
                if (match.Success && int.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out var fromLine))
                {
                    return fromLine;
                }
            }

            return null;
        }

        var slice = output[index..];
        var hexStart = slice.IndexOf("0x", StringComparison.OrdinalIgnoreCase);
        if (hexStart < 0) return null;
        var hex = new string(slice[(hexStart + 2)..].TakeWhile(Uri.IsHexDigit).ToArray());
        return int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var seconds) ? seconds : null;
    }

    private static void RunPowerCfg(params string[] args) => CapturePowerCfg(args);

    private static string CapturePowerCfg(params string[] args)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "powercfg.exe",
                Arguments = string.Join(" ", args),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Default,
                StandardErrorEncoding = Encoding.Default
            });
            if (process == null) return "";
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(15000);
            return output;
        }
        catch
        {
            return "";
        }
    }

    private static class Native
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);
    }
}
