using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using AngularNodeSwitcher.Models;
using AngularNodeSwitcher.Services;
using Microsoft.Win32;

namespace AngularNodeSwitcher;

public partial class MainWindow : Window
{
    private AppConfig _cfg = new();
    private NodeManager _nodes = null!;
    private LauncherService _launcher = null!;
    private ProjectProfile? _current;

    /// <summary>Guards control events while the details pane is being populated.</summary>
    private bool _loading;

    /// <summary>Real engines.node constraint for the selected project, when one exists.</summary>
    private string _engineRange = "";
    private string _engineSource = "";

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _cfg = ConfigStore.Load();
        _nodes = new NodeManager(_cfg.NodeRoot);
        _launcher = new LauncherService(_nodes);

        // Shown so a stale extracted copy is obvious at a glance. An older build
        // silently drops settings it does not know about when it saves the config.
        var exe = Environment.ProcessPath;
        var built = exe is not null && File.Exists(exe) ? File.GetLastWriteTime(exe).ToString("yyyy-MM-dd HH:mm") : "unknown";
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "?";

        Title = $"Angular / Node Switcher  {version}  (build {built})";
        TxtRoot.Text = $"Node store: {_cfg.NodeRoot}    Config: {ConfigStore.ConfigPath}";
        TxtBuild.Text = $"v{version}  ·  build {built}";

        var admin = new WindowsPrincipal(WindowsIdentity.GetCurrent())
            .IsInRole(WindowsBuiltInRole.Administrator);
        TxtElevation.Text = admin ? "running elevated" : "running as standard user";

        Log("Started. No elevation or domain admin rights are required.");

        if (!Directory.Exists(_cfg.NodeRoot))
            Log($"WARNING: node store {_cfg.NodeRoot} does not exist yet.");

        RefreshNodes();
        RefreshProjects();

