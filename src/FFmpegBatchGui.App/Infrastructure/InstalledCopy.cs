using FFmpegBatchGui.Core.Processes;
using Microsoft.Win32;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// Kurulum paketinin Windows'a yazdığı kayıt (Ayarlar › Uygulamalar). Uygulama kendini kurulum paketini çalıştırmadan
/// yenilediği için oradaki sürüm numarası eski kalırdı.
/// </summary>
public static class InstalledCopy
{
    /// <summary>installer/FFmpegBatchGui.iss içindeki AppId ve Inno Setup'ın eklediği "_is1".</summary>
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{8C1B3E0E-5B0A-4E0B-9C59-6C7F2B6D4A11}_is1";

    /// <summary>Kayıt bu kopyaya aitse sürümünü düzeltir; taşınabilir kopyada ve elle derlenende hiçbir şey yapmaz.</summary>
    public static void SyncVersion(string version)
    {
        if (AppUpdater.ParseRelease(version) is null) return;
        using var key = Registry.CurrentUser.OpenSubKey(Key, writable: true);
        if (key?.GetValue("InstallLocation") is not string folder
            || !string.Equals(folder.TrimEnd('\\'), AppPaths.Root, StringComparison.OrdinalIgnoreCase)
            || key.GetValue("DisplayVersion") as string == version) return;
        key.SetValue("DisplayVersion", version);
    }
}
