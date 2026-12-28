using CommunityToolkit.Mvvm.ComponentModel;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>Segment, çip ve açılır listelerde gösterilen seçenek.</summary>
public sealed record OptionItem(string Label, object? Value, string? Hint = null)
{
    public override string ToString() => Label;
}

/// <summary>
/// Ön ayarların gruplanmış görünümü. Görünüm modelinde bir kez kurulur ve ekranlar ona bağlanır.
/// <para>
/// Gruplama eskiden ekranın kaynaklarındaki bir CollectionViewSource ile yapılıyordu. Sayfa değişince ekran görsel
/// ağaçtan çıkar, kaynaktaki bağlama veri bağlamını yitirir ve geri dönüldüğünde liste yeni bir görünümle baştan
/// kurulurdu; seçili öğe o görünümde "bulunamaz" ve açılır liste boş kalırdı (seçim modelde dururken).
/// </para>
/// </summary>
public static class Grouping
{
    public static System.ComponentModel.ICollectionView ByGroup(System.Collections.ObjectModel.ObservableCollection<Core.Models.Preset> presets)
    {
        var view = new System.Windows.Data.ListCollectionView(presets);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(Core.Models.Preset.Group)));
        return view;
    }

    /// <summary>
    /// Listeyi kitaplıktaki ön ayarlarla eşitler: olmayanı çıkarır, yeniyi ekler, sırayı düzeltir. Liste boşaltılıp
    /// baştan doldurulmaz; boşaltıldığı an açılır liste seçimini bırakır ve aynı öğe geri gelse de yeniden seçmez
    /// (ön ayar kutusu, başka bir sayfaya gidip dönünce boş görünüyordu). Adı ya da grubu değişen ön ayarların
    /// yeniden çizilmesi için görünüm yenilenir; öğeler yerinde durduğundan seçim korunur.
    /// </summary>
    public static void Sync(System.Collections.ObjectModel.ObservableCollection<Core.Models.Preset> presets,
        IReadOnlyList<Core.Models.Preset> wanted, System.ComponentModel.ICollectionView view)
    {
        if (!presets.SequenceEqual(wanted))
        {
            for (var i = presets.Count - 1; i >= 0; i--)
                if (!wanted.Contains(presets[i])) presets.RemoveAt(i);
            for (var i = 0; i < wanted.Count; i++)
            {
                var at = presets.IndexOf(wanted[i]);
                if (at < 0) presets.Insert(i, wanted[i]);
                else if (at != i) presets.Move(at, i);
            }
        }
        view.Refresh();
    }
}

public interface ISearchable
{
    string SearchText { get; set; }
    string SearchPlaceholder { get; }
}

public interface INavigator
{
    void Navigate(object page);
    void NavigateByKey(string key);
    void GoBack();
    void SyncSearch();
    void ShowBanner(string message, BannerKind kind = BannerKind.Info, string? actionLabel = null, Action? action = null);
}

public static class NavigatorExtensions
{
    /// <summary>Metni panoya kopyalar ve sonucu bildirimle söyler.</summary>
    public static void Copy(this INavigator nav, string text, string successMessage)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
            nav.ShowBanner(successMessage, BannerKind.Success);
        }
        // Pano o anda başka bir uygulamada açıksa Windows reddeder; kullanıcı yeniden deneyebilir.
        catch (System.Runtime.InteropServices.COMException) { nav.ShowBanner(Loc.T("Pano şu anda kullanılamıyor; yeniden deneyin."), BannerKind.Warning); }
    }
}

public enum BannerKind { Info, Success, Warning }

/// <summary>Tepsi menüsünün bir satırı; <see cref="Run"/> yoksa ayırıcı çizgidir.</summary>
/// <param name="Default">Simgeye tıklanınca çalışan satır; menüde kalın yazılır.</param>
public sealed record TrayMenuItem(string Text, Action? Run, bool Enabled = true, bool Default = false)
{
    public static TrayMenuItem Separator { get; } = new("", null);
    public bool IsSeparator => Run is null;
}

/// <summary>Tepsi simgesinin göstereceği Windows bildirimi.</summary>
/// <param name="EvenWhenActive">Pencere öndeyken de gösterilir (pencerenin kendisi gizlenirken).</param>
public sealed record TrayToast(string Title, string Text, bool Warning, bool EvenWhenActive = false);

public sealed partial class FilterOption(string key, string label) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    [ObservableProperty] private int _count;
}

/// <summary>Bir sayfanın içindeki sekme (dosyanın sayfası: ayarlar, dosya bilgisi, günlük).</summary>
public sealed record PageTab(string Key, string Label);

public sealed record NavItem(string Key, string Label, string Glyph, string? ToolTip = null);
