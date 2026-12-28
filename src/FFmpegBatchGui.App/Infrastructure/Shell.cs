using System.Diagnostics;
using System.IO;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// Windows'un kendi programlarını açar. Programlar her zaman tam yoluyla verilir: yalnızca "shutdown" yazılsaydı Windows
/// onu önce geçerli klasörde arardı. Sağ tık menüsünden açılan uygulamanın geçerli klasörü videonun klasörüdür; oraya
/// konmuş sahte bir shutdown.exe çalıştırılabilirdi.
/// </summary>
public static class Shell
{
    private static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    private static readonly string ShutdownExe = Path.Combine(Environment.SystemDirectory, "shutdown.exe");

    /// <summary>Dosyayı Gezgin'de, seçili olarak gösterir.</summary>
    public static void Reveal(string file) => Process.Start(new ProcessStartInfo(Explorer, $"/select,\"{file}\"") { UseShellExecute = false });

    /// <summary>shutdown.exe'yi penceresiz çalıştırır.</summary>
    public static void Shutdown(string arguments) => Process.Start(new ProcessStartInfo(ShutdownExe, arguments) { CreateNoWindow = true, UseShellExecute = false });
}
