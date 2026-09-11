---
id: 16
title: MCP server tests
status: todo
depends: [10]
---

# 16 — MCP server tests

## Goal
Verify every MCP tool end-to-end against a real temp data folder, through the actual HTTP transport.

## Scope (`tests/Organizer.Mcp.Tests`)

### Setup
- `McpTestHost` fixture: starts `McpServerHost` on a free port with a `TempDataFolder` root (from Core tests, shared via project reference or duplicated helper).
- Client: `ModelContextProtocol` `McpClientFactory.CreateAsync` with `SseClientTransport`/Streamable HTTP pointing at the test host.

### Tests
- **Discovery** — `ListToolsAsync` returns exactly the documented tool set; every tool and parameter has a non-empty description; input schemas contain required fields.
- **Projects** — create/list/rename/delete; delete without `confirm` fails; deleting/renaming `No project` fails with a clear message.
- **Lists** — create each type; invalid type rejected; duplicate name rejected.
- **Items** — create issue/task/note with type-specific fields; `get_item` returns body; `update_item` partial patch leaves other fields intact; `delete_item`; `move_item` assigns a new id and removes old file; type-specific field on wrong type → validation error.
- **list_items** — filters (`status`, `done`, `priority`, `label`), `includeBody` false omits body, pagination `limit/offset`.
- **search** — finds body text across projects; respects `project`/`type` filters.
- **Disk truth** — after each mutating tool, assert the corresponding .md file exists/has expected front matter.
- **Lifecycle** — `StopAsync` closes the port (connection refused afterwards); restart on a new port works; starting on an occupied port yields `Status = Error` without throwing.
- **Health** — `GET /health` returns 200 with JSON.

## Acceptance criteria
- `dotnet test tests/Organizer.Mcp.Tests` green; runs in < 60 s.
- Every tool in task 10's table has at least one positive and one negative test.

## Depends on
10.
