using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>
/// "Önizleme" sayfası: seçili dosyanın istenen anından kısa bir örnek şimdiki ayarlarla kodlanır; kaynağın karesi
/// ile kodlanmış kare yan yana (bölme çizgisiyle) gösterilir. Kuyruk beklemeden "bu kalite yeter mi, kırpma doğru
/// mu, filigran yerinde mi" sorularına cevap verir.
/// </summary>
public sealed partial class PreviewViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly JobViewModel _row;
    private readonly Action? _openSettings;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private CancellationTokenSource? _cts;
    private int _generation;
    private CropRect? _crop;
    private bool _cropSearched;

    public PreviewViewModel(AppServices services, INavigator nav, JobViewModel row, Action? openSettings = null)
    {
        _services = services;
        _nav = nav;
        _row = row;
        _openSettings = openSettings;

        UpdateBounds(resetPosition: true);
        // Kaydırıcı sürüklenirken her adımda kodlama başlamasın: el durunca bir kez.
        _debounce.Tick += async (_, _) => await RenderAsync();
    }

    private bool _suppressSeek;

    private void UpdateBounds(bool resetPosition)
    {
        var media = _row.Job.Media;
        var total = media?.Duration.TotalSeconds ?? 0;
        var s = _row.Job.Settings;
        var min = Math.Clamp(s.TrimStart ?? 0, 0, Math.Max(0, total));
        var max = Math.Max(min, s.TrimEnd is > 0 ? Math.Min(s.TrimEnd.Value, total) : total);
        Minimum = min;
        Maximum = max;
        _suppressSeek = true;
        try
        {
            Position = resetPosition ? Math.Round(min + (max - min) / 2, 1) : Math.Clamp(Position, min, max);
        }
        finally { _suppressSeek = false; }
        OnPropertyChanged(nameof(CanSeek));
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(StepBackLabel));
        OnPropertyChanged(nameof(StepForwardLabel));
    }

    /// <summary>Ayarlar sayfasından geri dönüldüğünde yeni ayarlarla önizlemeyi yeniler.</summary>
    public void RefreshFromJob()
    {
        _cropSearched = false;
        _crop = null;
        UpdateBounds(resetPosition: false);
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(CanOpenSettings));
        _ = RenderAsync();
    }

    public string Title => Loc.T("{0} önizlemesi", _row.FileName);
    public string Subtitle => Loc.T("Ön ayar: {0} · {1}", _row.PresetName, _row.ToText);
    public bool CanOpenSettings => _openSettings is not null && _row.CanEdit;
    /// <summary>Kaydırıcının uçları: dönüştürülecek aralık (kesim varsa o kadar).</summary>
    [ObservableProperty] private double _minimum;
    [ObservableProperty] private double _maximum;
    public bool CanSeek => Maximum - Minimum > 0.5;
    private double StepSeconds => (Maximum - Minimum) switch { > 1800 => 30, > 300 => 10, _ => 5 };
    public string StepBackLabel => Loc.T("−{0} sn", (int)StepSeconds);
    public string StepForwardLabel => Loc.T("+{0} sn", (int)StepSeconds);

    /// <summary>Kaynaktaki an (sn).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PositionText))] private double _position;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFrames))] private ImageSource? _before;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFrames))] private ImageSource? _after;
    [ObservableProperty] private bool _isBusy;
    /// <summary>Çalışırken ne yapıldığı, bitince boş; olmadıysa nedeni.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasStatus))] private string _status = "";
    /// <summary>Örneğin ölçüleri: boyut, bu sahnenin bit hızı, kodlayıcı.</summary>
    [ObservableProperty] private string _info = "";

    public bool HasFrames => Before is not null && After is not null;
    public bool HasStatus => Status.Length > 0;
    public string PositionText => Clock(Position) + " / " + Clock(Maximum);

    partial void OnPositionChanged(double value)
    {
        if (_suppressSeek) return;
        _debounce.Stop();
        _debounce.Start();
    }

    [RelayCommand]
    private void StepBack()
    {
        if (!CanSeek) return;
        Position = Math.Max(Minimum, Math.Round(Position - StepSeconds, 1));
    }

    [RelayCommand]
    private void StepForward()
    {
        if (!CanSeek) return;
        Position = Math.Min(Maximum, Math.Round(Position + StepSeconds, 1));
    }

    [RelayCommand]
    private void OpenSettings() => _openSettings?.Invoke();

    [RelayCommand]
    private void CancelRender()
    {
        Cancel();
        Status = "";
    }

    [RelayCommand]
    private void Back()
    {
        Cancel();
        _nav.GoBack();
    }

    /// <summary>Süren önizlemeyi bırakır (sayfadan çıkılırken ya da yenisi başlarken).</summary>
    public void Cancel()
    {
        _debounce.Stop();
        _generation++;
        _cts?.Cancel();
        _cts = null;
        IsBusy = false;
    }

    /// <summary>
    /// Kaynağı taşıyacak iş sürerken örnek kodlanmaz: örnek kaynağı açık tutar ve biten çıktı yerine konamazdı.
    /// Sırada bekleyen işin önizlemesi serbesttir; iş başlarsa süren örnek bırakılır.
    /// </summary>
    private string? SourceWillMove => _row.Job.Status is JobStatus.Running or JobStatus.Paused && _row.MovesSource
        ? Loc.T("Bu iş bitince kaynak dosya taşınacak. Dönüştürmeyi bozmamak için önizlemeyi iş bitince yenileyin.")
        : null;

    [RelayCommand]
    public async Task RenderAsync()
    {
        Cancel();
        var generation = _generation;
        var cts = _cts = new CancellationTokenSource();

        if (_services.Locator.FFmpeg is not { } ffmpeg)
        {
            Status = Loc.T("FFmpeg bulunamadı. Ayarlar ekranından indirebilir ya da klasörünü seçebilirsiniz.");
            return;
        }
        if (_row.Request("onizleme") is not { } request)
        {
            Status = Loc.T("Dosya henüz analiz edilmedi.");
            return;
        }
        if ((SourceWillMove ?? PreviewBuilder.Unavailable(request)) is { } reason)
        {
            Status = reason;
            return;
        }

        void OnJobChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(ConversionJob.Status)) return;
            _debounce.Dispatcher.BeginInvoke(() =>      // durum motorun iş parçacığından değişir
            {
                if (generation != _generation || SourceWillMove is not { } started) return;
                Cancel();
                Status = started;
            });
        }
        _row.Job.PropertyChanged += OnJobChanged;

        IsBusy = true;
        Status = Loc.T("Örnek kodlanıyor…");
        var dir = AppPaths.TempPath("ffbatch_onizleme_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var media = request.Media;
            string? list = null;
            if (media.IsMerged)
            {
                list = Path.Combine(dir, "liste.txt");
                // BOM yazılmaz: liste ayrıştırıcısı ilk satırı tanımaz.
                await File.WriteAllTextAsync(list, MergePlan.ListFile(media.Parts.Select(p => p.Path)), new System.Text.UTF8Encoding(false), cts.Token);
            }
            // Otomatik kırpma asıl işte kodlamadan önce aranır; önizleme de aynı kadrajı göstersin. Bir kez aranır.
            if (request.Settings.Picture.AutoCrop && !_cropSearched)
            {
                Status = Loc.T("Siyah bantlar aranıyor…");
                _crop = await Analyzers.DetectCropAsync(ffmpeg, media, cts.Token, list);
                if (generation != _generation) return;
                _cropSearched = true;
                Status = Loc.T("Örnek kodlanıyor…");
            }
            request = request with { ConcatList = list, Crop = request.Settings.Picture.AutoCrop ? _crop : null };

            string? problem = null;
            var frames = await PreviewBuilder.RenderAsync(request, Position, dir,
                async (args, ct) =>
                {
                    var (code, _, err) = await ProcessRunner.CaptureAsync(ffmpeg, ["-hide_banner", "-nostats", "-y", .. args], ct, TimeSpan.FromMinutes(3));
                    return (code, err);
                },
                cts.Token, message => problem = message);
            if (generation != _generation) return;      // bu arada yenisi istendi ya da sayfadan çıkıldı
            if (frames is null)
            {
                Status = problem ?? Loc.T("Önizleme oluşturulamadı.");
                return;
            }

            var after = Load(frames.AfterPath);
            Before = Load(frames.BeforePath);
            After = after;
            Info = Describe(request, frames, after);
            Status = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            if (generation == _generation) Status = Loc.T("Önizleme oluşturulamadı: ") + ex.Message;
        }
        finally
        {
            _row.Job.PropertyChanged -= OnJobChanged;
            if (generation == _generation) IsBusy = false;
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string Describe(BuildRequest request, PreviewFrames frames, BitmapSource after)
    {
        var video = request.Settings.Video;
        var parts = new List<string>
        {
            $"{after.PixelWidth}×{after.PixelHeight}",
            Loc.T("bu sahnede görüntü ≈ {0} kbps", Format.Number(frames.Kbps, "#,0")),
            request.Encoder?.DisplayName ?? ""
        };
        var scale = QualityScale.For(request.Encoder);
        switch (video.RateControl)
        {
            case RateControl.ConstantQuality when scale is not null:
                parts.Add($"{scale.Label} {video.Quality}");
                break;
            case RateControl.TargetQuality when scale is not null:
                parts.Add(Loc.T("hedef kalite kodlamadan önce ölçülür; önizleme başlangıç değeriyle ({0} {1}) yapıldı", scale.Label, video.Quality));
                break;
            case RateControl.AverageBitrate:
                parts.Add(Loc.T("hedef {0} kbps", Format.Number(video.BitrateKbps, "#,0")));
                break;
            case RateControl.TargetSize:
                parts.Add(Loc.T("hedef boyut {0} MB", Format.Number(video.TargetSizeMb)));
                break;
        }
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    /// <summary>Resmi belleğe alır: dosya hemen silinebilsin ve aynı adla yeniden yazılan resim eski haliyle gelmesin.</summary>
    private static BitmapSource Load(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
