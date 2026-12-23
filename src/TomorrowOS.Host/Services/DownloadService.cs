using System.Collections.Concurrent;
using System.Net.Http;

namespace TomorrowOS.Host.Services;

internal sealed class DownloadService
{
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(120);

    private readonly StorageService _storage;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new();

    public DownloadService(StorageService storage)
    {
        _storage = storage;
    }

    public async Task<object> StartAsync(string id, string url, string destination, string fileName, Action<long, long>? onProgress = null)
    {
        var cts = new CancellationTokenSource();
        _active[id] = cts;
        try
        {
            var destDir = _storage.ToAbsPath(destination);
            Directory.CreateDirectory(destDir);
            var safeName = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "download.bin" : fileName);
            var partial = Path.Combine(destDir, safeName + ".partial");
            var finalAbs = Path.Combine(destDir, safeName);

            // Restarted by every block that arrives, so only a stalled transfer is given up.
            cts.CancelAfter(StallTimeout);
            using (var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(cts.Token);
                await using var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
                var total = response.Content.Headers.ContentLength ?? 0L;
                var received = 0L;
                var lastReport = Environment.TickCount64;
                var buffer = new byte[128 * 1024];
                int count;
                while ((count = await input.ReadAsync(buffer, cts.Token)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, count), cts.Token);
                    cts.CancelAfter(StallTimeout);
                    received += count;
                    var now = Environment.TickCount64;
                    if (now - lastReport >= 500)
                    {
                        lastReport = now;
                        onProgress?.Invoke(received, total);
                    }
                }

                onProgress?.Invoke(received, total);
            }

            if (File.Exists(finalAbs))
            {
                File.Delete(finalAbs);
            }

            File.Move(partial, finalAbs);
            var root = Path.GetFullPath(AppPaths.StorageRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(finalAbs);
            var rel = full.Length <= root.Length ? safeName : full[(root.Length + 1)..].Replace('\\', '/');
            return new { fullPath = rel, absPath = full.Replace('\\', '/') };
        }
        finally
        {
            _active.TryRemove(id, out _);
            cts.Dispose();
        }
    }

    public void Cancel(string id)
    {
        if (_active.TryGetValue(id, out var cts))
        {
            cts.Cancel();
        }
    }
}
