---
id: 13
title: System tray and start minimized
status: done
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

## Implementation notes
Done in the app only (no Core/MCP changes). Verified live on a scratch data folder: the icon appeared in the
notification area (overflow) with the tooltip "Organizer — MCP: listening on :8765"; the menu showed Open (bold) /
New item… / MCP server: On (checked) / Settings / Exit; toggling MCP from the menu switched the status bar to
"MCP: off" and back (settings.json followed); the close button and Alt+F4 hid the window with the process alive and
`http://127.0.0.1:8765` still answering; a left click on the icon and "Open" brought the window back at the same
placement; a second launch (and one with `----ms-protocol:organizer://Demo/Issues/3`) activated the running process
(one process, item #3 opened); "New item…" and "Settings" from the tray showed the window first and ran; Exit from the
tray with a dirty editor showed the window and asked "Save changes…?" (Cancel kept the app running); with
`startMinimized` / `--minimized` only the icon appeared, the server listened, "Open" restored the placement and the last
selection, and Exit ended the never-shown process; with "Minimize to tray" off the close button exited. No ghost icon
was left behind.
- Tray icon: `Services/TrayIcon.cs` is a small `Shell_NotifyIcon` wrapper (no package: H.NotifyIcon.WinUI is built
  for Windows App SDK 1.x, this app uses 2.x) — a hidden top-level window on the UI thread receives the version-4
  callbacks (`NIN_SELECT`/`NIN_KEYSELECT`/double click → `Selected`, `WM_CONTEXTMENU` → `ContextMenuRequested`) and the
  `TaskbarCreated` broadcast (icon re-added after an Explorer restart; a message-only window would not get it). The
  menu is a Win32 popup (`TrackPopupMenuEx`, `SetForegroundWindow` + `WM_NULL` so it closes on an outside click), so it
  works while the XAML window is hidden. `TrayController` builds the menu, keeps the tooltip in sync with
  `McpController.StatusText` (shared with the status bar) and raises Open/New item/Settings/Exit for the `App`; the MCP
  entry flips `AppSettings.McpEnabled` itself.
- Window: `MainWindow.ShowAsync()` (first `Activate()`, later `AppWindow.Show()` + `SW_RESTORE` when minimized +
  `Activate()`; completes when the content is loaded so dialogs can follow), `HideToTray()`, `CloseNow()`.
  `AppWindow.Closing` hides when `MinimizeToTray` is on and the icon exists, otherwise calls `App.ExitAsync()`. Hiding
  does not run the leave check (task 08 hook); `ExitAsync` shows the window first only when
  `INavigationService.HasUnsavedChanges` (new on `INavigationGuard`), then confirm → `MainViewModel.ShutdownAsync`
  (settings flush, MCP stop, watcher/workspace close) → tray disposed → window closed. An Exit button (power glyph)
  sits next to Settings in the tree pane; there is no menu bar to put "File ▸ Exit" in.
- Single instance: `Program.Main` (the generated one is disabled with `DISABLE_XAML_GENERATED_MAIN`) calls
  `SingleInstance.TryRedirect()` before `Application.Start`: `AppInstance.FindOrRegisterForKey("Organizer.Main")`,
  `RedirectActivationToAsync` awaited through `CoWaitForMultipleObjects` on the STA thread. Redirected activations reach
  `App.HandleActivationAsync` on the UI thread as a `LaunchRequest` (`Minimized`, `Link`), queued until the workspace
  is open. `LaunchRequest.Parse` reads `--minimized`, `organizer://…` and `----ms-protocol:organizer://…` (how the App
  SDK passes a protocol activation on the command line; `ExtendedActivationKind.Protocol` is handled too, for the MSIX
  registration of task 14). `MainViewModel.OpenLink` (moved from the item page) selects the node or warns.
- Start minimized: `StartMinimized` or `--minimized` skips the first `Activate()`; the window object exists (placement
  restored) and the workspace/MCP start as usual. The "Run at Windows startup" entry is unchanged (`StartMinimized`
  applies to every launch; `--minimized` is for shortcuts that should always start in the tray).
Hooks for later tasks:
- 14 (done): the MSIX manifest declares the `organizer` protocol and an `Organizer.exe` execution alias; the
  packaged "Run at startup" entry uses that alias. The tray icon file stays `Assets\Organizer.ico` next to the
  executable (published for both variants).
- 15: no unit tests (tray/activation are UI-thread and shell bound); the manual checklist is the verification above.
- 16: document `--minimized`, the tray menu and the `organizer://` links.
