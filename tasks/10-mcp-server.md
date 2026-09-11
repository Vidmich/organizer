---
id: 10
title: MCP server (Streamable HTTP, in-process)
status: done
depends: [3, 5]
---

# 10 — MCP server (Streamable HTTP, in-process)

## Goal
Expose the Organizer data to MCP clients over HTTP from inside the running app, controllable from settings.

## Scope (Organizer.Mcp)

### Host
- `McpServerHost : IHostedService`-like class with `StartAsync(port)`, `StopAsync()`, `Status` (Stopped/Starting/Running/Error), `StatusChanged` event.
  - The contract already exists from task 09: implement `Organizer.Mcp.Hosting.IMcpServerHost` (`McpServerStatus`,
    `McpEndpoint`) and swap the `PlaceholderMcpServerHost` registration in `App.ConfigureServices`; the app-side
    `McpController` (settings → start/stop/restart) and the status displays are done.
- Built on `WebApplication.CreateSlimBuilder` + `ModelContextProtocol.AspNetCore` (`AddMcpServer().WithHttpTransport().WithTools<...>()`, `MapMcp("/mcp")`).
- Binds to `http://127.0.0.1:{port}` only (loopback; no remote access in v1).
- `GET /health` returns `{ status, version, dataPath, projects }`.
- Port-in-use → `Status = Error` with message; does not crash the app.
- Reacts to `SettingsChanged(McpEnabled | McpPort)`: start/stop/restart.
- Server info: name `organizer`, version from assembly.

### Tools (all operate through `IOrganizerRepository`/`IOrganizerStore`, so UI updates live)
Identifiers: project and list by **name**, item by **id** (scoped to project + list).

| Tool | Params | Returns |
|---|---|---|
| `list_projects` | – | `[ { name, isDefault, lists: [ { name, type, itemCount } ] } ]` |
| `create_project` | `name` | project |
| `rename_project` | `name, newName` | project |
| `delete_project` | `name, confirm: true` | ok |
| `create_list` | `project, name, type (issues\|tasks\|notes)` | list |
| `rename_list` | `project, name, newName` | list |
| `delete_list` | `project, name, confirm: true` | ok |
| `list_items` | `project, list, status?, done?, priority?, label?, includeBody? (default false), limit?, offset?` | `[ item summary ]` |
| `get_item` | `project, list, id` | full item incl. body and file path |
| `create_item` | `project, list, title, body?, + type-specific fields` | item |
| `update_item` | `project, list, id, patch { title?, body?, status?, priority?, labels?, done?, due?, parent?, tags? }` | item |
| `delete_item` | `project, list, id` | ok |
| `move_item` | `project, list, id, targetProject, targetList` | item (new id) |
| `search` | `query, project?, type?, limit?` | `[ { project, list, id, title, snippet, score } ]` (uses task 11 search service) |

- Each tool has a `[Description]` on the method and parameters (the SDK exposes them in the schema).
- Type-specific fields validated (e.g. `status` only for issues) → `McpException` with clear message.
- Errors mapped: not found → "Project 'X' not found", validation → message, unexpected → generic + logged.

### Resources (optional, nice to have)
- `organizer://{project}/{list}/{id}` → item markdown as `text/markdown`.

### Wiring in App
- Registered in DI; `MainViewModel` shows status in the status bar; settings page (09) controls it.
- Logs to the app log file.

## Out of scope
Authentication, remote binding, stdio transport.

## Acceptance criteria
- With MCP enabled, `npx @modelcontextprotocol/inspector` (or Claude Code `claude mcp add --transport http organizer http://localhost:8765/mcp`) lists all tools and `list_projects` returns real data.
- `create_item` via MCP creates the .md file and the item appears in the UI tree without manual refresh.
- Disabling MCP in settings closes the port; re-enabling restarts it.
- Unit tests (task 16) pass.

## Depends on
03, 05.

