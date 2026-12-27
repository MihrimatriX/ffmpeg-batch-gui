using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// Uygulamaya gömülü başlık çubuğu için yerel Windows işleri:
/// koyu pencere çerçevesi, Windows 11 Mica arka planı, Snap Layouts (ekranı kapla düğmesi) ve
/// büyütülmüş pencerede ekran dışına taşmanın önlenmesi.
/// </summary>
public static class WindowHelper
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_MAINWINDOW = 2; // Mica

    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCMOUSELEAVE = 0x02A2;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int WM_NCLBUTTONUP = 0x00A2;
    private const int WM_NCMOUSEMOVE = 0x00A0;
    private const int HTMAXBUTTON = 9;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS margins);

    /// <summary>
    /// Pencere çerçevesi (ve onunla birlikte Mica arka planı) koyu mu açık mı çizilsin.
    /// Tema değişince açık pencerelere yeniden uygulanır.
    /// </summary>
    public static void SetDarkFrame(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;
        var value = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
    }

    /// <summary>Mica uygulanabildiyse true döner; o zaman kabuk arka planı yarı saydam yapılır.</summary>
    public static bool ApplyBackdrop(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return false;

        SetDarkFrame(window, AppTheme.IsDark);
        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

        // Mica: Windows 11 22H2 (22621) ve sonrası
        if (Environment.OSVersion.Version.Build < 22621) return false;

        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
        var backdrop = DWMSBT_MAINWINDOW;
        if (DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) != 0) return false;

        if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } target })
            target.BackgroundColor = Colors.Transparent;
        window.Background = Brushes.Transparent;
        return true;
    }

    /// <summary>
    /// Windows 11'de ekranı kapla düğmesinin üzerine gelince Snap Layouts menüsü açılsın diye
    /// o alan için HTMAXBUTTON döndürülür. Bu durumda WPF fare olaylarını almaz; tıklama ve
    /// üzerine gelme durumu burada elle işlenir.
    /// </summary>
    public static void EnableSnapLayouts(Window window, Button maximizeButton)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var source = HwndSource.FromHwnd(hwnd);
        if (source is null) return;

        bool IsOverMax(nint lParam)
        {
            if (!maximizeButton.IsVisible) return false;
            var x = (short)(lParam.ToInt64() & 0xFFFF);
            var y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
            try
            {
                var p = maximizeButton.PointFromScreen(new Point(x, y));
                return p.X >= 0 && p.Y >= 0 && p.X <= maximizeButton.ActualWidth && p.Y <= maximizeButton.ActualHeight;
            }
            catch (InvalidOperationException) { return false; }
        }

        source.AddHook((nint h, int msg, nint wParam, nint lParam, ref bool handled) =>
        {
            switch (msg)
            {
                case WM_NCHITTEST when IsOverMax(lParam):
                    maximizeButton.Tag = "hover";
                    handled = true;
                    return HTMAXBUTTON;
                case WM_NCHITTEST:
                    maximizeButton.Tag = null;
                    break;
                case WM_NCMOUSELEAVE:
                    maximizeButton.Tag = null;
                    break;
                case WM_NCMOUSEMOVE when wParam == HTMAXBUTTON:
                    handled = true;
                    break;
                case WM_NCLBUTTONDOWN when wParam == HTMAXBUTTON:
                    handled = true;
                    break;
                case WM_NCLBUTTONUP when wParam == HTMAXBUTTON:
                    window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                    handled = true;
                    break;
            }
            return 0;
        });
    }

    /// <summary>WindowChrome ile büyütülen pencere kenarlık kalınlığı kadar ekran dışına taşar; içeriği o kadar içeri al.</summary>
    public static Thickness MaximizedPadding()
    {
        var t = SystemParameters.WindowResizeBorderThickness;
        var f = SystemParameters.WindowNonClientFrameThickness;
        return new Thickness(t.Left + f.Left - 1, t.Top + 3, t.Right + f.Right - 1, t.Bottom + f.Bottom - 1);
    }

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
            hwnd = new WindowInteropHelper(window).Handle,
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

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    /// <summary>
    /// Kuyruk çalışırken Windows'un boşta kalınca bilgisayarı uyutmasını engeller; ekran yine kapanabilir. İstek onu yapan
    /// iş parçacığına bağlıdır: ikisi de arayüz iş parçacığından çağrılmalıdır. Uygulama kapanınca kendiliğinden kalkar.
    /// </summary>
    public static void KeepAwake(bool on) =>
        SetThreadExecutionState(on ? 0x80000001 /* ES_CONTINUOUS | ES_SYSTEM_REQUIRED */ : 0x80000000 /* ES_CONTINUOUS */);
}
