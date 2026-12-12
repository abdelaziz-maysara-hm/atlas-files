namespace AtlasFiles.Core.Magic;

public sealed record FileTypeResult(string Path, string Extension, string Format, string Description, string ExpectedExtensions, bool Identified, bool ExtensionMatches);

public static class FileTypeIdentifier
{
    private readonly record struct Signature(string Format, string Description, string Extensions, int Offset, byte[] Magic);

    private static readonly Signature[] Table =
    [
        new("PNG", "PNG image", "png", 0, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        new("JPEG", "JPEG image", "jpg,jpeg,jpe,jfif", 0, [0xFF, 0xD8, 0xFF]),
        new("GIF", "GIF image", "gif", 0, "GIF87a"u8.ToArray()),
        new("GIF", "GIF image", "gif", 0, "GIF89a"u8.ToArray()),
        new("BMP", "Bitmap image", "bmp,dib", 0, "BM"u8.ToArray()),
        new("TIFF", "TIFF image", "tif,tiff", 0, [0x49, 0x49, 0x2A, 0x00]),
        new("TIFF", "TIFF image", "tif,tiff", 0, [0x4D, 0x4D, 0x00, 0x2A]),
        new("ICO", "Windows icon", "ico", 0, [0x00, 0x00, 0x01, 0x00]),
        new("CUR", "Windows cursor", "cur", 0, [0x00, 0x00, 0x02, 0x00]),
        new("PSD", "Photoshop document", "psd", 0, "8BPS"u8.ToArray()),
        new("PDF", "PDF document", "pdf", 0, "%PDF"u8.ToArray()),
        new("ZIP", "ZIP archive", "zip", 0, [0x50, 0x4B, 0x03, 0x04]),
        new("ZIP", "ZIP archive", "zip", 0, [0x50, 0x4B, 0x05, 0x06]),
        new("ZIP", "ZIP archive", "zip", 0, [0x50, 0x4B, 0x07, 0x08]),
        new("7Z", "7-Zip archive", "7z", 0, [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]),
        new("RAR", "RAR archive", "rar", 0, [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00]),
        new("RAR", "RAR archive", "rar", 0, [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00]),
        new("GZIP", "gzip compressed", "gz,gzip,tgz", 0, [0x1F, 0x8B]),
        new("BZIP2", "bzip2 compressed", "bz2,bzip2,tbz2,tbz", 0, "BZh"u8.ToArray()),
        new("XZ", "XZ compressed", "xz", 0, [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00]),
        new("ZSTD", "Zstandard compressed", "zst,zstd", 0, [0x28, 0xB5, 0x2F, 0xFD]),
        new("LZ4", "LZ4 frame", "lz4", 0, [0x04, 0x22, 0x4D, 0x18]),
        new("CAB", "Microsoft Cabinet", "cab", 0, "MSCF"u8.ToArray()),
        new("ELF", "ELF executable", "elf,so,o,axf", 0, [0x7F, 0x45, 0x4C, 0x46]),
        new("WASM", "WebAssembly module", "wasm", 0, [0x00, 0x61, 0x73, 0x6D]),
        new("CLASS", "Java class", "class", 0, [0xCA, 0xFE, 0xBA, 0xBE]),
        new("DEX", "Android Dalvik executable", "dex", 0, "dex\n"u8.ToArray()),
        new("SQLITE", "SQLite database", "sqlite,sqlite3,db,db3", 0, "SQLite format 3\0"u8.ToArray()),
        new("FLAC", "FLAC audio", "flac", 0, "fLaC"u8.ToArray()),
        new("OGG", "Ogg container", "ogg,oga,opus", 0, "OggS"u8.ToArray()),
        new("MP3", "MP3 audio", "mp3", 0, "ID3"u8.ToArray()),
        new("ASF", "Advanced Systems Format", "asf,wma,wmv", 0, [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11]),
        new("MIDI", "MIDI sequence", "mid,midi", 0, "MThd"u8.ToArray()),
        new("FLV", "Flash video", "flv", 0, [0x46, 0x4C, 0x56, 0x01]),
        new("SWF", "Adobe Flash", "swf", 0, "FWS"u8.ToArray()),
        new("SWF", "Adobe Flash", "swf", 0, "CWS"u8.ToArray()),
        new("SWF", "Adobe Flash", "swf", 0, "ZWS"u8.ToArray()),
        new("RTF", "Rich Text Format", "rtf", 0, "{\\rtf"u8.ToArray()),
        new("WOFF", "Web Open Font", "woff", 0, "wOFF"u8.ToArray()),
        new("WOFF2", "Web Open Font 2", "woff2", 0, "wOF2"u8.ToArray()),
        new("OTF", "OpenType font", "otf", 0, "OTTO"u8.ToArray()),
        new("TTF", "TrueType font", "ttf,ttc", 0, [0x00, 0x01, 0x00, 0x00]),
        new("ICNS", "Apple icon", "icns", 0, "icns"u8.ToArray()),
        new("CHM", "Compiled HTML Help", "chm", 0, "ITSF"u8.ToArray()),
        new("LNK", "Windows shortcut", "lnk", 0, [0x4C, 0x00, 0x00, 0x00, 0x01, 0x14, 0x02, 0x00]),
        new("REG", "Registry file", "reg", 0, "Windows Registry Editor"u8.ToArray()),
        new("PEM", "PEM certificate or key", "pem,crt,cer,key", 0, "-----BEGIN"u8.ToArray()),
        new("DDS", "DirectDraw surface", "dds", 0, "DDS "u8.ToArray()),
        new("EXR", "OpenEXR image", "exr", 0, [0x76, 0x2F, 0x31, 0x01]),
        new("HDR", "Radiance HDR", "hdr,pic", 0, "#?RADIANCE"u8.ToArray()),
        new("BLEND", "Blender file", "blend", 0, "BLENDER"u8.ToArray()),
        new("VHDX", "Hyper-V virtual disk", "vhdx", 0, "vhdxfile"u8.ToArray()),
        new("QCOW", "QEMU disk image", "qcow,qcow2", 0, [0x51, 0x46, 0x49, 0xFB]),
        new("PCAP", "Packet capture", "pcap", 0, [0xD4, 0xC3, 0xB2, 0xA1]),
        new("PCAPNG", "Packet capture NG", "pcapng", 0, [0x0A, 0x0D, 0x0D, 0x0A]),
        new("EVTX", "Windows event log", "evtx", 0, "ElfFile\0"u8.ToArray()),
        new("PST", "Outlook personal store", "pst,ost", 0, "!BDN"u8.ToArray()),
        new("WIM", "Windows imaging format", "wim,esd,swm", 0, "MSWIM\0\0\0"u8.ToArray()),
        new("RPM", "RPM package", "rpm", 0, [0xED, 0xAB, 0xEE, 0xDB]),
        new("AR", "Unix archive", "a,lib,deb", 0, "!<arch>\n"u8.ToArray()),
        new("XAR", "XAR archive", "xar,pkg", 0, "xar!"u8.ToArray()),
        new("JP2", "JPEG 2000", "jp2,j2k", 0, [0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20]),
        new("JXL", "JPEG XL", "jxl", 0, [0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20]),
        new("JXL", "JPEG XL", "jxl", 0, [0xFF, 0x0A]),
        new("AU", "Sun audio", "au,snd", 0, ".snd"u8.ToArray()),
        new("AMR", "AMR audio", "amr", 0, "#!AMR"u8.ToArray()),
        new("CAF", "Core Audio format", "caf", 0, "caff"u8.ToArray()),
        new("MACHO", "Mach-O executable", "macho", 0, [0xFE, 0xED, 0xFA, 0xCE]),
        new("MACHO", "Mach-O executable", "macho", 0, [0xCE, 0xFA, 0xED, 0xFE]),
        new("MACHO", "Mach-O executable", "macho", 0, [0xFE, 0xED, 0xFA, 0xCF]),
        new("MACHO", "Mach-O executable", "macho", 0, [0xCF, 0xFA, 0xED, 0xFE]),
        new("XML", "XML document", "xml,svg,xsl,plist", 0, "<?xml"u8.ToArray()),
        new("HTML", "HTML document", "html,htm", 0, "<!DOCTYPE html"u8.ToArray()),
        new("HTML", "HTML document", "html,htm", 0, "<html"u8.ToArray()),
        new("RIFF", "RIFF container", "riff", 0, "RIFF"u8.ToArray()),
        new("EBML", "Matroska/WebM", "mkv,webm", 0, [0x1A, 0x45, 0xDF, 0xA3]),
        new("OLE", "OLE compound document", "doc,xls,ppt,msi,msg", 0, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]),
        new("ISO", "ISO 9660 image", "iso,img", 32769, "CD001"u8.ToArray()),
        new("TAR", "tar archive", "tar", 257, "ustar"u8.ToArray()),
    ];

