using System.Runtime.InteropServices;
using System.Text;

namespace AtlasFiles.Core.Search;

public sealed class WindowsUsnCatalog : IUsnCatalog
{
    public bool TryEnumerate(string root, CancellationToken cancellationToken, out IReadOnlyList<UsnEntry> entries, out string? failure)
    {
        entries = [];
        if (!OperatingSystem.IsWindows())
        {
            failure = "USN journal enumeration is only available on Windows NTFS.";
            return false;
        }

        try
        {
            var records = NtfsUsnReader.ReadRecords(root, cancellationToken);
            var volume = Path.GetPathRoot(Path.GetFullPath(root)) ?? root;
            entries = UsnPathBuilder.Build(records, volume);
            failure = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            failure = "USN journal was not readable (" + ex.Message.Trim() + "). Using a directory walk instead.";
            return false;
        }
    }
}

internal static class NtfsUsnReader
{
    public static List<UsnRecord> ReadRecords(string root, CancellationToken cancellationToken)
    {
        var volume = Path.GetPathRoot(Path.GetFullPath(root));
        if (string.IsNullOrWhiteSpace(volume) || volume.Length < 2 || volume[1] != ':')
        {
            throw new InvalidOperationException("USN enumeration needs a drive letter.");
        }

        var device = @"\\.\" + volume[..2];
        var handle = Native.CreateFile(device, Native.GenericRead, Native.FileShareRead | Native.FileShareWrite, IntPtr.Zero, Native.OpenExisting, 0, IntPtr.Zero);
        if (handle == Native.InvalidHandle)
        {
            throw new UnauthorizedAccessException("Opening " + device + " failed (Win32 " + Marshal.GetLastWin32Error() + "). Administrator rights are required.");
        }

        try
        {
            var journal = new Native.UsnJournalData();
            if (!Native.DeviceIoControl(handle, Native.FsctlQueryUsnJournal, IntPtr.Zero, 0, out journal, Marshal.SizeOf<Native.UsnJournalData>(), out _, IntPtr.Zero))
            {
                throw new IOException("The NTFS USN journal is not active on " + volume[..2] + " (Win32 " + Marshal.GetLastWin32Error() + ").");
            }

            var records = new List<UsnRecord>(1024);
            var input = new Native.MftEnumData
            {
                StartFileReferenceNumber = 0,
                LowUsn = 0,
                HighUsn = journal.NextUsn,
            };
            var buffer = new byte[64 * 1024];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ok = Native.DeviceIoControl(handle, Native.FsctlEnumUsnData, ref input, Marshal.SizeOf<Native.MftEnumData>(), buffer, buffer.Length, out var returned, IntPtr.Zero);
                if (!ok)
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == Native.ErrorHandleEof)
                    {
                        break;
                    }

                    throw new IOException("FSCTL_ENUM_USN_DATA failed (Win32 " + error + ").");
                }

                if (returned <= 8)
                {
                    break;
                }

                input.StartFileReferenceNumber = BitConverter.ToUInt64(buffer, 0);
                var position = 8;
                while (position + 8 <= returned)
                {
                    var recordLength = BitConverter.ToUInt32(buffer, position);
                    if (recordLength < 60 || position + recordLength > returned)
                    {
                        break;
                    }

                    var major = BitConverter.ToUInt16(buffer, position + 4);
                    if (TryParseRecord(buffer, position, major, out var record))
                    {
                        records.Add(record);
                    }

                    position += (int)recordLength;
                }
            }

            return records;
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    private static bool TryParseRecord(byte[] buffer, int position, ushort major, out UsnRecord record)
    {
        record = default!;
        try
        {
            ulong fileId;
            ulong parentId;
            int nameLength;
            int nameOffset;
            uint attributes;
            if (major == 2)
            {
                fileId = BitConverter.ToUInt64(buffer, position + 8);
                parentId = BitConverter.ToUInt64(buffer, position + 16);
                attributes = BitConverter.ToUInt32(buffer, position + 52);
                nameLength = BitConverter.ToUInt16(buffer, position + 56);
                nameOffset = BitConverter.ToUInt16(buffer, position + 58);
            }
            else if (major == 3)
            {
                fileId = BitConverter.ToUInt64(buffer, position + 8);
                parentId = BitConverter.ToUInt64(buffer, position + 24);
                attributes = BitConverter.ToUInt32(buffer, position + 68);
                nameLength = BitConverter.ToUInt16(buffer, position + 72);
                nameOffset = BitConverter.ToUInt16(buffer, position + 74);
            }
            else
            {
                return false;
            }

            if (nameLength <= 0 || nameOffset < 0 || position + nameOffset + nameLength > buffer.Length)
            {
                return false;
            }

            var name = Encoding.Unicode.GetString(buffer, position + nameOffset, nameLength);
            var isDirectory = (attributes & Native.FileAttributeDirectory) != 0;
            record = new UsnRecord(fileId, parentId, name, isDirectory);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static class Native
    {
        public const uint GenericRead = 0x80000000;
        public const uint FileShareRead = 0x00000001;
        public const uint FileShareWrite = 0x00000002;
        public const uint OpenExisting = 3;
        public const uint FsctlEnumUsnData = 0x000900B3;
        public const uint FsctlQueryUsnJournal = 0x000900F4;
        public const int ErrorHandleEof = 38;
        public const uint FileAttributeDirectory = 0x10;
        public static readonly IntPtr InvalidHandle = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        public struct UsnJournalData
        {
            public ulong UsnJournalId;
            public long FirstUsn;
            public long NextUsn;
            public long LowestValidUsn;
            public long MaxUsn;
            public ulong MaximumSize;
            public ulong AllocationDelta;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MftEnumData
        {
            public ulong StartFileReferenceNumber;
            public long LowUsn;
            public long HighUsn;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(IntPtr device, uint control, IntPtr inBuffer, int inSize, out UsnJournalData output, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(IntPtr device, uint control, ref MftEnumData input, int inSize, byte[] output, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);
    }
}
