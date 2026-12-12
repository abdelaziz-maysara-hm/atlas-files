# Changelog

## 1.0.0

First release of Atlas Files, Batch 3 of the NetSec Atlas Top 100 (catalog items 23–36).

- Archive Manager for ZIP, TAR, GZIP, and BZIP2, plus read-only extract of 7Z and RAR through SharpCompress, with Zip Slip checks before any file is written.
- Disk Usage Analyzer with a parallel folder walk, share bars, file counts, largest files, and drill-down.
- Instant File Name Search via the NTFS USN journal when elevated, with an automatic parallel directory fallback and a visible mode line.
- Search Inside Files: multi-threaded text and regex search, line numbers, highlighted snippets, binary skipping, and a size cap.
- Batch Rename with a live preview, collision blocking, and undo of the last batch.
- Duplicate Finder: size, partial hash, then full SHA-256, with keep-oldest / keep-newest / keep-shortest-path and confirmed delete or Recycle Bin.
- Split & Join with an `.atlas-split.json` manifest and SHA-256 checks on every part and the joined file.
- Folder checksum manifests (`SHA256SUMS.txt`) with OK / Modified / Missing / Extra.
- One-shot folder sync: Mirror, Update-Newer, and Copy-Missing, dry-run first, optional post-copy SHA-256.
- Empty folder scan and checked-only delete.
- Lock Inspector using Restart Manager. It lists processes and PIDs and does not stop them.
- Verified copy with speed, progress, and source/destination SHA-256.
- File type identification from signatures (60+ formats) with extension mismatch flags.
- Side-by-side folder compare with CSV and Markdown export.
- Dark theme by default, light mode toggle, and a sidebar whose scroll position stays put when a tool is selected.
