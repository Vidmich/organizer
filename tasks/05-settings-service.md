---
id: 5
title: Settings service
status: done
depends: [1]
---

# 05 — Settings service

## Goal
Persist and expose application settings; notify subscribers when they change.

## Scope (Organizer.Core)

### Model
```csharp
public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.System;   // System | Light | Dark
    public string DataPath { get; set; }   // default: %USERPROFILE%\Documents\Organizer
    public bool McpEnabled { get; set; } = false;
    public int McpPort { get; set; } = 8765;
    public bool StartMinimized { get; set; } = false;
    public bool MinimizeToTray { get; set; } = true;
    public WindowPlacement? Window { get; set; }             // size/position/maximized, restored on start
    public string? LastSelectedPath { get; set; }            // tree node to reselect on start
}
```

### Service
- `ISettingsService { AppSettings Current; Task LoadAsync(); Task SaveAsync(); event EventHandler<SettingsChangedEventArgs> Changed; }`
- File: `%LOCALAPPDATA%\Organizer\settings.json` (`System.Text.Json`, indented, camelCase, ignore unknown props).
- Missing/corrupt file → defaults + rename corrupt file to `settings.json.bak`.
- `SettingsChangedEventArgs` carries the list of changed property names so consumers (theme, MCP host, watcher) react only to what matters.
- Validation: port in 1024–65535; data path must be absolute and creatable (create it if missing).

## Out of scope
Settings UI (task 09).

## Acceptance criteria
- Round-trip save/load preserves all values.
- Corrupt JSON does not crash the app.
- Unit tests (15) for defaults, round-trip, corrupt-file handling, validation.

## Depends on
01.

## Implementation notes
Done in `Organizer.Core/Settings/`: `AppSettings` (+ `AppTheme`, `WindowPlacement` record),
`ISettingsService`/`SettingsService`, `SettingsChangedEventArgs`, `SettingsValidator`
(+ `SettingsError`, `SettingsValidationException`), source-generated JSON context. Hooks for later tasks:
- `SettingsService(filePath?, logger?)`; default file `SettingsService.DefaultFilePath`. Register as singleton (06).
- `Current` is one stable instance (bind to it, 09); `LoadAsync` updates it in place. `SaveAsync` validates,
  creates the data folder, normalizes `DataPath`, writes atomically, then raises `Changed`.
  `UpdateAsync(s => ...)` = edit + save in one call (window placement, tray toggles, `LastSelectedPath`).
- `Changed.Properties` uses `nameof(AppSettings.X)`; `e.Contains(nameof(AppSettings.Theme))` for the
  theme service (06), `McpEnabled`/`McpPort` for the MCP host (10), `DataPath` for store/watcher swap (04/06).
- Invalid values → `SettingsValidationException.Errors` (property + message) without writing; the page (09) can
  pre-check with `SettingsValidator.ValidatePort` / `TryNormalizeDataPath` / `Validate(settings, ensureDataFolder: false)`.
- `LoadAsync` never throws for bad content: corrupt/unreadable JSON → defaults + `settings.json.bak`; a single bad
  value (unknown theme, port out of range, relative path, zero-size window) → that value's default, warning logged.
  Load does not create the data folder — the store/watcher do that when they start (06 startup sequence).
- `%VAR%` in `dataPath` is expanded on load, so a hand-edited `"%USERPROFILE%\Documents\Organizer"` works.
