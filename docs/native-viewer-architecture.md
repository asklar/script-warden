# Native viewer design and architecture

The Windows viewer is a WinUI 3 desktop application for inspecting Script
Warden captures, grouping them for analysis, and configuring monitoring. It
shares storage and analysis code with the CLI but does not embed the browser
viewer or start a local HTTP server.

For installation and runtime prerequisites, see
[Try the native viewer](native-viewer-install.md).

## Components and boundaries

| Component | Responsibility |
|---|---|
| `src/ScriptWarden.Viewer/App.xaml.cs` | Owns the main window, dispatcher queue, and HWND used by desktop pickers. |
| `MainWindow.xaml` and `.xaml.cs` | Native title bar, Mica backdrop, icon, initial work-area-constrained window bounds, and root frame. |
| `MainPage.xaml` | Navigation shell and Events, Analysis, and Settings surfaces. |
| `MainPage.xaml.cs` | Navigation, responsive layout, watch lifecycle, dialogs/pickers, and native editor presentation. |
| `ViewModels/MainPageViewModel.cs` | Observable state, filtering/pagination, selection, analysis requests, capture preferences, and installed-CLI monitoring operations. |
| `NativeScriptPreview.cs` | Lexilla lexer selection, keyword lists, and Scintilla styles for captured scripts. |
| `src/ScriptWarden.Core` | Audit records, data-root resolution, capture queries, script storage/decoding, and per-user configuration. |
| `src/ScriptWarden.Analysis` | Shared taxonomy, indexing, rollup, and drill-down services. |
| `src/ScriptWarden.Windows` | IFEO registry status and native registry-change notifications. |
| Installed `script-warden.exe` | Privileged machine-wide hook installation/removal; the viewer itself remains unelevated. |

```mermaid
flowchart LR
    Navigation[WinUI NavigationView] --> State[MainPageViewModel]
    State --> Core[Core capture queries and stores]
    State --> Analysis[AnalysisService]
    Core --> Files[User and SYSTEM capture roots]
    Analysis --> Files
    State --> CLI[Installed monitoring CLI]
    CLI --> IFEO[32-bit and 64-bit IFEO registry views]
    IFEO --> RegistryWatch[RegNotifyChangeKeyValue]
    Files --> FileWatch[FileSystemWatcher]
    RegistryWatch --> Dispatcher[UI dispatcher and coalesced refresh]
    FileWatch --> Dispatcher
    Dispatcher --> State
    State --> Editor[Read-only WinUIEdit / Scintilla]
```

