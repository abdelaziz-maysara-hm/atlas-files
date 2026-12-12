using AtlasFiles.Core.Archives;
using AtlasFiles.Core.Checksums;
using AtlasFiles.Core.Compare;
using AtlasFiles.Core.ContentSearch;
using AtlasFiles.Core.Copy;
using AtlasFiles.Core.DiskUsage;
using AtlasFiles.Core.Duplicates;
using AtlasFiles.Core.EmptyFolders;
using AtlasFiles.Core.Locks;
using AtlasFiles.Core.Magic;
using AtlasFiles.Core.Rename;
using AtlasFiles.Core.Search;
using AtlasFiles.Core.SplitJoin;
using AtlasFiles.Core.Sync;

namespace AtlasFiles.Core.SelfTest;

public static class ProductSelfTest
{
    public static int Run(TextWriter output)
    {
        var checks = new (string Name, Action Run)[]
        {
            ("version", CheckVersion),
            ("zip-and-zip-slip", CheckZip),
            ("disk-usage", CheckDisk),
            ("name-search", CheckNames),
            ("content-search", CheckContent),
            ("rename-undo", CheckRename),
            ("duplicates", CheckDuplicates),
            ("split-join", CheckSplit),
            ("checksums", CheckChecksums),
            ("sync", CheckSync),
            ("empty-folders", CheckEmpty),
            ("lock-inspector", CheckLocks),
            ("verified-copy", CheckCopy),
            ("file-type", CheckTypes),
            ("folder-compare", CheckCompare),
        };

        output.WriteLine(AppInfo.VersionLine + " self-test");
        var failed = 0;
        foreach (var check in checks)
        {
            try
            {
                check.Run();
                output.WriteLine("[pass] " + check.Name);
            }
            catch (Exception ex)
            {
                failed++;
                output.WriteLine("[fail] " + check.Name + " — " + ex.Message);
            }
        }

        output.WriteLine(failed == 0 ? "SELF-TEST PASSED" : "SELF-TEST FAILED");
        return failed == 0 ? 0 : 1;
    }

    private static void CheckVersion()
    {
        if (AppInfo.Version != "1.0.0")
        {
            throw new InvalidOperationException("Expected 1.0.0.");
        }
    }

