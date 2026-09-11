---
id: 14
title: Packaging (MSIX) and CI
status: todo
depends: [6, 15, 16]
---

# 14 — Packaging (MSIX) and CI

## Goal
Produce an installable MSIX package and a GitHub Actions pipeline that builds, tests and publishes artifacts.

## Scope

### Packaging
- `Package.appxmanifest` in `Organizer.App`: identity `Organizer`, display name, publisher placeholder, logos (generate a simple icon set: 44x44, 150x150, 310x310, splash, store logo).
- Declarations: `organizer` URI protocol (for task 13 links); `runFullTrust`.
- Self-contained x64 (and arm64) build; `WindowsAppSDKSelfContained=true` so no runtime prerequisite.
- Signing: self-signed dev certificate script `scripts/New-DevCert.ps1`; CI signs with the cert from a secret (`SIGNING_PFX_BASE64`, `SIGNING_PFX_PASSWORD`) when present, otherwise produces an unsigned package.
- Also produce an **unpackaged portable zip** (`dotnet publish -p:WindowsPackageType=None`) for users who don't want MSIX.
- `README.md`: install instructions for both, how to trust the dev cert, MCP client configuration example, data folder layout summary.

### CI — `.github/workflows/build.yml`
- Triggers: push to `main`, pull requests, tags `v*`.
- Runner: `windows-latest`.
- Steps: checkout → setup .NET 10 → `dotnet restore` → `dotnet build -c Release` → `dotnet test` (Core + Mcp, with TRX results uploaded) → `dotnet publish` App (x64) → build MSIX → upload artifacts (`Organizer-<version>-x64.msix`, `Organizer-<version>-x64-portable.zip`).
- On tag: create a GitHub Release with the artifacts attached and auto-generated notes.
- Version: from `Directory.Build.props` `<Version>`, overridden by the tag on release builds.

## Out of scope
Microsoft Store submission, auto-update.

## Acceptance criteria
- `dotnet build` + MSIX creation succeeds locally via `scripts/Build-Package.ps1`.
- Installing the MSIX on a clean Windows 11 VM runs the app; `organizer://` links open it.
- CI is green on `main`; a `v0.1.0` tag produces a Release with both artifacts.

## Depends on
06, 15, 16 (everything else should be done before the first release).
