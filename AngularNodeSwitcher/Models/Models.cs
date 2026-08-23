namespace AngularNodeSwitcher.Models;

/// <summary>One registered Angular project and the runtime it needs.</summary>
public class ProjectProfile
{
    /// <summary>Display name, e.g. "MES Website (prod)".</summary>
    public string Name { get; set; } = "";

    /// <summary>Folder that directly contains package.json (the ClientApp folder).</summary>
    public string Path { get; set; } = "";

    /// <summary>Node version folder name to run this project with, e.g. "v18.20.8".</summary>
    public string NodeVersion { get; set; } = "";

    /// <summary>Angular major detected from package.json, cached for display.</summary>
    public int AngularMajor { get; set; }

    /// <summary>Raw @angular/core range as written in package.json.</summary>
    public string AngularRange { get; set; } = "";

    /// <summary>
    /// Adds NODE_OPTIONS=--openssl-legacy-provider. Needed when an Angular build
    /// older than v15 has to run on Node 17+ (webpack 4 md4 hash).
    /// </summary>
    public bool OpenSslLegacy { get; set; }

    /// <summary>npm script launched by the Run button.</summary>
    public string StartScript { get; set; } = "start";

    /// <summary>
    /// V8 old-space limit in MB, added as --max_old_space_size. 0 leaves Node's
    /// default (~4 GB on 64-bit), which is not enough to serve the larger MES apps -
    /// they die with "JavaScript heap out of memory" mid-build.
    /// </summary>
    public int MaxOldSpaceMb { get; set; }

    public override string ToString() => Name;

    public string Subtitle =>
        AngularMajor > 0
            ? $"Angular {AngularMajor}  ->  Node {NodeVersion}"
            : $"Node {NodeVersion}";
}

/// <summary>Persisted application settings.</summary>
public class AppConfig
{
    /// <summary>
    /// Root of the Node version store. Defaults to the existing NPMLoader layout so
    /// versions already downloaded there are picked up automatically.
    /// </summary>
    public string NodeRoot { get; set; } = @"C:\NodeLoader";

    public List<ProjectProfile> Projects { get; set; } = new();
}

/// <summary>A Node build available on nodejs.org/dist.</summary>
public class NodeRelease
{
    public string Version { get; set; } = "";
    public string? Lts { get; set; }
    public bool IsLts => !string.IsNullOrEmpty(Lts);

    public override string ToString() =>
        IsLts ? $"{Version}   (LTS {Lts})" : Version;
}
