using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>
/// Ayarlar'daki "Güncellemeler" kartı. Yeni sürüm arka planda iner; dosyalar uygulama yeniden açılırken değişir
/// (bkz. <see cref="AppUpdater"/>), bu yüzden süren bir dönüştürme hiçbir zaman kesilmez.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly AppUpdater? _updater;

    public UpdateViewModel(AppServices services, INavigator nav)
    {
        _services = services;
        _nav = nav;
        if (AppUpdater.ParseRelease(AppServices.Version) is not { } current)
            _status = Loc.T("Bu kopya elle derlenmiş; yalnızca yayımlanan sürümler kendini günceller.");
        else if (!AppPaths.IsPortable)
            _status = Loc.T("Uygulamanın klasörüne yazılamadığı için güncelleme kurulamaz. Yeni sürümü indirme sayfasından alabilirsiniz.");
        else
        {
            var http = new HttpClient { MaxResponseContentBufferSize = 64 * 1024 };
            // GitHub adsız istemcileri reddeder; kişisel bilgi içermeyen genel bir ad gönderilir.
            http.DefaultRequestHeaders.UserAgent.ParseAdd("FFmpegBatchGui");
            _updater = new AppUpdater(http, current, AppPaths.Updates);
        }
    }

    /// <summary>Yeni sürüm indirildi, kurulmaya hazır.</summary>
    public event Action<Version>? Ready;
    /// <summary>Uygulama kapanıp yeniden açılsın.</summary>
    public event Action? RestartRequested;

    public bool Supported => _updater is not null;

    [ObservableProperty] private string _status = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanCheck))] private bool _isBusy;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanCheck))] private bool _isReady;
    [ObservableProperty] private double _percent;
    [ObservableProperty] private bool _sizeKnown;

    public bool CanCheck => Supported && !IsBusy && !IsReady;

    public bool AutoUpdate
    {
        get => _services.Settings.AutoUpdate;
        set
        {
            if (value == _services.Settings.AutoUpdate) return;
            _services.Settings.AutoUpdate = value;
            _services.SaveSettings();
            OnPropertyChanged();
            if (value) _ = RunAsync(manual: false);
            else if (IsReady)
            {
                // İndirilmiş sürüm bir sonraki açılışta kurulurdu; kapatan kişi bunu istemiyor.
                _updater?.Discard();
                IsReady = false;
                Status = "";
            }
        }
    }

    /// <summary>Açılışta ve günde bir kez çağrılır; ayar kapalıysa hiçbir yere bağlanmaz.</summary>
    public Task CheckQuietlyAsync() => _services.Settings.AutoUpdate ? RunAsync(manual: false) : Task.CompletedTask;

    [RelayCommand] private Task CheckForUpdate() => RunAsync(manual: true);

    [RelayCommand]
    public void RestartToUpdate()
    {
        if (_services.Engine.IsRunning)
            _nav.ShowBanner(Loc.T("Dönüştürme sürüyor. Yeni sürüm, uygulama kapanıp yeniden açılınca kurulur."));
        else RestartRequested?.Invoke();
    }

    private async Task RunAsync(bool manual)
    {
        if (_updater is null || IsBusy || IsReady) return;
        IsBusy = true;
        SizeKnown = false;
        Percent = 0;
        Status = Loc.T("Yeni sürüm aranıyor…");
        // Bağlantı asılı kalırsa denetim sonsuza dek "sürüyor" görünmesin.
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        try
        {
            var update = await _updater.CheckAsync(limit.Token);
            if (update is null)
            {
                Status = Loc.T("En yeni sürümü kullanıyorsunuz.");
                return;
            }
            // Bir kez kurulamamış sürüm kendiliğinden yeniden denenmez; yoksa her açılışta baştan inerdi.
            if (!manual && _updater.HasFailed(update.Version))
            {
                Status = Loc.T("Sürüm {0} kurulamadı; eski sürümle devam ediliyor. Yeniden deneyebilir ya da indirme sayfasından kurabilirsiniz.", update.Version);
                return;
            }

            // Progress<T> oluşturulduğu iş parçacığına (arayüz) geri döner.
            var progress = new Progress<InstallProgress>(p =>
            {
                if (!IsBusy) return;
                SizeKnown = p.Fraction is not null;
                Percent = (p.Fraction ?? 0) * 100;
                Status = Loc.T("Sürüm {0} indiriliyor…", update.Version);
            });
            await _updater.DownloadAsync(update, progress, limit.Token);
            IsReady = true;
            Status = Loc.T("Sürüm {0} indirildi ve doğrulandı. Uygulama yeniden açılınca kurulur.", update.Version);
            Ready?.Invoke(update.Version);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = Loc.T("Güncelleme alınamadı: ") + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
