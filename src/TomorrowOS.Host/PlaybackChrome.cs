using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;

namespace TomorrowOS.Host;

internal sealed class PlaybackChrome
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNomove = 0x0002;
    private const uint SwpNosize = 0x0001;
    private const uint SwpShowwindow = 0x0040;

    private readonly DispatcherTimer _cursorTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _powerTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private Window? _window;
    private WebView2? _webView;
    private bool _maintenanceOpen;

    public bool HideCursor { get; private set; } = true;
    public bool HideTaskbar { get; private set; } = true;
    public bool DisableOverlays { get; private set; } = true;
    public bool DisableSleep { get; private set; } = true;
    public bool DisableScreensaver { get; private set; } = true;
    public bool PreventDisplayOff { get; private set; } = true;
    public bool Shared { get; private set; }
    public int DisplayIndex { get; private set; }

    public bool AllowIdleSleep => !DisableSleep;
    public bool AllowScreensaver => !DisableScreensaver;

    public static PlaybackChrome Load()
    {
        var chrome = new PlaybackChrome();
        try
        {
            if (!File.Exists(AppPaths.LauncherFile)) return chrome;
            var json = File.ReadAllText(AppPaths.LauncherFile);
            chrome.HideCursor = ReadBool(json, "hideCursorDuringPlayback", true);
            chrome.HideTaskbar = ReadBool(json, "hideTaskbarDuringPlayback", true);
            chrome.DisableOverlays = ReadBool(json, "disableGameOverlays", true);
            chrome.DisableSleep = ReadBool(json, "disableSleep", true);
            chrome.DisableScreensaver = ReadBool(json, "disableScreensaver", true);
            chrome.PreventDisplayOff = ReadBool(json, "preventDisplayOff", true);
            chrome.Shared = ReadString(json, "role", "dedicated").Equals("shared", StringComparison.OrdinalIgnoreCase);
            chrome.DisplayIndex = ReadInt(json, "displayIndex");
        }
        catch
        {
            // Keep the dedicated-player defaults.
        }

        return chrome;
    }

    public void Attach(Window window, WebView2 webView)
    {
        _window = window;
        _webView = webView;
        Place(window);
        _cursorTimer.Tick += (_, _) => SetCursorVisible(false);
        _powerTimer.Tick += (_, _) => HoldPowerRequests();
        window.MouseMove += (_, _) => NotePointerActivity();
        webView.MouseMove += (_, _) => NotePointerActivity();
        if (HideCursor)
        {
            SetCursorVisible(false);
        }

        HoldPowerRequests();
        if (DisableSleep || PreventDisplayOff)
        {
            _powerTimer.Start();
        }
    }

    public void OnWebViewReady()
    {
        if (_webView?.CoreWebView2 == null) return;
        _webView.CoreWebView2.NavigationCompleted += (_, args) =>
        {
            if (args.IsSuccess && HideCursor && !_maintenanceOpen) SetCursorVisible(false);
        };
        if (HideCursor) SetCursorVisible(false);
    }

    public void OnMaintenanceOpened()
    {
        _maintenanceOpen = true;
        _cursorTimer.Stop();
        SetCursorVisible(true);
        if (_window != null) _window.Topmost = false;
    }

    public void OnMaintenanceClosed()
    {
        _maintenanceOpen = false;
        if (_window == null) return;
        _window.Topmost = !Shared && DisableOverlays;
        if (HideCursor) SetCursorVisible(false);
        else SetCursorVisible(true);
    }

    public void Stop()
    {
        _cursorTimer.Stop();
        _powerTimer.Stop();
        SetThreadExecutionState(EsContinuous);
    }

    private void Place(Window window)
    {
        var monitors = Monitors();
        var index = DisplayIndex;
        if (index < 0 || index >= monitors.Count) index = 0;
        var monitor = monitors.Count == 0 ? default : monitors[index];
        var hwnd = new WindowInteropHelper(window).EnsureHandle();

        if (Shared)
        {
            window.WindowStyle = WindowStyle.SingleBorderWindow;
            window.ResizeMode = ResizeMode.CanResize;
            window.ShowInTaskbar = true;
            window.Topmost = false;
            window.WindowState = WindowState.Normal;
            if (monitors.Count > 0)
            {
                SetWindowPos(hwnd, IntPtr.Zero, monitor.WorkLeft, monitor.WorkTop, monitor.WorkWidth, monitor.WorkHeight, SwpShowwindow);
            }

            window.WindowState = WindowState.Maximized;
            return;
        }

        window.WindowStyle = WindowStyle.None;
        window.ShowInTaskbar = false;
        window.Topmost = DisableOverlays;
        window.WindowState = WindowState.Normal;
        if (monitors.Count == 0) return;

        if (HideTaskbar)
        {
            SetWindowPos(hwnd, DisableOverlays ? HwndTopmost : IntPtr.Zero, monitor.Left, monitor.Top, monitor.Width, monitor.Height, SwpShowwindow);
            window.WindowState = WindowState.Maximized;
            return;
        }

        SetWindowPos(hwnd, DisableOverlays ? HwndTopmost : IntPtr.Zero, monitor.WorkLeft, monitor.WorkTop, monitor.WorkWidth, monitor.WorkHeight, SwpShowwindow);
    }

    private void NotePointerActivity()
    {
        if (_maintenanceOpen || !HideCursor) return;
        SetCursorVisible(true);
        _cursorTimer.Stop();
        _cursorTimer.Start();
    }

    private void SetCursorVisible(bool visible)
    {
        if (_window == null) return;
        var cursor = visible ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.None;
        _window.Cursor = cursor;
        System.Windows.Input.Mouse.OverrideCursor = visible ? null : System.Windows.Input.Cursors.None;
        if (_webView != null) _webView.Cursor = cursor;
        try
        {
            var core = _webView?.CoreWebView2;
            if (core == null) return;
            var script = visible
                ? "(() => { const s = document.getElementById('tomorrowos-cursor-style'); if (s) s.remove(); document.documentElement.style.cursor = ''; if (document.body) document.body.style.cursor = ''; true; })()"
                : "(() => { let s = document.getElementById('tomorrowos-cursor-style'); if (!s) { s = document.createElement('style'); s.id = 'tomorrowos-cursor-style'; (document.head || document.documentElement).appendChild(s); } s.textContent = '*, *::before, *::after { cursor: none !important; }'; document.documentElement.style.cursor = 'none'; if (document.body) document.body.style.cursor = 'none'; true; })()";
            _ = core.ExecuteScriptAsync(script);
        }
        catch
        {
            // The WPF cursor still changes when the page script is not ready.
        }
    }

    private void HoldPowerRequests()
    {
        var flags = EsContinuous;
        if (DisableSleep) flags |= EsSystemRequired;
        if (PreventDisplayOff) flags |= EsDisplayRequired;
        SetThreadExecutionState(flags);
        if (DisableOverlays && _window != null && !_maintenanceOpen)
        {
            var hwnd = new WindowInteropHelper(_window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNomove | SwpNosize | SwpShowwindow);
            }
        }
    }

    private static bool ReadBool(string json, string name, bool fallback)
    {
        var match = Regex.Match(json, "\"" + name + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase) : fallback;
    }

    private static string ReadString(string json, string name, string fallback)
    {
        var match = Regex.Match(json, "\"" + name + "\"\\s*:\\s*\"([^\"]*)\"");
        return match.Success ? match.Groups[1].Value : fallback;
    }

    private static int ReadInt(string json, string name)
    {
        var match = Regex.Match(json, "\"" + name + "\"\\s*:\\s*(\\d+)");
        return match.Success ? int.Parse(match.Groups[1].Value) : 0;
    }

    private static List<MonitorRect> Monitors()
    {
        var list = new List<MonitorRect>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, IntPtr _, IntPtr _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(hMonitor, ref info))
            {
                list.Add(new MonitorRect(
                    info.Monitor.Left,
                    info.Monitor.Top,
                    info.Monitor.Right - info.Monitor.Left,
                    info.Monitor.Bottom - info.Monitor.Top,
                    info.Work.Left,
                    info.Work.Top,
                    info.Work.Right - info.Work.Left,
                    info.Work.Bottom - info.Work.Top));
            }

            return true;
        }, IntPtr.Zero);
        return list.OrderBy(m => m.Left).ThenBy(m => m.Top).ToList();
    }

    private readonly record struct MonitorRect(int Left, int Top, int Width, int Height, int WorkLeft, int WorkTop, int WorkWidth, int WorkHeight);

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
