using System.Diagnostics;
using System.IO;
using AngularNodeSwitcher.Models;

namespace AngularNodeSwitcher.Services;

/// <summary>
/// Starts editors, shells and npm with a per-process environment.
///
/// The point of this class: the Node version is injected into the child process's
/// PATH only. Nothing global changes, so an Angular 11 / Node 14 terminal and an
/// Angular 19 / Node 22 terminal can be open at the same time.
/// </summary>
public class LauncherService
{
    private readonly NodeManager _nodes;

    public LauncherService(NodeManager nodes) => _nodes = nodes;

    /// <summary>Builds the isolated environment for a profile.</summary>
    public Dictionary<string, string> BuildEnvironment(ProjectProfile p)
    {
        var version = p.NodeVersion;
        var nodeDir = _nodes.VersionDir(version);
        var globals = _nodes.GlobalsDir(version);
        var cache = _nodes.CacheDir(version);

        Directory.CreateDirectory(globals);
        Directory.CreateDirectory(cache);

        var env = new Dictionary<string, string>
        {
            // npm 6 reads these as npm_config_*; npm 8+ still honours them.
            ["npm_config_prefix"] = globals,
            ["npm_config_cache"] = cache,
            ["NODE_PATH"] = Path.Combine(globals, "node_modules"),
            // Marker so `echo %ANS_PROFILE%` inside a shell shows what it is.
            ["ANS_PROFILE"] = $"{p.Name} | Angular {p.AngularMajor} | Node {version}"
        };

        // NODE_OPTIONS is a single variable, so both settings share it.
        var nodeOptions = new List<string>();

        if (p.OpenSslLegacy)
            nodeOptions.Add("--openssl-legacy-provider");

        if (p.MaxOldSpaceMb > 0)
            nodeOptions.Add($"--max_old_space_size={p.MaxOldSpaceMb}");

        if (nodeOptions.Count > 0)
            env["NODE_OPTIONS"] = string.Join(" ", nodeOptions);

        env["PATH"] = BuildPath(nodeDir, globals);
        return env;
    }

    /// <summary>
    /// Puts the chosen Node first and strips every other Node-ish entry, so the
    /// machine-wide C:\NodeLoader\current and the shared %APPDATA%\npm folder
    /// cannot shadow it.
    /// </summary>
    private static string BuildPath(string nodeDir, string globalsDir)
    {
        var existing = Environment.GetEnvironmentVariable("PATH") ?? "";

        var cleaned = existing
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(seg => !IsNodeSegment(seg))
            .ToList();

        var parts = new List<string> { nodeDir, globalsDir };
        parts.AddRange(cleaned);

        return string.Join(";", parts.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private static bool IsNodeSegment(string seg)
    {
        var s = seg.Replace('/', '\\');
        return s.Contains(@"\nodejs", StringComparison.OrdinalIgnoreCase)
            || s.Contains("NodeLoader", StringComparison.OrdinalIgnoreCase)
            || s.Contains(@"Roaming\npm", StringComparison.OrdinalIgnoreCase)
            || s.Contains("nvm", StringComparison.OrdinalIgnoreCase);
    }

    private ProcessStartInfo Base(ProjectProfile p, string fileName, string args)
    {
        var psi = new ProcessStartInfo(fileName, args)
        {
            WorkingDirectory = p.Path,
            UseShellExecute = false
        };

        foreach (var kv in BuildEnvironment(p))
            psi.Environment[kv.Key] = kv.Value;

        return psi;
    }

    public void OpenVsCode(ProjectProfile p)
    {
        // Launched through cmd because `code` is a .cmd shim, not an .exe.
        var psi = Base(p, "cmd.exe", $"/c code \"{p.Path}\"");
        psi.CreateNoWindow = true;
        Process.Start(psi);
    }

    public void OpenTerminal(ProjectProfile p)
    {
        var banner =
            $"Write-Host '{Escape(p.Name)}' -ForegroundColor Cyan; " +
            "Write-Host \"node $(node -v)  npm $(npm -v)\" -ForegroundColor DarkGray; " +
            "Write-Host 'Use npx ng ... so the project-local Angular CLI is used.' -ForegroundColor DarkGray";

        var psi = Base(p, "powershell.exe", $"-NoExit -NoLogo -Command \"{banner}\"");
        psi.UseShellExecute = false;
        Process.Start(psi);
    }

    public void RunNpm(ProjectProfile p, string npmArgs)
    {
        // /k keeps the window open so build output stays readable after a failure.
        var psi = Base(p, "cmd.exe", $"/k npm {npmArgs}");
        Process.Start(psi);
    }

    /// <summary>Opens the project folder in Explorer (no special environment needed).</summary>
    public static void OpenFolder(ProjectProfile p)
    {
        if (Directory.Exists(p.Path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{p.Path}\"") { UseShellExecute = true });
    }

    private static string Escape(string s) => s.Replace("'", "''");
}
