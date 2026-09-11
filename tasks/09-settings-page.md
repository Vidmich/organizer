---
id: 9
title: Settings page
status: done
depends: [5, 6, 10]
---

# 09 — Settings page

## Goal
A configuration page where the user controls theme, MCP server, data path and startup behaviour.

## Scope (Organizer.App)

### Access
- Gear button in the title bar / bottom of tree pane; shortcut Ctrl+, . Opens `SettingsPage` in the content frame.

### Sections (use `SettingsCard`/`SettingsExpander` from CommunityToolkit)
1. **Appearance**
   - Theme: `RadioButtons` System / Light / Dark — applies immediately.
2. **Data**
   - Data folder: read-only `TextBox` + **Browse…** (`FolderPicker`) + **Open in Explorer**.
   - On change: validate, ask "Switch to this folder? Existing data stays where it is." → save setting → reload repository → restart watcher.
   - Show item/project counts for the current folder.
3. **MCP server**
   - Enable toggle.
   - Port `NumberBox` (1024–65535), **Apply** button (restart server if running).
   - Status line: Stopped / Listening on `http://localhost:{port}/mcp` / Error: port in use.
   - **Copy client config** button → copies a JSON snippet for Claude Desktop / Claude Code style clients:
     ```json
     { "mcpServers": { "organizer": { "type": "http", "url": "http://localhost:8765/mcp" } } }
     ```
4. **Startup & tray**
   - Start minimized to tray; Minimize to tray on close; (optional) Run at Windows startup (registry `HKCU\...\Run`).
   - Editor: **Autosave** toggle (`AppSettings.Autosave`, added in task 08; the editor's "⋯" menu toggles the same setting).
5. **About**
   - Version, link to data folder layout doc, logs folder.

### Behaviour
- Bound to `SettingsViewModel` over `ISettingsService`; changes saved on toggle/apply, not on page leave.
- Invalid port shows inline validation error and disables Apply.

## Out of scope
Per-list or per-project settings.

## Acceptance criteria
- All four settings from the original requirements (theme, MCP enabled, port, data path) are editable and persist across restarts.
- Toggling MCP off stops the listener within 1 s; toggling on starts it on the configured port.
- Changing data path to an empty folder creates `No project` there and the tree reflects the new folder.

## Depends on
05, 06, 10.

## Implementation notes
Done in `Organizer.App` (+ the host contract in `Organizer.Mcp`); verified by driving the app against a scratch
data folder: theme applied immediately and persisted, MCP toggle / port Apply / Copy client config, inline port
validation, data folder switch through the system picker (empty folder got `No project`, tree and counts followed,
switching back showed the old projects), startup toggles, Run at Windows startup written to and removed from the
`Run` key, Autosave toggle, About links; all values survived a restart.
- `Views/SettingsPage` + `SettingsViewModel` (created per navigation, disposed on leave, `INavigationGuard` that
  always allows leaving). Built from `SettingsCard` / `SettingsExpander`; sections Appearance (`RadioButtons`),
  Data (path, Browse…, Open, contents summary from the repository), MCP server (toggle, status, port `NumberBox` +
  Apply, client configuration + Copy), Startup & tray, Editor (Autosave), About (version, data folder layout
  document, logs folder, settings file).
- Every change is saved right away through `ISettingsService.UpdateAsync`; the view model follows
  `ISettingsService.Changed`, so the editor's Autosave menu and the settings page stay in sync. A failed save
  shows a message and reloads the values in effect.
- Data folder: `IDialogService.PickFolderAsync` uses `Microsoft.Windows.Storage.Pickers.FolderPicker` (works
  unpackaged, keyed by the window id). The path is normalised with `SettingsValidator.TryNormalizeDataPath`,
  confirmed ("Switch to this folder? Existing data stays where it is."), then saved; `MainViewModel` already
  reopens the workspace on a `DataPath` change (task 06) and the store creates the folder and `No project`.
- MCP: `Organizer.Mcp.Hosting.IMcpServerHost` (`Status`, `StatusChanged`, `StartAsync(port)`, `StopAsync`),
  `McpServerStatus` (`Stopped | Starting | Running | Error`, port, error text, `Url`) and `McpEndpoint`
  (`http://localhost:{port}/mcp`, `ClientConfigJson`). `Services/McpController` applies the settings to the host
  (start on launch when enabled, stop when disabled, restart when the port changes) and feeds the status bar
  (`MainViewModel.McpStatusText`) and the settings page. Task 10 provides the host (`McpServerHost`); until then a
  placeholder reported `Error: The MCP server is not built yet (task 10)`.
- Port: the `NumberBox` has no min/max so an out-of-range value shows the inline error from
  `SettingsValidator.ValidatePort` and disables Apply; Apply is enabled only for a valid, changed port.
- Run at Windows startup: `Services/StartupRegistration` reads/writes `HKCU\...\CurrentVersion\Run\Organizer`
  (`"<exe path>"`); the registry is the source of truth, an entry pointing at another executable counts as off.
- `docs/data-folder.md` (new) describes the folder layout and file format; it is copied next to the executable
  (`docs\data-folder.md`) and opened from About (`ShellLauncher.OpenTextFile`, Notepad when `.md` has no handler).
- `PlaceholderPage` is gone; `NavigationService.NavigateToSettings` shows the real page.
Hooks for later tasks:
- 10 (done): `McpServerHost` implements `IMcpServerHost` and is registered in `App.ConfigureServices`; port-in-use
  shows as `Error: Port N is already in use.`.
- 13 (done): `StartMinimized` / `MinimizeToTray` drive the launch and the close button; the tray tooltip shows
  `McpController.StatusText`; the tray menu toggles `McpEnabled` (the page follows through `ISettingsService.Changed`).
  The Run entry starts the app without arguments, so `StartMinimized` decides whether the window shows.
