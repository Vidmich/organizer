---
id: 6
title: App shell, navigation tree and theming
status: todo
depends: [3, 5]
---

# 06 — App shell, navigation tree and theming

## Goal
Main window layout with the project/list/item tree on the left and a content area on the right; light/dark theme applied from settings.

## Scope (Organizer.App)

### Layout
- `MainWindow` with a custom title bar (`ExtendsContentIntoTitleBar`) showing app name + current data path.
- Two-pane layout: left `TreeView` (resizable via `GridSplitter`, min 200 px), right content `Frame`.
- Bottom `InfoBar` area for non-modal messages (watcher conflicts, MCP status, errors).
- Status bar: item count, MCP status ("MCP: off" / "MCP: listening on :8765").

### Tree
- Nodes: Project → List → Item. Icons per node type (Segoe Fluent Icons): project 📁, Issues ⚠, Tasks ☑, Notes 📝; item icons reflect state (open/closed issue, done/undone task).
- `No project` always first; other projects alphabetical; lists in order created (persisted `order` in `_list.md`); items by `order` then id.
- Context menus:
  - Root / empty area: **New project**.
  - Project: **New list ▸ Issues / Tasks / Notes**, **Rename**, **Delete** (disabled for `No project`), **Open folder in Explorer**.
  - List: **New item**, **Rename**, **Delete**, **Open folder in Explorer**.
  - Item: **Open**, **Rename**, **Delete**, **Move to ▸** (list picker), **Copy link** (`organizer://Project/List/12`), **Open file in default editor**.
- Inline rename (F2) and delete (Del) with confirmation dialog.
- Selecting a list opens the list view (task 07); selecting an item opens the editor (task 08).
- Expand/collapse state and last selection persisted in settings (`LastSelectedPath`).
- Keyboard: Ctrl+N new item in current list, Ctrl+Shift+N new project, F5 refresh, Ctrl+, settings.

### ViewModels (CommunityToolkit.Mvvm)
- `MainViewModel`, `TreeNodeViewModel` (abstract) → `ProjectNodeVm`, `ListNodeVm`, `ItemNodeVm`.
- All bound to `IOrganizerRepository`; repository `Changed` events marshalled to the UI thread via `DispatcherQueue`.

### Theming
- `ThemeService` applies `ElementTheme` (Default/Light/Dark) to the window root on startup and on `SettingsChanged(Theme)`; title bar buttons recolored to match.
- Mica backdrop when available.

### Startup
- Load settings → ensure data folder → load repository → start watcher → restore window placement → start MCP if enabled (task 10).
- Global unhandled-exception handler logs to `%LOCALAPPDATA%\Organizer\logs\` and shows a dialog.

## Out of scope
List views, editor, settings page, search, DnD, tray (separate tasks).

## Acceptance criteria
- App starts, shows `No project` with no lists; user can create projects/lists/items through context menus and they appear on disk.
- Switching theme in settings changes the whole UI immediately.
- Window size/position and last selected node restored after restart.

## Depends on
03, 05.
