using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using TomorrowOS.Host.Services;

namespace TomorrowOS.Host;

public partial class MainWindow : Window
{
    private static readonly TimeSpan MaintenanceDebounce = TimeSpan.FromMilliseconds(100);

    private BridgeHost? _bridge;
    private PlaybackChrome? _chrome;
    private bool _allowClose;
    private bool _maintenancePromptOpen;
    private DateTime _lastMaintenanceRequestUtc = DateTime.MinValue;
    private PasscodeDialog? _passcodeDialog;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
        Closed += (_, _) =>
        {
            MaintenanceHotkeyHook.Stop();
            _chrome?.Stop();
        };
    }

    private async Task StartAsync()
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(WndProc);
        }

        MaintenanceHotkeyHook.Start(RequestMaintenancePrompt, hwnd);
        PreviewKeyDown += (_, e) => TryHandleMaintenanceChord(e);
        WebView.PreviewKeyDown += (_, e) => TryHandleMaintenanceChord(e);
        _chrome = PlaybackChrome.Load();
        _chrome.Attach(this, WebView);

        try
        {
            LauncherConfig.Load().ApplyInstalledOverrides();
            _bridge = new BridgeHost(WebView, this);
            await _bridge.InitializeAsync(_chrome.AllowIdleSleep, _chrome.AllowScreensaver, _chrome.HideCursor);
            _chrome.OnWebViewReady();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "TomorrowOS Host could not start the WebView2 runtime.\n\n" + ex.Message,
                "TomorrowOS Host",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    internal void SetQuietOverlay(bool muted)
    {
        QuietOverlay.Visibility = muted ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TryHandleMaintenanceChord(KeyEventArgs e)
    {
        if (!MaintenanceHotkeyHook.IsChordPhysicallyDown())
        {
            return;
        }

        e.Handled = true;
        RequestMaintenancePrompt();
    }

    private void RequestMaintenancePrompt()
    {
        if (_maintenancePromptOpen || _allowClose)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (now - _lastMaintenanceRequestUtc < MaintenanceDebounce)
        {
            return;
        }

        _lastMaintenanceRequestUtc = now;
        _maintenancePromptOpen = true;
        _chrome?.OnMaintenanceOpened();
        Topmost = false;
        _passcodeDialog = PasscodeDialog.ShowFloating(ValidatePasscode);
        _passcodeDialog.Unlocked += ExitAfterPasscode;
        _passcodeDialog.Closed += OnPasscodeDialogClosed;
    }

    private void OnPasscodeDialogClosed(object? sender, EventArgs e)
    {
        if (_passcodeDialog != null)
        {
            _passcodeDialog.Unlocked -= ExitAfterPasscode;
            _passcodeDialog.Closed -= OnPasscodeDialogClosed;
            _passcodeDialog = null;
        }

        _maintenancePromptOpen = false;
        if (!_allowClose)
        {
            _chrome?.OnMaintenanceClosed();
        }
    }

    private void ExitAfterPasscode()
    {
        try
        {
            AppPaths.WriteStopFlag();
        }
        catch
        {
            // Never block maintenance exit because the stop flag could not be written.
        }

        _allowClose = true;
        Close();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmClose = 0x0010;
        const int wmSyscommand = 0x0112;
        const int scClose = 0xF060;
        const int scScreensaver = 0xF140;
        const int scMonitorpower = 0xF170;

        if (!_allowClose && _chrome is { Shared: false })
        {
            if (msg == wmClose || (msg == wmSyscommand && (wParam.ToInt32() & 0xFFF0) == scClose))
            {
                handled = true;
                return IntPtr.Zero;
            }
        }

        if (msg == wmSyscommand && _chrome is { DisableSleep: true })
        {
            var cmd = wParam.ToInt32() & 0xFFF0;
            if (cmd == scScreensaver) handled = _chrome.DisableScreensaver;
            else if (cmd == scMonitorpower) handled = _chrome.PreventDisplayOff;
        }

        return IntPtr.Zero;
    }

    private static bool ValidatePasscode(string pass)
    {
        try
        {
            if (!File.Exists(AppPaths.LauncherFile))
            {
                return pass == "tomorrow";
            }

            var json = File.ReadAllText(AppPaths.LauncherFile);
            var match = Regex.Match(json, "\"maintenancePasscodeHash\"\\s*:\\s*\"([^\"]+)\"");
            if (!match.Success || string.IsNullOrWhiteSpace(match.Groups[1].Value))
            {
                return pass == "tomorrow";
            }

            var actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("tomorrowos:" + pass)));
            return string.Equals(match.Groups[1].Value, actual, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
        }
    }
}
