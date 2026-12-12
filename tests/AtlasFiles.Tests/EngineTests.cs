using System.IO.Compression;
using System.Text;
using AtlasFiles.Core;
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
using AtlasFiles.Core.SelfTest;
using AtlasFiles.Core.SplitJoin;
using AtlasFiles.Core.Sync;
using SharpCompress.Common;
using SharpCompress.Writers;
using Xunit;

namespace AtlasFiles.Tests;

public sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = Directory.CreateTempSubdirectory("atlas-files-tests-").FullName;
    }

    public string Path { get; }

    public string Dir(string relative)
    {
        var full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(full);
        return full;
    }

    public string Write(string relative, string content)
    {
        var full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public string Bytes(string relative, byte[] data)
    {
        var full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, data);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch (IOException)
        {
            // The assertion that failed is more useful than a cleanup error.
        }
    }
}

public class ArchiveTests
{
    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("foo/../../escape.txt")]
    [InlineData(@"..\escape.txt")]
    [InlineData("/etc/passwd")]
    [InlineData(@"C:\Windows\evil.txt")]
    [InlineData("safe/../../../../etc/passwd")]
    [InlineData("file.txt:stream")]
    public void ZipSlipGuard_blocks_escapes(string entry)
    {
        using var temp = new TempFolder();
        Assert.Throws<ZipSlipException>(() => ZipSlipGuard.Resolve(temp.Path, entry));
    }

    [Fact]
    public void ZipSlipGuard_allows_paths_that_stay_inside()
    {
        using var temp = new TempFolder();
        var resolved = ZipSlipGuard.Resolve(temp.Path, "foo/../inside.txt");
        Assert.Equal(System.IO.Path.Combine(temp.Path, "inside.txt"), resolved);
    }

    [Fact]
    public void Create_and_extract_zip_tar_gzip_and_bzip2()
    {
        using var temp = new TempFolder();
        var source = temp.Dir("src");
        temp.Write("src/nested/note.txt", "atlas-note");
        temp.Write("src/root.txt", "root");

        RoundTrip(temp, source, ArchiveCreateFormat.Zip, "pack.zip", "nested/note.txt");
        RoundTrip(temp, source, ArchiveCreateFormat.Tar, "pack.tar", "nested/note.txt");
        RoundTrip(temp, source, ArchiveCreateFormat.GZip, "pack.tar.gz", "nested/note.txt");
        RoundTrip(temp, source, ArchiveCreateFormat.BZip2, "pack.tar.bz2", "nested/note.txt");

        var single = temp.Write("plain.txt", "gzip-me");
        var gz = System.IO.Path.Combine(temp.Path, "plain.txt.gz");
        var created = ArchiveEngine.Create(single, gz, ArchiveCreateFormat.GZip);
        Assert.Equal(1, created.FileCount);
        var gzOut = temp.Dir("gz-out");
        ArchiveEngine.Extract(gz, gzOut);
        Assert.Equal("gzip-me", File.ReadAllText(System.IO.Path.Combine(gzOut, "plain.txt")));

        var bz = System.IO.Path.Combine(temp.Path, "plain.txt.bz2");
        ArchiveEngine.Create(single, bz, ArchiveCreateFormat.BZip2);
        var listing = ArchiveEngine.List(bz);
        Assert.Contains(listing.Entries, entry => entry.Path == "plain.txt");
        var bzOut = temp.Dir("bz-out");
        ArchiveEngine.Extract(bz, bzOut);
        Assert.Equal("gzip-me", File.ReadAllText(System.IO.Path.Combine(bzOut, "plain.txt")));
    }

    [Fact]
    public void Extract_blocks_zip_slip_before_writing()
    {
        using var temp = new TempFolder();
        var zip = System.IO.Path.Combine(temp.Path, "slip.zip");
        using (var stream = File.Create(zip))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            Add(archive, "../evil.txt", "pwned");
            Add(archive, "ok/../../also.txt", "nope");
            Add(archive, "safe/hi.txt", "yes");
        }

        var dest = temp.Dir("dest");
        Assert.Throws<ZipSlipException>(() => ArchiveEngine.Extract(zip, dest));
        Assert.False(File.Exists(System.IO.Path.Combine(temp.Path, "evil.txt")));
        Assert.False(File.Exists(System.IO.Path.Combine(dest, "safe", "hi.txt")));
        Assert.False(File.Exists(System.IO.Path.Combine(dest, "also.txt")));
    }

    [Fact]
    public void Extracts_7z_read_only_and_cannot_create_rar()
    {
        using var temp = new TempFolder();
        var payload = temp.Write("hello.txt", "seven");
        var seven = System.IO.Path.Combine(temp.Path, "pack.7z");
        using (var stream = File.Create(seven))
        using (var writer = WriterFactory.OpenWriter(stream, ArchiveType.SevenZip, new WriterOptions(CompressionType.LZMA)))
        {
            writer.Write("hello.txt", payload);
        }

        var listing = ArchiveEngine.List(seven);
        Assert.Contains(listing.Entries, entry => entry.Path == "hello.txt");
        var dest = temp.Dir("seven-out");
        var extracted = ArchiveEngine.Extract(seven, dest);
        Assert.Equal("seven", File.ReadAllText(System.IO.Path.Combine(dest, "hello.txt")));
        Assert.True(extracted.FileCount >= 1);
        Assert.DoesNotContain(Enum.GetNames<ArchiveCreateFormat>(), name => name is "Rar" or "SevenZip");
    }

    private static void RoundTrip(TempFolder temp, string source, ArchiveCreateFormat format, string fileName, string entry)
    {
        var archive = System.IO.Path.Combine(temp.Path, fileName);
        var created = ArchiveEngine.Create(source, archive, format);
        Assert.Equal(2, created.FileCount);
        var listing = ArchiveEngine.List(archive);
        Assert.Contains(listing.Entries, item => item.Path.Replace('\\', '/') == entry);
        var dest = temp.Dir("out-" + format);
        ArchiveEngine.Extract(archive, dest);
        Assert.Equal("atlas-note", File.ReadAllText(System.IO.Path.Combine(dest, "nested", "note.txt")));
    }

    private static void Add(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(text);
    }
}

