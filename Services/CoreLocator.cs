using System.Diagnostics;
using System.Text.RegularExpressions;
using Tunnelka.Models;
using Tunnelka.Storage;

namespace Tunnelka.Services;

public static class CoreLocator
{
    private static readonly object VersionGate = new();
    private static readonly Dictionary<string, (long Length, long Written, long Created, string Version, DateTime CheckedAt)> VersionCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static string BundledDir => Path.Combine(AppContext.BaseDirectory, "core");

    public static string DownloadedDir => Path.Combine(AppStorage.Folder, "core");

    public static string Find(string file)
    {
        var bundled = Path.Combine(BundledDir, file);
        var downloaded = Path.Combine(DownloadedDir, file);
        var package = CoreManifest.All.FirstOrDefault(p => p.Executable == file);
        if (package != null && File.Exists(downloaded) && IsCurrent(downloaded, package))
            return File.Exists(bundled) && IsCurrent(bundled, package) ? bundled : downloaded;
        return File.Exists(bundled) ? bundled : Path.Combine(DownloadedDir, file);
    }

    public static IReadOnlyList<CorePackage> Missing(bool tun, IEnumerable<ProxyServer> servers)
    {
        var needsSingBox = tun || servers.Any(SingBoxRelay.Needs);
        return CoreManifest.All
            .Where(p => (p != CoreManifest.SingBox || needsSingBox)
                && (!File.Exists(Find(p.Executable)) || (tun && !IsCurrent(Find(p.Executable), p))))
            .ToList();
    }

    private static bool IsCurrent(string path, CorePackage package)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
                return false;

            lock (VersionGate)
            {
                var written = file.LastWriteTimeUtc.Ticks;
                var created = file.CreationTimeUtc.Ticks;
                if (!VersionCache.TryGetValue(path, out var cached)
                    || cached.Length != file.Length || cached.Written != written || cached.Created != created
                    || cached.Version.Length == 0 && DateTime.UtcNow - cached.CheckedAt > TimeSpan.FromSeconds(10))
                {
                    cached = (file.Length, written, created, ReadVersion(path), DateTime.UtcNow);
                    VersionCache[path] = cached;
                }

                return cached.Version == package.Version;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string ReadVersion(string path)
    {
        using var process = Process.Start(new ProcessStartInfo(path, "version")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        });
        if (process == null)
            return "";
        if (!process.WaitForExit(2000))
        {
            process.Kill();
            return "";
        }

        return Regex.Match(process.StandardOutput.ReadToEnd(), @"\b\d+\.\d+\.\d+\b").Value;
    }
}
