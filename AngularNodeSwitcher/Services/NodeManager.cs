using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngularNodeSwitcher.Models;

namespace AngularNodeSwitcher.Services;

/// <summary>
/// Owns the on-disk Node version store. Everything here runs without elevation:
/// writes land under NodeRoot (user-writable) and switching uses a directory
/// junction, which - unlike a symlink - does not require admin or Developer Mode.
/// </summary>
public class NodeManager
{
    private readonly string _root;

    public NodeManager(string root) => _root = root;

    public string Root => _root;
    public string VersionsDir => Path.Combine(_root, "versions");
    public string CurrentDir => Path.Combine(_root, "current");

    /// <summary>Per-version npm global prefix. This is what stops Angular 11's CLI leaking into Angular 19.</summary>
    public string GlobalsDir(string version) => Path.Combine(_root, "npm-globals", version);

    /// <summary>Per-version npm cache. Old npm 6 and npm 10 cache formats do not mix well.</summary>
    public string CacheDir(string version) => Path.Combine(_root, "npm-cache", version);

    public string VersionDir(string version) => Path.Combine(VersionsDir, version);

    public bool IsInstalled(string version)
        => !string.IsNullOrWhiteSpace(version) && File.Exists(Path.Combine(VersionDir(version), "node.exe"));