## Implementation notes
Done in `Organizer.Mcp` (host, tools, resource) with the app only swapping one DI registration. Verified by the
Mcp test suite (25 tests over the real HTTP transport) and live against the running app on a scratch data folder:
status bar and settings page show `Listening on http://localhost:8765/mcp`, `GET /health` answers, the SDK client
lists 14 tools and `create_item` on `Demo/Issues` showed up in the list page without a refresh; disabling closed the
port (connection refused), enabling reopened it, Apply with a new port moved the listener, a port occupied by another
process gave `Error: Port 8765 is already in use.` without crashing, and app exit stopped the server.
- `Hosting/McpServerHost` implements `IMcpServerHost`: `WebApplication.CreateSlimBuilder` + Kestrel `ListenLocalhost`
  (127.0.0.1 and ::1, nothing else), `AddMcpServer().WithHttpTransport(Stateless).WithTools<OrganizerTools>()
  .WithResources<OrganizerResources>()`, `MapMcp("/mcp")`, `GET /health` → `{ status, version, dataPath, projects }`.
  Start/stop are gated; a bind failure ends in `Error` ("Port N is already in use." for `AddressInUseException`);
  stop waits at most 1 s (`StopTimeout`, also the host's `ShutdownTimeout`) and then aborts connections. The inner
  host logs through the app's `ILoggerFactory` (forwarding provider); `Microsoft.*`, `System.*` and
  `ModelContextProtocol.*` are filtered to warnings, the console lifetime is replaced by a no-op.
- Server info `organizer` / assembly version (`McpAssembly.Version`), with `ServerInstructions` describing the model.
  Session mode is stateless (the 2026-07-28 revision dropped sessions); clients using the older `initialize`
  handshake are served on the same endpoint (covered by a test with protocol version 2025-06-18).
- `Hosting/IRepositoryAccessor` hands the tools the repository of the folder that is open right now
  (`App/Services/WorkspaceRepositoryAccessor` over `IWorkspaceService`; `FixedRepositoryAccessor` for tests). Every
  call resolves it afresh, so switching the data folder needs no server restart; with no folder open the tools
  answer "No data folder is open.".
- `Tools/OrganizerTools`: the 14 tools from the table, `[Description]` on every method and parameter, annotations
  (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld = false`). Enums travel as their front-matter names
  (`issues`, `in-progress`, ...), dates as `yyyy-MM-dd`. `list_items` returns a page object
  `{ project, list, type, total, offset, limit, items }` (default limit 100) rather than a bare array so clients can
  page; `create_item` takes the type-specific fields flat, `update_item` takes them in `patch` (`due: ""` clears the
  date, `parent: 0` detaches); `delete_project` / `delete_list` need `confirm: true` (defaults to false so the
  message is the tool's, not the SDK's binding error). Type-specific fields on the wrong list type, unknown names,
  bad enum values, store rules (default project, duplicates, invalid names) and disk errors surface as `McpException`
  → `isError` result `An error occurred invoking 'tool': <message>`; anything else stays generic.
- `search` uses `Tools/SimpleSearch` (case-insensitive AND over title, labels/tags, body; `#12` = id; ranking
  title > labels > body, then updated desc; ±60-char snippet) until task 11's search service exists.
- `Resources/OrganizerResources`: `organizer://{project}/{list}/{id}` returns the item's Markdown file as
  `text/markdown` (names percent-encoded).
- Tests: `McpTestHost` starts a host on a free port over a temp folder and connects the SDK's `HttpClientTransport`
  client; `McpServerHostTests` (lifecycle, port in use, restart, health, handshake clients) and
  `OrganizerToolsTests` (discovery, every tool positive + negative, disk truth, filters/paging, search, resource).
Hooks for later tasks:
- 11: replace `SimpleSearch` in the `search` tool with the Core `ISearchService` (same hit shape: project, list,
  id, title, type, snippet, score).
- 13: the tray tooltip can show `McpController.Status`; nothing in the host needs to change.
- 14: the App now depends on the `Microsoft.AspNetCore.App` shared framework (transitively through Organizer.Mcp);
  the self-contained publish bundles it, a framework-dependent build needs the ASP.NET Core 10 runtime installed.
- 16: extend `OrganizerToolsTests` / `McpServerHostTests`; the fixture (`McpTestHost`, `TempDataFolder`) is in place.
