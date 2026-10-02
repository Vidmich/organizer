# Organizer

Windows desktop app (WinUI 3, .NET 10) for organizing projects, issues, tasks/milestones and notes.
All data is stored as Markdown files in a folder tree that mirrors the app; an optional built-in
MCP server exposes the same data to AI agents.

## Install

Requirements: Windows 10 19041 or later (Windows 11 recommended), x64. Both downloads are
self-contained — no .NET or Windows App SDK runtime needs to be installed. Get them from the
[Releases](../../releases) page (or from the `Organizer-x64` artifact of any CI run).

### MSIX package (`Organizer-<version>-x64.msix`)

Installs like a Store app: Start menu entry, `organizer://` links open items in the running app,
`Organizer.exe` can be started from Win+R, clean uninstall from Settings ▸ Apps.

Windows only installs signed packages. If the release is signed with a certificate that Windows
does not know yet (a self-signed one — the `.cer` file next to the package), trust it once from an
elevated PowerShell, then double-click the `.msix` (or run `Add-AppxPackage`):

```powershell
Import-Certificate -FilePath .\Organizer-<version>-x64.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
Add-AppxPackage .\Organizer-<version>-x64.msix
```

If a package is **unsigned** (CI builds without a signing secret), sign it yourself with a
development certificate before installing (see [Building](#building)):

```powershell
.\scripts\New-DevCert.ps1 -Trust      # creates scripts\OrganizerDev.pfx/.cer and trusts the .cer (prompts for elevation)
.\scripts\Sign-Package.ps1 .\Organizer-<version>-x64.msix -PfxPath .\scripts\OrganizerDev.pfx -PfxPassword organizer
Add-AppxPackage .\Organizer-<version>-x64.msix
```

### Portable (`Organizer-<version>-x64-portable.zip`)

Extract the zip anywhere and run `Organizer.exe`. Nothing is registered: no Start menu entry and
no system-wide `organizer://` link handler (links inside item bodies still work in the app, and a
second `Organizer.exe organizer://Project/List/12` launch hands the link to the running instance).
To update, replace the folder.

Both variants keep their settings and logs in `%LOCALAPPDATA%\Organizer` and the data in the
folder chosen in Settings (default `Documents\Organizer`), so switching between them keeps
everything. Uninstalling the package leaves those folders alone.

### Command line

- `Organizer.exe --minimized` starts with only the tray icon (the *Start minimized* setting does
  the same for every launch).
- `Organizer.exe organizer://Project/List/12` opens that item (activates the running instance if
  there is one). *Copy link* in the tree, list and item menus puts such a link on the clipboard.

## MCP server

Settings ▸ MCP server turns on a Streamable HTTP MCP endpoint at `http://localhost:8765/mcp`
(port configurable; localhost only). It exposes the open data folder with one set of tools per
kind — projects (`list_projects`, `get_project`, `create_/rename_/delete_project`), the lists of
each kind (`list_/create_/rename_/delete_issue_list`, `…_task_list`, `…_note_list`), issues
(`list_issues`, `search_issues`, `get_/create_/update_/delete_issue`, `set_issue_status`),
milestones and tasks (`list_/get_/create_/update_/delete_milestone`, `…_task`; tasks may belong
to a milestone), notes and their folders (`list_/get_/create_/update_/delete_note`,
`list_/create_/update_/delete_note_folder`; a note list is like a file-system folder) — plus
`search` across everything, `move_item`, and a `GET /health` endpoint. Settings ▸ MCP server ▸
Tools switches individual tools (or every read / create / update / delete tool) off; a switched-off
tool is not listed and a call to it is refused, effective immediately. Client configuration (Claude Desktop, Claude Code, Cursor and other
`mcpServers`-style clients; the settings page has a copy button for it):

```json
{
  "mcpServers": {
    "organizer": {
      "type": "http",
      "url": "http://localhost:8765/mcp"
    }
  }
}
```

Claude Code: `claude mcp add --transport http organizer http://localhost:8765/mcp`.
The server runs only while the app runs — with *Minimize to tray* on, closing the window keeps it
available; *Exit* (tray menu or the button next to Settings) stops it.

## Data folder

One folder, plain files, the tree mirrors the app (full description in
[docs/data-folder.md](docs/data-folder.md), also shown from Settings ▸ About):

```
<data folder>/
  No project/                default project, always present
    Issues/
      _list.md               type: issues, nextId: 13
      0001-login-fails.md    YAML front matter (id, title, status, priority, labels, …) + Markdown body
    Tasks/                   type: tasks (done, due, parent → milestone)
    Notes/                   type: notes; sub-directories are folders (any depth, optional _folder.md)
  My other project/
    ...
```

Edit the files with anything you like; the app watches the folder and refreshes live.

## Building

Prerequisites: .NET 10 SDK, Windows 10 19041+ (Windows 11 recommended). No Visual Studio needed.

```
dotnet build Organizer.sln
dotnet test Organizer.sln
dotnet run --project src/Organizer.App -p:Platform=x64
```

`dotnet run` runs the app unpackaged. `scripts\Test-Coverage.ps1` runs the tests with coverage
(coverlet, `tests\coverage.runsettings`), prints line/branch coverage per assembly and fails below
80 % for `Organizer.Core` and `Organizer.Presentation`; TRX files, cobertura XML and `coverage-summary.md` land in
`artifacts\test-results`. Packages are produced by

```powershell
.\scripts\Build-Package.ps1                                             # unsigned MSIX + portable zip in .\artifacts
.\scripts\Build-Package.ps1 -PfxPath .\scripts\OrganizerDev.pfx -PfxPassword organizer   # signed
.\scripts\Build-Package.ps1 -Platform arm64 -SkipTests
```

which restores, builds, runs `Test-Coverage.ps1`, publishes the
self-contained app twice (`WindowsPackageType=None` → zip, `=MSIX` → package) and writes
`SHA256SUMS.txt`. Published builds are trimmed (`PublishTrimmed` in `Organizer.App.csproj`):
unused parts of the runtime, of ASP.NET Core and of the WinRT projections are dropped, which
roughly halves the output. JSON therefore goes through source-generated contracts only
(`SettingsJsonContext`, `McpJsonContext`), and reflection-based `System.Text.Json` is switched
off in every build and in the MCP tests so a missing contract fails early instead of in a
published build. The version comes from `<Version>` in `Directory.Build.props` (`-Version` or a
`v1.2.3` tag overrides it); the MSIX Publisher is stamped from the signing certificate's subject.
`scripts\New-DevCert.ps1` makes a self-signed development certificate (`CN=Organizer Dev`,
password `organizer`) and `scripts\New-Logos.ps1` regenerates the package logos.

### CI

`.github/workflows/build.yml` runs on pushes to `main`, pull requests and `v*` tags: restore →
build → `Test-Coverage.ps1` (TRX and cobertura uploaded, coverage table in the job summary,
fails below 80 % Core coverage) → `Build-Package.ps1` → upload `Organizer-x64` (msix, zip,
checksums).
A tag creates a GitHub Release with the same files and generated notes; the tag name is the
version. Add the repository secrets `SIGNING_PFX_BASE64` (the .pfx as base64,
`[Convert]::ToBase64String([IO.File]::ReadAllBytes('OrganizerDev.pfx'))`) and
`SIGNING_PFX_PASSWORD` to get signed packages (the `.cer` is published alongside); without them
the package is unsigned.

## Layout

```
src/Organizer.Core   models, markdown storage, watcher, settings, search
src/Organizer.Mcp    MCP server host and tools
src/Organizer.Presentation  WinUI-free rules of the app's views (task list layout, drag & drop, tree expansion, date texts)
src/Organizer.App    WinUI 3 application (Package.appxmanifest for the MSIX)
tests/               xUnit test projects
scripts/             Build-Package, Test-Coverage, Sign-Package, New-DevCert, New-Logos
tasks/               implementation task list
```

See `tasks/00-overview.md` for design decisions and the task plan.
