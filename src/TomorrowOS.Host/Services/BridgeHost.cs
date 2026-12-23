using System.Diagnostics;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace TomorrowOS.Host.Services;

internal sealed class BridgeHost
{
    public const string ShellHost = "tomorrowos.host";
    public const string CacheHost = "tomorrowos.cache";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly WebView2 _webView;
    private readonly Window _window;
    private readonly StorageService _storage = new();
    private readonly DownloadService _downloads;
    private readonly PackageService _packages = new();
    private readonly ScreenshotService _screenshots = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private DispatcherTimer? _heartbeatTimer;

    public BridgeHost(WebView2 webView, Window window)
    {
        _webView = webView;
        _window = window;
        _downloads = new DownloadService(_storage);
    }

    public async Task InitializeAsync(bool allowIdleSleep = false, bool allowScreensaver = false, bool hideCursor = false)
    {
        AppPaths.EnsureDirectories();
        WriteHeartbeat();
        var suppressWakeLock = allowIdleSleep || allowScreensaver;
        // The shell is served from https://tomorrowos.host, but on-premise CMS servers are usually
        // plain http/ws on a LAN address. Without this flag Chromium blocks ws:// as mixed content.
        var browserArgs = "--allow-running-insecure-content";
        if (suppressWakeLock)
        {
            browserArgs += " --disable-features=WakeLock,IdleDetection,HardwareMediaKeyHandling";
        }

        var envOptions = new CoreWebView2EnvironmentOptions(browserArgs);
        var userData = Path.Combine(AppPaths.ProgramDataRoot, allowIdleSleep ? "webview2-allow-idle" : "webview2");
        Directory.CreateDirectory(userData);
        var env = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: userData, options: envOptions);
        await _webView.EnsureCoreWebView2Async(env);
        var core = _webView.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.SetVirtualHostNameToFolderMapping(ShellHost, AppPaths.WwwRoot, CoreWebView2HostResourceAccessKind.Allow);
        core.SetVirtualHostNameToFolderMapping(CacheHost, AppPaths.StorageRoot, CoreWebView2HostResourceAccessKind.Allow);
        core.SetVirtualHostNameToFolderMapping(PackageService.PackagesHost, AppPaths.PackagesRoot, CoreWebView2HostResourceAccessKind.Allow);
        core.WebMessageReceived += OnWebMessageReceived;
        // The runtime and the app source are plain static folders (for example https://tmr.sh/runtime) that usually
        // send no CORS headers. A Tizen widget ignores CORS, WebView2 does not, so requests to the configured
        // sources are made by the host and returned with the CORS headers added.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Fetch);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.XmlHttpRequest);
        core.WebResourceRequested += OnWebResourceRequested;
        core.NewWindowRequested += (_, args) => args.Handled = true;
        if (allowIdleSleep)
        {
            const string releaseWakeLock = "(() => { try { if (navigator.wakeLock) navigator.wakeLock.request = async () => { throw new DOMException('blocked', 'NotAllowedError'); }; } catch (_) {} true; })()";
            await core.AddScriptToExecuteOnDocumentCreatedAsync(releaseWakeLock);
        }