    private static void CheckZip()
    {
        var root = Temp();
        try
        {
            var source = Path.Combine(root, "src");
            Directory.CreateDirectory(Path.Combine(source, "nested"));
            File.WriteAllText(Path.Combine(source, "nested", "note.txt"), "atlas");
            var zip = Path.Combine(root, "pack.zip");
            var created = ArchiveEngine.Create(source, zip, ArchiveCreateFormat.Zip);
            if (created.FileCount != 1)
            {
                throw new InvalidOperationException("Zip did not contain the file.");
            }

            var listing = ArchiveEngine.List(zip);
            if (listing.Entries.All(entry => entry.Path != "nested/note.txt"))
            {
                throw new InvalidOperationException("Archive listing missed nested/note.txt.");
            }

            var dest = Path.Combine(root, "out");
            ArchiveEngine.Extract(zip, dest);
            if (File.ReadAllText(Path.Combine(dest, "nested", "note.txt")) != "atlas")
            {
                throw new InvalidOperationException("Extracted text did not match.");
            }

            ZipSlipGuard.Resolve(dest, "safe/file.txt");
            try
            {
                ZipSlipGuard.Resolve(dest, "../escape.txt");
                throw new InvalidOperationException("Zip Slip was not blocked.");
            }
            catch (ZipSlipException)
            {
                // expected
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckDisk()
    {
        var root = Temp();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "big.bin"), new byte[4096]);
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            File.WriteAllBytes(Path.Combine(root, "sub", "small.bin"), new byte[100]);
            var report = DiskUsageEngine.Analyze(root);
            if (report.Root.FileCount != 2 || report.Root.SizeBytes != 4196 || report.LargestFiles[0].SizeBytes != 4096)
            {
                throw new InvalidOperationException("Disk usage totals were wrong.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckNames()
    {
        var root = Temp();
        try
        {
            File.WriteAllText(Path.Combine(root, "Alpha.txt"), "a");
            var result = new FileNameSearchEngine(new RejectingUsn()).Search(new FileNameSearchRequest { Root = root, Pattern = "*.txt" });
            if (result.Backend != SearchBackend.ParallelDirectory || result.Hits.Count != 1 || !result.ModeDetail.Contains("directory", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Name search did not use the directory fallback.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckContent()
    {
        var root = Temp();
        try
        {
            File.WriteAllText(Path.Combine(root, "notes.txt"), "alpha\nbeta token\n");
            File.WriteAllBytes(Path.Combine(root, "bin.dat"), [0, 1, 2, 3]);
            var result = ContentSearchEngine.Search(new ContentSearchRequest { Root = root, Query = "token", Extensions = "txt" });
            if (result.Hits.Count != 1 || result.Hits[0].LineNumber != 2 || result.BinarySkipped != 0)
            {
                throw new InvalidOperationException("Content search missed the line.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckRename()
    {
        var root = Temp();
        try
        {
            var left = Path.Combine(root, "left.txt");
            var right = Path.Combine(root, "right.txt");
            File.WriteAllText(left, "L");
            File.WriteAllText(right, "R");
            var plan = BatchRenameEngine.Preview([left, right], new RenameOptions { Template = "item_{n}{ext}", NumberPadding = 2 });
            if (plan.HasBlockingIssues || plan.ChangeCount != 2)
            {
                throw new InvalidOperationException("Rename preview was not ready.");
            }

            var journal = Path.Combine(root, "journal.json");
            BatchRenameEngine.Apply(plan, journal);
            BatchRenameEngine.Undo(journal);
            if (!File.Exists(left) || !File.Exists(right))
            {
                throw new InvalidOperationException("Undo did not restore both names.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckDuplicates()
    {
        var root = Temp();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "a.bin"), [1, 2, 3, 4]);
            File.WriteAllBytes(Path.Combine(root, "b.bin"), [1, 2, 3, 4]);
            File.WriteAllBytes(Path.Combine(root, "c.bin"), [9, 9, 9, 9]);
            var report = DuplicateFinder.Find(new DuplicateRequest { Root = root, Keep = KeepPolicy.ShortestPath });
            if (report.Groups.Count != 1 || report.Groups[0].Files.Count(file => file.SuggestedDelete) != 1)
            {
                throw new InvalidOperationException("Duplicate grouping failed.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckSplit()
    {
        var root = Temp();
        try
        {
            var source = Path.Combine(root, "data.bin");
            var payload = Enumerable.Range(0, 5000).Select(value => (byte)value).ToArray();
            File.WriteAllBytes(source, payload);
            var split = SplitJoinEngine.Split(source, Path.Combine(root, "parts"), 1000);
            var joined = SplitJoinEngine.Join(split.ManifestPath, Path.Combine(root, "joined.bin"));
            if (!Sha256Hash.OfFile(source, CancellationToken.None).Equals(joined.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Split/join hash mismatch.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckChecksums()
    {
        var root = Temp();
        try
        {
            File.WriteAllText(Path.Combine(root, "a.txt"), "one");
            FolderChecksumEngine.Generate(root);
            File.WriteAllText(Path.Combine(root, "a.txt"), "two");
            File.WriteAllText(Path.Combine(root, "extra.txt"), "x");
            var verify = FolderChecksumEngine.Verify(root);
            if (verify.Modified != 1 || verify.Extra != 1)
            {
                throw new InvalidOperationException("Checksum verify missed a change.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckSync()
    {
        var root = Temp();
        try
        {
            var source = Path.Combine(root, "src");
            var dest = Path.Combine(root, "dst");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(dest);
            File.WriteAllText(Path.Combine(source, "keep.txt"), "new");
            File.WriteAllText(Path.Combine(dest, "old.txt"), "gone");
            var plan = FolderSyncEngine.Plan(new SyncRequest { Source = source, Destination = dest, Mode = SyncMode.Mirror });
            if (plan.CopyCount != 1 || plan.DeleteCount != 1)
            {
                throw new InvalidOperationException("Sync dry-run was wrong.");
            }

            var before = File.ReadAllText(Path.Combine(dest, "old.txt"));
            if (before != "gone")
            {
                throw new InvalidOperationException("Dry-run changed the destination.");
            }

            FolderSyncEngine.Execute(plan, verifyHash: true);
            if (!File.Exists(Path.Combine(dest, "keep.txt")) || File.Exists(Path.Combine(dest, "old.txt")))
            {
                throw new InvalidOperationException("Sync execute did not mirror.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckEmpty()
    {
        var root = Temp();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "empty", "child"));
            Directory.CreateDirectory(Path.Combine(root, "full"));
            File.WriteAllText(Path.Combine(root, "full", "a.txt"), "x");
            var found = EmptyFolderFinder.Find(root);
            if (!found.Any(path => path.EndsWith("child", StringComparison.OrdinalIgnoreCase)) || found.Any(path => path.EndsWith("full", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Empty folder scan was wrong.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckLocks()
    {
        var root = Temp();
        try
        {
            var file = Path.Combine(root, "locked.txt");
            File.WriteAllText(file, "busy");
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            var inspection = LockInspector.Inspect(file);
            if (OperatingSystem.IsWindows())
            {
                if (!inspection.Message.Contains("stopped", StringComparison.OrdinalIgnoreCase) && !inspection.Supported)
                {
                    throw new InvalidOperationException(inspection.Message);
                }
            }
            else if (inspection.Supported)
            {
                throw new InvalidOperationException("Lock inspection should be unavailable off Windows.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckCopy()
    {
        var root = Temp();
        try
        {
            var source = Path.Combine(root, "src");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "a.txt"), "copy-me");
            var result = VerifiedCopyEngine.Copy(source, Path.Combine(root, "dst"));
            if (result.Mismatches.Count != 0 || File.ReadAllText(Path.Combine(result.Destination, "a.txt")) != "copy-me")
            {
                throw new InvalidOperationException("Verified copy failed.");
            }

            var mismatch = VerifiedCopyEngine.CheckDestination("00", Path.Combine(source, "a.txt"), "a.txt", CancellationToken.None);
            if (mismatch is null)
            {
                throw new InvalidOperationException("Hash mismatch was not flagged.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckTypes()
    {
        if (FileTypeIdentifier.SignatureCount < 60)
        {
            throw new InvalidOperationException("Signature table is smaller than 60.");
        }

        var root = Temp();
        try
        {
            var png = Path.Combine(root, "photo.jpg");
            File.WriteAllBytes(png, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0]);
            var identified = FileTypeIdentifier.Identify(png);
            if (identified.Format != "PNG" || identified.ExtensionMatches)
            {
                throw new InvalidOperationException("PNG stored as .jpg was not flagged.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static void CheckCompare()
    {
        var root = Temp();
        try
        {
            var left = Path.Combine(root, "L");
            var right = Path.Combine(root, "R");
            Directory.CreateDirectory(left);
            Directory.CreateDirectory(right);
            File.WriteAllText(Path.Combine(left, "only.txt"), "L");
            File.WriteAllText(Path.Combine(left, "same.txt"), "same");
            File.WriteAllText(Path.Combine(right, "same.txt"), "same");
            File.WriteAllText(Path.Combine(right, "other.txt"), "R");
            var report = FolderCompareEngine.Compare(left, right, useHash: true);
            if (report.OnlyLeft != 1 || report.OnlyRight != 1 || report.Identical != 1)
            {
                throw new InvalidOperationException("Folder compare counts were wrong.");
            }

            if (!FolderCompareEngine.ToCsv(report).Contains("only.txt", StringComparison.Ordinal)
                || !FolderCompareEngine.ToMarkdown(report).Contains("Identical", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Compare export was empty.");
            }
        }
        finally
        {
            Delete(root);
        }
    }

    private static string Temp() => Directory.CreateTempSubdirectory("atlas-files-selftest-").FullName;

    private static void Delete(string path)
    {
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
            // Self-test still reports the original failure.
        }
    }

    private sealed class RejectingUsn : IUsnCatalog
    {
        public bool TryEnumerate(string root, CancellationToken cancellationToken, out IReadOnlyList<UsnEntry> entries, out string? failure)
        {
            entries = [];
            failure = "USN journal was not used.";
            return false;
        }
    }
}