    /// <summary>Installed versions, newest first.</summary>
    public List<string> ListInstalled()
    {
        if (!Directory.Exists(VersionsDir)) return new List<string>();

        return Directory.GetDirectories(VersionsDir)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n) && File.Exists(Path.Combine(VersionsDir, n!, "node.exe")))
            .Select(n => n!)
            .OrderByDescending(ParseVersion)
            .ToList();
    }

    /// <summary>
    /// Which version C:\NodeLoader\current points at. Reads the junction target when
    /// there is one, otherwise falls back to executing node.exe -v.
    /// </summary>
    public string? GetGlobalVersion()
    {
        try
        {
            if (!Directory.Exists(CurrentDir)) return null;

            var target = new DirectoryInfo(CurrentDir).LinkTarget;
            if (!string.IsNullOrEmpty(target))
                return Path.GetFileName(target.TrimEnd(Path.DirectorySeparatorChar));

            return ReadNodeVersion(Path.Combine(CurrentDir, "node.exe"));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Asks a node.exe what version it is. Null if it is missing or will not run.</summary>
    public static string? ReadNodeVersion(string nodeExe)
    {
        try
        {
            if (!File.Exists(nodeExe)) return null;

            var psi = new ProcessStartInfo(nodeExe, "-v")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var p = Process.Start(psi);
            if (p is null) return null;

            var outp = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(5000);
            return string.IsNullOrEmpty(outp) ? null : outp;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsEmptyDir(string dir)
    {
        try { return !Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch { return false; }
    }

    public static bool IsJunction(string dir)
    {
        try { return Directory.Exists(dir) && new DirectoryInfo(dir).LinkTarget is not null; }
        catch { return false; }
    }

    /// <summary>
    /// Repoints C:\NodeLoader\current at <paramref name="version"/> using a junction.
    /// The machine PATH already contains \current, so it is never touched - which is
    /// precisely why no admin rights are needed.
    /// </summary>
    public void SetGlobal(string version, Action<string> log)
    {
        if (!IsInstalled(version))
            throw new InvalidOperationException($"Node {version} is not installed under {VersionsDir}.");

        var target = VersionDir(version);

        if (Directory.Exists(CurrentDir))
        {
            if (IsJunction(CurrentDir))
            {
                // Deleting a junction removes only the link, never the target contents.
                Directory.Delete(CurrentDir);
                log($"Removed existing junction {CurrentDir}");
            }
            else
            {
                // A real folder, not a link - the NPMLoader layout. NPMLoader *moves*
                // a runtime into \current, which can leave the version store holding
                // only an empty placeholder for it. Shelving that folder as a backup
                // would make the runtime disappear, so adopt it into the store instead
                // whenever it is the last copy.
                var existing = ReadNodeVersion(Path.Combine(CurrentDir, "node.exe"));
                var adopted = existing is null ? null : VersionDir(existing);

                var canAdopt = existing is not null
                    && !IsInstalled(existing)
                    && (!Directory.Exists(adopted!) || IsEmptyDir(adopted!));

                if (canAdopt)
                {
                    if (Directory.Exists(adopted!)) Directory.Delete(adopted!);
                    Directory.CreateDirectory(VersionsDir);
                    Directory.Move(CurrentDir, adopted!);
                    log($"Adopted the existing \\current folder into the store as {existing}");
                }
                else
                {
                    var backup = CurrentDir + ".backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    Directory.Move(CurrentDir, backup);
                    log($"Existing real folder moved to {backup}");
                }
            }
        }

        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{CurrentDir}\" \"{target}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var p = Process.Start(psi)
            ?? throw new InvalidOperationException("Could not start cmd.exe.");

        var so = p.StandardOutput.ReadToEnd();
        var se = p.StandardError.ReadToEnd();
        p.WaitForExit(15000);

        if (p.ExitCode != 0)
            throw new InvalidOperationException($"mklink failed: {se}{so}");

        log($"Global Node is now {version} ({CurrentDir} -> {target})");
    }

    /// <summary>Removes an installed version. Refuses if it is the current global target.</summary>
    public void Uninstall(string version)
    {
        if (string.Equals(GetGlobalVersion(), version, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{version} is the current global Node. Switch away from it first.");

        var dir = VersionDir(version);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    // ---------- acquiring versions ----------

    private static HttpClient CreateClient()
    {
        // Honour the machine's configured proxy with the logged-on user's
        // credentials, which is what a corporate network normally requires.
        var handler = new HttpClientHandler
        {
            UseProxy = true,
            Proxy = WebRequest.GetSystemWebProxy(),
            DefaultProxyCredentials = CredentialCache.DefaultCredentials,
            UseDefaultCredentials = true
        };

        var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AngularNodeSwitcher/1.0");
        return http;
    }

    /// <summary>Fetches the release index from nodejs.org, filtered to Node 12+.</summary>
    public static async Task<List<NodeRelease>> FetchAvailableAsync()
    {
        using var http = CreateClient();
        var json = await http.GetStringAsync("https://nodejs.org/dist/index.json");

        using var doc = JsonDocument.Parse(json);
        var list = new List<NodeRelease>();

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var version = el.GetProperty("version").GetString() ?? "";
            if (AngularDetector.MajorOf(version) < 12) continue;

            // Only builds that ship a win-x64 zip can be installed this way.
            if (el.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            {
                var hasWin = files.EnumerateArray()
                    .Any(f => (f.GetString() ?? "").Contains("win-x64-zip", StringComparison.Ordinal));
                if (!hasWin) continue;
            }

            string? lts = null;
            if (el.TryGetProperty("lts", out var ltsEl) && ltsEl.ValueKind == JsonValueKind.String)
                lts = ltsEl.GetString();

            list.Add(new NodeRelease { Version = version, Lts = lts });
        }

        return list.OrderByDescending(r => ParseVersion(r.Version)).ToList();
    }

    /// <summary>Downloads and extracts a win-x64 build into the version store.</summary>
    public async Task DownloadAsync(string version, IProgress<string> progress, CancellationToken ct = default)
    {
        if (IsInstalled(version))
        {
            progress.Report($"{version} is already installed.");
            return;
        }

        Directory.CreateDirectory(VersionsDir);

        var name = $"node-{version}-win-x64";
        var url = $"https://nodejs.org/dist/{version}/{name}.zip";
        var tempZip = Path.Combine(Path.GetTempPath(), $"{name}-{Guid.NewGuid():N}.zip");
        var tempDir = Path.Combine(Path.GetTempPath(), $"ans-{Guid.NewGuid():N}");

        try
        {
            progress.Report($"Downloading {url}");

            using (var http = CreateClient())
            using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();

                var total = resp.Content.Headers.ContentLength ?? 0L;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(tempZip);

                var buffer = new byte[81920];
                long read = 0;
                var lastPct = -1;
                int n;

                while ((n = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                    read += n;

                    if (total > 0)
                    {
                        var pct = (int)(read * 100 / total);
                        if (pct != lastPct && pct % 10 == 0)
                        {
                            progress.Report($"  {pct}%  ({read / 1048576} MB)");
                            lastPct = pct;
                        }
                    }
                }
            }

            progress.Report("Extracting...");
            ZipFile.ExtractToDirectory(tempZip, tempDir);

            // The archive contains a single node-<version>-win-x64 folder.
            var inner = Directory.GetDirectories(tempDir).FirstOrDefault() ?? tempDir;
            var dest = VersionDir(version);

            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            Directory.Move(inner, dest);

            progress.Report($"Installed {version} to {dest}");
        }
        finally
        {
            TryDeleteFile(tempZip);
            TryDeleteDir(tempDir);
        }
    }

    /// <summary>
    /// Installs from a locally supplied node-vX-win-x64.zip. This is the escape hatch
    /// when nodejs.org is blocked - copy the zip in from anywhere and import it.
    /// </summary>
    public string ImportZip(string zipPath, IProgress<string> progress)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ans-{Guid.NewGuid():N}");

        try
        {
            progress.Report($"Extracting {zipPath}");
            ZipFile.ExtractToDirectory(zipPath, tempDir);

            var inner = Directory.GetDirectories(tempDir).FirstOrDefault() ?? tempDir;

            // Trust node.exe itself for the version rather than the file name.
            var exe = Path.Combine(inner, "node.exe");
            if (!File.Exists(exe))
                throw new InvalidOperationException("That zip does not look like a Node win-x64 build (no node.exe).");

            var psi = new ProcessStartInfo(exe, "-v")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi)!;
            var version = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(5000);

            if (string.IsNullOrWhiteSpace(version))
                throw new InvalidOperationException("Could not determine the Node version from the zip.");

            Directory.CreateDirectory(VersionsDir);
            var dest = VersionDir(version);
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            Directory.Move(inner, dest);

            progress.Report($"Imported {version} to {dest}");
            return version;
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    // ---------- helpers ----------

    /// <summary>Sortable key for version strings like "v18.20.8".</summary>
    public static long ParseVersion(string? version)
    {
        var m = Regex.Match(version ?? "", @"(\d+)\.(\d+)\.(\d+)");
        if (!m.Success) return 0;

        return long.Parse(m.Groups[1].Value) * 1_000_000L
             + long.Parse(m.Groups[2].Value) * 1_000L
             + long.Parse(m.Groups[3].Value);
    }

    private static void TryDeleteFile(string p)
    {
        try { if (File.Exists(p)) File.Delete(p); } catch { }
    }

    private static void TryDeleteDir(string p)
    {
        try { if (Directory.Exists(p)) Directory.Delete(p, true); } catch { }
    }
}
