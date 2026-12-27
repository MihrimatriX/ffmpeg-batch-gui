using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>Puan şeridindeki bir çubuk.</summary>
public sealed record ScoreBar(double At, double Height, bool IsWorst, string Label);

/// <summary>
/// "Karşılaştır" sayfası: eski (kaynak) ve yeni video aynı anda, aynı karede oynar. Dosya bittiyse yeni taraf çıktının
/// kendisidir. Bitmediyse o andan birkaç saniye şimdiki ayarlarla kodlanıp döngüde oynatılır; dönüştürme sürüyorsa
/// bölüm, kodlamanın geldiği yeri izler.
/// </summary>
public sealed partial class CompareViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly INavigator _nav;
    private readonly JobViewModel _row;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly string _dir = AppPaths.TempPath("ffbatch_karsilastir_" + Guid.NewGuid().ToString("N"));
    private readonly List<ComparisonScore> _scores = [];
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _scoreCts;
    private ComparisonPair? _pair;
    private CropRect? _crop;
    private bool _cropSearched;
    private bool _suppressSeek;
    private bool _playAfterSeek;
    private bool _closed;
    private double _fps = 30;

    public CompareViewModel(AppServices services, INavigator nav, JobViewModel row)
    {
        _services = services;
        _nav = nav;
        _row = row;
        _following = CanFollow;
        _row.Job.PropertyChanged += OnJobChanged;
        // Kaydırıcı sürüklenirken her adımda ffmpeg başlamasın: el durunca bir kez.
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            _ = RunAsync(reload: false, play: _playAfterSeek);
        };
    }

    public string Title => Loc.T("{0} karşılaştırması", _row.FileName);

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFrames))] private WriteableBitmap? _before;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFrames))] private WriteableBitmap? _after;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PositionText))] [NotifyPropertyChangedFor(nameof(CanSeek))] private double _maximum;
    /// <summary>Çıktının zaman çizgisindeki an (sn).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PositionText))] private double _position;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PlayGlyph))] [NotifyPropertyChangedFor(nameof(PlayLabel))] private bool _isPlaying;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasStatus))] private string _status = "";
    [ObservableProperty] private string _info = "";
    [ObservableProperty] private string _afterLabel = "";
    /// <summary>0: yan yana, 1: üst üste, bölme çizgisiyle.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsSideBySide))] [NotifyPropertyChangedFor(nameof(IsSplit))] private int _layoutIndex;
    /// <summary>Dönüştürme sürerken gösterilen bölüm, kodlamanın geldiği yeri izlesin mi?</summary>
    [ObservableProperty] private bool _following;

    public bool HasFrames => Before is not null && After is not null;
    public bool HasStatus => Status.Length > 0;
    public bool IsSideBySide => LayoutIndex == 0;
    public bool IsSplit => LayoutIndex == 1;
    public bool CanSeek => Maximum > 0.5;
    public bool CanFollow => _row.Job.Status is JobStatus.Running or JobStatus.Paused;
    public string PositionText => Clock(Position) + " / " + Clock(Maximum);
    public string PlayGlyph => IsPlaying ? "\uE769" : "\uE768";
    public string PlayLabel => IsPlaying ? Loc.T("Duraklat") : Loc.T("Oynat");

    // ------------------------------------------------------------ oynatma

    public Task StartAsync() => RunAsync(reload: true, play: true);

    [RelayCommand]
    private Task PlayPause() => RunAsync(reload: false, play: !IsPlaying);

    [RelayCommand] private void StepBack() => Step(-1);
    [RelayCommand] private void StepForward() => Step(1);

    /// <summary>Bir kare ileri ya da geri; oynuyorsa durur.</summary>
    private void Step(int frames)
    {
        if (_pair is not { } pair || IsBusy) return;
        var last = Math.Max(pair.Offset, pair.End - 2 / _fps);
        SetPosition(Math.Clamp(Position + frames / _fps, pair.Offset, last));
        _ = RunAsync(reload: false, play: false);
    }

    partial void OnPositionChanged(double value)
    {
        if (_suppressSeek || _closed) return;
        // Kullanıcı başka bir yere bakmak istedi: kodlamanın geldiği yere geri çekilmez.
        Following = false;
        if (!_debounce.IsEnabled) _playAfterSeek = IsPlaying || IsBusy;
        _debounce.Stop();
        _debounce.Start();
    }

    partial void OnFollowingChanged(bool value)
    {
        if (value && !_closed && CanFollow) _ = RunAsync(reload: true, play: true);
    }

    private void SetPosition(double value)
    {
        _suppressSeek = true;
        try { Position = value; }
        finally { _suppressSeek = false; }
    }

    [RelayCommand]
    private void CancelWork()
    {
        StopPlayback();
        Status = "";
    }

    [RelayCommand]
    private void Back()
    {
        Cancel();
        _nav.GoBack();
    }

    /// <summary>Sayfadan çıkılıyor: süren her şey bırakılır, geçici dosyalar silinir.</summary>
    public void Cancel()
    {
        if (_closed) return;
        _closed = true;
        _row.Job.PropertyChanged -= OnJobChanged;
        StopPlayback();
        _scoreCts?.Cancel();
        _ = Task.Run(async () =>
        {
            // Kapatılan ffmpeg dosyayı birkaç yüz milisaniye daha açık tutabilir.
            for (var i = 0; i < 20 && Directory.Exists(_dir); i++)
            {
                try { Directory.Delete(_dir, recursive: true); return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                await Task.Delay(250).ConfigureAwait(false);
            }
        });
    }

    private void StopPlayback()
    {
        _debounce.Stop();
        _cts?.Cancel();
        _cts = null;
        IsBusy = false;
        IsPlaying = false;
    }

    private void OnJobChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConversionJob.Status)) _dispatcher.BeginInvoke(OnJobStatusChanged);
    }

    private void OnJobStatusChanged()
    {
        if (_closed) return;
        OnPropertyChanged(nameof(CanFollow));
        if (SourceWillMove is { } reason)
        {
            StopPlayback();
            StopScoring();
            _pair = null;
            Status = reason;
        }
        else if (_row.IsCompleted) _ = RunAsync(reload: true, play: true);
    }

    /// <summary>
    /// İş bitince kaynağı taşıyacak ya da yerine yazacaksa, dönüştürme sürerken kaynak burada açık tutulmaz: Windows açık
    /// dosyayı taşıtmaz ve iş, kodlama bittikten sonra başarısız olurdu.
    /// </summary>
    private string? SourceWillMove
    {
        get
        {
            var batch = _services.Settings.Batch.ForJob(_row.Job);
            return _row.IsActive && (batch.Source != SourceAction.Keep || (batch.Destination == DestinationMode.ReplaceSource && !_row.IsMerged))
                ? Loc.T("Bu iş bitince kaynak dosya taşınacak. Dönüştürmeyi bozmamak için karşılaştırma iş bitince açılır.")
                : null;
        }
    }

    private async Task RunAsync(bool reload, bool play)
    {
        if (_closed) return;
        StopPlayback();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        try
        {
            Status = "";
            if (reload || _pair is not { } current || Position < current.Offset - 0.001 || Position > current.End + 0.001)
            {
                IsBusy = true;
                var loaded = await LoadAsync(ct);
                ct.ThrowIfCancellationRequested();
                IsBusy = false;
                if (!loaded) return;
                Status = "";
            }
            if (play)
            {
                IsPlaying = true;
                await LoopAsync(ct);
            }
            // Durunca kare tam boyutta yeniden alınır; oynatırken küçültülmüş olabilir.
            if (_pair is { } pair) await ShowStillAsync(pair, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or Win32Exception)
        {
            if (ReferenceEquals(_cts, cts)) Status = Loc.T("Karşılaştırma yapılamadı: ") + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                IsBusy = false;
                IsPlaying = false;
            }
        }
    }

    /// <summary>Karşılaştırılacak ikiliyi hazırlar. Yapılamıyorsa nedenini <see cref="Status"/>'a yazar ve false döner.</summary>
    private async Task<bool> LoadAsync(CancellationToken ct)
    {
        if (_services.Locator.FFmpeg is not { } ffmpeg)
        {
            Status = Loc.T("FFmpeg bulunamadı. Ayarlar ekranından indirebilir ya da klasörünü seçebilirsiniz.");
            return false;
        }
        if (SourceWillMove is { } reason)
        {
            Status = reason;
            return false;
        }
        Directory.CreateDirectory(_dir);
        if (await PrepareAsync(ffmpeg, ct) is not { } request) return false;

        var total = VideoComparison.OutputSeconds(request);
        SetPosition(Math.Clamp(Position, 0, total));
        // Kaydırıcı yeni sınırı alırken değerini kendisi kırpabilir; bu bir arama sayılmaz.
        _suppressSeek = true;
        try { Maximum = total; }
        finally { _suppressSeek = false; }

        if (_row.IsCompleted)
        {
            if (_row.Job.OutputPath is not { } output || !File.Exists(output))
            {
                Status = Loc.T("Çıktı dosyası bulunamadı; taşınmış ya da silinmiş olabilir.");
                return false;
            }
            Status = Loc.T("Kareler eşleniyor…");
            SetPair(await VideoComparison.AlignAsync(new ComparisonPair(request, output, 0, total), Tool(ffmpeg), ct));
            return true;
        }

        Status = Loc.T("Bölüm şimdiki ayarlarla kodlanıyor…");
        var at = Following && CanFollow ? VideoComparison.EncodingPosition(request, _row.Job.Progress) : Position;
        var (pair, problem) = await EncodeAsync(ffmpeg, request, at, ct);
        ct.ThrowIfCancellationRequested();
        if (pair is null)
        {
            Status = Loc.T("Bölüm kodlanamadı: ") + problem;
            return false;
        }
        SetPair(pair);
        if (Position < pair.Offset || Position >= pair.End || Following) SetPosition(pair.Offset);
        return true;
    }

    private async Task<BuildRequest?> PrepareAsync(string ffmpeg, CancellationToken ct)
    {
        var job = _row.Job;
        if (_row.Request("karsilastirma") is not { } request)
        {
            Status = Loc.T("Dosya henüz analiz edilmedi.");
            return null;
        }
        if (job.SourceSetAside && !job.IsMerged)
        {
            // Orijinalin yerine yazıldıysa eski yolda artık çıktı durur; eski video kenara alınan dosyadır.
            if (job.SourceMovedTo is not { } moved)
            {
                Status = Loc.T("Kaynak dosya Geri Dönüşüm Kutusu'na gönderildi. Karşılaştırmak için geri yükleyip yeniden ekleyin.");
                return null;
            }
            request = request with { Media = request.Media with { Path = moved } };
        }
        if (VideoComparison.Unavailable(request) is { } reason)
        {
            Status = reason;
            return null;
        }

        var settings = request.Settings.Clone();
        // "Hedef kalite" aramasının bulduğu değer: bölüm, asıl çıktının kodlandığı değerle kodlanır.
        if (job.FoundQuality is { } quality) settings.Video.Quality = quality;
        string? list = null;
        if (request.Media.IsMerged)
        {
            list = Path.Combine(_dir, "liste.txt");
            // BOM yazılmaz: liste ayrıştırıcısı ilk satırı tanımaz.
            await File.WriteAllTextAsync(list, MergePlan.ListFile(request.Media.Parts.Select(p => p.Path)), new System.Text.UTF8Encoding(false), ct);
        }
        if (settings.Picture.AutoCrop && !_cropSearched)
        {
            Status = Loc.T("Siyah bantlar aranıyor…");
            _crop = await Analyzers.DetectCropAsync(ffmpeg, request.Media, ct, list);
            ct.ThrowIfCancellationRequested();
            _cropSearched = true;
        }
        return request with
        {
            Settings = settings,
            ConcatList = list,
            Crop = settings.Picture.AutoCrop ? _crop : null,
            SidecarSubtitle = !job.IsMerged && settings.Subtitles.Mode == SubtitleMode.BurnIn ? BatchEngine.FindSidecar(job.SourcePath) : null
        };
    }

    private async Task<(ComparisonPair? Pair, string Problem)> EncodeAsync(string ffmpeg, BuildRequest request, double at, CancellationToken ct)
    {
        var (start, length) = VideoComparison.Segment(request, at);
        var file = Path.Combine(_dir, Guid.NewGuid().ToString("N")[..8] + EncodeSettings.ExtensionFor(request.Settings.Container));
        var run = Tool(ffmpeg);
        var (code, log) = await run(ArgumentBuilder.Build(VideoComparison.SegmentRequest(request, start, length, file)), ct);
        if (code != 0 || !File.Exists(file)) return (null, QualitySearch.LastLine(log));
        return (await VideoComparison.AlignAsync(new ComparisonPair(request, file, start, length), run, ct), "");
    }

    /// <summary>Bölüm kodlama ve ölçüm düşük öncelikle çalışır; süren kuyruğu yavaşlatmasın.</summary>
    private static ToolRunner Tool(string ffmpeg) => async (args, ct) =>
    {
        var stderr = new System.Text.StringBuilder();
        var result = await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostats", "-y", .. args], new ProcessRunOptions
        {
            LowPriority = true,
            GracefulStopTimeout = TimeSpan.FromSeconds(1),
            OnStderr = line => { lock (stderr) stderr.AppendLine(line); }
        }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        lock (stderr) return (result.ExitCode, stderr.ToString());
    };

    private void SetPair(ComparisonPair pair)
    {
        var old = _pair;
        _pair = pair;
        _fps = ArgumentBuilder.OutputFps(pair.Job.Settings, pair.Job.Media.PrimaryVideo!);
        StopScoring();
        _scores.Clear();
        ShowScores();
        if (old is not null && old.File != pair.File && old.File.StartsWith(_dir, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(old.File); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* sayfa kapanınca klasörle birlikte silinir */ }
        }

        var finished = _row.IsCompleted;
        AfterLabel = finished ? Loc.T("Yeni (çıktı)") : Loc.T("Yeni (şimdi kodlandı)");
        Info = finished
            ? Loc.T("Eski: {0}, {1}  →  Yeni: {2}, {3}", _row.FromText, _row.SourceSizeText, _row.ToText, Format.Bytes(_row.Job.OutputSize))
            : Loc.T("Eski: {0}  →  Yeni: {1} · {2}–{3} arası şimdiki ayarlarla kodlandı ve döngüde oynuyor", _row.FromText, _row.ToText, Clock(pair.Offset), Clock(pair.End));
        ScoreCommand.NotifyCanExecuteChanged();
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        Task<(ComparisonPair? Pair, string Problem)>? next = null;
        while (_pair is { } pair)
        {
            // Dönüştürme sürüyorsa bu bölüm oynarken kodlamanın yeni geldiği yer hazırlanır.
            if (next is null && Following && CanFollow && _services.Locator.FFmpeg is { } ffmpeg)
            {
                var at = VideoComparison.EncodingPosition(pair.Job, _row.Job.Progress);
                if (at > pair.Offset + 1) next = EncodeAsync(ffmpeg, pair.Job, at, ct);
            }

            var from = Position >= pair.End - 3 / _fps ? pair.Offset : Position;
            var result = await PlayAsync(pair, from, ct);
            if (result.Frames == 0)
            {
                Status = Loc.T("Karşılaştırma yapılamadı: ") + QualitySearch.LastLine(result.Error);
                return;
            }
            if (_row.IsCompleted) return;      // bütün video oynadı

            if (next is { IsCompleted: true })
            {
                var (ready, _) = await next;
                next = null;
                if (!Following) { /* bu arada başka bir yere bakılmak istendi */ }
                else if (ready is null) Following = false;
                else SetPair(ready);
            }
            SetPosition(_pair.Offset);
        }
    }

    private async Task<RawFrameResult> PlayAsync(ComparisonPair pair, double from, CancellationToken ct)
    {
        var size = VideoComparison.PanelSize(pair.Job, 1280, 720);
        var fps = VideoComparison.PlaybackFps(pair.Job);
        var clock = new Stopwatch();
        var late = 0.0;
        var args = VideoComparison.FrameArgs(pair, from, size, stillOnly: false);
        return await Task.Run(() => RawFrameReader.ReadAsync(_services.Locator.FFmpeg!, args, size.Width * size.Height * 8, async (n, frame, token) =>
        {
            if (n == 0) clock.Start();
            // Bilgisayar yetişemezse kare atlanmaz, video yavaşlar: karşılaştırmada her kare görülmeli.
            var wait = n / fps + late - clock.Elapsed.TotalSeconds;
            if (wait > 0.001) await Task.Delay(TimeSpan.FromSeconds(wait), token).ConfigureAwait(false);
            else if (wait < -0.2) late -= wait;
            await _dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;
                Show(frame, size);
                SetPosition(Math.Min(from + n / fps, pair.End));
            }, DispatcherPriority.Render, token).Task.ConfigureAwait(false);
        }, ct), ct);
    }

    private async Task ShowStillAsync(ComparisonPair pair, CancellationToken ct)
    {
        var size = VideoComparison.PanelSize(pair.Job, 3840, 2160);
        var at = Math.Clamp(Position, pair.Offset, Math.Max(pair.Offset, pair.End - 2 / _fps));
        await Task.Run(() => RawFrameReader.ReadAsync(_services.Locator.FFmpeg!, VideoComparison.FrameArgs(pair, at, size, stillOnly: true), size.Width * size.Height * 8,
            (_, frame, token) => _dispatcher.InvokeAsync(() => { if (!token.IsCancellationRequested) Show(frame, size); }, DispatcherPriority.Render, token).Task, ct), ct);
    }

    /// <summary>Karenin üst yarısı eski, alt yarısı yeni videodur.</summary>
    private void Show(byte[] frame, (int Width, int Height) size)
    {
        if (Before is null || Before.PixelWidth != size.Width || Before.PixelHeight != size.Height)
        {
            Before = new WriteableBitmap(size.Width, size.Height, 96, 96, PixelFormats.Bgr32, null);
            After = new WriteableBitmap(size.Width, size.Height, 96, 96, PixelFormats.Bgr32, null);
        }
        Before.WritePixels(new Int32Rect(0, 0, size.Width, size.Height), frame, size.Width * 4, 0, 0);
        After!.WritePixels(new Int32Rect(0, size.Height, size.Width, size.Height), frame, size.Width * 4, 0, 0);
    }

    // ------------------------------------------------------------ puan

    public ObservableCollection<ScoreBar> Bars { get; } = [];
    [ObservableProperty] private bool _isScoring;
    [ObservableProperty] private string _scoreText = "";
    public bool HasScores => _scores.Count > 0;

    public string ScoreTooltip => QualityMetric.BestFor(_services.Encoders) is null
        ? Loc.T("Bu FFmpeg derlemesinde VMAF ölçümü (libvmaf) yok. Ayarlar ekranındaki “FFmpeg'i indir” düğmesinin kurduğu derlemede vardır.")
        : Loc.T("Yeni videonun eskisine ne kadar benzediğini VMAF ile puanlar (100 = ayırt edilemez). Puanlar ölçüldükçe görünür.");

    private bool CanScore() => _pair is not null && QualityMetric.BestFor(_services.Encoders) is not null;

    /// <summary>Ölçümü başlatır; sürüyorsa durdurur.</summary>
    [RelayCommand(CanExecute = nameof(CanScore), AllowConcurrentExecutions = true)]
    private async Task Score()
    {
        if (IsScoring) { StopScoring(); return; }
        if (_pair is not { } pair || QualityMetric.BestFor(_services.Encoders) is not { } metric || _services.Locator.FFmpeg is not { } ffmpeg) return;
        // Ölçülen bölüm ölçüm sürerken değişmesin.
        Following = false;
        _scores.Clear();
        ShowScores();
        var cts = _scoreCts = new CancellationTokenSource();
        IsScoring = true;
        ScoreText = Loc.T("Ölçülüyor…");
        try
        {
            await VideoComparison.ScoreAsync(pair, metric, Tool(ffmpeg), score => _dispatcher.Invoke(() =>
            {
                if (cts.IsCancellationRequested) return;
                _scores.Add(score);
                ShowScores();
            }), cts.Token);
            if (_scores.Count == 0 && !cts.IsCancellationRequested) ScoreText = Loc.T("VMAF ölçülemedi.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception) { ScoreText = ex.Message; }
        finally
        {
            if (ReferenceEquals(_scoreCts, cts))
            {
                _scoreCts = null;
                IsScoring = false;
            }
        }
    }

    private void StopScoring()
    {
        _scoreCts?.Cancel();
        _scoreCts = null;
        IsScoring = false;
        if (_scores.Count == 0) ScoreText = "";
    }

    private void ShowScores()
    {
        Bars.Clear();
        OnPropertyChanged(nameof(HasScores));
        if (_scores.Count == 0)
        {
            ScoreText = "";
            return;
        }
        var worst = _scores.MinBy(x => x.Score)!;
        var average = _scores.Average(x => x.Score);
        foreach (var x in _scores)
            // Gözle ayrılan aralık 60–100'dür; altı aynı kısa çubukta toplanır.
            Bars.Add(new ScoreBar(x.Start + x.Duration / 2, 6 + 34 * Math.Clamp((x.Score - 60) / 40, 0, 1), ReferenceEquals(x, worst),
                Clock(x.Start) + " · VMAF " + Format.Number(x.Score, "0.0")));
        ScoreText = Loc.T("Ortalama VMAF {0} · {1} · en kötü yer {2} ({3})", Format.Number(average, "0.0"), Verdict(average), Clock(worst.Start), Format.Number(worst.Score, "0.0"));
    }

    private static string Verdict(double vmaf) => vmaf switch
    {
        >= 93 => Loc.T("fark gözle zor seçilir"),
        >= 85 => Loc.T("dikkatli bakınca fark görülebilir"),
        >= 70 => Loc.T("fark görülür"),
        _ => Loc.T("fark belirgin")
    };

    /// <summary>Puanlanan bir yere gider ve orada durur: iki kare tam boyutta yan yana kalır.</summary>
    [RelayCommand]
    private void GoTo(ScoreBar? bar)
    {
        if (bar is null || _pair is null) return;
        SetPosition(bar.At);
        _ = RunAsync(reload: false, play: false);
    }

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
