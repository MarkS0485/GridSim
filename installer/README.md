# GridSim Windows installer

A per-user MSI built with WiX Toolset v5 (`GridSim.Installer.wixproj`, SDK-style, `dotnet build`). Windows x64 only.
User documentation: `docs/manual/0001 Getting started.md`, section "Installing with the Windows installer".

Build and test, on Windows, from the repository root:

    pwsh tools\installer\build-installer.ps1 -Test

## Files

| File | Purpose |
|---|---|
| `GridSim.Installer.wixproj` | The WiX project. Pins `WixToolset.Sdk` and `WixToolset.UI.wixext` at 5.0.2. Reads the version from `Directory.Build.props`. Not in `GridSim.slnx`. |
| `Package.wxs` | The package: folders, files (from the staging folder), Start menu, PATH, the GRIDSIM_HOME actions. |
| `gridsim-env.ps1` | Run by the MSI as the user: sets `GRIDSIM_HOME` only if absent, removes it only if the installer set it. |
| `GridSim-Web.cmd` | The Start menu entry for GridSim.Web: loopback only, opens the browser, no service. |
| `sdk-README.txt` | Copied to `sdk\README.txt` in the install. |
| `Directory.Build.props`, `.targets` | Empty on purpose: keep the repository's C# settings (warnings as errors, lock files) off this project. |

## Decisions

- Per-user (`Scope="perUser"`): no admin rights, `%LOCALAPPDATA%\Programs\GridSim`, `HKCU` PATH, per-user Start menu.
- Inputs are the release workflow's self-contained single-file win-x64 publishes (CLI and desktop app use their publish
  profiles); the other three apps use the same settings by command line. GridSim.Web is self-contained, not single file.
- PATH uses the Windows Installer `Environment` table (appends one entry, removes that one entry). `GRIDSIM_HOME` does
  not: that table's create action removes a variable on uninstall even if the user had set it, so a script does it.
- Files are harvested with the WiX `Files` element; the ICE rules that a per-user package cannot satisfy
  (ICE38, ICE57, ICE64, ICE91) are suppressed in the project, as is ICE61 (the expected warning for
  `AllowSameVersionUpgrades`); nothing else is.
- No code signing yet: the signing step in `build-installer.ps1` is disabled and marked. SmartScreen will warn.
- Offline: the MSI has no download, telemetry, firewall rule, service or auto-start.
- The publishes rewrite five `packages.lock.json` files (GridSim.Scripting, GridSim.Scripting.Console,
  GridSim.SchemaEditor, GridSim.SchemaEditor.Gui, GridSim.Web): they add a `net10.0/win-x64` section, and Web's
  GridSim.Core range moves to the current version. The solution restores and builds without them; revert them after
  an installer build (`git checkout -- "*packages.lock.json"`) and do not commit them without review.
