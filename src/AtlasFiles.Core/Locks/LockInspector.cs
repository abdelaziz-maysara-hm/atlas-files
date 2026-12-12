using System.Runtime.InteropServices;
using System.Text;

namespace AtlasFiles.Core.Locks;

public sealed record LockingProcess(int ProcessId, string Name, string Kind);

public sealed record LockInspection(bool Supported, string Message, IReadOnlyList<LockingProcess> Processes);

public static class LockInspector
{
    public static LockInspection Inspect(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full) && !Directory.Exists(full))
        {
            throw new FileNotFoundException("Nothing was found at that path.", full);
        }

        if (!OperatingSystem.IsWindows())
        {
            return new LockInspection(false, "Restart Manager lock inspection is only available on Windows. No process was signaled or stopped.", []);
        }

        var key = new StringBuilder(33);
        var started = Native.RmStartSession(out var session, 0, key);
        if (started != 0)
        {
            return new LockInspection(false, "Restart Manager could not start a session (code " + started + "). No process was stopped.", []);
        }

        try
        {
            var register = Native.RmRegisterResources(session, 1, [full], 0, IntPtr.Zero, 0, IntPtr.Zero);
            if (register != 0)
            {
                return new LockInspection(false, "Restart Manager could not register the path (code " + register + "). No process was stopped.", []);
            }

            uint needed = 0;
            uint count = 0;
            uint reasons = 0;
            var result = Native.RmGetList(session, out needed, ref count, null, ref reasons);
            if (result == Native.ErrorMoreData)
            {
                var processes = new Native.RmProcessInfo[needed];
                count = needed;
                result = Native.RmGetList(session, out needed, ref count, processes, ref reasons);
                if (result != 0)
                {
                    return new LockInspection(false, "Restart Manager could not list locking processes (code " + result + "). No process was stopped.", []);
                }

                var listed = new List<LockingProcess>();
                var take = (int)Math.Min(count, (uint)processes.Length);
                for (var i = 0; i < take; i++)
                {
                    listed.Add(new LockingProcess(processes[i].Process.ProcessId, processes[i].AppName ?? "", KindName(processes[i].ApplicationType)));
                }

                return new LockInspection(true, listed.Count == 0
                    ? "Restart Manager reported no locking process. Nothing was stopped."
                    : $"Found {listed.Count} locking process{(listed.Count == 1 ? "" : "es")}. Nothing was stopped.", listed);
            }

            if (result != 0)
            {
                return new LockInspection(false, "Restart Manager could not list locking processes (code " + result + "). No process was stopped.", []);
            }

            return new LockInspection(true, "Restart Manager reported no locking process. Nothing was stopped.", []);
        }
        finally
        {
            Native.RmEndSession(session);
        }
    }

    private static string KindName(uint kind) => kind switch
    {
        1 => "Window",
        2 => "Other window",
        3 => "Service",
        4 => "Explorer",
        5 => "Console",
        1000 => "Critical",
        _ => "Unknown",
    };

    private static class Native
    {
        public const int ErrorMoreData = 234;

        [StructLayout(LayoutKind.Sequential)]
        public struct FileTime
        {
            public uint Low;
            public uint High;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RmUniqueProcess
        {
            public int ProcessId;
            public FileTime StartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct RmProcessInfo
        {
            public RmUniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string AppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string ServiceShortName;
            public uint ApplicationType;
            public uint AppStatus;
            public int SessionId;
            [MarshalAs(UnmanagedType.Bool)]
            public bool Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        public static extern int RmStartSession(out uint session, int flags, StringBuilder sessionKey);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        public static extern int RmEndSession(uint session);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        public static extern int RmRegisterResources(uint session, uint files, string[] fileNames, uint applications, IntPtr applicationList, uint services, IntPtr serviceNames);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        public static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RmProcessInfo[]? processes, ref uint rebootReasons);
    }
}