        if (_cfg.Projects.Count == 0)
            Log("No projects registered yet. Use Add... for one folder, or Scan... to find them all.");
    }

    // ================= projects =================

    private void RefreshProjects(ProjectProfile? select = null)
    {
        LstProjects.ItemsSource = null;
        LstProjects.ItemsSource = _cfg.Projects;

        if (select is not null && _cfg.Projects.Contains(select))
            LstProjects.SelectedItem = select;
        else if (_cfg.Projects.Count > 0 && LstProjects.SelectedItem is null)
            LstProjects.SelectedIndex = 0;
    }

    private void LstProjects_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _current = LstProjects.SelectedItem as ProjectProfile;
        PnlDetails.IsEnabled = _current is not null;

        if (_current is null) return;

        _loading = true;
        try
        {
            TxtName.Text = _current.Name;
            TxtPath.Text = _current.Path;
            TxtScript.Text = _current.StartScript;
            TxtHeap.Text = _current.MaxOldSpaceMb.ToString();
            ChkOpenSsl.IsChecked = _current.OpenSslLegacy;

            // Re-read package.json every time: the upgrade branch changes underneath us,
            // and node_modules may have appeared since the last look.
            var det = AngularDetector.Detect(_current.Path);
            _engineRange = det?.EngineRange ?? "";
            _engineSource = det?.EngineSource ?? "";

            if (det is not null)
            {
                _current.AngularMajor = det.Major;
                _current.AngularRange = det.Range;
            }

            TxtAngular.Text = _current.AngularMajor > 0
                ? $"Angular {_current.AngularMajor}   (@angular/core {_current.AngularRange})"
                : "No package.json / @angular/core found in this folder.";

            TxtSupport.Text = _current.AngularMajor > 0
                ? $"Supports {AngularDetector.DescribeSupport(_current.AngularMajor, _engineRange, _engineSource)}"
                : "";

            PopulateNodeCombo(_current.NodeVersion);
            UpdateNodeWarning();
        }
        finally
        {
            _loading = false;
        }
    }

    private void PopulateNodeCombo(string selected)
    {
        var installed = _nodes.ListInstalled();

        // Keep a configured-but-missing version visible instead of silently losing it.
        if (!string.IsNullOrWhiteSpace(selected) && !installed.Contains(selected))
            installed.Insert(0, selected);

        CmbNode.ItemsSource = installed;
        CmbNode.SelectedItem = installed.Contains(selected) ? selected : null;
    }

    private void UpdateNodeWarning()
    {
        if (_current is null) { TxtNodeWarn.Visibility = Visibility.Collapsed; return; }

        var version = CmbNode.SelectedItem as string ?? "";
        var msgs = new List<string>();

        // The quiet failure: a project added but never given a Node version, or
        // chosen in the dropdown and never saved.
        if (string.IsNullOrWhiteSpace(version))
            msgs.Add("No Node version chosen for this project. Pick one above, then press Save changes.");

        if (!string.IsNullOrWhiteSpace(version) && !_nodes.IsInstalled(version))
            msgs.Add($"Node {version} is not installed. Download it in the right-hand panel first.");

        if (AngularDetector.IsMismatch(_current.AngularMajor, version, _engineRange))
            msgs.Add($"Angular {_current.AngularMajor} does not support Node " +
                     $"{AngularDetector.MajorOf(version)}. Expected " +
                     $"{AngularDetector.DescribeSupport(_current.AngularMajor, _engineRange, _engineSource)}.");

        if (AngularDetector.IsAssumed(_current.AngularMajor, _engineRange))
            msgs.Add($"Angular {_current.AngularMajor} is newer than this app's built-in table, so its " +
                     "Node requirement is an assumption. Run npm install and reselect the project to " +
                     "read the real one from the installed CLI.");

        if (AngularDetector.NeedsOpenSslLegacy(_current.AngularMajor, version) && ChkOpenSsl.IsChecked != true)
            msgs.Add("This combination usually needs the --openssl-legacy-provider option ticked.");

        TxtNodeWarn.Text = string.Join("\n", msgs);
        TxtNodeWarn.Visibility = msgs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CmbNode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        UpdateNodeWarning();
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select the folder containing package.json" };
        if (dlg.ShowDialog(this) != true) return;

        AddProject(dlg.FolderName, announce: true);
        ConfigStore.Save(_cfg);
    }

    /// <summary>
    /// Accepts a repository root and descends to the folder that actually holds
    /// package.json. Picking the repo root is the easy mistake, and npm then fails
    /// with a bare ENOENT that does not explain itself.
    /// </summary>
    private string ResolveProjectFolder(string folder, bool announce)
    {
        if (File.Exists(Path.Combine(folder, "package.json"))) return folder;

        // Only descend when there is exactly one Angular project below, so an
        // ambiguous repo is never silently resolved to the wrong app.
        var found = FindAngularFolders(folder, 3).Take(2).ToList();
        if (found.Count != 1) return folder;

        if (announce) Log($"No package.json in that folder - using {found[0]} instead.");
        return found[0];
    }

    private ProjectProfile? AddProject(string folder, bool announce)
    {
        folder = ResolveProjectFolder(folder, announce);

        if (_cfg.Projects.Any(p => string.Equals(p.Path, folder, StringComparison.OrdinalIgnoreCase)))
        {
            if (announce) Log($"Already registered: {folder}");
            return null;
        }

        var det = AngularDetector.Detect(folder);
        var installed = _nodes.ListInstalled();

        var profile = new ProjectProfile
        {
            Path = folder,
            Name = SuggestName(folder),
            AngularMajor = det?.Major ?? 0,
            AngularRange = det?.Range ?? "",
            NodeVersion = det is not null
                ? AngularDetector.Recommend(det.Major, installed, det.EngineRange)
                : installed.FirstOrDefault() ?? ""
        };

        profile.OpenSslLegacy = AngularDetector.NeedsOpenSslLegacy(profile.AngularMajor, profile.NodeVersion);

        _cfg.Projects.Add(profile);
        RefreshProjects(profile);

        Log($"Added {profile.Name}: Angular {profile.AngularMajor} -> Node {profile.NodeVersion}");
        return profile;
    }

    /// <summary>
    /// "ClientApp" alone is useless when four MES apps all end in it, so drop the
    /// generic wrapper segments and keep the two most specific ones that remain
    /// (e.g. "Emblishment / ResQ.WEB").
    /// </summary>
    private static string SuggestName(string folder)
    {
        var generic = new[] { "clientapp", "src", "app", "frontend", "client", "web" };

        var segments = new List<string>();
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            var name = dir.Name.Trim(Path.DirectorySeparatorChar, ':');
            if (string.IsNullOrEmpty(name)) continue;
            if (generic.Contains(name.ToLowerInvariant())) continue;
            segments.Insert(0, name);
        }

        var pick = segments.TakeLast(2).ToList();
        return pick.Count > 0 ? string.Join(" / ", pick) : new DirectoryInfo(folder).Name;
    }

    private void BtnScan_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select a root folder to scan for Angular projects" };
        if (dlg.ShowDialog(this) != true) return;

        Log($"Scanning {dlg.FolderName} ...");
        var found = 0;

        foreach (var folder in FindAngularFolders(dlg.FolderName, 6))
        {
            if (AddProject(folder, announce: false) is not null) found++;
        }

        ConfigStore.Save(_cfg);
        Log(found > 0 ? $"Scan complete: {found} new project(s)." : "Scan complete: nothing new found.");
    }

    /// <summary>Depth-limited search for folders holding an Angular package.json.</summary>
    private static IEnumerable<string> FindAngularFolders(string root, int maxDepth)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();

            if (File.Exists(Path.Combine(dir, "package.json")) &&
                AngularDetector.Detect(dir) is not null)
            {
                // An Angular project never nests another one below it.
                yield return dir;
                continue;
            }

            if (depth >= maxDepth) continue;

            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch { continue; }

            foreach (var sub in subs)
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') ||
                    name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("dist", StringComparison.OrdinalIgnoreCase))
                    continue;

                queue.Enqueue((sub, depth + 1));
            }
        }
    }

    private void BtnRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;

        var answer = MessageBox.Show(
            $"Remove \"{_current.Name}\" from this list?\n\nOnly the entry is removed - nothing on disk is touched.",
            "Remove project", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        Log($"Removed {_current.Name}");
        _cfg.Projects.Remove(_current);
        _current = null;
        ConfigStore.Save(_cfg);
        RefreshProjects();
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;

        var dlg = new OpenFolderDialog { Title = "Select the folder containing package.json" };
        if (dlg.ShowDialog(this) != true) return;

        _current.Path = dlg.FolderName;
        TxtPath.Text = dlg.FolderName;

        var det = AngularDetector.Detect(dlg.FolderName);
        _current.AngularMajor = det?.Major ?? 0;
        _current.AngularRange = det?.Range ?? "";

        LstProjects_SelectionChanged(this, null!);
    }

    private void BtnRecommend_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;

        if (_current.AngularMajor == 0)
        {
            Log("Cannot recommend: no Angular version detected for this folder.");
            return;
        }

        var pick = AngularDetector.Recommend(_current.AngularMajor, _nodes.ListInstalled(), _engineRange);
        PopulateNodeCombo(pick);
        CmbNode.SelectedItem = pick;
        ChkOpenSsl.IsChecked = AngularDetector.NeedsOpenSslLegacy(_current.AngularMajor, pick);

        UpdateNodeWarning();
        Log($"Recommended Node {pick} for Angular {_current.AngularMajor}.");
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveCurrent(verbose: true);

    private bool SaveCurrent(bool verbose)
    {
        if (_current is null) return false;

        if (string.IsNullOrWhiteSpace(TxtName.Text))
        {
            MessageBox.Show("Give the project a name.", "Missing name", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        _current.Name = TxtName.Text.Trim();
        _current.NodeVersion = CmbNode.SelectedItem as string ?? "";
        _current.OpenSslLegacy = ChkOpenSsl.IsChecked == true;
        _current.StartScript = string.IsNullOrWhiteSpace(TxtScript.Text) ? "start" : TxtScript.Text.Trim();

        if (!int.TryParse(TxtHeap.Text?.Trim(), out var heap) || heap < 0)
        {
            MessageBox.Show("Node heap limit must be a whole number of MB (0 for Node's default).",
                "Invalid heap limit", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        _current.MaxOldSpaceMb = heap;

        ConfigStore.Save(_cfg);
        RefreshProjects(_current);

        if (verbose) Log($"Saved {_current.Name}.");
        return true;
    }

    // ================= launching =================

    /// <summary>Commits pending edits and verifies the runtime exists before launching.</summary>
    private ProjectProfile? Ready()
    {
        if (_current is null) return null;
        if (!SaveCurrent(verbose: false)) return null;

        if (!Directory.Exists(_current.Path))
        {
            MessageBox.Show($"Project folder no longer exists:\n{_current.Path}",
                "Missing folder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        // npm run from a folder with no package.json fails with a bare ENOENT that
        // does not say what is actually wrong, so catch it here and say it plainly.
        if (!File.Exists(Path.Combine(_current.Path, "package.json")))
        {
            var hint = FindAngularFolders(_current.Path, 3).Take(2).ToList();
            var suggestion = hint.Count == 1
                ? $"\n\nIt looks like you want:\n{hint[0]}\n\nUse the ... button to point at that folder."
                : "\n\nPick the folder that contains package.json - in these repos it is usually ClientApp.";

            MessageBox.Show(
                $"There is no package.json in:\n{_current.Path}\n\nThis is usually the repository root rather than the Angular app.{suggestion}",
                "No package.json here", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        if (!_nodes.IsInstalled(_current.NodeVersion))
        {
            MessageBox.Show(
                $"Node {_current.NodeVersion} is not installed.\n\nDownload or import it in the right-hand panel first.",
                "Node not installed", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        return _current;
    }

    private void Launch(string what, Action<ProjectProfile> action)
    {
        var p = Ready();
        if (p is null) return;

        try
        {
            action(p);
            Log($"{what}: {p.Name} with Node {p.NodeVersion}{(p.OpenSslLegacy ? " (+openssl-legacy)" : "")}");
        }
        catch (Exception ex)
        {
            Log($"FAILED {what}: {ex.Message}");
            MessageBox.Show(ex.Message, "Launch failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnCode_Click(object sender, RoutedEventArgs e)
        => Launch("VS Code", p => _launcher.OpenVsCode(p));

    private void BtnTerm_Click(object sender, RoutedEventArgs e)
        => Launch("Terminal", p => _launcher.OpenTerminal(p));

    private void BtnRun_Click(object sender, RoutedEventArgs e)
        => Launch("npm run", p => _launcher.RunNpm(p, $"run {p.StartScript}"));

    private void BtnInstall_Click(object sender, RoutedEventArgs e)
        => Launch("npm install", p => _launcher.RunNpm(p, "install"));

    private void BtnFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not null) LauncherService.OpenFolder(_current);
    }

    private void BtnEnv_Click(object sender, RoutedEventArgs e)
    {
        var p = Ready();
        if (p is null) return;

        var env = _launcher.BuildEnvironment(p);
        Log($"--- environment for {p.Name} ---");

        foreach (var kv in env.OrderBy(k => k.Key))
        {
            // PATH is long; only the entries that actually decide which node runs matter.
            var value = kv.Key == "PATH"
                ? string.Join(";", kv.Value.Split(';').Take(2)) + ";..."
                : kv.Value;
            Log($"  {kv.Key} = {value}");
        }
    }

    // ================= node runtimes =================

    private void RefreshNodes()
    {
        var installed = _nodes.ListInstalled();
        LstNodes.ItemsSource = installed;

        var global = _nodes.GetGlobalVersion();
        TxtGlobal.Text = global ?? "unknown";

        if (global is not null && !NodeManager.IsJunction(_nodes.CurrentDir))
            Log($"Note: {_nodes.CurrentDir} is a real folder, not a junction. " +
                "The first 'Set as global' will back it up and replace it with a junction (instant switching).");

        Log($"{installed.Count} Node runtime(s) installed: {string.Join(", ", installed)}");
    }

    private void BtnSetGlobal_Click(object sender, RoutedEventArgs e)
    {
        if (LstNodes.SelectedItem is not string version)
        {
            MessageBox.Show("Select an installed runtime first.", "Set as global",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MessageBox.Show(
            $"Point {_nodes.CurrentDir} at Node {version}?\n\n" +
            "This changes the default Node for every NEW terminal on this machine.\n" +
            "Projects launched from this app are unaffected - they always use their own version.",
            "Set global Node", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        try
        {
            _nodes.SetGlobal(version, Log);
            TxtGlobal.Text = version;
        }
        catch (Exception ex)
        {
            Log($"FAILED to set global Node: {ex.Message}");
            MessageBox.Show(ex.Message, "Switch failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnUninstall_Click(object sender, RoutedEventArgs e)
    {
        if (LstNodes.SelectedItem is not string version) return;

        var inUse = _cfg.Projects.Where(p => p.NodeVersion == version).Select(p => p.Name).ToList();
        var warning = inUse.Count > 0
            ? $"\n\nStill used by: {string.Join(", ", inUse)}"
            : "";

        var answer = MessageBox.Show(
            $"Delete Node {version} from {_nodes.VersionsDir}?{warning}",
            "Uninstall runtime", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes) return;

        try
        {
            _nodes.Uninstall(version);
            Log($"Uninstalled {version}.");
            RefreshNodes();
        }
        catch (Exception ex)
        {
            Log($"FAILED to uninstall: {ex.Message}");
            MessageBox.Show(ex.Message, "Uninstall failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnFetch_Click(object sender, RoutedEventArgs e)
    {
        BtnFetch.IsEnabled = false;
        Log("Fetching release list from nodejs.org ...");

        try
        {
            var releases = await NodeManager.FetchAvailableAsync();

            // LTS lines first - those are the ones Angular actually supports.
            CmbAvailable.ItemsSource = releases.OrderByDescending(r => r.IsLts)
                                               .ThenByDescending(r => NodeManager.ParseVersion(r.Version))
                                               .ToList();
            CmbAvailable.SelectedIndex = 0;
            BtnDownload.IsEnabled = true;

            Log($"{releases.Count} downloadable versions listed.");
        }
        catch (Exception ex)
        {
            Log($"Could not reach nodejs.org: {ex.Message}");
            Log("Use 'Import zip' instead: download node-vX-win-x64.zip on any machine and import it here.");
        }
        finally
        {
            BtnFetch.IsEnabled = true;
        }
    }

    private async void BtnDownload_Click(object sender, RoutedEventArgs e)
    {
        if (CmbAvailable.SelectedItem is not NodeRelease release) return;

        BtnDownload.IsEnabled = false;

        try
        {
            var progress = new Progress<string>(Log);
            await _nodes.DownloadAsync(release.Version, progress);
            RefreshNodes();

            if (_current is not null) PopulateNodeCombo(_current.NodeVersion);
        }
        catch (Exception ex)
        {
            Log($"Download failed: {ex.Message}");
            MessageBox.Show(ex.Message, "Download failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnDownload.IsEnabled = true;
        }
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select a node-vX.Y.Z-win-x64.zip",
            Filter = "Node win-x64 zip|*.zip"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var progress = new Progress<string>(Log);
            _nodes.ImportZip(dlg.FileName, progress);
            RefreshNodes();

            if (_current is not null) PopulateNodeCombo(_current.NodeVersion);
        }
        catch (Exception ex)
        {
            Log($"Import failed: {ex.Message}");
            MessageBox.Show(ex.Message, "Import failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ================= log =================

    private void Log(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => Log(message));
            return;
        }

        TxtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        TxtLog.ScrollToEnd();
    }
}

