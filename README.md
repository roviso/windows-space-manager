# Windows Space Manager

A fast, safe disk space analyzer and cleanup tool for Windows 10/11. It shows what's filling your drive and frees space without breaking anything.

- **Whole drive in seconds.** As administrator it reads the NTFS Master File Table directly: 3.67M files on a 1 TB drive in 3.5 s. Without admin it uses a multi-threaded folder walk (about 400k files/s).
- **One-click cleanups** for 34 known Windows space hogs: Temp, Windows Update cache, crash dumps, browser/shader caches, npm/pip/uv/NuGet/Gradle/Cargo caches, Docker/WSL disks, `node_modules` and more.
- **Safe by default.** Deletes go to the Recycle Bin and can be restored in the app. System folders are refused. Permanent deletes need you to type `DELETE`.
- **Private.** Everything runs on your PC. Nothing is uploaded, and there's no telemetry.
- **Use it your way:** a desktop app, a portable exe, a JSON command-line tool, a local HTTP API, or a skill for AI coding agents (Claude Code, Codex, Gemini CLI and others).

## Install

Download from the [**latest release**](https://github.com/roviso/windows-space-manager/releases/latest):

| File | What it is |
|---|---|
| `WindowsSpaceManager-Setup-<version>-x64.exe` | **Installer (recommended).** Adds a Start Menu entry and an uninstaller in *Settings > Apps*. Installs for your user only, so no admin prompt. |
| `SpaceManager-portable-x64.exe` | **Portable.** A single exe: run it from anywhere and nothing gets installed. |

Neither needs .NET or anything else installed. The app opens in its own window (Microsoft Edge app mode, or your default browser if Edge is missing).

> **"Windows protected your PC"?** The exe isn't code-signed yet, so SmartScreen warns about it at first. Click **More info > Run anyway**. You can also build it yourself from source (below).

**Turbo mode:** click **Relaunch as admin** in the app to switch on the MFT engine (one UAC prompt). Scans then take seconds instead of minutes.

## What's inside

| View | What it does |
|---|---|
| **Clean up** | Audits 34 known space hogs, each rated *safe*, *review* or *careful*. **Clean** previews exactly what will run (e.g. `pip cache purge`), runs it and reports the bytes freed. One button cleans every *safe* item. |
| **Explore** | A nested treemap plus a sortable, filterable folder table with multi-select and Recycle. |
| **Largest files** | The 500 biggest files (50 MB+). |
| **Types & age** | Space by extension, and how much hasn't been touched in a year or more. |
| **Dev bloat** | `node_modules`, `.venv`, `__pycache__`, `.next`, `.gradle`, Rust `target/`, .NET `bin/obj`. One click selects the ones untouched for 90+ days. |
| **Duplicates** | Matches by size, then a 64 KB fingerprint, then full SHA-256. Cloud-only OneDrive files are skipped. |
| **Recycle Bin** | Every recycled item with its original path. Restore, delete forever, or empty. |
| **Apps** | Installed programs with their real on-disk size, and their uninstaller one click away. |

## Use it as an AI agent skill

The repo is itself a skill: [SKILL.md](SKILL.md) tells the agent what the tool does and the safety rules it must follow. Install it with one command:

```powershell
# Claude Code
git clone https://github.com/roviso/windows-space-manager "$HOME\.claude\skills\windows-space-manager"

# Codex, Gemini CLI, Antigravity and other agents that read ~/.agents/skills
git clone https://github.com/roviso/windows-space-manager "$HOME\.agents\skills\windows-space-manager"
```

Already have a clone? `scripts\start.ps1 install` copies it to both locations, and `uninstall` removes it again.

Then ask, for example: *"My C: drive is almost full. Use Windows Space Manager to find what's taking space and help me clean it safely."*

The skill needs no setup. On first use, `start.ps1` looks for an exe in this order:
1. The app you installed with Setup.
2. A build from source, if the .NET 9 SDK is installed.
3. The portable exe, downloaded from the latest release.

## Command line

All commands go through `scripts\start.ps1`. To run it: `powershell -ExecutionPolicy Bypass -File .\scripts\start.ps1 <command>`.

| Command | |
|---|---|
| `start` / `admin` | Open the app (`admin` = elevated MFT turbo, one UAC prompt) |
| `stop` / `restart` / `status` / `url` | Manage the background server |
| `doctor` | Check Windows, the exe, admin rights, drives and Edge |
| `logs` | Show the last 40 actions from the audit log |
| `scan <path> [--top N]` | **JSON:** folder size, biggest children, largest files, types, ages, dev bloat |
| `audit` | **JSON:** the 34 space hogs, installed programs and old installers in Downloads |
| `dupes <path>` | **JSON:** duplicate file groups |
| `install` / `uninstall` | Add or remove the agent skill |
| `build` / `package [version]` / `download` | See below |

The JSON commands are read-only, need no server, and work on the exe directly too, e.g. `SpaceManager.exe scan C:\Users\me --top 25`.

The dashboard runs on `http://127.0.0.1:8796/`, a local HTTP API you can script against. It accepts connections from this PC only and requires a per-launch token for every change. Endpoints are listed in [references/how-it-works.md](references/how-it-works.md#http-api-1270018796).

## Build from source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) (`winget install Microsoft.DotNet.SDK.9`).

```powershell
git clone https://github.com/roviso/windows-space-manager
cd windows-space-manager
.\scripts\start.ps1 build        # bin\SpaceManager.exe (small; needs the .NET 9 runtime to run)
.\scripts\test.ps1               # scanner self-test
.\scripts\start.ps1 start        # run it
```

### Make the .exe and the installer

```powershell
winget install JRSoftware.InnoSetup    # once, for the installer
.\scripts\start.ps1 package 1.0.0
```

This produces, in `dist\`:
- `SpaceManager-portable-x64.exe`: about 45 MB, with the .NET runtime inside, so it runs on any Windows 10/11 x64 PC.
- `WindowsSpaceManager-Setup-1.0.0-x64.exe`: the installer, built from [installer/SpaceManager.iss](installer/SpaceManager.iss).

### Publish a release

GitHub Actions ([.github/workflows/build.yml](.github/workflows/build.yml)) builds, tests and packages every push. The exe files are attached to each run as artifacts. Push a version tag to publish a release:

```powershell
git tag v1.0.0
git push origin v1.0.0
```

The workflow builds both files with that version number and creates the GitHub Release with them attached.

## Safety

- Deleting moves files to the Recycle Bin by default. A permanent delete needs you to type `DELETE`.
- These are refused no matter what is requested:
  - drive roots and `C:\Windows`, except its Temp, update cache, dumps and logs
  - Program Files, ProgramData and WindowsApps
  - `C:\Users`, your profile root, and its top-level Desktop, Documents, Downloads and similar folders
  - `.ssh`, page and hibernation files
- Cleanups come from a fixed list in [src/Cleaners.cs](src/Cleaners.cs). The UI sends only an item id and never a command or a path.
- The server listens on `127.0.0.1` only, checks the Host header, and needs a per-launch token for every change.
- Every action is logged to `%LOCALAPPDATA%\WinSpaceManager\audit.jsonl`.

## How it works

Scan engines, the in-memory index, cleanups, the HTTP API and troubleshooting: [references/how-it-works.md](references/how-it-works.md).

## Contributing

Issues and pull requests are welcome. Before you open a PR, run `.\scripts\start.ps1 build` and `.\scripts\test.ps1`. Keep the safety rules above intact.

## License

[MIT](LICENSE)
