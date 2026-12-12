# Atlas Files

Free, lightweight Windows desktop toolkit for the file jobs people actually search for. Version 1.0 is a .NET 10 WPF app from [netsecatlas.com](https://netsecatlas.com): fourteen tools, no ads, no accounts, and no bundled binaries in git.

Catalog items 23–36 of the NetSec Atlas Top 100. Batch 3.

## Tools

| # | Tool | What it does |
| --- | --- | --- |
| 23 | Archive Manager | Create ZIP, TAR, GZIP, and BZIP2. A folder becomes `.tar.gz` or `.tar.bz2`. Browse, then extract. 7Z and RAR extract only, through SharpCompress. Zip Slip paths are rejected before any file is written. |
| 24 | Disk Usage Analyzer | Parallel directory walk with folder sizes, share bars, file counts, the largest files, drill-down, and Show in Explorer. Junctions are skipped. |
| 25 | Instant File Name Search | Wildcard or regex on the file name or the full path. Elevated NTFS uses the USN journal (`FSCTL_ENUM_USN_DATA`). Otherwise the status line says why and the scan uses a parallel directory walk. |
| 26 | Search Inside Files | Multi-threaded text and regex search, extension filter, line numbers, highlighted snippets, NUL/binary skipping, and a max file size (default 32 MB). |
| 27 | Batch Rename | Find/replace, regex, prefix, suffix, numbering, case, and date tokens. A preview table is shown first. Collisions and invalid names block Apply. Undo restores the last batch, including swaps. |
| 28 | Duplicate Files Finder | Group by size, then header/tail SHA-256, then full SHA-256. Keep oldest, newest, or shortest path. Recycle Bin or permanent delete applies only to ticked rows, after a confirmation. |
| 29 | Split & Join Files | Fixed-size parts (25 MB, 100 MB, or custom) plus `name.atlas-split.json` with part order and SHA-256. Join checks every part and the final file, and deletes a failed join. |
| 30 | Folder Checksum Manifest | Write and verify `SHA256SUMS.txt`. Rows are OK, Modified, Missing, or Extra. |
| 31 | Folder Sync (One-Shot) | Mirror, Update-Newer, or Copy-Missing. Dry-run table first. Mirror can delete destination-only files. Optional SHA-256 after each copy. |
| 32 | Empty Folders Finder | Nested empty trees, checkboxes, delete only what is checked. |
| 33 | Who Has This File Open | Restart Manager (`RmStartSession`, `RmRegisterResources`, `RmGetList`) names locking processes and PIDs. It does not call `RmShutdown` and does not kill anything. |
| 34 | Verified Copy | Copy a file or folder with speed and progress, then compare source and destination SHA-256. Mismatches stay on disk and are listed. |
| 35 | File Type From Contents | Signatures for 60+ formats (PNG, JPEG, WebP, GIF, PDF, ZIP, 7Z, RAR, GZ, MP4, MKV, MP3, FLAC, WAV, PE/EXE, ELF, SQLite, DOCX/XLSX/PPTX, and more). Extension mismatches are flagged. |
| 36 | Compare Two Folders | Only in left, only in right, different, and identical, by size and optional SHA-256. Export CSV or Markdown. |

Every tool has drag-and-drop where a path is the input, a progress percent, cancel, a status line, and **Open output folder**. Choosing a tool does not reset the sidebar scroll position.

The manifest requests `asInvoker`. Run as administrator only when you want the USN journal; a normal launch still searches by walking directories and says which mode is active.

## Build and test

Requires the .NET 10 SDK.

```bash
dotnet restore AtlasFiles.slnx
dotnet build AtlasFiles.slnx -c Release
dotnet test AtlasFiles.slnx -c Release
```

The core library and the tests target `net10.0`. The WPF app targets `net10.0-windows` and sets `EnableWindowsTargeting`, so the solution also builds on Linux. The UI itself runs on Windows.

Publish a single-file Windows x64 app:

```bash
dotnet publish src/AtlasFiles.App/AtlasFiles.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Headless checks, used by Windows CI before anyone launches the GUI:

```text
AtlasFiles.exe --version
AtlasFiles.exe --self-test
```

`--self-test` exits 0 after exercising all fourteen engines on a temporary folder (create/extract, Zip Slip, disk usage, both searches, rename/undo, duplicates, split/join, checksums, sync, empty folders, lock inspection, verified copy, signatures, and folder compare). It does not open a window. A normal launch hides the console window.

GitHub Actions (`.github/workflows/build-windows.yml`) runs on `windows-latest` for push, pull request, and `workflow_dispatch`. It restores, builds, tests, publishes `AtlasFiles.exe`, runs `--version` and `--self-test` (exit codes checked in PowerShell), and uploads the artifact `AtlasFiles-win-x64`.

## Layout

- `src/AtlasFiles.Core` — engines for all fourteen tools, Zip Slip checks, USN path building, signatures, and the self-test. No WPF.
- `src/AtlasFiles.App` — .NET 10 WPF UI (`net10.0-windows`).
- `tests/AtlasFiles.Tests` — xUnit coverage on real temporary files for every engine.

## Theme

Fluent-inspired dark theme by default, with a light mode toggle. The choice is stored in `%LocalAppData%\AtlasFiles\settings.json`. The last rename journal is `%LocalAppData%\AtlasFiles\last-rename.json`.

## License

The application is MIT. Third-party terms are in `THIRD-PARTY-LICENSES.md`. There is no GPL or AGPL dependency, and no 7-Zip binary.
