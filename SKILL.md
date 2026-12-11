---
name: windows-space-manager
description: >-
  Local Windows 10/11 disk space analyzer and safe cleanup dashboard (http://127.0.0.1:8796/,
  single C#/.NET 9 exe). Indexes a whole NTFS drive in seconds by reading the Master File Table
  directly when run as admin (WizTree-class speed), otherwise a parallel NtQueryDirectoryFile walk.
  Nested treemap, largest files, file types and ages, dev bloat (node_modules, .venv, target, bin/obj),
  SHA-256 duplicate finder, Recycle Bin browse/restore/empty, installed programs with real on-disk
  sizes and uninstall, and a 34-item audit of Windows space hogs (Temp, Windows Update cache,
  WinSxS, hiberfil/pagefile, crash dumps, browser/npm/pip/NuGet/Gradle caches, Docker/WSL vhdx,
  iPhone backups, Windows.old). Use this whenever the user asks why their PC/C: drive is full,
  what is taking up space on Windows, wants to free disk space, find big or duplicate files,
  clean caches or developer bloat, check the Recycle Bin, or uninstall large programs on Windows.
---

# Windows Space Manager

Zero-install dashboard + CLI. Everything runs locally; nothing leaves the machine.

## Quick start

All commands go through [start.ps1](./scripts/start.ps1) (relative to this skill folder). No setup needed. The script uses, in order:
1. `$env:SM_EXE`
2. `bin\SpaceManager.exe`
3. The app installed by the Setup (found through the `App Paths` registry key)

With none of those present, it builds from source if the .NET 9 SDK is installed, and otherwise downloads the portable exe from the latest GitHub release (`start.ps1 download`). If the download fails (offline), tell the user to install the app from https://github.com/roviso/windows-space-manager/releases.

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\start.ps1 doctor    # runtime, admin, drives, Edge
powershell -ExecutionPolicy Bypass -File .\scripts\start.ps1 start     # builds once if needed, opens the app window
powershell -ExecutionPolicy Bypass -File .\scripts\start.ps1 admin     # restart elevated = MFT turbo engine (UAC prompt)
powershell -ExecutionPolicy Bypass -File .\scripts\start.ps1 status | stop | restart | url | logs
```

Deep links: `http://127.0.0.1:8796/#view=explore&path=C%3A%5CUsers` · views: `cleanup explore files types bloat dupes recycle apps`.

### Read-only CLI for agents (JSON on stdout, no server needed)

```powershell
.\scripts\start.ps1 scan C:\Users\me --top 25   # folder size, biggest children, largest files, types, ages, dev bloat
.\scripts\start.ps1 audit                       # 34 Windows space hogs + installed programs + Downloads installers
.\scripts\start.ps1 dupes C:\Users\me\Pictures  # duplicate groups (size -> 64 KB hash -> full SHA-256)
```
Run the terminal as administrator for `scan` to use the MFT engine (whole drive in ~2–10 s).

## Recommended workflow

1. `doctor`, then `start` (or `admin` for speed). On launch the app audits known space hogs in the background (~5–25 s; instant when the drive is MFT-indexed).
2. **Clean up** view, Safe first: User/Windows Temp, crash dumps, Windows Update download cache, Delivery Optimization, shader/browser caches, npm/pip/uv/yarn/NuGet/Gradle/Cargo caches. Each row has a **Clean** button that previews and then runs that item's official cleanup (`pip cache purge`, `uv cache clean`, `npm cache clean --force`, `docker builder prune -af`, DISM, `powercfg /hibernate off`...) or empties the cache folder when the tool is not installed, then reports bytes freed and command output. **Clean N safe items** runs every Safe, no-admin, no-confirm item in one go. Review/Careful actions require typing `CLEAN`; admin-only ones need *Relaunch as admin*.
3. **Review**: Downloads installers table, Windows.old (remove via Settings > Storage), hiberfil.sys (`powercfg /hibernate off`), Docker/WSL virtual disks (prune inside, then compact; `wsl --manage <distro> --set-sparse true`), OneDrive local copies (Free up space), `~/.cache` models, Steam games.
4. **Explore / Largest files / Dev bloat / Duplicates** for anything user-specific. Dev bloat offers "select untouched for 90+ days".
5. **Recycle Bin** view: items recycled through the app still use space until the bin is emptied there (typed `EMPTY`).

## Safety rules for the agent (do not weaken)

- Default to **Move to Recycle Bin** (restorable). Permanent delete only when the user explicitly asks; it requires typing `DELETE`.
- **Never delete without the user confirming the exact paths.** Scans, audits, listings and the CLI are read-only and always safe.
- **Clean buttons delete cache contents permanently** (that is how the space is freed). Run one only after the user agrees to that specific item; never use "Clean all" on the user's behalf without asking. Cleanup commands are a fixed server-side catalogue (`src/Cleaners.cs`); the API accepts only item ids, never command text.
- Protected paths are refused server-side: drive roots, `C:\Windows` (except Temp, SoftwareDistribution\Download, Minidump, Logs, LiveKernelReports, MEMORY.DMP), Program Files roots, WindowsApps, ProgramData, `C:\Users`, the profile root and its Desktop/Documents/Downloads/Pictures/Videos/Music/AppData/OneDrive roots, `.ssh`, `$Recycle.Bin`, System Volume Information, pagefile/hiberfil/swapfile. Do not try to bypass them.
- **WinSxS, Windows Installer cache, pagefile: never delete by hand.** Use DISM / Disk Cleanup / Settings.
- Program files are "careful": uninstall from the **Apps** view (runs the program's registered uninstaller) instead of deleting folders.
- **Docker**: never delete the `wsl` vhdx directly; prune with Docker commands.
- The duplicate finder skips cloud-only OneDrive placeholders so hashing never triggers downloads.

## Reference

Architecture, scan engines, HTTP API and troubleshooting: [references/how-it-works.md](./references/how-it-works.md).
