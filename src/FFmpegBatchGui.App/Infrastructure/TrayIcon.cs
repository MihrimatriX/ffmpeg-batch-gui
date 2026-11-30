using System.ComponentModel;
using System.Windows;
using FFmpegBatchGui.App.ViewModels;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// Bildirim alanındaki (sistem tepsisi) simge. Üstüne gelince ilerlemeyi gösterir, tıklanınca pencereyi açar,
/// sağ tıkta kısa bir menü sunar ve kuyruk bitince Windows bildirimi gösterir.
/// <para>
/// WPF'te tepsi simgesi yoktur; WinForms'un <see cref="Forms.NotifyIcon"/>'u kullanılır (ek paket gerekmez,
/// Windows 10/11'de balon ipucu bildirim olarak gösterilir). Ne gösterileceğine <see cref="MainViewModel"/>
/// karar verir; bu sınıf yalnızca onu Windows'a taşır.
/// </para>
/// </summary>
public sealed class TrayIcon : IDisposable
{
    /// <summary>Windows'un simge ipucu için kabul ettiği en uzun metin.</summary>
    public const int MaxTextLength = 127;

    private readonly Forms.NotifyIcon _icon = new();
    private readonly Forms.ContextMenuStrip _menu = new();
    private readonly Drawing.Icon? _image;
    private Drawing.Font? _bold;
    private readonly MainViewModel _main;
    private readonly Action _show;
    private readonly Action _exit;
    private readonly Func<bool> _windowActive;

    /// <param name="show">Pencereyi gösterir ve öne getirir.</param>
    /// <param name="exit">Uygulamadan çıkar (dönüştürme sürüyorsa pencere onay ister).</param>
    /// <param name="windowActive">Pencere görünür ve önde mi; öyleyse bildirim gösterilmez (bant zaten ekranda).</param>
    public TrayIcon(MainViewModel main, Action show, Action exit, Func<bool> windowActive)
    {
        _main = main;
        _show = show;
        _exit = exit;
        _windowActive = windowActive;

        _image = LoadIcon();
        _icon.Icon = _image ?? Drawing.SystemIcons.Application;
        _icon.ContextMenuStrip = _menu;
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) _show(); };
        _icon.BalloonTipClicked += (_, _) => _show();
        _menu.Opening += OnMenuOpening;

        _main.PropertyChanged += OnMainChanged;
        _main.ToastRequested += Show;
        _main.TraySettingsChanged += Apply;
        UpdateText();
        Apply();
    }

    /// <summary>Simge şu anda bildirim alanında mı. Pencere ancak bu doğruyken tepsiye gizlenir.</summary>
    public bool IsVisible => _icon.Visible;

    /// <summary>Simgenin üstüne gelince görünen metin.</summary>
    public string Text => _icon.Text;

    /// <summary>Ayar değiştiyse simgeyi gösterir ya da kaldırır.</summary>
    public void Apply() => _icon.Visible = _main.TrayEnabled;

    /// <summary>Menüyü o anki duruma göre kurar ve satırlarını döndürür (ayırıcılar boş metinle).</summary>
    public IReadOnlyList<string> RebuildMenu()
    {
        // Eski satırlar yalnızca listeden çıkarılırsa pencere tutamaçları sızar.
        while (_menu.Items.Count > 0)
        {
            var old = _menu.Items[0];
            _menu.Items.RemoveAt(0);
            old.Dispose();
        }
        foreach (var item in _main.TrayMenu(_show, _exit))
        {
            if (item.IsSeparator)
            {
                _menu.Items.Add(new Forms.ToolStripSeparator());
                continue;
            }
            var run = item.Run!;
            var entry = new Forms.ToolStripMenuItem(item.Text) { Enabled = item.Enabled };
            if (item.Default) entry.Font = _bold ??= new Drawing.Font(entry.Font, Drawing.FontStyle.Bold);
            entry.Click += (_, _) => run();
            _menu.Items.Add(entry);
        }
        return _menu.Items.Cast<Forms.ToolStripItem>().Select(i => i is Forms.ToolStripSeparator ? "" : i.Text ?? "").ToList();
    }

    /// <summary>Windows bildirimi gösterir. Simge kapalıysa ya da pencere zaten öndeyse gösterilmez.</summary>
    public void Show(TrayToast toast)
    {
        if (!_icon.Visible || (!toast.EvenWhenActive && _windowActive())) return;
        _icon.ShowBalloonTip(5000, toast.Title, toast.Text, toast.Warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        RebuildMenu();
        // Boş menü açılmak istenince WinForms açılışı kendiliğinden iptal eder; satırlar şimdi eklendi.
        e.Cancel = false;
    }

    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.TrayText) or null or "") UpdateText();
    }

    private void UpdateText()
    {
        var text = _main.TrayText;
        _icon.Text = text.Length > MaxTextLength ? text[..(MaxTextLength - 1)] + "…" : text;
    }

    private static Drawing.Icon? LoadIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/FFmpegBatchGui;component/Assets/app.ico"));
            if (resource is null) return null;
            using var stream = resource.Stream;
            return new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        }
        catch (Exception ex) when (ex is System.IO.IOException or ArgumentException or Win32Exception)
        {
            return null;     // simge okunamadıysa Windows'un genel uygulama simgesi kullanılır
        }
    }

    public void Dispose()
    {
        _main.PropertyChanged -= OnMainChanged;
        _main.ToastRequested -= Show;
        _main.TraySettingsChanged -= Apply;
        // Önce gizlenmezse simge, fare üstüne gelene kadar tepside "hayalet" olarak kalır.
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _bold?.Dispose();
        _image?.Dispose();
    }
}