public class DiskAndSearchTests
{
    [Fact]
    public void Disk_usage_reports_sizes_percents_and_largest_files()
    {
        using var temp = new TempFolder();
        temp.Bytes("big.bin", new byte[4000]);
        temp.Dir("sub");
        temp.Bytes("sub/small.bin", new byte[1000]);
        var report = DiskUsageEngine.Analyze(temp.Path);
        Assert.Equal(2, report.Root.FileCount);
        Assert.Equal(5000, report.Root.SizeBytes);
        Assert.Equal(4000, report.LargestFiles[0].SizeBytes);
        var folder = report.Root.Children.Single(child => !child.IsFile);
        Assert.Equal(1000, folder.SizeBytes);
        Assert.Equal(1, folder.FileCount);
        Assert.True(folder.Percent > 0);
        Assert.Equal(100, report.Root.Percent);
    }

    [Fact]
    public void File_name_search_supports_wildcard_regex_and_shows_directory_mode()
    {
        using var temp = new TempFolder();
        temp.Write("Alpha.txt", "a");
        temp.Write("nested/Beta.log", "b");
        var engine = new FileNameSearchEngine(new RejectingUsn());
        var wildcard = engine.Search(new FileNameSearchRequest { Root = temp.Path, Pattern = "*.txt" });
        Assert.Equal(SearchBackend.ParallelDirectory, wildcard.Backend);
        Assert.Contains("directory", wildcard.ModeDetail, StringComparison.OrdinalIgnoreCase);
        Assert.Single(wildcard.Hits);
        Assert.Equal("Alpha.txt", wildcard.Hits[0].Name);

        var regex = engine.Search(new FileNameSearchRequest { Root = temp.Path, Pattern = @"^B.*\.log$", UseRegex = true });
        Assert.Equal("Beta.log", Assert.Single(regex.Hits).Name);
    }

