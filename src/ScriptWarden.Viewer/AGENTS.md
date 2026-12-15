# Working on this app

This is a WinUI 3 app built with the
[Windows App SDK](https://learn.microsoft.com/windows/apps/windows-app-sdk/).
Read `docs/native-viewer-architecture.md` for page boundaries, state flow,
the native script editor, packaging requirements, and validation expectations.

## Use the WinApp CLI

The [WinApp CLI](https://github.com/microsoft/WinAppCli) handles the
Windows-specific parts of app development. Install it with:

```powershell
winget install Microsoft.winappcli --source winget
```

A sample of the commands it provides:

| Command | Use it to |
|---------|-----------|
| `winapp run` | Build and launch the app with full MSIX package identity |
| `winapp find-ui "<query>"` | Find a working WinUI code example before writing a control from scratch |
| `winapp ui inspect -a <app>` | Inspect the running app's UI element tree |
| `winapp ui invoke\|set-value\|send-keys` | Drive the UI to verify a change works |
| `winapp ui screenshot -a <app>` | Capture the window as a PNG |
| `winapp manifest` | Create and modify `Package.appxmanifest` |
| `winapp package` / `winapp sign` | Build and code-sign an MSIX for distribution |
| `winapp cert` | Create a development signing certificate |

Prefer these over hand-rolled scripts for packaging, signing, and UI verification.

## Development workflow

Run disruptive UI tests in Windows Sandbox, not in the developer's desktop
session. This includes contrast themes, text scaling, and machine-wide monitoring
changes. Check readiness with `winapp target snapshot sandbox --json` before
deployment. If the guest is unavailable, report the blocker rather than falling
back to the host. Do not enable Windows features or restart the host without
explicit approval.

Use guest-native UI Automation (`winapp ui --on sandbox` or sandbox-mcp's guest
UIA tools), not host mouse or keyboard input into the remote-desktop canvas.
Keep one Sandbox manager for a guest's lifetime: sandbox-mcp does not adopt
unrelated guests. With WinApp, guard commands with `--expect-sandbox <id>`.
Host foreground control is not required for guest UI tests.

1. From the project directory, run `dotnet build` and fix any build errors.
2. Launch with `dotnet run`. Keep the app running and use another terminal
   for UI verification.
3. Run `winapp ui inspect -a <app> --interactive`, replacing `<app>` with
   the app's process name or PID. Use the reported selectors with
   `winapp ui invoke` or `winapp ui set-value` to exercise the changed UI,
   then inspect again to confirm the expected result. For visual changes,
   capture a screenshot with `winapp ui screenshot -a <app> -o screenshot.png`.

## Discovering commands

The list above is only a sample. Every command documents itself — check the
help before guessing at syntax:

```powershell
winapp --help
winapp <command> --help
winapp --cli-schema      # full command tree as JSON, for tooling
```

## WinUI skills

Use the repository-local Microsoft skills in `.github/skills`:

- Read `winui-design/SKILL.md` before changing XAML or choosing controls, and
  `winui-design/references/layout-review.md` for responsive layout changes.
- Apply `winui-code-review/SKILL.md` before handing off native viewer changes.
- Use `winui-ui-testing/SKILL.md` for interaction and visual verification,
  respecting the current session's UI automation tools and permissions.

Microsoft Learn and native Gallery samples are the design baseline. Generic
web design guidance does not replace native WinUI control guidance.
API presence is not proof of desktop compatibility: check runtime prerequisites
such as CoreWindow. For contrast notifications, use window-bound
`Microsoft.UI.System.ThemeSettings.Changed`, not the UWP
`AccessibilitySettings.HighContrastChanged` event.

Review every affected page and dialog, not just the changed control. Check each
control's purpose and commit semantics, measure margins and padding in DIPs,
and verify header/content alignment and the intended owner of scrolling.
Exercise narrow and wide layouts, keyboard navigation, and applicable loading,
empty, selected, and error states. Inspect the deployed build: a successful
compilation or accessibility-tree check alone does not establish visual quality.

See `.github/skills/README.md` for the upstream revision, license, and update
procedure. The full upstream
[WinUI plugin](https://github.com/microsoft/WinAppCli/tree/main/plugins/winui)
also provides setup, development, packaging, and migration skills.
