# script-warden

**Record and review every script that runs on your Windows machine, including the hidden ones.**

📝 **[Blog post: What Scripts Is Your IT Department Running on Your Machine?](https://asklar.dev/tools/windows/security/2026/07/03/script-warden/)**

On a managed PC, your IT department, device-management tooling, and background automation
constantly run scripts through PowerShell, `cmd`, and the Windows Script Host. Usually silently,
with no window, and gone before you can look. script-warden gives you a durable record: what ran,
when, who started it, whether it was visible or hidden, and **a saved copy of the actual script**,
all browsable in a local web viewer.

## Why you'd want this

- **Know what's running on your own machine.** Logon scripts, scheduled tasks, config-management
  agents, and remote-management tools push scripts constantly. script-warden captures them so you
  can actually read what executed.
- **Keep a copy.** Even a script that deletes itself, decodes an inline command, or runs for
  a few milliseconds in the background is copied and kept, content-addressed and de-duplicated.
- **Spot the silent stuff.** Every launch is tagged **Visible** or **Hidden**, so you can filter to
  exactly the background scripts that ran with no console.
- **Trace where it came from.** Each launch records its full parent chain, from the script all the
  way up to the management agent or scheduled-task host that kicked it off.
- **Stay out of your way.** Interpreters keep working exactly as before; capturing is transparent
  and fail-open, so nothing you run breaks even if logging can't.

## What it captures

For every launch of `powershell.exe`, `cmd.exe`, `pwsh.exe`, `cscript.exe`, and `wscript.exe`:

- The full, verbatim command line, working directory, user, and timestamp.
- **The script itself**: referenced `.ps1`/`.bat`/`.cmd`/`.vbs`/`.js` files are copied; inline
  `-Command` / `cmd /c` text is saved; `-EncodedCommand` payloads are decoded and saved as readable
  scripts.
- Whether it ran **Visible** (had a console) or **Hidden** (no window / background).
- How long it ran and its exit code.
- The complete process ancestry that led to the launch.

## The viewer

`script-warden serve` opens a local web app (React + Fluent UI) to browse everything it has
captured:

- Fast, paginated, searchable audit trail with filters by interpreter, origin, parent process, and
  visibility.
- Click any entry for the full command line, the launch chain, and the captured script (view or
  download).
- Auto-refresh, light/dark/system themes, and a settings page to pause recording or ignore noisy
  sources (e.g. your own tooling).
- Reads both your per-user data and the machine's SYSTEM-level data, so you can see scripts that ran
  with full privileges too.

![Audit log: every script launch with interpreter, origin, visibility, and duration](docs/images/script-warden-list.png)

![Detail view: command line, parent chain, and captured scripts](docs/images/script-warden-detail.png)

### Analysis

The **Analysis** tab classifies captured activity with data-driven **taxonomies** and rolls it up so
you can spot patterns and drill into the scripts that matter. Built-in taxonomies group by:

- **Source** — who or what launched the script: management agents (Intune/MDM, ConfigMgr), scheduled
  tasks, Group Policy, Windows servicing, EDR/AV, dev tools, interactive sessions, or SYSTEM.
- **Behavior** — what the script does: install/uninstall, update, inventory, config change,
  persistence, network/download, remote execution, credential access, or obfuscation.
- **Visibility, Interpreter, Ran as, Outcome** — the audit dimensions, as rollups.

More ways to narrow down:

- **Composable filters** — stack any number of conditions (taxonomy include/exclude, time range, and
  content search) with a live match count, then drill into the matching events.
- **Full-text script search** — find launches whose *captured script content* mentions something
  (e.g. `outlook.exe`, a URL, a registry key), not just the command line.
- Click any rollup category to filter the audit log to just those entries.

Scripts in the detail view are **syntax-highlighted** for their interpreter (PowerShell, cmd,
VBScript, …).

Taxonomies are just JSON under `%LOCALAPPDATA%\script-warden\taxonomies\` — edit them or drop in your
own. script-warden auto-refreshes the built-ins you haven't touched, and `analyze --reset-taxonomies`
restores the shipped set (custom taxonomies are kept). Building the analysis database is an explicit
gesture: run `script-warden analyze`, or hit **Refresh analysis** in the viewer.

![Analysis grouped by source](docs/images/script-warden-analysis-source.png)

![Analysis grouped by behavior](docs/images/script-warden-analysis-behavior.png)

## Quick start

Install the x64 MSI from [Releases](https://github.com/asklar/script-warden/releases),
then open a **new terminal** so the updated PATH is available. No .NET runtime is needed.
Installing the package does **not** start recording; enable monitoring explicitly:

```powershell
script-warden install      # start monitoring (prompts for admin; machine-wide)
script-warden serve        # open the web viewer in your browser
script-warden status       # see what's being monitored
script-warden uninstall    # stop monitoring
```

The Start menu's **script-warden** shortcut opens the viewer. Remove the application through
Windows **Installed apps** to delete its binaries and stop monitoring registered to that
installation; captured data is retained. `script-warden uninstall` only stops monitoring.

Once the first WinGet submission is accepted, installation will also be available as
`winget install --exact --id asklar.script-warden`. Microsoft Store publication is a separate
publisher submission; neither channel is live merely because packaging support exists.
See [Distribution](docs/distribution.md) for builds, signing, and submission instructions.

For a portable install, extract the release ZIP (including `e_sqlite3.dll`) to a permanent,
machine-readable directory, then run `.\script-warden.exe install --no-copy` from there.
Stop monitoring before moving or deleting that directory.

## Commands

```
script-warden install [--images a,b] [--exe-path DIR] [--no-copy]
script-warden uninstall [--images a,b] [--exe-path DIR]
script-warden status
script-warden serve [--port N] [--no-open] [--verbose]
script-warden list [--json] [--image NAME] [--since DATE] [--limit N]
script-warden analyze [--group-by TAX] [--search TEXT] [--filter-taxonomy TAX --filter-label L] [--reset-taxonomies] [--json]
script-warden diagnose
```

- **install** : begins monitoring the script hosts machine-wide (self-elevates). `--images` limits
  which interpreters; `--no-copy` runs from the current exe location instead of copying to Program
  Files.
- **uninstall** : stops monitoring (removes only what script-warden added; never touches another
  tool's settings). `--exe-path DIR` limits removal to hooks pointing to that installation.
- **status** : shows which interpreters are currently monitored.
- **serve** : starts the localhost viewer and opens a browser. `--verbose` traces connection,
  request, and shutdown activity to stderr.
- **list** : prints recent activity to the console (`--json` for scripting).
- **analyze** : builds/updates the analysis database and prints a rollup grouped by a taxonomy
  (default `source`). `--search` finds launches whose captured script content mentions text;
  `--reset-taxonomies` restores the built-in taxonomies (your custom ones are kept). The viewer's
  Analysis tab uses the same engine.
- **diagnose** : self-test: resolved data locations + write access, current monitoring state, and a
  simulated capture of representative command lines. Run this first if something looks off.

## Where data lives

Per-user, under `%LOCALAPPDATA%\script-warden` (override with `SCRIPT_WARDEN_DATA`):

```
events\<utc-timestamp>-<pid>-<id>.json   one file per launch (lock-free)
scripts\<sha256>.<ext>                   captured scripts, de-duplicated by content
taxonomies\*.json                        analysis rules (editable; built-ins auto-managed)
analysis.db                              analysis database, built by `analyze`
```

Scripts that run as **SYSTEM** are captured under
`C:\Windows\System32\config\systemprofile\AppData\Local\script-warden`. The viewer reads both
locations; reading the SYSTEM location generally requires elevation, so the viewer runs best-effort
and flags it in the UI when it can't.

---

## Under the hood

script-warden is a **.NET 10 Native AOT** (ahead-of-time compiled) executable, with a native SQLite
library for analysis. Fast to start (it runs on *every* interpreter launch), no .NET runtime dependency.

It works by registering itself as the **[Image File Execution Options][ifeo] `Debugger`** for each
monitored interpreter. When an IFEO `Debugger` value is set for `image.exe`, Windows launches
`<debugger> "<full path to image.exe>" <original args>` instead of the image. script-warden then:

1. Records the launch metadata and captures any referenced or inline script.
2. Relaunches the real interpreter with `CreateProcess(DEBUG_ONLY_THIS_PROCESS)` and immediately
   detaches. The debug flag makes the loader **skip** the IFEO redirection (otherwise the relaunch
   would re-invoke script-warden forever), and detaching lets the child run with completely normal
   semantics. stdio, working directory, environment, and exit code are all forwarded, and the
   original command line is passed through verbatim (via `GetCommandLineW`, to preserve exact
   quoting under AOT).
3. Everything on the capture path is **fail-open**: if auditing throws, the interpreter still runs.

The shim manifest is `asInvoker`, so it never triggers UAC on a normal launch; only
`install`/`uninstall` need admin, and they self-elevate. All interop uses `[LibraryImport]` source
generators and all JSON uses `System.Text.Json` source generators, so the build is fully AOT-clean.

[ifeo]: https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/debugging-a-launched-process

## Build

Requires the .NET 10 SDK, Node 20+, and the MSVC C++ toolchain (for Native AOT linking).

```powershell
# Web UI (produces web/dist/index.html, embedded into the exe)
cd web; npm ci; npm run build; cd ..

# Native AOT exe + native SQLite library -> src/ScriptWarden/bin/Release/net10.0-windows/win-x64/publish/
dotnet publish src/ScriptWarden/ScriptWarden.csproj -c Release -r win-x64
```

If the AOT link step reports `'vswhere.exe' is not recognized`, add the VS Installer directory
(`%ProgramFiles(x86)%\Microsoft Visual Studio\Installer`) to `PATH` and republish.

```powershell
dotnet test          # unit + CLI tests
```

### Copilot cloud-agent development

The [Copilot setup workflow](.github/workflows/copilot-setup-steps.yml) prepares a
`windows-latest` runner with .NET 10 and Node 22, installs dependencies, and builds the
web UI and Release solution using the same commands as CI. Setup is limited to 20 minutes;
CI runs the tests separately. Native AOT publishing remains manual. To conserve Actions
minutes, setup validation runs only for PRs changing that workflow or by manual dispatch,
not on pushes to `main`.

To activate Windows agent sessions:

1. Review and merge the setup workflow into the default branch (`main`).
2. In repository **Settings > Copilot > Internet access** (under **Copilot in the cloud**),
   disable Copilot's integrated firewall. Windows is incompatible with that firewall.
   **This removes Copilot's outbound allowlisting**, not just a Windows build restriction.
   GitHub recommends larger runners with Azure private networking or isolated self-hosted
   runners with your own network controls for stronger protection.
3. Start a **new Actions-backed** Copilot agent session (select **Actions**, not **Cloud**).
   Linux cloud sandboxes ignore this setup file and cannot become Windows sessions.
   Confirm the session logs show the Windows runner and successful setup/build steps.

After merging, you can also validate setup manually via **Actions > Copilot Setup Steps >
Run workflow**. A successful workflow validates setup and compilation, not a complete
agent session or Native AOT publishing. If setup fails, inspect the logs: Copilot may
continue with an incomplete environment. These files do not change firewall settings,
enable autonomous issue processing, or authorize merging; maintainers review and merge PRs.

See GitHub's [agent environment documentation](https://docs.github.com/en/copilot/how-tos/copilot-on-github/customize-copilot/customize-cloud-agent/customize-the-agent-environment)
and [Cloud versus Actions guidance](https://docs.github.com/en/copilot/concepts/security-governance-and-network-settings/about-cloud-sandboxes#choosing-where-copilot-runs).

## Notes / caveats

- The IFEO `Debugger` value lives in HKLM, so monitoring is **machine-wide** and affects all users.
- A broken shim would affect every launch of the monitored interpreters, so the shim is heavily
  guarded and `uninstall` only removes its own values. Verify with a spare/test image first if you
  are cautious.
- The `DEBUG_ONLY_THIS_PROCESS` bypass is skipped only if the shim's process has the (rare) global
  `FLG_ENABLE_EXEC_OPTIONS` flag set; a depth-guard env var bounds any pathological loop.