    [Fact]
    public void Usn_path_builder_and_backend_chooser()
    {
        var entries = UsnPathBuilder.Build(
        [
            new UsnRecord(5, 5, ".", true),
            new UsnRecord(10, 5, "Windows", true),
            new UsnRecord(11, 10, "note.txt", false),
        ], @"C:\");
        Assert.Contains(entries, entry => entry.FullPath.Replace('\\', '/').EndsWith("Windows/note.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(SearchBackend.NtfsUsnJournal, SearchBackendChooser.Decide(true, true, "NTFS", true));
        Assert.Equal(SearchBackend.ParallelDirectory, SearchBackendChooser.Decide(true, false, "NTFS", true));
        Assert.Equal(SearchBackend.ParallelDirectory, SearchBackendChooser.Decide(true, true, "FAT32", true));
        Assert.Equal(SearchBackend.ParallelDirectory, SearchBackendChooser.Decide(false, true, "NTFS", true));
        Assert.Contains("administrator", SearchBackendChooser.Describe(SearchBackend.ParallelDirectory, "Run as administrator for the journal."), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Injected_usn_catalog_is_reported_as_journal_mode()
    {
        using var temp = new TempFolder();
        var file = temp.Write("from-usn.txt", "x");
        var engine = new FileNameSearchEngine(new StaticUsn([new UsnEntry(file, false)]));
        if (OperatingSystem.IsWindows() && WindowsElevation.IsElevated() && string.Equals(VolumeInfo.TryFileSystem(temp.Path), "NTFS", StringComparison.OrdinalIgnoreCase))
        {
            var result = engine.Search(new FileNameSearchRequest { Root = temp.Path, Pattern = "*.txt" });
            Assert.Equal(SearchBackend.NtfsUsnJournal, result.Backend);
            Assert.Contains("USN", result.Mode, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            var result = engine.Search(new FileNameSearchRequest { Root = temp.Path, Pattern = "*.txt" });
            Assert.Equal(SearchBackend.ParallelDirectory, result.Backend);
            Assert.NotEmpty(result.ModeDetail);
        }
    }

    [Fact]
    public void Content_search_returns_lines_skips_binary_and_honors_the_size_cap()
    {
        using var temp = new TempFolder();
        temp.Write("notes.txt", "alpha\nbeta TOKEN here\n");
        temp.Write("skip.md", "token should be filtered");
        temp.Bytes("bin.dat", [0x00, 0x01, 0x02, 0x03, 0x54]);
        temp.Bytes("huge.txt", Encoding.UTF8.GetBytes(new string('a', 200) + "token"));
        var result = ContentSearchEngine.Search(new ContentSearchRequest
        {
            Root = temp.Path,
            Query = "token",
            Extensions = "txt",
            MaxFileBytes = 80,
        });
        var hit = Assert.Single(result.Hits);
        Assert.Equal(2, hit.LineNumber);
        Assert.Equal("TOKEN", hit.Snippet.Substring(hit.HighlightStart, hit.HighlightLength), StringComparer.OrdinalIgnoreCase);
        Assert.True(result.TooLargeSkipped >= 1);

        var binary = ContentSearchEngine.Search(new ContentSearchRequest { Root = temp.Path, Query = "a", MaxFileBytes = 1024 * 1024 });
        Assert.True(binary.BinarySkipped >= 1);
        var regex = ContentSearchEngine.Search(new ContentSearchRequest { Root = temp.Path, Query = @"TO\w+", UseRegex = true, Extensions = "txt", MaxFileBytes = 1024 });
        Assert.Contains(regex.Hits, item => item.LineNumber == 2);
    }

    private sealed class RejectingUsn : IUsnCatalog
    {
        public bool TryEnumerate(string root, CancellationToken cancellationToken, out IReadOnlyList<UsnEntry> entries, out string? failure)
        {
            entries = [];
            failure = "journal unavailable";
            return false;
        }
    }

    private sealed class StaticUsn(IReadOnlyList<UsnEntry> entries) : IUsnCatalog
    {
        public bool TryEnumerate(string root, CancellationToken cancellationToken, out IReadOnlyList<UsnEntry> found, out string? failure)
        {
            found = entries;
            failure = null;
            return true;
        }
    }
}

public class RenameDuplicateSplitTests
{
    [Fact]
    public void Rename_preview_collision_blocks_apply_and_undo_restores_a_swap()
    {
        using var temp = new TempFolder();
        var left = temp.Write("a.txt", "A");
        var right = temp.Write("b.txt", "B");
        var collision = BatchRenameEngine.Preview([left, right], new RenameOptions { Template = "same.txt" });
        Assert.True(collision.HasBlockingIssues);
        Assert.All(collision.Rows, row => Assert.Equal(RenameStatus.Collision, row.Status));
        Assert.Throws<InvalidOperationException>(() => BatchRenameEngine.Apply(collision, System.IO.Path.Combine(temp.Path, "no.json")));

        var preview = BatchRenameEngine.Preview([left], new RenameOptions
        {
            Template = "{name}{ext}",
            Prefix = "pre_",
            Suffix = "_x",
            CaseMode = RenameCaseMode.Lower,
        });
        Assert.Equal("pre_a_x.txt", Assert.Single(preview.Rows).NewName);

        File.SetLastWriteTime(left, new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Local));
        var dated = BatchRenameEngine.Preview([left], new RenameOptions { Template = "{name}_{yyyy}{MM}{dd}{ext}" });
        Assert.Equal("a_20240506.txt", Assert.Single(dated.Rows).NewName);

        var regex = BatchRenameEngine.Preview([temp.Write("report-12.txt", "r")], new RenameOptions
        {
            Template = "{name}{ext}",
            Find = @"report-(\d+)",
            Replace = "item-$1",
            FindIsRegex = true,
        });
        Assert.Equal("item-12.txt", Assert.Single(regex.Rows).NewName);

        var swap = new RenamePlan
        {
            Rows =
            [
                new RenameRow(left, "a.txt", "b.txt", right, RenameStatus.Ok, "Ready."),
                new RenameRow(right, "b.txt", "a.txt", left, RenameStatus.Ok, "Ready."),
            ],
        };
        var journal = System.IO.Path.Combine(temp.Path, "journal.json");
        var applied = BatchRenameEngine.Apply(swap, journal);
        Assert.Equal(2, applied.Renamed);
        Assert.Equal("B", File.ReadAllText(left));
        Assert.Equal("A", File.ReadAllText(right));
        BatchRenameEngine.Undo(journal);
        Assert.Equal("A", File.ReadAllText(left));
        Assert.Equal("B", File.ReadAllText(right));
        Assert.False(File.Exists(journal));
    }

    [Fact]
    public void Duplicates_use_size_then_partial_then_full_hash_and_delete_only_selected()
    {
        using var temp = new TempFolder();
        var keep = temp.Bytes("short/a.bin", [1, 2, 3, 4]);
        var copy = temp.Bytes("deeper/folder/b.bin", [1, 2, 3, 4]);
        temp.Bytes("other.bin", [9, 9, 9, 9]);
        File.SetLastWriteTimeUtc(keep, DateTime.UtcNow.AddDays(-2));
        File.SetLastWriteTimeUtc(copy, DateTime.UtcNow);
        var oldest = DuplicateFinder.Find(new DuplicateRequest { Root = temp.Path, Keep = KeepPolicy.Oldest });
        var group = Assert.Single(oldest.Groups);
        Assert.Equal(keep, group.KeeperPath);
        Assert.Contains(group.Files, file => file.SuggestedDelete && file.Path == copy);

        var newest = DuplicateFinder.Find(new DuplicateRequest { Root = temp.Path, Keep = KeepPolicy.Newest });
        Assert.Equal(copy, Assert.Single(newest.Groups).KeeperPath);
        var shortest = DuplicateFinder.Find(new DuplicateRequest { Root = temp.Path, Keep = KeepPolicy.ShortestPath });
        Assert.Equal(keep, Assert.Single(shortest.Groups).KeeperPath);

        var deleted = DuplicateFinder.Delete([copy], recycle: false);
        Assert.Equal(1, deleted.Deleted);
        Assert.False(File.Exists(copy));
        Assert.True(File.Exists(keep));

        if (!OperatingSystem.IsWindows())
        {
            var recycle = DuplicateFinder.Delete([keep], recycle: true);
            Assert.NotEmpty(recycle.Errors);
            Assert.True(File.Exists(keep));
        }

        temp.Bytes("empty/a.txt", []);
        temp.Bytes("empty/b.txt", []);
        var skipped = DuplicateFinder.Find(new DuplicateRequest { Root = temp.Path, MinimumBytes = 1 });
        Assert.DoesNotContain(skipped.Groups, item => item.Size == 0);
        var included = DuplicateFinder.Find(new DuplicateRequest { Root = temp.Path, MinimumBytes = 0 });
        Assert.Contains(included.Groups, item => item.Size == 0);
    }

    [Fact]
    public void Same_size_files_with_a_different_middle_are_not_duplicates()
    {
        using var temp = new TempFolder();
        var left = new byte[200 * 1024];
        var right = new byte[200 * 1024];
        left[100 * 1024] = 1;
        right[100 * 1024] = 2;
        temp.Bytes("left.bin", left);
        temp.Bytes("right.bin", right);
        temp.Bytes("copy.bin", left);
        var report = DuplicateFinder.Find(new DuplicateRequest { Root = temp.Path });
        var group = Assert.Single(report.Groups);
        Assert.Equal(2, group.Files.Count);
        Assert.DoesNotContain(group.Files, file => file.Path.EndsWith("right.bin", StringComparison.Ordinal));
    }

    [Fact]
    public void Split_join_verifies_manifest_and_rejects_a_tampered_part()
    {
        using var temp = new TempFolder();
        var payload = Enumerable.Range(0, 5000).Select(value => (byte)(value % 251)).ToArray();
        var source = temp.Bytes("data.bin", payload);
        var parts = temp.Dir("parts");
        var split = SplitJoinEngine.Split(source, parts, 1000);
        Assert.Equal(5, split.PartCount);
        var joined = SplitJoinEngine.Join(split.ManifestPath, System.IO.Path.Combine(temp.Path, "joined.bin"));
        Assert.Equal(Sha256Hash.OfFile(source, CancellationToken.None), joined.Sha256, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(payload, File.ReadAllBytes(joined.OutputPath));

        var part = Directory.GetFiles(parts, "*.part002").Single();
        var bytes = File.ReadAllBytes(part);
        bytes[0] ^= 0xFF;
        File.WriteAllBytes(part, bytes);
        var bad = System.IO.Path.Combine(temp.Path, "bad.bin");
        Assert.Throws<InvalidDataException>(() => SplitJoinEngine.Join(split.ManifestPath, bad));
        Assert.False(File.Exists(bad));
    }
}

public class SyncChecksumEmptyCopyTests
{
    [Fact]
    public void Checksums_mark_ok_modified_missing_and_extra()
    {
        using var temp = new TempFolder();
        temp.Write("keep.txt", "same");
        temp.Write("change.txt", "one");
        temp.Write("gone.txt", "bye");
        var generated = FolderChecksumEngine.Generate(temp.Path);
        Assert.Equal(3, generated.FileCount);
        File.WriteAllText(System.IO.Path.Combine(temp.Path, "change.txt"), "two");
        File.Delete(System.IO.Path.Combine(temp.Path, "gone.txt"));
        temp.Write("extra.txt", "new");
        var verify = FolderChecksumEngine.Verify(temp.Path);
        Assert.Equal(1, verify.Ok);
        Assert.Equal(1, verify.Modified);
        Assert.Equal(1, verify.Missing);
        Assert.Equal(1, verify.Extra);
        Assert.Contains(verify.Rows, row => row.State == ChecksumState.Ok && row.RelativePath == "keep.txt");
    }

    [Fact]
    public void Sync_dry_run_then_mirror_update_and_copy_missing()
    {
        using var temp = new TempFolder();
        var source = temp.Dir("src");
        var dest = temp.Dir("dst");
        temp.Write("src/keep.txt", "new");
        temp.Write("src/newer.txt", "source");
        temp.Write("dst/newer.txt", "dest");
        temp.Write("dst/only-dest.txt", "gone");
        temp.Dir("dst/extra-dir");
        File.SetLastWriteTimeUtc(System.IO.Path.Combine(source, "newer.txt"), DateTime.UtcNow);
        File.SetLastWriteTimeUtc(System.IO.Path.Combine(dest, "newer.txt"), DateTime.UtcNow.AddDays(-3));
        var before = File.ReadAllText(System.IO.Path.Combine(dest, "only-dest.txt"));
        var mirror = FolderSyncEngine.Plan(new SyncRequest { Source = source, Destination = dest, Mode = SyncMode.Mirror });
        Assert.Equal(before, File.ReadAllText(System.IO.Path.Combine(dest, "only-dest.txt")));
        Assert.Contains(mirror.Items, item => item.Operation == SyncOperation.Copy && item.RelativePath == "keep.txt");
        Assert.Contains(mirror.Items, item => item.Operation == SyncOperation.Delete && item.RelativePath == "only-dest.txt");
        Assert.Contains(mirror.Items, item => item.Operation == SyncOperation.Delete && item.IsDirectory);
        var executed = FolderSyncEngine.Execute(mirror, verifyHash: true);
        Assert.True(executed.Copied >= 2);
        Assert.True(executed.Verified >= 2);
        Assert.Empty(executed.Mismatches);
        Assert.False(File.Exists(System.IO.Path.Combine(dest, "only-dest.txt")));
        Assert.Equal("new", File.ReadAllText(System.IO.Path.Combine(dest, "keep.txt")));

        var older = temp.Dir("older-src");
        var newerDest = temp.Dir("older-dst");
        var sourceFile = temp.Write("older-src/file.txt", "old");
        var destFile = temp.Write("older-dst/file.txt", "fresh");
        File.SetLastWriteTimeUtc(sourceFile, DateTime.UtcNow.AddDays(-4));
        File.SetLastWriteTimeUtc(destFile, DateTime.UtcNow);
        var update = FolderSyncEngine.Plan(new SyncRequest { Source = older, Destination = newerDest, Mode = SyncMode.UpdateNewer });
        Assert.Equal(SyncOperation.Skip, Assert.Single(update.Items).Operation);

        File.SetLastWriteTimeUtc(sourceFile, DateTime.UtcNow.AddDays(2));
        var newer = FolderSyncEngine.Plan(new SyncRequest { Source = older, Destination = newerDest, Mode = SyncMode.UpdateNewer });
        Assert.Equal(SyncOperation.Copy, Assert.Single(newer.Items).Operation);

        temp.Write("missing-src/have.txt", "present");
        temp.Write("missing-src/need.txt", "copy");
        temp.Write("missing-dst/have.txt", "different");
        var missing = FolderSyncEngine.Plan(new SyncRequest
        {
            Source = System.IO.Path.Combine(temp.Path, "missing-src"),
            Destination = System.IO.Path.Combine(temp.Path, "missing-dst"),
            Mode = SyncMode.CopyMissing,
        });
        Assert.Contains(missing.Items, item => item.RelativePath == "need.txt" && item.Operation == SyncOperation.Copy);
        Assert.Contains(missing.Items, item => item.RelativePath == "have.txt" && item.Operation == SyncOperation.Skip);
        FolderSyncEngine.Execute(missing, verifyHash: false);
        Assert.Equal("different", File.ReadAllText(System.IO.Path.Combine(temp.Path, "missing-dst", "have.txt")));
        Assert.Equal("copy", File.ReadAllText(System.IO.Path.Combine(temp.Path, "missing-dst", "need.txt")));
    }

    [Fact]
    public void Empty_folders_include_nested_trees_and_delete_only_checked()
    {
        using var temp = new TempFolder();
        temp.Dir("empty/child");
        temp.Dir("full");
        temp.Write("full/a.txt", "x");
        var found = EmptyFolderFinder.Find(temp.Path);
        Assert.Contains(found, path => path.EndsWith(System.IO.Path.Combine("empty", "child"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(found, path => path.EndsWith("empty", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(found, path => path.EndsWith("full", StringComparison.OrdinalIgnoreCase));
        var child = found.Single(path => path.EndsWith(System.IO.Path.Combine("empty", "child"), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, EmptyFolderFinder.Delete([child]));
        Assert.False(Directory.Exists(child));
        Assert.True(Directory.Exists(System.IO.Path.Combine(temp.Path, "empty")));
    }

    [Fact]
    public void Verified_copy_checks_bytes_and_flags_a_hash_mismatch()
    {
        using var temp = new TempFolder();
        temp.Write("src/a.txt", "copy-me");
        var result = VerifiedCopyEngine.Copy(System.IO.Path.Combine(temp.Path, "src"), System.IO.Path.Combine(temp.Path, "dst"));
        Assert.Empty(result.Mismatches);
        Assert.Equal("copy-me", File.ReadAllText(System.IO.Path.Combine(result.Destination, "a.txt")));
        Assert.True(result.BytesCopied > 0);
        var mismatch = VerifiedCopyEngine.CheckDestination("00", System.IO.Path.Combine(temp.Path, "src", "a.txt"), "a.txt", CancellationToken.None);
        Assert.NotNull(mismatch);
        Assert.NotEqual(mismatch.SourceHash, mismatch.DestinationHash, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Lock_inspector_is_read_only()
    {
        using var temp = new TempFolder();
        var file = temp.Write("locked.txt", "busy");
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var inspection = LockInspector.Inspect(file);
            Assert.Contains("stopped", inspection.Message, StringComparison.OrdinalIgnoreCase);
            if (!OperatingSystem.IsWindows())
            {
                Assert.False(inspection.Supported);
                Assert.Empty(inspection.Processes);
            }

            Assert.True(stream.CanRead);
        }

        Assert.Equal("busy", File.ReadAllText(file));
    }
}

public class TypeAndCompareTests
{
    [Fact]
    public void Identifies_formats_and_flags_extension_mismatches()
    {
        Assert.True(FileTypeIdentifier.SignatureCount >= 60);
        using var temp = new TempFolder();
        AssertFormat(temp.Bytes("picture.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0]), "PNG", true);
        AssertFormat(temp.Bytes("photo.jpg", [0xFF, 0xD8, 0xFF, 0xD9]), "JPEG", true);
        AssertFormat(temp.Bytes("doc.pdf", "%PDF-1.7"u8.ToArray()), "PDF", true);
        AssertFormat(temp.Bytes("pack.zip", [0x50, 0x4B, 0x03, 0x04, 0, 0]), "ZIP", true);
        AssertFormat(temp.Bytes("data.gz", [0x1F, 0x8B, 0x08]), "GZIP", true);
        AssertFormat(temp.Bytes("data.7z", [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]), "7Z", true);
        AssertFormat(temp.Bytes("data.rar", [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00]), "RAR", true);
        AssertFormat(temp.Bytes("app.elf", [0x7F, 0x45, 0x4C, 0x46, 2]), "ELF", true);
        AssertFormat(temp.Bytes("db.sqlite", "SQLite format 3\0"u8.ToArray()), "SQLITE", true);
        var wav = new byte[12];
        "RIFF"u8.CopyTo(wav);
        "WAVE"u8.CopyTo(wav.AsSpan(8));
        AssertFormat(temp.Bytes("sound.wav", wav), "WAV", true);
        var mp4 = new byte[16];
        mp4[3] = 0x18;
        "ftyp"u8.CopyTo(mp4.AsSpan(4));
        "isom"u8.CopyTo(mp4.AsSpan(8));
        AssertFormat(temp.Bytes("clip.mp4", mp4), "MP4", true);
        AssertFormat(temp.Bytes("renamed.jpg", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]), "PNG", false);

        var docx = System.IO.Path.Combine(temp.Path, "page.docx");
        using (var stream = File.Create(docx))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("word/document.xml");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("<xml/>");
        }

        var office = FileTypeIdentifier.Identify(docx);
        Assert.Equal("DOCX", office.Format);
        Assert.True(office.ExtensionMatches);

        var exe = new byte[160];
        exe[0] = (byte)'M';
        exe[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(exe, 0x3C);
        exe[0x80] = (byte)'P';
        exe[0x81] = (byte)'E';
        AssertFormat(temp.Bytes("tool.exe", exe), "EXE", true);
    }

    [Fact]
    public void Folder_compare_classifies_files_and_exports_reports()
    {
        using var temp = new TempFolder();
        temp.Write("L/only.txt", "left");
        temp.Write("L/same.txt", "same");
        temp.Write("L/diff.txt", "aaaa");
        temp.Write("R/same.txt", "same");
        temp.Write("R/diff.txt", "bbbb");
        temp.Write("R/other.txt", "right");
        var hashed = FolderCompareEngine.Compare(System.IO.Path.Combine(temp.Path, "L"), System.IO.Path.Combine(temp.Path, "R"), useHash: true);
        Assert.Equal(1, hashed.OnlyLeft);
        Assert.Equal(1, hashed.OnlyRight);
        Assert.Equal(1, hashed.Different);
        Assert.Equal(1, hashed.Identical);
        Assert.Contains(hashed.Rows, row => row.RelativePath == "diff.txt" && row.Kind == CompareKind.Different);
        var bySize = FolderCompareEngine.Compare(System.IO.Path.Combine(temp.Path, "L"), System.IO.Path.Combine(temp.Path, "R"), useHash: false);
        Assert.Contains(bySize.Rows, row => row.RelativePath == "diff.txt" && row.Kind == CompareKind.Identical);
        var csv = FolderCompareEngine.ToCsv(hashed);
        var markdown = FolderCompareEngine.ToMarkdown(hashed);
        Assert.Contains("only.txt", csv, StringComparison.Ordinal);
        Assert.Contains("OnlyLeft", csv, StringComparison.Ordinal);
        Assert.Contains("| diff.txt | Different |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Self_test_passes()
    {
        using var writer = new StringWriter();
        var code = ProductSelfTest.Run(writer);
        Assert.Equal(0, code);
        Assert.Contains("SELF-TEST PASSED", writer.ToString(), StringComparison.Ordinal);
    }

    private static void AssertFormat(string path, string format, bool extensionMatches)
    {
        var result = FileTypeIdentifier.Identify(path);
        Assert.Equal(format, result.Format);
        Assert.Equal(extensionMatches, result.ExtensionMatches);
    }
}
