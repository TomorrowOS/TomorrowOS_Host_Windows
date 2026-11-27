using System.IO.Compression;

namespace TomorrowOS.Host.Services;

internal sealed class StorageService
{
    public string NormalizeRelPath(string? input)
    {
        var value = (input ?? string.Empty).Replace('\\', '/').Trim('/');
        while (value.Contains("..", StringComparison.Ordinal))
        {
            value = value.Replace("..", "", StringComparison.Ordinal);
        }

        return value;
    }

    public string ToAbsPath(string? relPath)
    {
        var rel = NormalizeRelPath(relPath);
        var root = Path.GetFullPath(AppPaths.StorageRoot);
        var candidate = string.IsNullOrEmpty(rel)
            ? root
            : Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsUnder(candidate, root))
        {
            throw new InvalidOperationException("Path escapes storage root");
        }

        return candidate;
    }

    public object Resolve(string pathInput, string mode)
    {
        var abs = ToAbsPath(pathInput);
        if (Directory.Exists(abs) || File.Exists(abs))
        {
            return MakeEntry(abs);
        }

        if (string.Equals(mode, "rw", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(abs);
            return MakeEntry(abs);
        }

        return new { isDirectory = false, fullPath = NormalizeRelPath(pathInput), exists = false };
    }

    public List<object> List(string pathInput)
    {
        var abs = ToAbsPath(pathInput);
        if (!Directory.Exists(abs))
        {
            return [];
        }

        return Directory.EnumerateFileSystemEntries(abs).Select(MakeEntry).Cast<object>().ToList();
    }

    public void Mkdir(string pathInput) => Directory.CreateDirectory(ToAbsPath(pathInput));

    public void ExtractZip(string zipRel, string targetRel)
    {
        var zipAbs = ToAbsPath(zipRel);
        var targetAbs = ToAbsPath(targetRel);
        ExtractZipFile(zipAbs, targetAbs);
    }

    public static void ExtractZipFile(string zipAbs, string targetAbs)
    {
        Directory.CreateDirectory(targetAbs);
        var root = Path.GetFullPath(targetAbs);
        using var archive = ZipFile.OpenRead(zipAbs);
        foreach (var entry in archive.Entries)
        {
            var destination = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!IsUnder(destination, root))
            {
                throw new InvalidOperationException("ZIP slip blocked: " + entry.FullName);
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            entry.ExtractToFile(destination, overwrite: true);
        }
    }

    public string ReadBase64(string pathInput)
    {
        var abs = ToAbsPath(pathInput);
        if (!File.Exists(abs))
        {
            throw new InvalidOperationException("File was not found");
        }

        var info = new FileInfo(abs);
        if (info.Length > 8 * 1024 * 1024)
        {
            throw new InvalidOperationException("File is too large to read through the SDK");
        }

        return Convert.ToBase64String(File.ReadAllBytes(abs));
    }

    public void WriteText(string pathInput, string text)
    {
        if (text.Length > 1024 * 1024)
        {
            throw new InvalidOperationException("File is too large to write through the SDK");
        }

        var abs = ToAbsPath(pathInput);
        var parent = Path.GetDirectoryName(abs);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllText(abs, text);
    }

    public void Remove(string pathInput)
    {
        var abs = ToAbsPath(pathInput);
        if (Directory.Exists(abs))
        {
            Directory.Delete(abs, recursive: true);
        }
        else if (File.Exists(abs))
        {
            File.Delete(abs);
        }
    }

    private object MakeEntry(string absPath)
    {
        var isDir = Directory.Exists(absPath);
        var root = Path.GetFullPath(AppPaths.StorageRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(absPath);
        var rel = full.Length <= root.Length ? "" : full[(root.Length + 1)..].Replace('\\', '/');
        return new
        {
            isDirectory = isDir,
            exists = true,
            fullPath = rel,
            absPath = full.Replace('\\', '/'),
            name = Path.GetFileName(full)
        };
    }

    internal static bool IsUnder(string candidate, string root)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullCandidate = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return fullCandidate.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) ||
               fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
