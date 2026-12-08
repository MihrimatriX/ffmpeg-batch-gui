using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>Avalonia'nın sunmadığı birkaç yerel Windows işi: görev çubuğunda ilerleme, yanıp sönme, öne geçme izni, uyku.</summary>
public static class WindowHelper
{
    private static nint Handle(Window window) => window.TryGetPlatformHandle()?.Handle ?? 0;

    // ------------------------------------------------------------ görev çubuğu düğmesindeki ilerleme

    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(nint hwnd);
        void DeleteTab(nint hwnd);
        void ActivateTab(nint hwnd);
        void SetActiveAlt(nint hwnd);
        void MarkFullscreenWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(nint hwnd, ulong completed, ulong total);
        void SetProgressState(nint hwnd, int flags);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class TaskbarList;

    private static ITaskbarList3? _taskbar;

    /// <summary>
    /// Görev çubuğu düğmesinde genel ilerleme: dönüştürme yokken boş, çalışırken yeşil, duraklatılınca sarı.
    /// Gezgin çalışmıyorsa (ör. sunucu çekirdeği) sessizce hiçbir şey yapmaz.
    /// </summary>
    public static void SetTaskbarProgress(Window window, bool running, bool paused, double progress)
    {
        var hwnd = Handle(window);
        if (hwnd == 0) return;
        try
        {
            if (_taskbar is null)
            {
                _taskbar = (ITaskbarList3)new TaskbarList();
                _taskbar.HrInit();
            }
            const int none = 0, normal = 2, pausedState = 8;
            _taskbar.SetProgressState(hwnd, !running ? none : paused ? pausedState : normal);
            if (running) _taskbar.SetProgressValue(hwnd, (ulong)(Math.Clamp(progress, 0, 1) * 1000), 1000);
        }
        catch (COMException) { }
        catch (InvalidCastException) { }
    }

    // ------------------------------------------------------------ yanıp sönme, öne geçme, uyku

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO { public uint cbSize; public nint hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO info);

    /// <summary>Uygulama arka plandayken görev çubuğu düğmesini yanıp söndürür.</summary>
    public static void Flash(Window window)
    {
        if (window.IsActive) return;
        var info = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = Handle(window),
            dwFlags = 3 | 12, // FLASHW_ALL | FLASHW_TIMERNOFG
            uCount = 5
        };
        FlashWindowEx(ref info);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>
    /// Windows, arka plandaki bir programın kendini öne almasına izin vermez. İkinci kez açılan kopya (kullanıcının
    /// az önce başlattığı, öne geçme hakkı olan süreç) bu hakkı çalışan kopyaya devreder; o da penceresini öne alabilir.
    /// </summary>
    public static void AllowForeground() => AllowSetForegroundWindow(-1 /* ASFW_ANY */);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    public static void Sleep() => SetSuspendState(false, false, false);
}
