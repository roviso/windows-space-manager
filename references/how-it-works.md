# Windows Space Manager: architecture & reference

## Layout

```text
windows-space-manager/
├── SKILL.md                 agent instructions + safety rules
├── README.md                install, usage, build, release
├── scripts/start.ps1        start|admin|stop|restart|status|url|doctor|logs|install|uninstall|build|package|download|scan|audit|dupes
├── scripts/test.ps1         scanner self-test (also run by CI)
├── installer/SpaceManager.iss   Inno Setup installer (per-user, Start Menu, uninstaller)
├── .github/workflows/build.yml  CI: build + test + package; GitHub Release on v* tags
├── bin/SpaceManager.exe     local build or downloaded portable exe (git-ignored)
├── dist/                    `package` output: portable exe + Setup (git-ignored)
├── src/
│   ├── icon.ico             app icon (exe, Start Menu, installer)
│   ├── Scanner.cs           MFT engine, parallel walk engine, job runner
│   ├── Index.cs             flat in-memory tree, totals, insights
│   ├── Audit.cs             34 culprits, installed programs, Downloads installers, Recycle Bin
│   ├── Dupes.cs             size -> 64 KB head hash -> full SHA-256
│   ├── Safety.cs            risk levels and protected paths
│   ├── Native.cs            Win32/NT P/Invoke
│   ├── Program.cs           Kestrel server, HTTP API, CLI
│   └── wwwroot/             dashboard (embedded into the exe)
└── references/how-it-works.md
```

