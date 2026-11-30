using System.IO;
using System.Windows;
using FFmpegBatchGui.Core.Models;
using Microsoft.Win32;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// Koyu ve açık görünüm. Renkler iki sözlükte durur (Colors.Dark.xaml ve Colors.Light.xaml; anahtarları aynıdır)
/// ve ekranlar onları DynamicResource ile okur: sözlük değişince açık pencereler yeniden kurulmadan renk değiştirir.
/// Windows'un hazır denetimleri (açılır liste, kaydırma çubuğu, menü, ipucu) için Fluent temasının kipi de
/// aynı anda değişir; ikisi hep aynı kararı izler.
/// </summary>
public static class AppTheme
{
    private const string PalettePrefix = "Themes/Colors.";
    private static ThemeChoice _choice = ThemeChoice.Dark;
    private static bool _watching;

    /// <summary>Şu an yüklü palet koyu mu.</summary>
    public static bool IsDark { get; private set; } = true;

    /// <summary>Seçimi uygular. "Windows ile aynı" seçiliyse Windows'un ayarı okunur ve değiştikçe izlenir.</summary>
    public static void Apply(ThemeChoice choice)
    {
        _choice = choice;
        Watch(choice == ThemeChoice.System);
        Load(choice switch
        {
            ThemeChoice.Light => false,
            ThemeChoice.System => SystemPrefersDark(),
            _ => true
        });
    }

    /// <summary>Uygulama kapanırken Windows ayarını izlemeyi bırakır (statik olay aboneliği geride kalmasın).</summary>
    public static void StopWatching() => Watch(false);

    /// <summary>
    /// Windows'ta "uygulama kipi" koyu mu (Ayarlar › Kişiselleştirme › Renkler). Değer okunamıyorsa açık sayılır:
    /// bu ayarı tanımayan eski Windows'larda uygulamalar açık renklidir.
    /// </summary>
    public static bool SystemPrefersDark()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", null) is int light
                   && light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Load(bool dark)
    {
        if (Application.Current is not { } app) return;

        // App.xaml'deki ThemeMode="Dark" ile aynı özellik (deneysel API; WPF0001 proje dosyasında susturulur).
        var mode = dark ? ThemeMode.Dark : ThemeMode.Light;
        if (app.ThemeMode != mode) app.ThemeMode = mode;

        SwapPalette(app.Resources, dark);
        IsDark = dark;
        // Başlık çubuğunun çerçevesi ve Mica arka planı da aynı kipe geçer.
        foreach (Window window in app.Windows) WindowHelper.SetDarkFrame(window, dark);
    }

    /// <summary>
    /// Uygulamanın kendi palet sözlüğünü yerinde değiştirir. Öteki sözlüklere (Fluent teması, Theme.xaml) dokunulmaz;
    /// palet, kaynağının adından bulunur, çünkü Fluent teması kip değişirken kendi sözlüğünü ekleyip çıkarabilir.
    /// </summary>
    private static void SwapPalette(ResourceDictionary resources, bool dark)
    {
        var file = dark ? "Colors.Dark.xaml" : "Colors.Light.xaml";
        var merged = resources.MergedDictionaries;
        for (var i = 0; i < merged.Count; i++)
        {
            var source = merged[i].Source?.OriginalString ?? "";
            if (!source.Contains(PalettePrefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!source.EndsWith(file, StringComparison.OrdinalIgnoreCase)) merged[i] = Palette(file);
            return;
        }
        merged.Add(Palette(file));
    }

    private static ResourceDictionary Palette(string file) =>
        new() { Source = new Uri("pack://application:,,,/FFmpegBatchGui;component/Themes/" + file) };

    private static void Watch(bool on)
    {
        if (on == _watching) return;
        _watching = on;
        if (on) SystemEvents.UserPreferenceChanged += OnSystemChanged;
        else SystemEvents.UserPreferenceChanged -= OnSystemChanged;
    }

    /// <summary>Windows ayarı değişti. Olay başka bir iş parçacığından gelebilir; arayüz iş parçacığına taşınır.</summary>
    private static void OnSystemChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_choice != ThemeChoice.System) return;
            var dark = SystemPrefersDark();
            if (dark != IsDark) Load(dark);
        });
}
