---
id: 14
title: Packaging (MSIX) and CI
status: done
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

## Implementation notes
Done before 15/16 (the user asked for it in this order; the CI already runs whatever tests exist). Everything runs
with the .NET SDK alone: the MSIX is built by the `Microsoft.Windows.SDK.BuildTools.MSIX` targets that the
Windows App SDK pulls in, so no Visual Studio is needed locally or on the runner.
- Manifest: `src/Organizer.App/Package.appxmanifest` — identity `Organizer`, publisher placeholder `CN=Organizer Dev`,
  `organizer` protocol, an app execution alias `Organizer.exe` (Win+R, the startup entry), `runFullTrust`, and
  `unvirtualizedResources` with file/registry write virtualization disabled so the packaged app uses the same
  `%LOCALAPPDATA%\Organizer` (settings, logs) and the same HKCU `Run` entry as the portable build (and "open folder"
  buttons show real folders). `Identity/@Version` and `@Publisher` are stamped into the generated manifest by the
  `StampAppxManifest` target in the csproj (`$(Version)` → `0.1.0.0`, `$(AppxPublisher)`), so the source manifest is
  never edited by a build. The csproj keeps `WindowsPackageType=None` as the default (developer builds run
  unpackaged); the package build passes `-p:WindowsPackageType=MSIX -p:PublishAppxPackage=true`.
- Logos: `scripts/New-Logos.ps1` draws the icon set (scale-100…400 for Square44/Square150/Wide310/LargeTile/
  SmallTile/StoreLogo/SplashScreen plus targetsize-16…256 and unplated variants; tiles are the white ring on the
  manifest `BackgroundColor`) into `Assets/`; `Assets\**` now has `CopyToOutputDirectory` so `dotnet publish` (the
  portable zip) takes the folder with it — without it the published unpackaged build had no `Organizer.ico`.
- Size: the `Microsoft.WindowsAppSDK` 2.4 meta package drags in the AI/ML (onnxruntime, DirectML), Search and
  Widgets components; `ExcludeAssets="all"` references keep them out of the self-contained output (−52 MB; note
  `Microsoft.Extensions.AI.Abstractions` must stay, the MCP SDK needs it). Output ≈ 205 MB unpacked, 82 MB zipped.
- `StartupRegistration.Command` uses the execution alias (`%LOCALAPPDATA%\Microsoft\WindowsApps\Organizer.exe`)
  when the process has package identity (`GetCurrentPackageFullName`): the real path under `WindowsApps` changes
  with every update and cannot be started directly.
- Scripts: `Build-Package.ps1` (restore → build → test with TRX → publish portable + zip → publish MSIX → copy
  as `Organizer-<version>-<platform>.msix` / `-portable.zip`, `SHA256SUMS.txt`; `-Version`, `-Platform arm64`,
  `-PfxPath/-PfxPassword` or `SIGNING_PFX_PATH/SIGNING_PFX_PASSWORD`, `-Skip*`); `New-DevCert.ps1` (self-signed
  `CN=Organizer Dev`, exports .pfx/.cer, `-Trust` imports the .cer into `LocalMachine\TrustedPeople` with
  elevation); `Sign-Package.ps1` (signtool from the Windows Kits or the BuildTools NuGet cache). Windows refuses to
  install an unsigned package that contains an executable (`Add-AppxPackage -AllowUnsigned` fails with `0x80073D2B`,
  "an unsigned package cannot include Executable activations"), so the unsigned CI artifact is meant to be signed by
  the user; the README says how.
- CI: `.github/workflows/build.yml` — push to `main`, PRs, `v*` tags; `windows-latest`, .NET 10; restore → build →
  `dotnet test Organizer.sln` (TRX uploaded) → `Build-Package.ps1 -SkipTests` → `Organizer-x64` artifact; on a tag
  `softprops/action-gh-release` with generated notes. The certificate comes from `SIGNING_PFX_BASE64` /
  `SIGNING_PFX_PASSWORD` when present. Not run yet (no GitHub remote at the time of writing).
- Verified locally: `Build-Package.ps1` end to end (0 warnings; Core 367, MCP 25 with TRX); the zip runs from a
  scratch folder (icon, tray, MCP on :8765, tray Exit); the MSIX unpacked with `makeappx` has the stamped manifest,
  `resources.pri`, `Assets`, `docs`; signing with the dev certificate works (`Sign-Package.ps1`, signature by
  `CN=Organizer Dev`). Installing the signed package needs the certificate in `LocalMachine\TrustedPeople`
  (elevation), see the report of this task for the outcome of that step.
Hooks for later tasks:
- 15 (done)/16: tests are picked up by `dotnet test Organizer.sln` (`scripts/Test-Coverage.ps1`) in CI and in
  `Build-Package.ps1` automatically; new test projects only need to be in the solution.
- 16: document the release procedure (`Directory.Build.props` version bump, tag `vX.Y.Z`) if a docs task grows.
