using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using FFmpegBatchGui.App.ViewModels;

namespace FFmpegBatchGui.App.Views;

/// <summary>
/// Sayfa görünüm modelini ekranına çevirir ve o ekranı saklar: aynı sayfaya dönüldüğünde aynı görünüm gösterilir.
/// <para>
/// Türe göre DataTemplate kullanılsaydı her sayfa değişiminde görünüm baştan kurulurdu: kaydırma konumu ve çoklu
/// seçim kaybolur, üstelik eski görünüm sökülmeden hemen önce yeni sayfayı veri bağlamı olarak görür ve
/// listelerdeki seçimi görünüm modeline "boş" diye geri yazar (ön ayar ve kuyruk seçimi böyle siliniyordu).
/// Burada her görünümün veri bağlamı bir kez, açıkça verilir ve sonra değişmez.
/// </para>
/// </summary>
public sealed class PageViewConverter : IValueConverter
{
    public static readonly PageViewConverter Instance = new();

    // Zayıf tablo: "Tüm ayarlar" gibi her açılışta yeniden oluşturulan sayfalar kapanınca görünümleriyle birlikte toplanır.
    private readonly ConditionalWeakTable<object, Control> _views = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? null : _views.GetValue(value, Create);

    private static Control Create(object page)
    {
        Control view = page switch
        {
            QueueViewModel => new QueueView(),
            SettingsViewModel => new SettingsView(),
            PreviewViewModel => new PreviewView(),
            ExportViewModel => new ExportView(),
            PresetsViewModel => new PresetsView(),
            HistoryViewModel => new HistoryView(),
            AppSettingsViewModel => new AppSettingsView(),
            _ => new ContentControl { Content = page }
        };
        view.DataContext = page;
        return view;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
