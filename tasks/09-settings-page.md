---
id: 9
title: Settings page
status: todo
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
