---
id: 10
title: MCP server (Streamable HTTP, in-process)
status: todo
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
