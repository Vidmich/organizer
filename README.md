# Organizer

Windows desktop app (WinUI 3, .NET 10) for organizing projects, issues, tasks/milestones and notes.
All data is stored as Markdown files in a folder tree that mirrors the app; an optional built-in
MCP server exposes the same data to AI agents.

## Building

Prerequisites: .NET 10 SDK, Windows 10 19041+ (Windows 11 recommended).

```
dotnet build Organizer.sln
dotnet test Organizer.sln
dotnet run --project src/Organizer.App -p:Platform=x64
```

## Layout

```
src/Organizer.Core   models, markdown storage, watcher, settings, search
src/Organizer.Mcp    MCP server host and tools
src/Organizer.App    WinUI 3 application
tests/               xUnit test projects
tasks/               implementation task list
```

See `tasks/00-overview.md` for design decisions and the task plan.
