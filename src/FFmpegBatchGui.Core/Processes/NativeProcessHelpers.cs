using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FFmpegBatchGui.Core.Processes;

/// <summary>
/// Windows Job Object: KILL_ON_JOB_CLOSE bayrağıyla, uygulama kapanınca (çökse bile)
/// bağlı tüm ffmpeg süreçleri işletim sistemi tarafından sonlandırılır.
/// </summary>
internal static class ChildProcessTracker
{
    private static readonly nint JobHandle = CreateJob();

    public static void Track(Process process)
    {
        if (!OperatingSystem.IsWindows() || JobHandle == 0) return;
        try { AssignProcessToJobObject(JobHandle, process.Handle); }
        catch { /* süreç çok hızlı bittiyse */ }
    }

    private static nint CreateJob()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var handle = CreateJobObject(0, null);
        if (handle == 0) return 0;

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE }
        };
        var length = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(length);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ptr, (uint)length);
        }
        finally { Marshal.FreeHGlobal(ptr); }
        return handle;
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateJobObject(nint lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(nint hJob, int infoType, nint lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);
}

/// <summary>
/// Duraklat / devam et. Windows'ta NtSuspendProcess ffmpeg'in tüm iş parçacıklarını dondurur;
/// Linux ve macOS'ta aynı işi SIGSTOP / SIGCONT yapar.
/// </summary>
public static class ProcessSuspender
{
    public static bool Suspend(Process p)
    {
        try
        {
            if (p.HasExited) return false;
            return OperatingSystem.IsWindows() ? NtSuspendProcess(p.Handle) == 0 : Signal(p.Id, stop: true);
        }
        catch { return false; }
    }

    public static bool Resume(Process p)
    {
        try
        {
            if (p.HasExited) return false;
            return OperatingSystem.IsWindows() ? NtResumeProcess(p.Handle) == 0 : Signal(p.Id, stop: false);
        }
        catch { return false; }
    }

    private static bool Signal(int pid, bool stop)
    {
        // Sinyal numaraları platforma göre değişir: Linux'ta SIGSTOP=19, SIGCONT=18; macOS/BSD'de 17 ve 19.
        var linux = OperatingSystem.IsLinux();
        var signal = stop ? (linux ? 19 : 17) : (linux ? 18 : 19);
        return kill(pid, signal) == 0;
    }

    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(nint processHandle);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(nint processHandle);
    [DllImport("libc", SetLastError = true)] private static extern int kill(int pid, int sig);
}
