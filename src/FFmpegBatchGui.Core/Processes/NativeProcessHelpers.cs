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
/// Bir sürecin alt süreçleri (Windows). FFmpeg çoğu kurulumda doğrudan değil, küçük bir aracı program
/// ("shim") üzerinden başlar: Chocolatey ve Scoop PATH'e asıl ffmpeg.exe'yi değil, onu çocuk süreç olarak
/// çalıştıran bir kopyayı koyar. O durumda başlattığımız süreç yalnızca bekler; işi yapan, çocuğudur.
/// Duraklatma ve öncelik gibi işlemler bu yüzden bütün ağaca uygulanır.
/// </summary>
public static class ProcessTree
{
    /// <summary>Kökün kendisi hariç, altındaki süreçlerin kimlikleri. Windows dışında boş döner.</summary>
    public static IReadOnlyList<int> Descendants(Process root)
    {
        var result = new List<int>();
        if (!OperatingSystem.IsWindows()) return result;

        long rootCreated;
        uint rootId;
        try
        {
            rootId = (uint)root.Id;
            rootCreated = root.StartTime.ToFileTimeUtc();
        }
        catch { return result; }

        var children = new Dictionary<uint, List<uint>>();
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == 0 || snapshot == -1) return result;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snapshot, ref entry)) return result;
            do
            {
                // conhost, penceresiz konsolun sahibidir; dondurmanın yararı yok
                if (string.Equals(entry.szExeFile, "conhost.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (!children.TryGetValue(entry.th32ParentProcessID, out var list)) children[entry.th32ParentProcessID] = list = [];
                list.Add(entry.th32ProcessID);
            }
            while (Process32NextW(snapshot, ref entry));
        }
        finally { CloseHandle(snapshot); }

        var seen = new HashSet<uint> { rootId };
        var pending = new Queue<uint>();
        pending.Enqueue(rootId);
        while (pending.Count > 0)
        {
            if (!children.TryGetValue(pending.Dequeue(), out var kids)) continue;
            foreach (var kid in kids)
            {
                // Süreç kimlikleri yeniden kullanılır: kökten önce doğmuş bir süreç onun çocuğu olamaz.
                if (kid == 0 || !seen.Add(kid) || !CreatedAtOrAfter(kid, rootCreated)) continue;
                result.Add((int)kid);
                pending.Enqueue(kid);
            }
        }
        return result;
    }

    /// <summary>Verilen erişim hakkıyla her alt süreci açıp işlemi uygular; kaç tanesinde başarılı olduğunu döndürür.</summary>
    internal static int ForEachDescendant(Process root, uint access, Func<nint, bool> action)
    {
        var done = 0;
        foreach (var pid in Descendants(root))
        {
            var handle = OpenProcess(access, false, (uint)pid);
            if (handle == 0) continue;
            try { if (action(handle)) done++; }
            finally { CloseHandle(handle); }
        }
        return done;
    }

    /// <summary>Alt süreçleri de "normalin altı" önceliğe alır (kökün önceliği sonradan değiştiği için çocuğa geçmez).</summary>
    public static void LowerPriority(Process root)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { ForEachDescendant(root, PROCESS_SET_INFORMATION, h => SetPriorityClass(h, BELOW_NORMAL_PRIORITY_CLASS)); }
        catch { /* öncelik düşürülemediyse dönüştürme yine de sürer */ }
    }

    private static bool CreatedAtOrAfter(uint pid, long rootCreated)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0) return false;
        try { return GetProcessTimes(handle, out var created, out _, out _, out _) && created >= rootCreated; }
        finally { CloseHandle(handle); }
    }

    internal const uint PROCESS_SUSPEND_RESUME = 0x0800;
    private const uint PROCESS_SET_INFORMATION = 0x0200;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(nint hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(nint hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(nint hProcess, out long creationTime, out long exitTime, out long kernelTime, out long userTime);

    [DllImport("kernel32.dll")]
    private static extern bool SetPriorityClass(nint hProcess, uint dwPriorityClass);
}

/// <summary>
/// Duraklat / devam et. Windows'ta NtSuspendProcess sürecin tüm iş parçacıklarını dondurur ve aynı işlem
/// alt süreçlere de uygulanır (bkz. <see cref="ProcessTree"/>); Linux ve macOS'ta SIGSTOP / SIGCONT kullanılır.
/// </summary>
public static class ProcessSuspender
{
    public static bool Suspend(Process p) => Apply(p, suspend: true);

    public static bool Resume(Process p) => Apply(p, suspend: false);

    private static bool Apply(Process p, bool suspend)
    {
        try
        {
            if (p.HasExited) return false;
            if (!OperatingSystem.IsWindows()) return Signal(p.Id, stop: suspend);

            var ok = (suspend ? NtSuspendProcess(p.Handle) : NtResumeProcess(p.Handle)) == 0;
            var children = ProcessTree.ForEachDescendant(p, ProcessTree.PROCESS_SUSPEND_RESUME,
                h => (suspend ? NtSuspendProcess(h) : NtResumeProcess(h)) == 0);
            return ok || children > 0;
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
