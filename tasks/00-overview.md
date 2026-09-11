# Organizer — Project Overview & Decisions

Windows desktop app for organizing projects, issues, tasks/milestones and notes.
Data lives on disk as Markdown files in a folder tree that mirrors the app tree.
An optional in-process MCP server exposes the data to AI agents.

## Decisions (from kickoff Q&A, 2026-09-11)

| Topic | Decision |
|---|---|
| Runtime | .NET 10, C# |
| UI | WinUI 3 (Windows App SDK), MVVM (CommunityToolkit.Mvvm) |
| Data layout | `<root>/<Project>/<List>/<NNNN>-<slug>.md`, one file per item, YAML front matter + Markdown body |
| List types (v1) | Issues, Tasks/Milestones, Notes |
| Item IDs | Sequential per list (`id: 12`), filename `0012-<slug>.md` |
| Default project | `No project` — always exists, cannot be deleted or renamed |
| MCP | Streamable HTTP, in-process (ASP.NET Core + official `ModelContextProtocol` C# SDK), `http://localhost:<port>/mcp`, full CRUD tools |
| File watching | `FileSystemWatcher` on data root, live tree refresh, conflict handling for open editor |
| Editor | Split: plain text Markdown editor + rendered preview |
| Settings | `%LOCALAPPDATA%\Organizer\settings.json`; default data path `%USERPROFILE%\Documents\Organizer` |
| Settings page | Theme (System/Light/Dark), MCP enabled, MCP port, data path |
| Extras | Global search/filter, drag & drop reorder/move, system tray + start minimized, MSIX packaging + GitHub Actions CI |
| Tests | xUnit for Core (storage, models, services) and MCP tools; UI tested manually |

## Solution structure

```
Organizer.sln
src/
  Organizer.Core/        # models, markdown/front-matter (de)serialization, file storage, watcher, search, settings
  Organizer.Mcp/         # MCP server host + tools (references Core)
  Organizer.App/         # WinUI 3 app (references Core, Mcp)
tests/
  Organizer.Core.Tests/
  Organizer.Mcp.Tests/
tasks/                   # these task files
```

## Task order / dependencies

```
01 solution setup
 └─ 02 data model & markdown format
     └─ 03 file storage
         ├─ 04 file watcher
         ├─ 05 settings service
         ├─ 06 app shell & tree            (needs 05)
         │   ├─ 07 list views
         │   ├─ 08 item editor
         │   ├─ 09 settings page          (needs 05, 10)
         │   ├─ 11 search & filter
         │   ├─ 12 drag & drop
         │   └─ 13 tray & minimized
         └─ 10 MCP server & tools
15 core tests (alongside 03/04/05)
16 MCP tests (alongside 10)
14 packaging & CI (last)
```

## Conventions for task files

Each task has: **Goal**, **Scope**, **Out of scope**, **Details**, **Acceptance criteria**, **Depends on**.
Mark a task done by adding `status: done` to its front matter.
