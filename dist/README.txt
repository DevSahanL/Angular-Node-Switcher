Angular / Node Switcher 1.0.0
=============================

Runs each Angular project with its own Node version, at the same time.

No install. No admin rights. No UAC prompt.


GETTING STARTED
---------------
1. Unzip anywhere you can write (Desktop, D:\Tools, a USB stick).
2. Run "Create Desktop Shortcut.cmd" once, if you want a desktop icon.
3. Start AngularNodeSwitcher.exe.

On first start it reads the Node runtimes already in C:\NodeLoader\versions
and lists any projects you have registered before.


ADDING YOUR PROJECTS
--------------------
Scan...   point it at D:\My job works and it finds every Angular project
          underneath, reads each package.json, and picks a matching Node.

Add...    register one folder by hand. Pick the folder that directly
          contains package.json - usually ...\ResQ.WEB\ClientApp.


DAY TO DAY
----------
Select a project on the left, then:

  Open in VS Code   opens the folder with that project's Node on PATH
  Open terminal     PowerShell in the folder, prints node -v and npm -v
  npm install       installs dependencies with the correct Node
  npm run ...       runs the script named in the details pane
  Show env          prints exactly what the launch will use

Every launch is independent. An Angular 11 window on Node 14 and an
Angular 19 window on Node 22 can be open side by side.

Always build with the project's own CLI - "npx ng build", not a globally
installed "ng".

IMPORTANT - VS Code reuses a running instance. If VS Code is already
open, the folder is handed to that existing process and its integrated
terminal keeps the OLD environment. To be certain of the Node version,
use "Open terminal" from this app, or close every VS Code window before
using "Open in VS Code". Editing code needs no Node at all, so this only
matters when you run commands.


NODE HEAP LIMIT
---------------
The larger MES apps exhaust Node's default heap (~4 GB) partway through
a build and die with "JavaScript heap out of memory". Set the heap field
to 8192 for those. It is applied as --max_old_space_size via NODE_OPTIONS
on every launch, including npm run and npm install.


PICKING THE RIGHT FOLDER
------------------------
Register the folder that holds package.json - usually ClientApp, not the
repository root. If you pick the root, the app looks one or two levels
down and, when it finds exactly one Angular project, uses that instead.
Running npm from a folder with no package.json only produces a bare
ENOENT that does not explain itself, so the launch buttons refuse.


GETTING MORE NODE VERSIONS
--------------------------
Right-hand panel:

  Load list   fetches the release list from nodejs.org (uses your proxy)
  Download    installs the selected version
  Import zip  if nodejs.org is blocked, download node-vX.Y.Z-win-x64.zip
              on any machine, copy it over, and import it here


"SET AS GLOBAL"
---------------
Only affects terminals opened OUTSIDE this app, by repointing
C:\NodeLoader\current. Projects launched from the app ignore it.

The first time you use it, the existing C:\NodeLoader\current folder is
renamed to current.backup-<date> and replaced with a junction. Nothing is
deleted, and switching is instant from then on.


WHICH NODE GOES WITH WHICH ANGULAR
----------------------------------
  Angular 11, 12    Node 12, 14
  Angular 13, 14    Node 14, 16
  Angular 15        Node 14, 16, 18
  Angular 16        Node 16.14+, 18.10+
  Angular 17        Node 18.13+, 20.9+
  Angular 18, 19    Node 18.19+, 20.11+, 22
  Angular 20        Node 20.19+, 22.12+, 24

The app warns you when a pairing is outside this table.


NOTES
-----
- Tick "--openssl-legacy-provider" only when an Angular build older than
  v15 has to run on Node 17 or newer. Angular 11 on Node 14 does not
  need it.
- npm install on the old Angular 11 apps may need Python and VS Build
  Tools if the lockfile still pulls node-sass.
- Settings live in %APPDATA%\AngularNodeSwitcher\config.json. It is plain
  JSON - safe to edit, back up, or copy to another machine.
