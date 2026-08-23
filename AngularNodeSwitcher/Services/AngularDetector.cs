using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AngularNodeSwitcher.Services;

/// <summary>
/// Works out which Node an Angular project needs.
///
/// Precedence, most trustworthy first:
///   1. engines.node from the project's installed @angular/cli - the package that
///      actually refuses to run, so it is the last word;
///   2. engines.node from the project's own package.json;
///   3. a verified range recorded below for a known Angular major;
///   4. the major-only table below;
///   5. for an Angular newer than anything here, an assumption, clearly flagged.
/// </summary>
public static class AngularDetector
{
    /// <summary>
    /// Angular major -> Node majors that release supports, best first.
    /// Source: the engines constraint each @angular/cli release ships with.
    /// </summary>
    private static readonly Dictionary<int, int[]> Supported = new()
    {
        [10] = new[] { 12, 14 },
        [11] = new[] { 14, 12 },
        [12] = new[] { 14, 12 },
        [13] = new[] { 16, 14 },
        [14] = new[] { 16, 14 },
        [15] = new[] { 18, 16, 14 },
        [16] = new[] { 18, 16 },
        [17] = new[] { 20, 18 },
        [18] = new[] { 22, 20, 18 },
        [19] = new[] { 22, 20, 18 },
        [20] = new[] { 22, 24, 20 },
    };

    /// <summary>
    /// Exact engines.node strings, where a major-only rule is too coarse to be safe.
    /// Angular 22 is the case in point: it allows Node 24, but only from 24.15.0, so
    /// a major-only check would wrongly bless 24.13.1.
    /// Read from the npm registry on 2026-08-11 for @angular/cli 22.0.1.
    /// </summary>
    private static readonly Dictionary<int, string> KnownRanges = new()
    {
        [22] = "^22.22.3 || ^24.15.0 || >=26.0.0",
    };

    /// <summary>Fallback pin used when nothing matching is installed yet.</summary>
    private static readonly Dictionary<int, string> Preferred = new()
    {
        [11] = "v14.21.3",
        [12] = "v14.21.3",
        [13] = "v16.20.2",
        [14] = "v16.20.2",
        [15] = "v18.20.8",
        [16] = "v18.20.8",
        [17] = "v20.19.0",
        [18] = "v22.14.0",
        [19] = "v22.14.0",
        [20] = "v22.14.0",
        [22] = "v24.19.0",
    };

    /// <summary>
    /// What a project needs. <paramref name="EngineRange"/> is empty unless a real
    /// engines constraint was found or is known for that Angular major.
    /// </summary>
    public sealed record Detection(int Major, string Range, string EngineRange, string EngineSource);

    /// <summary>Finds package.json in <paramref name="projectDir"/> and reads @angular/core.</summary>
    public static Detection? Detect(string projectDir)
    {
        var pkg = Path.Combine(projectDir, "package.json");
        if (!File.Exists(pkg)) return null;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(pkg));
            var root = doc.RootElement;

            var range = ReadDep(root, "dependencies", "@angular/core")
                     ?? ReadDep(root, "devDependencies", "@angular/core")
                     ?? ReadDep(root, "devDependencies", "@angular/cli");

            if (range is null) return null;

            var m = Regex.Match(range, @"(\d+)");
            if (!m.Success) return null;

            var major = int.Parse(m.Groups[1].Value);
            var (engineRange, source) = ReadEngines(projectDir, root, major);