State lives in `%LOCALAPPDATA%\WinSpaceManager\`: `audit.json` (last audit) and `audit.jsonl` (append-only log of every job, recycle, delete, restore and uninstall).

## Scan engines

**MFT turbo (administrator, local NTFS).** Opens `\\.\C:`, asks NTFS for the MFT location (`FSCTL_GET_NTFS_VOLUME_DATA`), decodes `$MFT`'s own runlist from record 0, then splits the MFT into 4 MB chunks. Every core reads its own chunk with positional I/O (`RandomAccess.Read`, many reads in flight on NVMe) and parses the 1 KB `FILE` records in place: fix-up arrays, `$STANDARD_INFORMATION` (mtime, cloud attributes), `$FILE_NAME` (Win32 name over the 8.3 alias, parent reference), and the unnamed `$DATA` (real and allocated size; compressed/sparse size for compressed and cloud files). Attributes in extension records are merged into their base record. No directory is ever opened and there are no per-file system calls. Hard links count once, because a file is one MFT record.
Measured on a 1 TB NVMe system drive with 3.67M files: **3.5 s for the whole volume**, accounting for 99.1% of used space. The rest is shadow copies and NTFS metadata streams.

**Parallel walk (no admin, any file system).** `NtQueryDirectoryFile` with `FileIdFullDirectoryInformation` returns hundreds of entries per call, including size, allocation size, times, attributes, FileId and reparse tag, so files are never stat'ed one by one. Directories go on a shared LIFO stack served by 2× core-count threads. Symlinks and junctions are not followed, and cloud placeholders are counted but not followed. Hard links are deduplicated by FileId (WinSxS, pnpm stores). FAT/exFAT and network shares fall back to `FileFullDirectoryInformation`.
Measured: 2.98M files in about 7 s warm, about 12 s cold-ish.

Both engines produce the same flat index: parallel arrays of parent, name, allocated size, logical size, mtime and flags. Children are a CSR list, and totals come from one bottom-up pass in BFS order. After one scan, every folder, treemap, insight and duplicate search is answered from memory. Deleting through the app subtracts the subtree from its ancestors (O(depth)) instead of rescanning.

Sizes are **size on disk**, in binary units (1 GB = 1024 MB) to match Explorer.

## One-click cleanups

`src/Cleaners.cs` maps each Clean up item id to its action. The browser sends only the id, so the dashboard can never run arbitrary commands or delete arbitrary paths. Each step is one of:
- **run** a built-in Windows command, or a developer tool if it is on PATH (`pip`, `uv`, `npm`, `yarn`, `pnpm`, `dotnet`, `docker`), through `cmd.exe` so `.cmd` shims resolve. Output is captured, there is a 45-minute timeout, and Cancel kills the process tree.
- **empty** a folder's contents permanently, skipping locked files, protected paths and the targets of junctions. This is also the fallback when a tool is not installed (e.g. no `pip`: empty `%LOCALAPPDATA%\pip\Cache`).
- **open** a settings page or app (Windows.old, page file, Steam).

Sizes are re-measured from disk before and after. The in-memory index is then corrected without a rescan: deleted children are dropped and folder totals fixed. Admin-only steps are refused unless elevated. Review/Careful actions (DISM, hibernation, Docker prune, OneDrive free-up) require typing `CLEAN`.

## HTTP API (127.0.0.1:8796)

Every POST needs the `X-SM-Token` header (from `GET /api/config`, new on each launch). Requests with any Host other than `127.0.0.1` or `localhost` are rejected.

| Method | Path | Purpose |
|---|---|---|
| GET | `/api/config` | token, admin flag, home, quick paths |
| GET | `/api/drives` | drives, free/total, MFT-capable, index metadata |
| POST | `/api/scan` `{path}` | index (MFT for the whole drive when admin, else walk the folder); returns a job |
| GET | `/api/list?path=` | children with sizes, file counts, mtime, risk (shallow listing if not indexed) |
| GET | `/api/tree?path=` | 2-level tree for the treemap |
| GET | `/api/insights?path=` | top 500 files ≥ 50 MB, types, age buckets, dev bloat |
| POST/GET | `/api/dupes` `{path}` | duplicate search job / last result |
| GET / POST | `/api/audit`, `/api/audit/run` | culprits (each with its `action`: steps, admin, confirm word) + apps + installers |
| POST | `/api/clean` `{id, confirm}` or `{ids}` | run catalogue cleanups as a job; result = bytes freed per item + each step's output. `{ids}` accepts only items needing no confirm word |
| GET | `/api/recycle` | `$Recycle.Bin\<SID>\$I*` items for the current user |
| POST | `/api/recycle/restore` `{id}` · `/purge` `{id, confirm:"DELETE"}` · `/empty` `{confirm:"EMPTY"}` | |
| POST | `/api/precheck` `{paths, permanent}` | risk per path + required confirm word |
| POST | `/api/delete` `{paths, permanent, confirm}` | job; recycle via `SHFileOperation` (`FOF_ALLOWUNDO`, `FOF_WANTNUKEWARNING`) |
| POST | `/api/uninstall` `{key}` | runs the program's registered UninstallString |
| POST | `/api/reveal` `{path}`, `/api/open-settings` `{page}` | Explorer / Settings |
| POST | `/api/elevate` | relaunch elevated (UAC) on the same port |
| GET/POST | `/api/jobs`, `/api/job?id=`, `/api/job/cancel` | background jobs |

Environment: `SM_PORT` (default 8796), `SM_NO_OPEN=1` (do not open a window), `SM_BROWSER=default` (use the default browser instead of an Edge `--app` window).

## Troubleshooting

- **"Parallel walk engine" shown**: the app is not elevated. Use *Relaunch as admin* or `start.ps1 admin`.
- **`stop` fails**: an elevated instance can only be stopped from an elevated terminal, or from Task Manager.
- **Free space did not grow after recycling**: recycled items keep their space until the Recycle Bin is emptied (Recycle Bin view).
- **`package` fails with NU1101**: the self-contained publish downloads runtime packs from nuget.org; check your internet or proxy. The default `build` needs only the installed .NET 9 SDK.
- **SmartScreen warns on the downloaded exe**: release builds are not code-signed yet. Choose *More info > Run anyway*, or build from source.
- **Sizes smaller than Explorer's "Size"**: the app shows size *on disk*. Compressed folders and cloud-only OneDrive files use far less than their logical size, and the hero line shows both.
