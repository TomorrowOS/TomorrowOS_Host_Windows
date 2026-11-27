using System.Text.Json;
using System.Text.Json.Serialization;

namespace TomorrowOS.Host;

internal sealed class LauncherConfig
{
    public const string DefaultRuntimeUrl = "https://tmr.sh/runtime";
    public const string BundledRuntimeVersion = "1.2.3";

    public bool Configured { get; set; }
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
    public string MaintenancePasscodeHash { get; set; } = "";
    public string ConfiguredAt { get; set; } = "";
    public bool ReplaceBranding { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = true
    };

    public static LauncherConfig Load()
    {
        try
        {
            if (!File.Exists(AppPaths.LauncherFile))
            {
                return new LauncherConfig();
            }

            var parsed = JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(AppPaths.LauncherFile), JsonOptions);
            return parsed ?? new LauncherConfig();
        }
        catch
        {
            return new LauncherConfig();
        }
    }

    public void Save()
    {
        AppPaths.EnsureDirectories();
        Configured = true;
        if (string.IsNullOrWhiteSpace(ConfiguredAt))
        {
            ConfiguredAt = DateTime.UtcNow.ToString("O");
        }

        File.WriteAllText(AppPaths.LauncherFile, JsonSerializer.Serialize(this, JsonOptions));
        ApplyBuiltinCms();
    }

    public void ApplyInstalledOverrides()
    {
        ApplyBuiltinCms();
    }

    public void MergeFrom(LauncherConfig incoming)
    {
        Configured = true;
        RuntimeUrl = incoming.RuntimeUrl?.Trim() ?? "";
        AppSourceUrl = incoming.AppSourceUrl?.Trim() ?? "";
        UseBuiltinApp = incoming.UseBuiltinApp || string.IsNullOrWhiteSpace(AppSourceUrl);
        if (UseBuiltinApp)
        {
            AppSourceUrl = "";
        }

        if (incoming.ReplaceBranding)
        {
            if (!string.IsNullOrWhiteSpace(incoming.AppName)) AppName = incoming.AppName.Trim();
            LogoUrl = incoming.LogoUrl?.Trim() ?? "";
            SupportText = incoming.SupportText?.Trim() ?? "";
            PairingHeadline = incoming.PairingHeadline?.Trim() ?? "";
            PairingInstructions = incoming.PairingInstructions?.Trim() ?? "";
        }

        if (!string.IsNullOrWhiteSpace(incoming.CmsEndpoint)) CmsEndpoint = incoming.CmsEndpoint.Trim();
        ConfiguredAt = DateTime.UtcNow.ToString("O");
    }

    public object ToClient()
    {
        return new
        {
            configured = Configured,
            runtimeUrl = RuntimeUrl ?? "",
            appSourceUrl = UseBuiltinApp ? "" : (AppSourceUrl ?? ""),
            useBuiltinApp = UseBuiltinApp || string.IsNullOrWhiteSpace(AppSourceUrl),
            defaultRuntimeUrl = DefaultRuntimeUrl,
            bundledRuntimeVersion = BundledRuntimeVersion,
            branding = new
            {
                appName = string.IsNullOrWhiteSpace(AppName) ? "TomorrowOS" : AppName,
                logoUrl = LogoUrl ?? "",
                supportText = SupportText ?? "",
                pairingHeadline = PairingHeadline ?? "",
                pairingInstructions = PairingInstructions ?? ""
            },
            cmsEndpoint = CmsEndpoint ?? ""
        };
    }

    private void ApplyBuiltinCms()
    {
        if (string.IsNullOrWhiteSpace(CmsEndpoint))
        {
            return;
        }

        var builtinDir = Path.Combine(AppPaths.WwwRoot, "builtin");
        if (!Directory.Exists(builtinDir))
        {
            return;
        }

        var escaped = CmsEndpoint.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var orientation = string.IsNullOrWhiteSpace(Orientation) ? "landscape" : Orientation.Replace("\"", "");
        var fit = string.IsNullOrWhiteSpace(ContentFit) ? "cover" : ContentFit.Replace("\"", "");
        var content =
            "window.TOMORROWOS_CONFIG = {\n" +
            $"  cmsEndpoint: \"{escaped}\",\n" +
            $"  orientation: \"{orientation}\",\n" +
            $"  contentFit: \"{fit}\",\n" +
            $"  displayIndex: {Math.Max(0, DisplayIndex)}\n" +
            "};\n";
        File.WriteAllText(Path.Combine(builtinDir, "config.js"), content);
    }
}