    public static int SignatureCount => Table.Length;

    public static FileTypeResult Identify(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException("File was not found.", full);
        }

        var extension = Path.GetExtension(full).TrimStart('.').ToLowerInvariant();
        var sample = ReadSample(full, 4096);
        var match = Best(sample);
        if (match is null && new FileInfo(full).Length > 32769 + 5)
        {
            var iso = ReadAt(full, 32769, 5);
            if (iso.AsSpan().SequenceEqual("CD001"u8))
            {
                match = Find("ISO");
            }
        }

        if (match is not null && new FileInfo(full).Length > 262)
        {
            var tar = ReadAt(full, 257, 5);
            if (tar.AsSpan().SequenceEqual("ustar"u8) && match.Value.Format is not ("ZIP" or "GZIP" or "BZIP2" or "7Z" or "RAR"))
            {
                match = Find("TAR");
            }
        }

        var format = match?.Format ?? "Unknown";
        var description = match?.Description ?? "No signature matched";
        var expected = match?.Extensions ?? "";
        if (match is not null)
        {
            var refined = Refine(full, sample, match.Value);
            format = refined.Format;
            description = refined.Description;
            expected = refined.Extensions;
        }

        var identified = format != "Unknown";
        var matches = !identified || expected.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(item => string.Equals(item, extension, StringComparison.OrdinalIgnoreCase));
        return new FileTypeResult(full, extension, format, description, expected, identified, matches);
    }

    public static IReadOnlyList<FileTypeResult> IdentifyMany(IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        var results = new List<FileTypeResult>();
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(path))
            {
                foreach (var file in FileTree.EnumerateFiles(path, cancellationToken))
                {
                    results.Add(Identify(file));
                }
            }
            else if (File.Exists(path))
            {
                results.Add(Identify(path));
            }
        }

        return results;
    }

    private static Signature? Best(byte[] sample)
    {
        Signature? best = null;
        foreach (var signature in Table)
        {
            if (signature.Offset + signature.Magic.Length > sample.Length)
            {
                continue;
            }

            if (!sample.AsSpan(signature.Offset, signature.Magic.Length).SequenceEqual(signature.Magic))
            {
                continue;
            }

            if (best is null || signature.Magic.Length > best.Value.Magic.Length)
            {
                best = signature;
            }
        }

        if (sample.Length >= 12
            && sample[4] == (byte)'f' && sample[5] == (byte)'t' && sample[6] == (byte)'y' && sample[7] == (byte)'p'
            && (best is null || best.Value.Magic.Length < 4))
        {
            return RefineFtyp(System.Text.Encoding.ASCII.GetString(sample, 8, Math.Min(4, sample.Length - 8)));
        }

        if (sample.Length >= 2 && sample[0] == (byte)'M' && sample[1] == (byte)'Z' && (best is null || best.Value.Magic.Length < 2))
        {
            return new Signature("EXE", "Windows executable", "exe,dll,sys,scr", 0, "MZ"u8.ToArray());
        }

        if (best is null && LooksLikeMp3(sample))
        {
            return new Signature("MP3", "MP3 audio", "mp3", 0, [0xFF, 0xFB]);
        }

        if (best?.Format == "RIFF")
        {
            return RefineRiff(sample) ?? best;
        }

        if (best?.Format == "TIFF" && sample.Length > 10 && sample[8] == (byte)'C' && sample[9] == (byte)'R')
        {
            return new Signature("CR2", "Canon RAW", "cr2", 0, best.Value.Magic);
        }

        return best;
    }

    private static Signature Refine(string path, byte[] sample, Signature match)
    {
        var text = System.Text.Encoding.Latin1.GetString(sample);
        switch (match.Format)
        {
            case "ZIP":
                return RefineZip(path, text);
            case "OGG" when text.Contains("OpusHead", StringComparison.Ordinal):
                return new Signature("OPUS", "Opus audio", "opus,ogg,oga", 0, match.Magic);
            case "XML" when text.Contains("<svg", StringComparison.OrdinalIgnoreCase):
                return new Signature("SVG", "SVG image", "svg,xml", 0, match.Magic);
            case "EBML":
                return text.Contains("webm", StringComparison.OrdinalIgnoreCase)
                    ? new Signature("WEBM", "WebM video", "webm", 0, match.Magic)
                    : new Signature("MKV", "Matroska video", "mkv,mka,mk3d", 0, match.Magic);
            case "OLE":
                return RefineOle(path, sample, match);
            case "AR" when text.Contains("debian-binary", StringComparison.Ordinal):
                return new Signature("DEB", "Debian package", "deb", 0, match.Magic);
            default:
                if (sample.Length > 12 && text.Length > 8 && sample[4] == (byte)'f' && text.AsSpan(4, 4).SequenceEqual("ftyp"))
                {
                    return RefineFtyp(text[8..]);
                }

                if (match.Format == "PE" || (sample.Length > 2 && sample[0] == (byte)'M' && sample[1] == (byte)'Z'))
                {
                    return RefinePe(path, sample) ?? match;
                }

                return match;
        }
    }

    private static Signature RefineZip(string path, string header)
    {
        var probe = header;
        if (probe.Length < 512)
        {
            probe += System.Text.Encoding.Latin1.GetString(ReadSample(path, 256 * 1024));
        }

        if (probe.Contains("word/", StringComparison.Ordinal))
        {
            return new Signature("DOCX", "Word document", "docx", 0, []);
        }

        if (probe.Contains("xl/", StringComparison.Ordinal))
        {
            return new Signature("XLSX", "Excel workbook", "xlsx", 0, []);
        }

        if (probe.Contains("ppt/", StringComparison.Ordinal))
        {
            return new Signature("PPTX", "PowerPoint presentation", "pptx", 0, []);
        }

        if (probe.Contains("application/vnd.oasis.opendocument.text", StringComparison.Ordinal))
        {
            return new Signature("ODT", "OpenDocument text", "odt", 0, []);
        }

        if (probe.Contains("application/vnd.oasis.opendocument.spreadsheet", StringComparison.Ordinal))
        {
            return new Signature("ODS", "OpenDocument spreadsheet", "ods", 0, []);
        }

        if (probe.Contains("application/vnd.oasis.opendocument.presentation", StringComparison.Ordinal))
        {
            return new Signature("ODP", "OpenDocument presentation", "odp", 0, []);
        }

        if (probe.Contains("application/epub+zip", StringComparison.Ordinal))
        {
            return new Signature("EPUB", "EPUB book", "epub", 0, []);
        }

        if (probe.Contains("AndroidManifest.xml", StringComparison.Ordinal))
        {
            return new Signature("APK", "Android package", "apk", 0, []);
        }

        if (probe.Contains("META-INF/MANIFEST.MF", StringComparison.Ordinal))
        {
            return new Signature("JAR", "Java archive", "jar", 0, []);
        }

        return Find("ZIP") ?? new Signature("ZIP", "ZIP archive", "zip", 0, [0x50, 0x4B, 0x03, 0x04]);
    }

    private static Signature RefineOle(string path, byte[] sample, Signature match)
    {
        var blob = sample.Length < 8192 ? ReadSample(path, 8192) : sample;
        var utf16 = System.Text.Encoding.Unicode.GetString(blob);
        if (utf16.Contains("WordDocument", StringComparison.Ordinal))
        {
            return new Signature("DOC", "Word 97-2003 document", "doc", 0, match.Magic);
        }

        if (utf16.Contains("Workbook", StringComparison.Ordinal))
        {
            return new Signature("XLS", "Excel 97-2003 workbook", "xls", 0, match.Magic);
        }

        if (utf16.Contains("PowerPoint Document", StringComparison.Ordinal))
        {
            return new Signature("PPT", "PowerPoint 97-2003 presentation", "ppt", 0, match.Magic);
        }

        var latin = System.Text.Encoding.Latin1.GetString(blob);
        if (latin.Contains("Windows Installer", StringComparison.Ordinal) || utf16.Contains("Windows Installer", StringComparison.Ordinal))
        {
            return new Signature("MSI", "Windows Installer package", "msi", 0, match.Magic);
        }

        return match;
    }

    private static Signature RefineFtyp(string brandAndRest)
    {
        var brand = brandAndRest.Length >= 4 ? brandAndRest[..4].Trim() : "";
        var lower = brand.ToLowerInvariant();
        if (lower is "qt" or "moov")
        {
            return new Signature("MOV", "QuickTime movie", "mov,qt", 4, "ftyp"u8.ToArray());
        }

        if (lower.StartsWith("3gp", StringComparison.Ordinal) || lower is "3g2a")
        {
            return new Signature("3GP", "3GPP media", "3gp,3g2", 4, "ftyp"u8.ToArray());
        }

        if (lower is "heic" or "heix" or "hevc" or "heif" or "mif1")
        {
            return new Signature("HEIC", "HEIF image", "heic,heif", 4, "ftyp"u8.ToArray());
        }

        if (lower is "avif" or "avis")
        {
            return new Signature("AVIF", "AVIF image", "avif", 4, "ftyp"u8.ToArray());
        }

        if (lower is "m4a " or "m4b " or "m4a" or "m4b")
        {
            return new Signature("M4A", "MPEG-4 audio", "m4a,m4b", 4, "ftyp"u8.ToArray());
        }

        return new Signature("MP4", "MPEG-4 video", "mp4,m4v,mov", 4, "ftyp"u8.ToArray());
    }

    private static Signature? RefineRiff(byte[] sample)
    {
        if (sample.Length < 12)
        {
            return null;
        }

        var kind = System.Text.Encoding.ASCII.GetString(sample, 8, 4);
        return kind switch
        {
            "WAVE" => new Signature("WAV", "WAV audio", "wav", 0, "RIFF"u8.ToArray()),
            "AVI " => new Signature("AVI", "AVI video", "avi", 0, "RIFF"u8.ToArray()),
            "WEBP" => new Signature("WEBP", "WebP image", "webp", 0, "RIFF"u8.ToArray()),
            _ => new Signature("RIFF", "RIFF container", "riff", 0, "RIFF"u8.ToArray()),
        };
    }

    private static Signature? RefinePe(string path, byte[] sample)
    {
        if (sample.Length < 0x40 || sample[0] != (byte)'M' || sample[1] != (byte)'Z')
        {
            return null;
        }

        var lfanew = BitConverter.ToInt32(sample, 0x3C);
        var data = sample;
        if (lfanew < 0 || lfanew > 1024 * 1024)
        {
            return new Signature("EXE", "Windows executable", "exe,dll,sys,scr,msi", 0, "MZ"u8.ToArray());
        }

        if (lfanew + 26 > data.Length)
        {
            data = ReadSample(path, lfanew + 64);
        }

        if (lfanew + 24 >= data.Length || data[lfanew] != (byte)'P' || data[lfanew + 1] != (byte)'E')
        {
            return new Signature("EXE", "DOS/Windows executable", "exe,dll,sys,scr", 0, "MZ"u8.ToArray());
        }

        var characteristics = BitConverter.ToUInt16(data, lfanew + 22);
        var dll = (characteristics & 0x2000) != 0;
        return dll
            ? new Signature("DLL", "Windows DLL", "dll,sys", 0, "MZ"u8.ToArray())
            : new Signature("EXE", "Windows executable", "exe,scr,com", 0, "MZ"u8.ToArray());
    }

    private static bool LooksLikeMp3(byte[] sample)
    {
        if (sample.Length < 2 || sample[0] != 0xFF)
        {
            return false;
        }

        return (sample[1] & 0xE0) == 0xE0 && (sample[1] & 0x18) != 0x08 && (sample[1] & 0x06) != 0;
    }

    private static Signature? Find(string format)
    {
        foreach (var signature in Table)
        {
            if (signature.Format == format)
            {
                return signature;
            }
        }

        return null;
    }

    private static byte[] ReadSample(string path, int count)
    {
        using var stream = Sha256Hash.OpenRead(path, 4096);
        var length = (int)Math.Min(count, stream.Length);
        var buffer = new byte[length];
        if (length > 0)
        {
            stream.ReadExactly(buffer);
        }

        return buffer;
    }

    private static byte[] ReadAt(string path, int offset, int count)
    {
        using var stream = Sha256Hash.OpenRead(path, 4096);
        if (stream.Length < offset + count)
        {
            return [];
        }

        stream.Position = offset;
        var buffer = new byte[count];
        stream.ReadExactly(buffer);
        return buffer;
    }
}