The viewer targets .NET 10 and Windows App SDK 2.7.
[WinUIEdit](https://github.com/BreeceW/WinUIEdit) is pinned to
`0.0.5-prerelease`. It is a native WinRT control with x64 and ARM64 assets,
not the WinForms Scintilla.NET control. Its upstream project still describes
the API as prerelease; upgrades require an actual packaged-app regression run.

## Page structure and control choices

Use `NavigationView` for the persistent Events, Analysis, and Settings
destinations. These are application sections, not open documents, so they
are not `TabView` items.

The shared spacing baseline is a 24-DIP page gutter, 16-DIP card padding and
pane separation, 12-DIP groups, and 8-DIP related controls. Navigation header
resources align headers with content in expanded and minimal navigation.
Breakpoints below refer to available workspace width, not physical pixels.

### Events

The primary task is locating an execution and inspecting its evidence.
An `AutoSuggestBox` filters commands, processes, and paths. Additional native
filter controls live in an `Expander`; its bounded scrolling is independent
of the result list.

`ListView` owns result scrolling and virtualizes rows. The view model shows
100 events per page and preserves selection by event ID during refresh,
following the selected event to its new page if captures arrive or disappear.
Filtering resets pagination, and refresh clamps a page that no longer exists.

At 900 DIP of workspace width, the event list and inspector are side by side.
Below that, selection opens the inspector in the same workspace, with **Back
to events** restoring the list. The list/filter toolbar yields its space to
the narrow inspector.

The inspector's `SelectorBar` switches between two views of the same event:

- **Details:** a metadata `ScrollViewer` containing launch information,
  command text, and expandable process ancestry.
- **Scripts:** a native script selector, status, Save and Wrap commands, and
  the stretching read-only code control.

The editor owns its scrolling. Do not wrap it in another `ScrollViewer` or
put both inspector modes inside an outer scrolling page.

### Analysis

`AnalysisService` supplies grouping taxonomies, rollups, and matching events.
Group by is a native `ComboBox`; advanced category, parent, date, and duration
filters use platform controls. The view model validates dates and whole-number
durations before querying.
Refreshing analysis also reloads the available categories and labels, preserving
selections that still exist after taxonomy edits.

At 850 DIP of workspace width, categories and matching events are side by
side. Below that, selecting a category opens its events with **Back to
categories**. Activating a matching event reveals it on Events, including
events outside the current event page.

Category items show a label followed by event count and total milliseconds,
rather than fixed-width numeric columns that fail with large text.
Automation names include those same measures instead of exposing a DTO type
name. Empty guidance is hidden while loading or showing a query error.

### Settings

Monitoring belongs here, not as routine status chrome on the data pages.

The master `ToggleSwitch` is on whenever any known interpreter is monitored.
Its summary describes mixed states, such as five of seven interpreters.
Turning it off removes all of Script Warden's known hooks; turning it on
enables every known interpreter. It does not restore a previous subset.
Individual switches select a subset.

Monitoring switches apply immediately through one CLI operation and
administrator approval. They show actual registry state, revert a speculative
UI toggle until completion, and disable conflicting operations while busy.
Unavailable registry state prevents bulk changes; hooks belonging to another
tool are not overwritten.

Capture pause and exclusions are separate per-user preferences with delayed
commit. They use a checkbox and selection/text fields followed by **Save
capture settings** and **Reload**. Editing them must not silently change the
applied capture state.

Appearance uses the system, light, or dark theme. The current theme selection
is not persisted across restarts. Clearing captured data uses a
`ContentDialog` that explains the permanent scope and defaults to Cancel.

## Live updates and privilege separation

The default user root is `%LOCALAPPDATA%\script-warden`, with `events` and
`scripts` subdirectories and a per-user `config.json`. `SCRIPT_WARDEN_DATA`
overrides the current-user root. SYSTEM captures use
`%SystemRoot%\System32\config\systemprofile\AppData\Local\script-warden`;
they are not stored in ProgramData. `DataRoots.ForViewer` merges accessible
roots and annotates missing or unreadable locations for the UI.

The MSIX manifest exempts `%LOCALAPPDATA%\script-warden` from filesystem
virtualization on Windows 11 so the packaged viewer and unpackaged CLI share
the same configuration and captures. On Windows 10, filesystem write
virtualization is disabled for this package, with the required
`unvirtualizedResources` capability. The minimum OS is Windows 10 1903;
1809 does not support this opt-out. Registry virtualization is not disabled.
Without these declarations, an unelevated viewer can report capture paused
while its package-private config remains invisible to the monitoring shim.

The viewer reads both 32-bit and 64-bit IFEO views. `IfeoChangeWatcher`
registers asynchronous `RegNotifyChangeKeyValue` notifications for value and
subtree changes, rearms before requesting a refresh, and watches an existing
ancestor if a key has been deleted. This covers key deletion and recreation
without a polling timer.

`FileSystemWatcher` observes available capture roots and per-user
configuration changes. Callbacks marshal to the UI dispatcher. A 150-ms delay
coalesces bursts from multi-interpreter operations or atomic saves; it is not
a periodic status poll. Window activation reconnects watchers and refreshes
state. Page unload/window close disposes the watchers. Manual and notification
refreshes share one in-flight scan and retain a pending rescan when a change
arrives during that scan, so completion records are not silently dropped.

Applied configuration and draft form values are distinct. An external change
updates the applied summary but preserves unsaved edits and displays an
explicit conflict/reload message.

Machine-wide changes invoke
`%ProgramFiles%\script-warden\script-warden.exe` with validated image names
through `ProcessStartInfo.ArgumentList`. The installed CLI owns elevation and
hook ownership checks. Cancellation, missing installation, partial failure,
and inaccessible roots are surfaced as messages rather than reported as
successful operations.

## Native script preview

`WinUIEditor.CodeEditorControl` owns selection, clipboard interaction,
keyboard navigation, and scrolling. There is no HTML document, JavaScript
bridge, local web server, or WebView2 runtime requirement for this preview.
The browser viewer remains a separate CLI feature.

The editor is read-only. Loading a new capture temporarily permits the
programmatic `SetText`, clears undo history, and restores read-only mode in a
`finally` block. Preview text is never executed.

`NativeScriptPreview` calls the `CreateLexer` export in the packaged
`WinUIEditor.dll` and transfers the resulting lexer to Scintilla, which owns
its lifetime. The application configures the following lexers explicitly
because the control's high-level presets do not cover every capture language:

| Capture language | Lexilla lexer |
|---|---|
| PowerShell, including captures from `pwsh.exe` | `powershell` |
| Batch | `batch` |
| VBScript | `vbscript` |
| JScript | `cpp`, with JavaScript keywords |
| Windows Script File | `xml` |
| Unknown or more than 1 MiB of captured bytes | `null` (plain text) |

Highlighting is lexical, not execution or semantic validation. PowerShell
keywords, common cmdlets, and aliases have explicit word lists. WSF is
highlighted as its XML container, not as an independently analyzed embedded
script. Lexer initialization errors are shown to the user.

Wrapping is on by default and does not change the document's text. The Wrap
command controls Scintilla's wrap mode and horizontal scrollbar. Save exports
the original captured byte array, not text obtained from the editor, and
snapshots that byte array before opening the picker.

`App.xaml` supplies semantic light/dark code palettes. In High Contrast,
foreground, background, and selection use Windows system brushes and syntax
colors give way to the system foreground. WinUIEdit's default styling alone
is not treated as sufficient High Contrast support.

Use window-bound `Microsoft.UI.System.ThemeSettings.CreateForWindowId` and
its `Changed` event for live contrast updates, retaining the object for the
subscription's lifetime. Do not use
`AccessibilitySettings.HighContrastChanged`: it
[requires a UWP `CoreWindow`](https://learn.microsoft.com/uwp/api/windows.ui.viewmanagement.accessibilitysettings.highcontrastchanged)
and fails in a WinUI 3 desktop window. `UISettings.TextScaleFactorChanged`
updates native editor font sizes, and UI changes are dispatched to the UI
thread. The inner editor has the stable `ScriptPreviewText` automation ID and
a human-readable accessible name.

## Build, packaging, and validation

Build the viewer without building the web project:

```powershell
dotnet build src\ScriptWarden.Viewer\ScriptWardenViewer.csproj -c Debug -p:Platform=x64
dotnet test tests\ScriptWarden.Cli.Tests\ScriptWarden.Cli.Tests.csproj --filter "FullyQualifiedName~ViewerTests|FullyQualifiedName~IfeoChangeWatcherTests"
```

CI builds and validates x64 and ARM64 MSIX packages on pull requests, but uploads
downloadable viewer and monitoring-engine artifacts only on manual
`workflow_dispatch` runs to conserve Actions storage. Both
`winapp package --self-contained` and `-p SelfContained=true` are intentional:
the former bundles the Windows App SDK, while the latter bundles .NET.
Packaging verifies that `coreclr.dll` is present. The architecture-specific
`WinUIEditor.dll`, its projection assembly, and PRI resources must also reach
the MSIX. A successful local build is not an installation test.

`release.yml` separately responds to `vMAJOR.MINOR.PATCH` tags (including
prerelease suffixes). It creates a draft GitHub Release, builds/tests x64 and
ARM64 bundles on matching Windows runners, and publishes only when both
bundles and checksum assets are present. Bundle uploads go directly to the
draft Release, not Actions artifact storage. Failed builds leave the release
in draft. The first three MSIX version fields come from the tag; the fourth
uses the workflow run number so a stable tag can upgrade an earlier prerelease.
`scripts/Build-ReleaseBundle.ps1` is the same local build entry point.
It packages all CLI publish dependencies, not just the native AOT executable,
and removes the private signing key after use.

Each release architecture bundle has a generated self-signed test certificate
and `Install-ScriptWarden.ps1`, which requires an administrator and explicit
confirmation before trusting that certificate, copying CLI dependencies, and
installing the viewer for the current account. Monitoring installation is an
explicit `-EnableMonitoring` choice. The manifest publisher must continue to
match the signing certificate. This is a test-distribution mechanism, not a
production trust or automatic-update service.

ICO and PNG assets have output and publish copy metadata. The native window
icon uses an absolute path under `AppContext.BaseDirectory`; the manifest's
`ScriptWarden44` and `ScriptWarden150` PNG resources supply shell/taskbar
branding. Verify the deployed files and generated resource index, not
only the title-bar image.

Run disruptive validation in Windows Sandbox through guest-native UI
Automation, such as sandbox-mcp. Do not drive the remote-desktop canvas with
host input or change the developer's contrast/text settings. Keep one manager
for a guest's lifetime. If retaining a sandbox-mcp guest for feedback, set
`SANDBOX_MCP_IDLE_MINUTES=0` when starting its agent; closing Sandbox or
restarting Windows still discards guest-only data.

The regression matrix includes signed-MSIX installation without separately
installed .NET, all five preview languages, blocked editing with working
copy/save, byte-for-byte export, wrapping, wide/narrow navigation, live
Light/Dark/High Contrast changes, 200% Windows text size, actual Narrator
speech recap, external monitoring changes, and cancellation/error/empty
states. Tests that only inspect UIA names do not prove Narrator output or
visual layout.

Use the repository-local [WinUI skills](../.github/skills/README.md) for design,
review, and UI testing. When diagnosing a crash, collect dumps inside the
guest and copy them to host session artifacts for analysis; do not commit
capture data, private certificates, or crash dumps.
