using System.Diagnostics;

namespace TomorrowOS.Watchdog;

internal static class Program
{
    private static readonly string ProgramDataRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TomorrowOSHost");

    private static readonly string HeartbeatFile = Path.Combine(ProgramDataRoot, "host.heartbeat");
    private static readonly string StopFlag = Path.Combine(ProgramDataRoot, "host.stop");
    private static readonly string UserStopFlag = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TomorrowOSHost", "host.stop");
    private static bool StopRequested() => File.Exists(StopFlag) || File.Exists(UserStopFlag);
    private static readonly string MutexName = "Global\\TomorrowOS.Host.Watchdog";
    private static DateTime _lastRestartAttemptUtc = DateTime.MinValue;
    private static DateTime _lastStaleLogUtc = DateTime.MinValue;
    private static int _rapidRestartCount;

    private static string HostExe => Path.Combine(AppContext.BaseDirectory, "TomorrowOS.Host.exe");

    [STAThread]
    private static void Main()
    {
        Directory.CreateDirectory(ProgramDataRoot);
        using var mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew) return;

        EnsureRunning("startup");
        while (true)
        {
            try
            {
                if (StopRequested())
                {
                    Thread.Sleep(TimeSpan.FromSeconds(5));
                    continue;
                }

                if (Environment.HasShutdownStarted) return;
                if (!IsHostAlive()) StartHost("process-missing");
                else LogStaleHeartbeat();
            }
            catch (Exception ex)
            {
                TryLog(ex.ToString());
            }

            Thread.Sleep(TimeSpan.FromSeconds(5));
        }
    }

    private static void EnsureRunning(string reason)
    {
        if (!StopRequested() && !IsHostAlive()) StartHost(reason);
    }

    private static bool IsHostAlive() => Process.GetProcessesByName("TomorrowOS.Host").Length > 0;

    private static void StartHost(string reason)
    {
        if (!File.Exists(HostExe) || IsHostAlive()) return;
        var now = DateTime.UtcNow;
        if (_lastRestartAttemptUtc != DateTime.MinValue && now - _lastRestartAttemptUtc < TimeSpan.FromSeconds(15))
        {
            TryLog($"Skipping start ({reason}): too soon after previous attempt.");
            return;
        }

        if (_lastRestartAttemptUtc != DateTime.MinValue && now - _lastRestartAttemptUtc > TimeSpan.FromMinutes(2))
        {
            _rapidRestartCount = 0;
        }

        if (_rapidRestartCount >= 6 && now - _lastRestartAttemptUtc < TimeSpan.FromSeconds(45))
        {
            TryLog($"Skipping start ({reason}): backoff after {_rapidRestartCount} rapid starts.");
            return;
        }

        _rapidRestartCount = _lastRestartAttemptUtc != DateTime.MinValue && now - _lastRestartAttemptUtc <= TimeSpan.FromMinutes(2)
            ? _rapidRestartCount + 1
            : 1;
        _lastRestartAttemptUtc = now;
        TryLog($"Starting host ({reason})");
        Process.Start(new ProcessStartInfo
        {
            FileName = HostExe,
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = true
        });
        try { File.WriteAllText(HeartbeatFile, DateTime.UtcNow.ToString("O")); } catch { /* ignore */ }
    }

    private static void LogStaleHeartbeat()
    {
        try
        {
            if (!File.Exists(HeartbeatFile)) return;
            if (!DateTime.TryParse(File.ReadAllText(HeartbeatFile).Trim(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var ts)) return;
            var age = DateTime.UtcNow - ts.ToUniversalTime();
            if (age <= TimeSpan.FromMinutes(2) || DateTime.UtcNow - _lastStaleLogUtc < TimeSpan.FromMinutes(5)) return;
            _lastStaleLogUtc = DateTime.UtcNow;
            TryLog($"Warning: host heartbeat stale ({(int)age.TotalSeconds}s) but process still alive — not killing.");
        }
        catch
        {
            // ignore
        }
    }

    private static void TryLog(string message)
    {
        try
        {
            var dir = Path.Combine(ProgramDataRoot, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "watchdog.log"), $"[{DateTime.Now:O}] {message}\n");
        }
        catch
        {
            // ignore
        }
    }
}