            return new Detection(major, range, engineRange, source);
        }
        catch
        {
            return null;
        }
    }

    private static (string Range, string Source) ReadEngines(string projectDir, JsonElement projectRoot, int major)
    {
        var cli = Path.Combine(projectDir, "node_modules", "@angular", "cli", "package.json");
        if (File.Exists(cli))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cli));
                var fromCli = ReadEnginesNode(doc.RootElement);
                if (!string.IsNullOrWhiteSpace(fromCli)) return (fromCli!, "installed @angular/cli");
            }
            catch
            {
                // Unreadable package.json just means we fall back.
            }
        }

        var own = ReadEnginesNode(projectRoot);
        if (!string.IsNullOrWhiteSpace(own)) return (own!, "package.json engines");

        if (KnownRanges.TryGetValue(major, out var known)) return (known, "built-in table");

        return ("", "");
    }

    private static string? ReadEnginesNode(JsonElement root)
        => root.TryGetProperty("engines", out var e) && e.ValueKind == JsonValueKind.Object
           ? ReadDep(root, "engines", "node")
           : null;

    private static string? ReadDep(JsonElement root, string section, string name)
    {
        if (root.TryGetProperty(section, out var deps) &&
            deps.ValueKind == JsonValueKind.Object &&
            deps.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.String)
        {
            return v.GetString();
        }
        return null;
    }

    // ---------- range matching ----------

    /// <summary>
    /// True when <paramref name="version"/> satisfies an engines range such as
    /// "^22.22.3 || ^24.15.0 || >=26.0.0". Comparing majors alone is not enough:
    /// Node 24.13.1 shares a major with ^24.15.0 but does not satisfy it.
    /// </summary>
    public static bool SatisfiesRange(string? version, string? range)
    {
        if (string.IsNullOrWhiteSpace(range)) return false;

        var v = Parse(version);
        if (v is null) return false;

        foreach (var clause in range.Split("||"))
        {
            var m = Regex.Match(clause.Trim(), @"^(\^|~|>=|>|=)?\s*v?(\d+)\.(\d+)\.(\d+)");
            if (!m.Success) continue;

            var op = m.Groups[1].Value;
            var tMajor = int.Parse(m.Groups[2].Value);
            var t = Key(tMajor, int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value));

            var ok = op switch
            {
                "^"  => v.Value.Major == tMajor && v.Value.Key >= t,
                "~"  => v.Value.Major == tMajor && v.Value.Key >= t
                        && Regex.IsMatch(clause.Trim(), $@"~\s*v?{tMajor}\.{v.Value.Minor}\."),
                ">=" => v.Value.Key >= t,
                ">"  => v.Value.Key > t,
                _    => v.Value.Key == t
            };

            if (ok) return true;
        }

        return false;
    }

    private static long Key(int major, int minor, int patch)
        => major * 1_000_000L + minor * 1_000L + patch;

    private static (int Major, int Minor, long Key)? Parse(string? version)
    {
        var m = Regex.Match(version ?? "", @"v?(\d+)\.(\d+)\.(\d+)");
        if (!m.Success) return null;

        var major = int.Parse(m.Groups[1].Value);
        var minor = int.Parse(m.Groups[2].Value);
        return (major, minor, Key(major, minor, int.Parse(m.Groups[3].Value)));
    }

    /// <summary>
    /// Pulls the major versions out of a range such as
    /// "^20.19.0 || ^22.12.0 || ^24.0.0", giving 24, 22, 20 (newest first).
    /// </summary>
    public static int[] ParseNodeRange(string? range)
    {
        if (string.IsNullOrWhiteSpace(range)) return Array.Empty<int>();

        return Regex.Matches(range, @"(\d+)\.\d+")
            .Select(m => int.Parse(m.Groups[1].Value))
            .Distinct()
            .OrderByDescending(x => x)
            .ToArray();
    }

    // ---------- decisions ----------

    /// <summary>
    /// Node majors this project can run on, best first. Used for display and for the
    /// coarse fallback when no exact range is available.
    /// </summary>
    public static int[] SupportedMajors(int angularMajor, string? engineRange = null)
    {
        if (!string.IsNullOrWhiteSpace(engineRange)) return ParseNodeRange(engineRange);
        if (Supported.TryGetValue(angularMajor, out var majors)) return majors;
        if (angularMajor > Supported.Keys.Max()) return new[] { 24, 22 };
        return Array.Empty<int>();
    }

    /// <summary>True when no verified constraint was available and we are guessing.</summary>
    public static bool IsAssumed(int angularMajor, string? engineRange = null)
        => string.IsNullOrWhiteSpace(engineRange)
           && !Supported.ContainsKey(angularMajor)
           && angularMajor > Supported.Keys.Max();

    /// <summary>
    /// Picks the best installed Node for a project, or returns the preferred pin
    /// (not installed) so the UI can offer to download it.
    /// </summary>
    public static string Recommend(int angularMajor, IEnumerable<string> installed, string? engineRange = null)
    {
        var list = installed.ToList();

        if (!string.IsNullOrWhiteSpace(engineRange))
        {
            // Newest runtime that genuinely satisfies the range, patch level included.
            var hit = list
                .Where(v => SatisfiesRange(v, engineRange))
                .OrderByDescending(NodeManager.ParseVersion)
                .FirstOrDefault();

            if (hit is not null) return hit;
        }
        else
        {
            foreach (var major in SupportedMajors(angularMajor))
            {
                var hit = list
                    .Where(v => MajorOf(v) == major)
                    .OrderByDescending(NodeManager.ParseVersion)
                    .FirstOrDefault();

                if (hit is not null) return hit;
            }
        }

        return Preferred.TryGetValue(angularMajor, out var pin) ? pin : "";
    }

    /// <summary>True when the version is outside what this project supports.</summary>
    public static bool IsMismatch(int angularMajor, string nodeVersion, string? engineRange = null)
    {
        if (angularMajor == 0 || string.IsNullOrWhiteSpace(nodeVersion)) return false;

        // An exact range is authoritative, and catches too-old patch levels.
        if (!string.IsNullOrWhiteSpace(engineRange))
            return !SatisfiesRange(nodeVersion, engineRange);

        var majors = SupportedMajors(angularMajor);
        if (majors.Length == 0) return false;

        return !majors.Contains(MajorOf(nodeVersion));
    }

    /// <summary>Angular below 15 uses webpack 4, which needs the legacy OpenSSL provider on Node 17+.</summary>
    public static bool NeedsOpenSslLegacy(int angularMajor, string nodeVersion)
        => angularMajor > 0 && angularMajor < 15 && MajorOf(nodeVersion) >= 17;

    public static int MajorOf(string version)
    {
        var m = Regex.Match(version ?? "", @"(\d+)");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    public static string DescribeSupport(int angularMajor, string? engineRange = null, string engineSource = "")
    {
        if (!string.IsNullOrWhiteSpace(engineRange))
            return $"node {engineRange}   (from {engineSource})";

        var majors = SupportedMajors(angularMajor);
        if (majors.Length == 0) return "unknown";

        var text = "Node " + string.Join(" / ", majors.OrderBy(x => x));

        return IsAssumed(angularMajor)
            ? $"{text}   (assumed - run npm install so the real requirement can be read)"
            : text;
    }
}