        if (hideCursor)
        {
            // Runs in every frame (shell, the app iframe and anything nested in it). The app has its own
            // stylesheet (cursor: pointer, video controls, ...), so a style injected only into the shell
            // page does not cover it. Re-applied in case the app replaces <head> or removes the element.
            const string hideCursorScript = @"(() => {
  const ID = 'tomorrowos-cursor-style';
  const apply = () => {
    const root = document.documentElement;
    if (!root || document.getElementById(ID)) return;
    const s = document.createElement('style');
    s.id = ID;
    s.textContent = '*, *::before, *::after { cursor: none !important; }';
    root.appendChild(s);
  };
  apply();
  document.addEventListener('readystatechange', apply);
  document.addEventListener('DOMContentLoaded', apply);
  setInterval(apply, 1000);
})();";
            await core.AddScriptToExecuteOnDocumentCreatedAsync(hideCursorScript);
        }

        core.Navigate($"https://{ShellHost}/index.html");

        _heartbeatTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _heartbeatTimer.Tick += (_, _) => WriteHeartbeat();
        _heartbeatTimer.Start();
    }

    private static readonly HttpClient SourceHttp = new(new HttpClientHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All
    })
    { Timeout = TimeSpan.FromSeconds(60) };

    private static readonly HashSet<string> SkippedResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Length", "Content-Encoding", "Transfer-Encoding", "Connection", "Keep-Alive",
        "Access-Control-Allow-Origin", "Access-Control-Allow-Headers", "Access-Control-Allow-Methods",
        "Access-Control-Allow-Credentials", "Access-Control-Expose-Headers"
    };

    private const string CorsHeaders =
        "Access-Control-Allow-Origin: *\r\n" +
        "Access-Control-Allow-Methods: GET, HEAD, OPTIONS\r\n" +
        "Access-Control-Allow-Headers: *\r\n" +
        "Access-Control-Expose-Headers: *\r\n";

    private static bool IsConfiguredSource(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        var launcher = LauncherConfig.Load();
        foreach (var raw in new[] { launcher.RuntimeUrl, LauncherConfig.DefaultRuntimeUrl, launcher.AppSourceUrl })
        {
            if (Uri.TryCreate(raw?.Trim(), UriKind.Absolute, out var source)
                && string.Equals(source.Authority, uri.Authority, StringComparison.OrdinalIgnoreCase)
                && source.Scheme == uri.Scheme)
            {
                return true;
            }
        }

        return false;
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;
            if (uri.Host.StartsWith("tomorrowos.", StringComparison.OrdinalIgnoreCase)) return;
            if (!IsConfiguredSource(uri)) return;

            var method = e.Request.Method?.ToUpperInvariant() ?? "GET";
            var env = _webView.CoreWebView2.Environment;
            if (method == "OPTIONS")
            {
                e.Response = env.CreateWebResourceResponse(null, 204, "No Content", CorsHeaders + "Access-Control-Max-Age: 600\r\n");
                return;
            }

            if (method != "GET" && method != "HEAD") return;

            var deferral = e.GetDeferral();
            _ = ProxySourceAsync(e, uri, method, env, deferral);
        }
        catch
        {
            // fall back to the normal network path
        }
    }

    private static async Task ProxySourceAsync(
        CoreWebView2WebResourceRequestedEventArgs e,
        Uri uri,
        string method,
        CoreWebView2Environment env,
        CoreWebView2Deferral deferral)
    {
        try
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), uri);
            request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
            using var response = await SourceHttp.SendAsync(request, HttpCompletionOption.ResponseContentRead).ConfigureAwait(true);
            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(true);

            var headers = new System.Text.StringBuilder();
            foreach (var header in response.Headers.Concat(response.Content.Headers))
            {
                if (SkippedResponseHeaders.Contains(header.Key)) continue;
                headers.Append(header.Key).Append(": ").Append(string.Join(", ", header.Value)).Append("\r\n");
            }

            headers.Append(CorsHeaders);
            e.Response = env.CreateWebResourceResponse(
                new MemoryStream(bytes),
                (int)response.StatusCode,
                response.ReasonPhrase ?? "OK",
                headers.ToString());
        }
        catch (Exception ex)
        {
            e.Response = env.CreateWebResourceResponse(
                new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ex.Message)),
                502,
                "Bad Gateway",
                CorsHeaders + "Content-Type: text/plain\r\n");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? id = null;
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            id = root.TryGetProperty("id", out var idEl) ? idEl.ToString() : null;
            var method = root.TryGetProperty("method", out var methodEl) ? methodEl.GetString() : null;
            var paramsEl = root.TryGetProperty("params", out var p) ? p : default;
            var result = await DispatchAsync(method, paramsEl, (receivedSize, totalSize) =>
                Post(new { id, progress = new { receivedSize, totalSize } }));
            Post(new { id, ok = true, result });
        }
        catch (Exception ex)
        {
            Post(new { id, ok = false, error = ex.Message });
        }
    }

    private async Task<object?> DispatchAsync(string? method, JsonElement paramsEl, Action<long, long> onProgress)
    {
        switch (method)
        {
            case "host.getBootstrap":
                return new
                {
                    storageRoot = AppPaths.StorageRoot.Replace('\\', '/'),
                    cacheVirtualHost = $"https://{CacheHost}/",
                    packagesVirtualHost = $"https://{PackageService.PackagesHost}/",
                    deviceInfo = DeviceInfo()
                };

            case "host.getLauncher":
                return LauncherConfig.Load().ToClient();

            case "host.setLauncher":
            {
                var current = LauncherConfig.Load();
                current.MergeFrom(ReadLauncher(paramsEl));
                current.Save();
                return current.ToClient();
            }

            case "app.heartbeat":
                WriteHeartbeat();
                return new { ok = true };

            case "fs.resolve":
                return _storage.Resolve(GetString(paramsEl, "path") ?? "", GetString(paramsEl, "mode") ?? "r");

            case "fs.list":
                return _storage.List(GetString(paramsEl, "path") ?? "");

            case "fs.mkdir":
                _storage.Mkdir(GetString(paramsEl, "path") ?? "");
                return new { ok = true };

            case "fs.findFile":
            {
                var depth = paramsEl.ValueKind == JsonValueKind.Object &&
                            paramsEl.TryGetProperty("depth", out var depthEl) &&
                            depthEl.TryGetInt32(out var parsedDepth)
                    ? parsedDepth
                    : 4;
                return _storage.FindFile(
                    GetString(paramsEl, "root") ?? "",
                    GetString(paramsEl, "name") ?? "",
                    depth);
            }

            case "fs.read":
                return new
                {
                    path = GetString(paramsEl, "path") ?? "",
                    dataBase64 = _storage.ReadBase64(GetString(paramsEl, "path") ?? "")
                };

            case "fs.write":
                _storage.WriteText(GetString(paramsEl, "path") ?? "", GetString(paramsEl, "text") ?? "");
                return new { ok = true };

            case "fs.remove":
                _storage.Remove(GetString(paramsEl, "path") ?? "");
                return new { ok = true };

            case "download.start":
                return await _downloads.StartAsync(
                    GetString(paramsEl, "id") ?? Guid.NewGuid().ToString("N"),
                    GetString(paramsEl, "url") ?? throw new InvalidOperationException("url required"),
                    GetString(paramsEl, "destination") ?? "downloads/tomorrowos/staging",
                    GetString(paramsEl, "fileName") ?? "download.bin",
                    onProgress);

            case "download.cancel":
                _downloads.Cancel(GetString(paramsEl, "id") ?? "");
                return new { ok = true };

            case "archive.extract":
                return _storage.ExtractZip(
                    GetString(paramsEl, "zipPath") ?? throw new InvalidOperationException("zipPath required"),
                    GetString(paramsEl, "targetDir") ?? throw new InvalidOperationException("targetDir required"),
                    GetString(paramsEl, "entry"));

            case "packages.install":
                return await _packages.InstallAsync(
                    GetString(paramsEl, "packageUrl") ?? throw new InvalidOperationException("packageUrl required"),
                    GetString(paramsEl, "destination") ?? throw new InvalidOperationException("destination required"),
                    GetString(paramsEl, "entry"));

            case "packages.exists":
                return new { exists = _packages.Exists(GetString(paramsEl, "path")) };

            case "packages.remove":
                _packages.Remove(GetString(paramsEl, "path"));
                return new { ok = true };

            case "device.captureScreenshot":
            {
                var orientation = GetString(paramsEl, "orientation") ?? LauncherConfig.Load().Orientation;
                object? capture = null;
                await _window.Dispatcher.InvokeAsync(() =>
                {
                    capture = _screenshots.CaptureWindow(_window, orientation);
                });
                return capture ?? throw new InvalidOperationException("Screenshot failed");
            }

            case "device.reboot":
                AppPaths.ClearStopFlags();
                Process.Start(new ProcessStartInfo
                {
                    FileName = "shutdown",
                    Arguments = "/r /t 3 /c \"TomorrowOS reboot\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                return new { ok = true };

            case "display.setMuted":
            {
                var muted = ReadBool(paramsEl, "muted");
                await _window.Dispatcher.InvokeAsync(() =>
                {
                    if (_window is MainWindow main)
                    {
                        main.SetQuietOverlay(muted);
                    }
                });
                return new { muted, quiet = muted };
            }

            case "http.probe":
            {
                var url = GetString(paramsEl, "url") ?? throw new InvalidOperationException("url required");
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                return new { ok = response.IsSuccessStatusCode, status = (int)response.StatusCode };
            }

            case "http.getJson":
            {
                var url = GetString(paramsEl, "url") ?? throw new InvalidOperationException("url required");
                using var response = await _http.GetAsync(url);
                var body = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");
                }

                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                return new { json = doc.RootElement.Clone() };
            }

            default:
                throw new InvalidOperationException("Unknown host method: " + method);
        }
    }

    private static LauncherConfig ReadLauncher(JsonElement paramsEl)
    {
        return new LauncherConfig
        {
            RuntimeUrl = GetString(paramsEl, "runtimeUrl") ?? "",
            AppSourceUrl = GetString(paramsEl, "appSourceUrl") ?? "",
            UseBuiltinApp = ReadBool(paramsEl, "useBuiltinApp"),
            AppName = GetString(paramsEl, "appName") ?? "",
            LogoUrl = GetString(paramsEl, "logoUrl") ?? "",
            SupportText = GetString(paramsEl, "supportText") ?? "",
            PairingHeadline = GetString(paramsEl, "pairingHeadline") ?? "",
            PairingInstructions = GetString(paramsEl, "pairingInstructions") ?? "",
            CmsEndpoint = GetString(paramsEl, "cmsEndpoint") ?? "",
            ReplaceBranding = ReadBool(paramsEl, "replaceBranding")
        };
    }

    private static object DeviceInfo()
    {
        string deviceId;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            deviceId = key?.GetValue("MachineGuid")?.ToString() ?? Environment.MachineName;
        }
        catch
        {
            deviceId = Environment.MachineName;
        }

        return new
        {
            online = NetworkInterface.GetIsNetworkAvailable(),
            deviceId,
            model = Environment.MachineName,
            firmware = Environment.OSVersion.VersionString,
            serialNumber = deviceId,
            hostname = Environment.MachineName,
            platform = "windows",
            system = "Windows",
            bootUptimeSec = Environment.TickCount64 / 1000.0
        };
    }

    private void WriteHeartbeat()
    {
        try
        {
            File.WriteAllText(AppPaths.HeartbeatFile, DateTime.UtcNow.ToString("O"));
        }
        catch
        {
            // The watchdog restarts the process if it exits. A missed heartbeat file is logged there.
        }
    }

    private void Post(object payload)
    {
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        _webView.Dispatcher.Invoke(() => _webView.CoreWebView2?.PostWebMessageAsString(json));
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    private static bool ReadBool(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return false;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
            _ => false
        };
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
