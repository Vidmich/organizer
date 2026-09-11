---
id: 13
title: System tray and start minimized
status: todo
depends: [6, 10]
---

# 13 — System tray and start minimized

## Goal
Keep Organizer (and its MCP server) running in the background with a tray icon; optionally start hidden.

## Scope (Organizer.App)
- Tray icon via `H.NotifyIcon.WinUI` (or `Shell_NotifyIcon` P/Invoke wrapper if the package is unsuitable).
- Icon tooltip: "Organizer — MCP: listening on :8765" / "MCP: off".
- Tray context menu: **Open**, **New item…** (opens window on last list), **MCP server: On/Off** (toggle), **Settings**, **Exit**.
- Left-click / double-click → show and activate the window.
- Settings (task 05/09):
  - `StartMinimized` → on launch, don't show the window; only the tray icon.
  - `MinimizeToTray` → clicking the window close button hides to tray instead of exiting (Exit only via tray menu or Alt+F4 when… no — Alt+F4 also hides; Exit is tray-only or File ▸ Exit).
- Single instance: launching a second copy activates the existing window (`AppInstance.FindOrRegisterForKey`); command-line arg `--minimized` supported for the Windows startup entry.
- `organizer://Project/List/12` protocol activation (registered by MSIX, task 14) → activates window and opens the item.
- On Exit: stop MCP host, dispose watcher, flush settings.

## Out of scope
Toast notifications for due tasks (backlog).

## Acceptance criteria
- Closing the window with MinimizeToTray on keeps the process alive and the MCP endpoint reachable.
- Starting with StartMinimized shows only the tray icon; Open restores the last window placement.
- A second launch does not create a second process.

## Depends on
06, 10.
