using System.Globalization;
using System.Windows.Data;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>XAML'den {x:Static} ile kullanılan küçük bool → metin dönüştürücüleri.</summary>
public static class Glyphs
{
    public static IValueConverter PauseResume { get; } = new BoolText("", "");
    public static IValueConverter PauseResumeLabel { get; } = new BoolText("Devam et", "Duraklat");
    public static IValueConverter CommandLabel { get; } = new BoolText("FFmpeg komutunu gizle", "FFmpeg komutunu göster");

    private sealed class BoolText(string whenTrue, string whenFalse) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? whenTrue : whenFalse;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
