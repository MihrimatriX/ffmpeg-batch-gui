using System.Globalization;
using System.Windows.Data;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>XAML'den {x:Static} ile kullanılan küçük bool → metin dönüştürücüleri.</summary>
public static class Glyphs
{
    public static IValueConverter PauseResume { get; } = new BoolText("", "");
    public static IValueConverter PauseResumeLabel { get; } = new BoolText(() => Loc.T("Devam et"), () => Loc.T("Duraklat"));
    public static IValueConverter PanelArrow { get; } = new BoolText("\uE70D", "\uE70E");
    public static IValueConverter PanelLabel { get; } = new BoolText(() => Loc.T("Ayrıntıları gizle"), () => Loc.T("Ayrıntıları göster"));

    /// <summary>Metin her dönüşümde sorulur: dönüştürücü bir kez kurulur ama yazı geçerli dilde gelmelidir.</summary>
    private sealed class BoolText(Func<string> whenTrue, Func<string> whenFalse) : IValueConverter
    {
        public BoolText(string whenTrue, string whenFalse) : this(() => whenTrue, () => whenFalse) { }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? whenTrue() : whenFalse();
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
