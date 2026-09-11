---
id: 6
title: App shell, navigation tree and theming
status: done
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

## Implementation notes
Done in `Organizer.App` (WinUI 3, builds with `-p:Platform=x64`). Verified by running the app: create/rename/delete
project, list and item via context menus, dialogs, F2/Del/Ctrl+N/Ctrl+Shift+N; external file appears live; dark/light
theme incl. caption buttons; window placement, expansion and selection restored after restart.
- Layout: `MainWindow.xaml` — custom title bar (icon, name, data path; caption-button insets from `AppWindow.TitleBar`),
  tree pane | `CommunityToolkit.WinUI.Controls.Sizers` `GridSplitter` | `Frame` in a rounded layer, InfoBar list bound
  to `MainViewModel.Messages`, status bar (`StatusText`, `McpStatusText`). Mica backdrop when supported.
- Services (`Services/`): `IUiDispatcher` (UI-thread marshalling), `IDialogService` (`ConfirmAsync`/`PromptAsync`
  with inline validation/`ShowErrorAsync` over `ContentDialog`), `INavigationService` (`NavigateHome/ToList/ToItem/
  ToSettings/Refresh`, `CurrentTarget`), `IWorkspaceService` (store + repository + watcher for one data path; `OpenAsync`
  disposes the old set and raises `Changed`), `ThemeService`, `ShellLauncher` (Explorer/default editor/clipboard),
  `TreeGlyphs`. `Logging/FileLoggerProvider` → `%LOCALAPPDATA%\Organizer\logs\organizer-yyyyMMdd.log` (7 kept).
- View models: `MainViewModel` (tree, selection, commands, messages, persistence), `TreeNodeViewModel` →
  `ProjectNodeVm`/`ListNodeVm`/`ItemNodeVm` (`Path` = `Project`, `Project/List`, `Project/List/12`; `Owner` = the
  main VM, so templates bind `Owner.XxxCommand` with the node as parameter). Repository events are posted to the UI
  thread and applied incrementally; `StructureChanged`/`Reset` rebuild the affected subtree keeping expansion by path.
- Settings: added `AppSettings.ExpandedPaths` (Core) next to `LastSelectedPath`; both saved 750 ms after a change and
  on close. `WindowPlacement` saved on move/resize/maximize and on close.
- WinUI gotchas handled in `MainWindow.xaml.cs`: `TreeView.SelectedItem` is ignored for unrealized containers → retried
  on low-priority dispatcher passes (`TrySelect`); `SelectionChanged` is read from `AddedItems`, and `ItemInvoked` also
  syncs the selection; F2/Del accelerators ignore keys while a TextBox has focus.
Hooks for later tasks:
- 07/08/09: replace the `PlaceholderPage` branches in `NavigationService.NavigateToList/ToItem/ToSettings` with the real
  pages; `HomePage` gets `MainViewModel` from `App.Current.Services`. `INavigationService.Refresh()` re-shows the current
  target after renames/external changes; `CurrentTarget` tells which model is on screen (dirty-check prompt in 08 can
  hook `MainViewModel.OnSelectedNodeChanged` / `MainWindow.OnClosing`).
- 09: settings page just saves via `ISettingsService`; `MainViewModel` reopens the workspace on `DataPath` change and
  `ThemeService` re-applies the theme. `App.LogDirectory` for the About section.
- 10: register the host in `App.ConfigureServices`, start it at the end of `MainViewModel.InitializeAsync`, and set
  `MainViewModel.McpStatusText` from its `StatusChanged`. Tools should resolve `IWorkspaceService.Repository` per call
  (the instance changes when the data folder changes).
- 13: `MainWindow.OnClosing` is where minimize-to-tray goes (`args.Cancel`); `MainViewModel.ShutdownAsync()` flushes
  settings and closes the workspace; `MainViewModel.SelectPath("Project/List/12")` handles `organizer://` activation
  (`ItemNodeVm.Link` produces the escaped form).
