---
id: 5
title: Settings service
status: todo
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
