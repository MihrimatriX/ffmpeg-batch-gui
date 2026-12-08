using System.Globalization;
using System.IO;
using Avalonia;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Dil her şeyden önce seçilir: ekranlar, listeler, varsayılan adlar ve sağ tık menüsünün yazısı bu dille kurulur.
        // Sayı ve tarih biçimi de dile uyar (Türkçe 1,5 GB; İngilizce 1.5 GB).
        Loc.Use(JsonStore.ReadLanguage());
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = Loc.Culture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = Loc.Culture;

        // Kurulum paketinin çağırdığı, pencere açmayan komut (sağ tık menüsünü yaz ya da sil)
        if (ExplorerMenu.TryRunCommand(args) is { } exitCode) return exitCode;

        // Komut satırından, "Birlikte aç" ile ya da sağ tık menüsünden gelen dosya ve klasörler
        var files = args.Where(a => File.Exists(a) || Directory.Exists(a)).Select(Path.GetFullPath).ToList();

        // Uygulama zaten açıksa dosyalar ona yollanır ve bu kopya kapanır. Ulaşılamıyorsa (öteki kopya o an
        // kapanıyor olabilir) bu kopya olağan biçimde açılır.
        var instance = new SingleInstance(App.InstanceName);
        if (!instance.IsOwner)
        {
            WindowHelper.AllowForeground();
            if (instance.SendAsync(files, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult())
            {
                instance.Dispose();
                return 0;
            }
        }

        App.Instance = instance;
        App.StartupFiles = files;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
