using System.IO;
using AngularNodeSwitcher.Models;
using AngularNodeSwitcher.Services;

// Smoke tests for the logic that decides which Node runs. No UI, no network.
// Exit code 0 = pass, 1 = fail.

var failures = new List<string>();

void Check(string name, bool condition, string detail = "")
{
    if (condition)
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"  PASS  {name}");
    }
    else
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"  FAIL  {name}   {detail}");
        failures.Add(name);
    }
    Console.ResetColor();
}

var sandbox = Path.Combine(Path.GetTempPath(), "ans-smoke-" + Guid.NewGuid().ToString("N"));

try
{
    // ---------- version parsing ----------
    Console.WriteLine("version parsing");
    Check("v18.20.8 sorts above v14.21.3",
        NodeManager.ParseVersion("v18.20.8") > NodeManager.ParseVersion("v14.21.3"));
    Check("v24.13.1 sorts above v18.20.8",
        NodeManager.ParseVersion("v24.13.1") > NodeManager.ParseVersion("v18.20.8"));
    Check("v14.21.3 sorts above v14.9.0",
        NodeManager.ParseVersion("v14.21.3") > NodeManager.ParseVersion("v14.9.0"));
    Check("garbage parses to 0", NodeManager.ParseVersion("not-a-version") == 0);

    // ---------- package.json detection ----------
    Console.WriteLine("\nangular detection");

    string MakeProject(string name, string core)
    {
        var dir = Path.Combine(sandbox, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "package.json"),
            $$"""
            { "name": "{{name}}",
              "dependencies": { "@angular/core": "{{core}}" },
              "devDependencies": { "@angular/cli": "{{core}}" } }
            """);
        return dir;
    }

    var oldMes = MakeProject("mes-old", "^11.0.1");
    var upgrade = MakeProject("hmes-upgrade", "^16.0.0");
    var ng19 = MakeProject("ng19", "^19.2.0");

    Check("Angular 11 detected", AngularDetector.Detect(oldMes)?.Major == 11);
    Check("Angular 16 detected", AngularDetector.Detect(upgrade)?.Major == 16);
    Check("Angular 19 detected", AngularDetector.Detect(ng19)?.Major == 19);
    Check("range preserved", AngularDetector.Detect(oldMes)?.Range == "^11.0.1");

    var empty = Path.Combine(sandbox, "not-angular");
    Directory.CreateDirectory(empty);
    Check("non-angular folder returns null", AngularDetector.Detect(empty) is null);

    // ---------- recommendation ----------
    Console.WriteLine("\nnode recommendation");
    var installed = new List<string> { "v14.21.3", "v18.20.8", "v24.13.1" };

    Check("Angular 11 -> Node 14", AngularDetector.Recommend(11, installed) == "v14.21.3",
        AngularDetector.Recommend(11, installed));
    Check("Angular 16 -> Node 18", AngularDetector.Recommend(16, installed) == "v18.20.8",
        AngularDetector.Recommend(16, installed));
    Check("Angular 19 falls back to Node 18 when 22 absent",
        AngularDetector.Recommend(19, installed) == "v18.20.8",
        AngularDetector.Recommend(19, installed));
    Check("Angular 19 prefers Node 22 once installed",
        AngularDetector.Recommend(19, installed.Append("v22.14.0")) == "v22.14.0",
        AngularDetector.Recommend(19, installed.Append("v22.14.0")));
    Check("highest patch within a major wins",
        AngularDetector.Recommend(11, new[] { "v14.9.0", "v14.21.3" }) == "v14.21.3");

    // ---------- semver range matching ----------
    // The whole point: a major-only check would bless Node 24.13.1 against
    // ^24.15.0, which is exactly the trap Angular 22 sets.
    Console.WriteLine("\nengines range matching");
    const string ng22 = "^22.22.3 || ^24.15.0 || >=26.0.0";

    Check("24.13.1 does NOT satisfy ^24.15.0", !AngularDetector.SatisfiesRange("v24.13.1", ng22));
    Check("24.15.0 satisfies ^24.15.0", AngularDetector.SatisfiesRange("v24.15.0", ng22));
    Check("24.19.0 satisfies ^24.15.0", AngularDetector.SatisfiesRange("v24.19.0", ng22));
    Check("25.0.0 does not satisfy (no clause)", !AngularDetector.SatisfiesRange("v25.0.0", ng22));
    Check("22.23.2 satisfies ^22.22.3", AngularDetector.SatisfiesRange("v22.23.2", ng22));
    Check("22.14.0 does NOT satisfy ^22.22.3", !AngularDetector.SatisfiesRange("v22.14.0", ng22));
    Check("26.7.0 satisfies >=26.0.0", AngularDetector.SatisfiesRange("v26.7.0", ng22));
    Check("18.20.8 satisfies nothing", !AngularDetector.SatisfiesRange("v18.20.8", ng22));
    Check("garbage version fails safely", !AngularDetector.SatisfiesRange("nonsense", ng22));
    Check("empty range fails safely", !AngularDetector.SatisfiesRange("v24.19.0", ""));

    // ---------- angular newer than the built-in table ----------
    Console.WriteLine("\nangular newer than the table (21, 22, ...)");
    var pwa = AngularDetector.Detect(MakeProject("pwa", "^22.0.0"));
    Check("Angular 22 detected", pwa?.Major == 22);
    Check("Angular 22 uses the verified range", pwa?.EngineRange == ng22, pwa?.EngineRange ?? "");
    Check("its source is named", pwa?.EngineSource == "built-in table", pwa?.EngineSource ?? "");

    Check("Angular 22 rejects the installed 24.13.1",
        AngularDetector.IsMismatch(22, "v24.13.1", pwa!.EngineRange));
    Check("Angular 22 accepts 24.19.0",
        !AngularDetector.IsMismatch(22, "v24.19.0", pwa.EngineRange));
    Check("recommendation falls back to the pin when nothing installed fits",
        AngularDetector.Recommend(22, installed, pwa.EngineRange) == "v24.19.0",
        AngularDetector.Recommend(22, installed, pwa.EngineRange));
    Check("recommendation picks a satisfying runtime once present",
        AngularDetector.Recommend(22, installed.Append("v24.19.0"), pwa.EngineRange) == "v24.19.0");
    Check("table majors are never 'assumed'", !AngularDetector.IsAssumed(16));
    Check("Angular 21 has no verified range, so it is assumed", AngularDetector.IsAssumed(21));

    // A real engines constraint must beat everything else.
    Console.WriteLine("\nengines.node from the project");
    Check("parses a multi-clause range",
        AngularDetector.ParseNodeRange("^20.19.0 || ^22.12.0 || ^24.0.0")
            .SequenceEqual(new[] { 24, 22, 20 }));
    Check("empty range yields nothing", AngularDetector.ParseNodeRange(null).Length == 0);
    Check("engines override the assumption", !AngularDetector.IsAssumed(21, ">=22.0.0"));
    Check("engines override the table for Angular 16",
        !AngularDetector.IsMismatch(16, "v24.13.1", "^24.0.0"));

    var enginesProject = MakeProject("with-engines", "^22.0.0");
    var cliDir = Path.Combine(enginesProject, "node_modules", "@angular", "cli");
    Directory.CreateDirectory(cliDir);
    File.WriteAllText(Path.Combine(cliDir, "package.json"),
        """{ "version": "22.0.1", "engines": { "node": "^24.20.0" } }""");

    var withEngines = AngularDetector.Detect(enginesProject);
    Check("installed CLI beats the built-in table",
        withEngines?.EngineRange == "^24.20.0", withEngines?.EngineRange ?? "");
    Check("engine source is reported",
        withEngines?.EngineSource == "installed @angular/cli", withEngines?.EngineSource ?? "");
    Check("project with no engines and no known range reports none",
        AngularDetector.Detect(oldMes)!.EngineRange.Length == 0);

    // ---------- mismatch warnings ----------
    Console.WriteLine("\ncompatibility warnings");
    Check("Angular 19 on Node 24 is a mismatch", AngularDetector.IsMismatch(19, "v24.13.1"));
    Check("Angular 19 on Node 22 is fine", !AngularDetector.IsMismatch(19, "v22.14.0"));
    Check("Angular 11 on Node 18 is a mismatch", AngularDetector.IsMismatch(11, "v18.20.8"));
    Check("Angular 11 on Node 14 is fine", !AngularDetector.IsMismatch(11, "v14.21.3"));
    Check("unknown angular never warns", !AngularDetector.IsMismatch(0, "v22.14.0"));

    Check("Angular 11 on Node 18 needs openssl-legacy",
        AngularDetector.NeedsOpenSslLegacy(11, "v18.20.8"));
    Check("Angular 11 on Node 14 does not",
        !AngularDetector.NeedsOpenSslLegacy(11, "v14.21.3"));
    Check("Angular 16 never needs it",
        !AngularDetector.NeedsOpenSslLegacy(16, "v18.20.8"));

    // ---------- version store + junction switching ----------
    Console.WriteLine("\nnode store and junction switching");
    var store = Path.Combine(sandbox, "store");
    var nodes = new NodeManager(store);

    foreach (var v in new[] { "v14.21.3", "v18.20.8" })
    {
        var dir = nodes.VersionDir(v);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "node.exe"), "stub");
    }

    Check("both runtimes listed", nodes.ListInstalled().Count == 2);
    Check("newest listed first", nodes.ListInstalled()[0] == "v18.20.8");
    Check("IsInstalled true for present", nodes.IsInstalled("v18.20.8"));
    Check("IsInstalled false for absent", !nodes.IsInstalled("v22.14.0"));

    // This is the switch that must work without admin rights.
    nodes.SetGlobal("v18.20.8", _ => { });
    Check("current is a junction", NodeManager.IsJunction(nodes.CurrentDir));
    Check("global reads back as v18.20.8", nodes.GetGlobalVersion() == "v18.20.8",
        nodes.GetGlobalVersion() ?? "<null>");

    nodes.SetGlobal("v14.21.3", _ => { });
    Check("re-switch works", nodes.GetGlobalVersion() == "v14.21.3",
        nodes.GetGlobalVersion() ?? "<null>");
    Check("switching never destroys the target",
        File.Exists(Path.Combine(nodes.VersionDir("v18.20.8"), "node.exe")));

    var uninstallBlocked = false;
    try { nodes.Uninstall("v14.21.3"); }
    catch (InvalidOperationException) { uninstallBlocked = true; }
    Check("cannot uninstall the active global", uninstallBlocked);

    // ---------- taking over an NPMLoader-style real \current folder ----------
    Console.WriteLine("\nadopting a real current folder");
    Check("ReadNodeVersion is null for a missing file",
        NodeManager.ReadNodeVersion(Path.Combine(store, "nope", "node.exe")) is null);
    Check("ReadNodeVersion is null for a non-executable stub",
        NodeManager.ReadNodeVersion(Path.Combine(nodes.VersionDir("v18.20.8"), "node.exe")) is null);

    // Replace the junction with a real folder, the way NPMLoader leaves it.
    Directory.Delete(nodes.CurrentDir);
    Directory.CreateDirectory(nodes.CurrentDir);
    File.WriteAllText(Path.Combine(nodes.CurrentDir, "node.exe"), "stub");
    File.WriteAllText(Path.Combine(nodes.CurrentDir, "keepme.txt"), "irreplaceable");

    nodes.SetGlobal("v18.20.8", _ => { });

    var backups = Directory.GetDirectories(store, "current.backup-*");
    Check("a real current folder is never deleted", backups.Length == 1);
    Check("its contents survive",
        backups.Length == 1 && File.Exists(Path.Combine(backups[0], "keepme.txt")));
    Check("current is a junction again", NodeManager.IsJunction(nodes.CurrentDir));

    // ---------- launch environment isolation ----------
    Console.WriteLine("\nlaunch environment");
    var launcher = new LauncherService(nodes);

    var profile = new ProjectProfile
    {
        Name = "old mes",
        Path = oldMes,
        NodeVersion = "v14.21.3",
        AngularMajor = 11
    };

    var env = launcher.BuildEnvironment(profile);
    var path = env["PATH"];
    var first = path.Split(';')[0];

    Check("chosen runtime is first on PATH", first == nodes.VersionDir("v14.21.3"), first);
    Check("per-version npm prefix set", env["npm_config_prefix"] == nodes.GlobalsDir("v14.21.3"));
    Check("per-version npm cache set", env["npm_config_cache"] == nodes.CacheDir("v14.21.3"));
    Check("npm prefix folder created", Directory.Exists(env["npm_config_prefix"]));
    Check("shared Roaming npm stripped", !path.Contains(@"Roaming\npm", StringComparison.OrdinalIgnoreCase));
    Check("global NodeLoader stripped", !path.Contains("NodeLoader", StringComparison.OrdinalIgnoreCase));
    Check("no openssl flag on Node 14", !env.ContainsKey("NODE_OPTIONS"));

    profile.OpenSslLegacy = true;
    Check("openssl flag applied when ticked",
        launcher.BuildEnvironment(profile)["NODE_OPTIONS"] == "--openssl-legacy-provider");

    // The large MES apps OOM on Node's default heap, so both settings must be able
    // to share the single NODE_OPTIONS variable.
    profile.OpenSslLegacy = false;
    profile.MaxOldSpaceMb = 8192;
    Check("heap limit applied",
        launcher.BuildEnvironment(profile)["NODE_OPTIONS"] == "--max_old_space_size=8192",
        launcher.BuildEnvironment(profile).GetValueOrDefault("NODE_OPTIONS", "<none>"));

    profile.OpenSslLegacy = true;
    Check("both flags combine into one NODE_OPTIONS",
        launcher.BuildEnvironment(profile)["NODE_OPTIONS"] == "--openssl-legacy-provider --max_old_space_size=8192",
        launcher.BuildEnvironment(profile).GetValueOrDefault("NODE_OPTIONS", "<none>"));

    profile.OpenSslLegacy = false;
    profile.MaxOldSpaceMb = 0;
    Check("no NODE_OPTIONS when neither is set",
        !launcher.BuildEnvironment(profile).ContainsKey("NODE_OPTIONS"));

    // Two projects at once is the whole point of the app.
    var newer = new ProjectProfile { Name = "upgrade", Path = upgrade, NodeVersion = "v18.20.8", AngularMajor = 16 };
    var envB = launcher.BuildEnvironment(newer);

    Check("two profiles resolve to different runtimes",
        env["PATH"].Split(';')[0] != envB["PATH"].Split(';')[0]);
    Check("two profiles get separate npm prefixes",
        env["npm_config_prefix"] != envB["npm_config_prefix"]);
}
finally
{
    try
    {
        // The junction must be unlinked before a recursive delete, or the
        // delete would follow it into the version folder.
        var current = Path.Combine(sandbox, "store", "current");
        if (NodeManager.IsJunction(current)) Directory.Delete(current);
        if (Directory.Exists(sandbox)) Directory.Delete(sandbox, true);
    }
    catch { }
}

Console.WriteLine();
if (failures.Count == 0)
{
    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine("All smoke tests passed.");
    Console.ResetColor();
    return 0;
}

Console.ForegroundColor = ConsoleColor.Red;
Console.WriteLine($"{failures.Count} test(s) failed: {string.Join(", ", failures)}");
Console.ResetColor();
return 1;
