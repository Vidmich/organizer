---
id: 1
title: Solution and project setup
status: todo
depends: []
---

# 01 — Solution and project setup

## Goal
Create the .NET 10 solution with all projects, shared build settings and baseline dependencies so every later task has a place to land.

## Scope
- `Organizer.sln` at repo root.
- `src/Organizer.Core` — `net10.0` class library.
- `src/Organizer.Mcp` — `net10.0` class library (MCP host + tools).
- `src/Organizer.App` — `net10.0-windows10.0.19041.0` WinUI 3 app (Windows App SDK, unpackaged-capable).
- `tests/Organizer.Core.Tests`, `tests/Organizer.Mcp.Tests` — xUnit.
- `Directory.Build.props`: `Nullable` enable, `ImplicitUsings` enable, `LangVersion` latest, `TreatWarningsAsErrors` for Core/Mcp, common version.
- `Directory.Packages.props` with central package management.
- `.editorconfig`, `.gitignore` (VS/.NET), `README.md` stub.
- NuGet packages:
  - Core: `YamlDotNet` (front matter), `Microsoft.Extensions.Logging.Abstractions`.
  - Mcp: `ModelContextProtocol`, `ModelContextProtocol.AspNetCore`, `Microsoft.AspNetCore.App` framework reference.
  - App: `Microsoft.WindowsAppSDK`, `CommunityToolkit.Mvvm`, `CommunityToolkit.WinUI.Controls.*` (as needed), `Microsoft.Extensions.DependencyInjection`, `Microsoft.Extensions.Hosting`.
  - Tests: `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, `FluentAssertions`.
- DI container wired in `App.xaml.cs` (`IServiceProvider` accessible via `App.Services`).

## Out of scope
Any feature code. Packaging (see task 14).

## Acceptance criteria
- `dotnet build Organizer.sln` succeeds on a clean machine with .NET 10 SDK + Windows App SDK workload.
- `dotnet test` runs (zero tests is fine) for both test projects.
- `Organizer.App` launches and shows an empty window.

## Depends on
None.
