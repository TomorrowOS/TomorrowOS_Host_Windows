namespace TomorrowOS.Setup;

internal sealed class InstallRequest
{
    public string InstallDir { get; set; } = @"C:\Program Files\TomorrowOS Host";
    public string RuntimeUrl { get; set; } = "";
    public string AppSourceUrl { get; set; } = "";
    public bool UseBuiltinApp { get; set; } = true;
    public string AppName { get; set; } = "TomorrowOS";
    public string LogoUrl { get; set; } = "";
    public string SupportText { get; set; } = "";
    public string PairingHeadline { get; set; } = "";
    public string PairingInstructions { get; set; } = "";
    public string CmsEndpoint { get; set; } = "";
    public string Orientation { get; set; } = "landscape";
    public int DisplayIndex { get; set; }
    public string ContentFit { get; set; } = "cover";
    public string Passcode { get; set; } = "";
    public string SetupType { get; set; } = "standard";
    public string Role { get; set; } = "dedicated";
    public bool AutoStart { get; set; } = true;
    public bool StartWatchdog { get; set; } = true;
    public bool HideNotifications { get; set; }
    public string TimeZone { get; set; } = "";
    public string MaintenanceWindow { get; set; } = "";
    public bool CreateDesktopShortcut { get; set; } = true;
    public bool DisableScreensaver { get; set; }
    public bool PreventDisplayOff { get; set; }
    public bool DisableSleep { get; set; }
    public bool DisableHibernate { get; set; }
    public bool HideCursorDuringPlayback { get; set; }
    public bool HideTaskbarDuringPlayback { get; set; }
    public bool DisableGameOverlays { get; set; }
    public bool ConfigureWindowsUpdate { get; set; }
}
