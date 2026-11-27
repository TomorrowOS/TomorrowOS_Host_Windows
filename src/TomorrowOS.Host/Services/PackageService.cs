using System.Net.Http;

namespace TomorrowOS.Host.Services;

internal sealed class PackageService
{
    public const string PackagesHost = "tomorrowos.packages";
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(30) };

    public async Task<object> InstallAsync(string packageUrl, string destination, string? entry)
    {
        var rel = SanitizeRelative(destination);
        var target = Absolute(rel);
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        Directory.CreateDirectory(target);
        var zipPath = Path.Combine(Path.GetTempPath(), "tomorrowos-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var response = await _http.GetAsync(packageUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync();
                await using var output = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
                await input.CopyToAsync(output);
            }

            StorageService.ExtractZipFile(zipPath, target);
        }
        catch
        {
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }

            throw;
        }
        finally
        {
            try { File.Delete(zipPath); } catch { /* staging cleanup is best-effort */ }
        }

        var entryRel = string.IsNullOrWhiteSpace(entry) ? "" : entry.Replace('\\', '/').Trim('/');
        string? entryPath = null;
        if (!string.IsNullOrEmpty(entryRel))
        {
            var found = FindEntry(target, entryRel);
            if (found == null)
            {
                Directory.Delete(target, recursive: true);
                throw new InvalidOperationException("Package does not contain " + entryRel);
            }

            entryPath = RelativeFromPackages(found);
        }

        var bootstrap = FindEntry(target, "runtime/bootstrap.js");
        return new
        {
            rootPath = rel,
            rootUrl = VirtualDirectoryUrl(rel),
            entryPath,
            entryUrl = entryPath == null ? "" : VirtualFileUrl(entryPath),
            bootstrapPath = bootstrap == null ? "" : RelativeFromPackages(bootstrap)
        };
    }

    public bool Exists(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var abs = Absolute(path);
        return File.Exists(abs) || Directory.Exists(abs);
    }

    public void Remove(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var abs = Absolute(path);
        if (Directory.Exists(abs))
        {
            Directory.Delete(abs, recursive: true);
        }
        else if (File.Exists(abs))
        {
            File.Delete(abs);
        }
    }

    private static string? FindEntry(string root, string entry)
    {
        if (string.IsNullOrWhiteSpace(entry))
        {
            return null;
        }

        var direct = Path.GetFullPath(Path.Combine(root, entry.Replace('/', Path.DirectorySeparatorChar)));
        if (StorageService.IsUnder(direct, root) && File.Exists(direct))
        {
            return direct;
        }

        var name = Path.GetFileName(entry);
        foreach (var file in Directory.EnumerateFiles(root, name, SearchOption.AllDirectories))
        {
            if (file.Replace('\\', '/').EndsWith(entry.TrimStart('/'), StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }

    private static string SanitizeRelative(string? input)
    {
        var value = (input ?? "").Replace('\\', '/').Trim('/');
        if (string.IsNullOrWhiteSpace(value) || value.Contains("..", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Package path is not allowed");
        }

        return value;
    }

    private static string Absolute(string relative)
    {
        var rel = SanitizeRelative(relative);
        var root = Path.GetFullPath(AppPaths.PackagesRoot);
        var candidate = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!StorageService.IsUnder(candidate, root))
        {
            throw new InvalidOperationException("Package path escapes the package root");
        }

        return candidate;
    }

    private static string RelativeFromPackages(string? absolute)
    {
        if (string.IsNullOrWhiteSpace(absolute))
        {
            return "";
        }

        var root = Path.GetFullPath(AppPaths.PackagesRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(absolute);
        if (full.Length <= root.Length)
        {
            return "";
        }

        return full[(root.Length + 1)..].Replace('\\', '/');
    }

    public static string VirtualDirectoryUrl(string relative)
    {
        var rel = (relative ?? "").Replace('\\', '/').Trim('/');
        return string.IsNullOrEmpty(rel)
            ? $"https://{PackagesHost}/"
            : $"https://{PackagesHost}/{rel}/";
    }

    public static string VirtualFileUrl(string relative)
    {
        var rel = (relative ?? "").Replace('\\', '/').Trim('/');
        return $"https://{PackagesHost}/{rel}";
    }
}
