using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
    // Zayıf tablo: "Tüm ayarlar" gibi her açılışta yeniden oluşturulan sayfalar kapanınca görünümleriyle birlikte toplanır.
    private readonly ConditionalWeakTable<object, FrameworkElement> _views = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? null : _views.GetValue(value, Create);

    private static FrameworkElement Create(object page)
    {
        FrameworkElement view = page switch
        {
            QueueViewModel => new QueueView(),
            SettingsViewModel => new SettingsView(),
            PreviewViewModel => new PreviewView(),
            CompareViewModel => new CompareView(),
            ExportViewModel => new ExportView(),
            PresetsViewModel => new PresetsView(),
            HistoryViewModel => new HistoryView(),
            AppSettingsViewModel => new AppSettingsView(),
            _ => new ContentPresenter { Content = page }
        };
        view.DataContext = page;
        return view;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
