# Angular / Node Switcher

A .NET 8 WPF desktop app for working on Angular projects that need **different Node
versions at the same time** — the MES production apps (Angular 11) and the HMES
upgrade branch (Angular 16, heading to 19).

## Why not just switch Node globally

The existing `C:\NodeLoader\NPMLoader.exe` flips one global Node version. That works,
but it means:

- you must stop and switch every time you move between the old and the new project;
- both Node versions share one npm global folder (`%APPDATA%\npm`, already on your
  PATH), so Angular 11's global CLI shadows the Angular 16/19 one and vice versa;
- you cannot run the old app and the upgrade app side by side.

This app injects the Node version into **each launched process only**. Nothing global
changes, so an Angular 11 / Node 14 terminal and an Angular 19 / Node 22 terminal can
be open at once. Each Node version also gets its own npm prefix and cache.

## No admin or domain rights needed

Verified on this machine, as a standard (non-elevated) user:

| Requirement | Status |
| --- | --- |
| Write to `C:\NodeLoader` | OK |
| `mklink /J` (directory junction) | exit 0 — junctions, unlike symlinks, need no admin or Developer Mode |
| Machine PATH already contains `C:\NodeLoader\current` | never modified by this app |
| .NET 8 SDK | 8.0.101 / 8.0.200 installed |

The manifest requests `asInvoker`, so Windows never shows a UAC prompt. Everything
written goes to `C:\NodeLoader` and `%APPDATA%\AngularNodeSwitcher`.

`nvm-windows` is deliberately *not* used — it is the one tool here that **does**
require admin, because it installs to `C:\Program Files` and creates a symlink.

## Build and package

```
.\build.ps1
```

Runs the smoke tests, publishes a single-file self-contained exe to
`release\AngularNodeSwitcher\`, and repacks
`AngularNodeSwitcher-1.0.0-win-x64.zip` (63 MB).

Tests alone:

```
dotnet run --project tests\SmokeTest\SmokeTest.csproj
```

There are no NuGet dependencies, so this builds with no network access. The zip
needs no installer and no .NET runtime on the target machine — unzip and run.

```
Angular Node Switcher\
  AngularNodeSwitcher\      WPF source
  tests\SmokeTest\          47 assertions, no UI and no network
  dist\                     README.txt + Create Desktop Shortcut.cmd
  release\                  publish output
  build.ps1
  AngularNodeSwitcher-1.0.0-win-x64.zip
```

## Layout on disk

```
C:\NodeLoader\
  versions\v14.21.3\      installed runtimes
  versions\v18.20.8\
  versions\v22.x.y\
  npm-globals\v14.21.3\   per-version npm prefix  (stops CLI leaking between projects)
  npm-cache\v14.21.3\     per-version npm cache   (npm 6 and npm 10 formats differ)
  current -> versions\... junction; on the machine PATH, used by shells opened outside this app
```

Config lives at `%APPDATA%\AngularNodeSwitcher\config.json` — plain JSON, safe to edit
or copy to another machine.

## Using it

1. **Add...** picks one folder containing `package.json`; **Scan...** walks a root
   folder and registers every Angular project under it.
2. The Angular version is read from `package.json` on every selection, so switching
   branches is picked up automatically.
3. **Recommend** picks the best installed Node for that Angular major, and warns when
   the pairing is unsupported.
4. **Open in VS Code / Open terminal / npm install / npm run** all launch with that
   project's Node on PATH and nothing else Node-ish.
5. **Set as global** repoints `C:\NodeLoader\current` for shells started outside the
   app. Projects launched from the app ignore this entirely.

The first **Set as global** finds `current` as a real folder (NPMLoader's approach)
and replaces it with a junction. Nothing is ever deleted:

- if that folder holds the **only** copy of its runtime, it is *adopted* into
  `versions\<version>\` so the runtime survives;
- otherwise it is renamed to `current.backup-<timestamp>`.

After that, switching is instant.

### One-off repair done on 2026-08-11

`versions\v14.21.3` was **empty**. NPMLoader had *moved* Node 14 into `current`
instead of copying it, so the version store no longer held it — the app correctly
reported "Node v14.21.3 is not installed" for all four Angular 11 projects. Fixed by
copying `current\*` back into `versions\v14.21.3\`. The adoption rule above is what
stops this recurring.

## Angular to Node support matrix

Taken from the `engines` constraint each `@angular/cli` release ships with.

| Angular | Supported Node | Notes |
| --- | --- | --- |
| 11, 12 | 12, 14 | npm 6 |
| 13, 14 | 14, 16 | |
| 15 | 14, 16, 18 | webpack 5 — legacy OpenSSL no longer needed |
| 16 | 16.14+, 18.10+ | the HMES upgrade branch today |
| 17 | 18.13+, 20.9+ | |
| 18, 19 | 18.19+, 20.11+, 22 | |
| 20 | 20.19+, 22.12+, 24 | |

## Two Windows traps this app cannot fix for you

**VS Code reuses a running instance.** `code <folder>` hands the folder to an
already-running VS Code over IPC, so the new window's integrated terminal inherits
that process's environment, not the one set here. Use **Open terminal** from the app
for anything that runs Node, or close every VS Code window first. Editing needs no
Node, so it only matters for commands.

**MAX_PATH.** Some MES component paths exceed 260 characters. With
`core.longpaths` unset and Windows `LongPathsEnabled=0`, git *silently* fails to
check those files out - it creates the directories but not the files - and the build
then fails with `Module not found` plus thousands of misleading `NG8001 / NG8002 /
NG8004` template errors that are pure fallout. Diagnose with:

```
git ls-files --deleted          # tracked files missing from disk
```

Fix per-repo, no admin needed:

```
git config core.longpaths true
git checkout -- <the missing paths>
```

The durable fixes are shortening the paths, or `LongPathsEnabled=1` machine-wide
(that one does need admin).

## Things worth knowing

- **Angular CLI is per project.** Never `npm i -g @angular/cli` for these. Use
  `npx ng build` or the npm scripts; the local `node_modules/.bin/ng` is what matters.
  The per-version npm prefix in this app is a safety net, not a licence to go global.
- **Node 24 will not work for Angular 19.** You have `v24.13.1` installed, but Angular
  19 supports 18.19 / 20.11 / 22 only. Download **Node 22 LTS** before starting the
  19 work.
- **`--openssl-legacy-provider`** is only for Angular below 15 forced onto Node 17+.
  Angular 11 on Node 14 does not need it; the tickbox stays off.
- **`npm install` on the Angular 11 apps** may need Python and VS Build Tools if the
  lockfile still pulls `node-sass`. That is a machine prerequisite, not something this
  app can arrange.
- **If nodejs.org is blocked** by the corporate proxy, use **Import zip**: fetch
  `node-vX.Y.Z-win-x64.zip` on any machine, copy it over, and import. The downloader
  does try the system proxy with your Windows credentials first.
