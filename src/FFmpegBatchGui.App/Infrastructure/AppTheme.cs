using Avalonia;
using Avalonia.Styling;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// Koyu ve açık görünüm. Renkler Palette.axaml'de iki tema sözlüğünde durur (anahtarları aynıdır); ekranlar onları
/// DynamicResource ile okur, tema değişince açık pencereler yeniden kurulmadan renk değiştirir. "Windows ile aynı"
/// seçiliyse Avalonia Windows'un uygulama rengi ayarını kendisi izler.
/// </summary>
public static class AppTheme
{
    public static void Apply(ThemeChoice choice)
    {
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = choice switch
        {
            ThemeChoice.Light => ThemeVariant.Light,
            ThemeChoice.System => ThemeVariant.Default,
            _ => ThemeVariant.Dark
        };
    }

    /// <summary>Şu an gösterilen görünüm koyu mu.</summary>
    public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
}
