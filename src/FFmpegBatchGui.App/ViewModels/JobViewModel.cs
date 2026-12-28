using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>Kuyruk satırı: <see cref="ConversionJob"/>'u insanın okuyacağı metinlere çevirir.</summary>
public sealed class JobViewModel : ObservableObject
{
    private readonly AppServices _services;
    private Plan? _plan;
    private IReadOnlyList<MediaDetailRow>? _details;
    private IReadOnlyList<string>? _badges;

    /// <summary>Ayarların bu dosyaya uyarlanmış hali ve seçilecek kodlayıcı. Hesabı pahalıdır (derin kopya), bu yüzden saklanır.</summary>
    private sealed record Plan(EncodeSettings Settings, ResolvedEncoder? Encoder);

    public JobViewModel(ConversionJob job, AppServices services)
    {
        Job = job;
        _services = services;
        job.PropertyChanged += OnJobChanged;
    }

    public ConversionJob Job { get; }

    private void OnJobChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // Sık gelenler: yalnızca ilgili metinler yenilenir. Hepsini yenilemek her ilerleme satırında
            // tüm satırı ve dosyanın sayfasını (medya bilgisi, çıktı yolu) baştan hesaplatır.
            case nameof(ConversionJob.LogText):
                OnPropertyChanged(nameof(LogText));
                OnPropertyChanged(nameof(HasLog));
                break;
            case nameof(ConversionJob.Progress):
            case nameof(ConversionJob.Fps):
            case nameof(ConversionJob.Speed):
            case nameof(ConversionJob.Remaining):
            case nameof(ConversionJob.Phase):
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(PercentText));
                OnPropertyChanged(nameof(DetailText));
                break;
            case nameof(ConversionJob.ThumbnailPath):
                OnPropertyChanged(nameof(ThumbnailPath));
                break;
            case nameof(ConversionJob.Command):
                OnPropertyChanged(nameof(Command));
                OnPropertyChanged(nameof(CommandText));
                OnPropertyChanged(nameof(CommandLine));
                OnPropertyChanged(nameof(EncoderText));
                break;
            case nameof(ConversionJob.Media):
            case nameof(ConversionJob.Settings):
            case nameof(ConversionJob.Preset):
                if (e.PropertyName == nameof(ConversionJob.Media)) _details = null;
                _plan = null;
                _badges = null;
                OnPropertyChanged(string.Empty);
                break;
            default:
                OnPropertyChanged(string.Empty);
                break;
        }
    }

    /// <summary>Ayarlar yerinde değiştirildiğinde (Tüm ayarlar ekranı, kalite seçimi) çağrılır.</summary>
    public void Refresh()
    {
        _plan = null;
        _badges = null;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Kullanıcı ayarı değiştirdi. Bitmiş, sorunlu ya da iptal edilmiş dosya yeni ayarlarla yeniden
    /// dönüştürülebilsin diye "Hazır"a döner.
    /// </summary>
    public void MarkEdited()
    {
        Job.IsCustomized = true;
        if (Job.IsFinished && Job.Media is not null)
        {
            Job.ResetForRun();
            Job.Status = JobStatus.Ready;
        }
        Refresh();
    }

    /// <summary>Dönüştürülmekte olan dosyanın ayarı değiştirilemez; sırada bekleyeninki değiştirilebilir.</summary>
    public bool CanEdit => Job.Status is not (JobStatus.Running or JobStatus.Paused);
    public bool IsCustomized => Job.IsCustomized;
    public bool IsCompleted => Job.Status == JobStatus.Completed;
    public bool IsActive => Job.IsActive;
    public bool CanStartRow => Job.CanStart && Job.Media is not null;
    public bool CanPreviewRow => Job.Media is { HasVideo: true };
    public bool HasLog => !string.IsNullOrEmpty(Job.LogText);

    /// <summary>
    /// İş bitince kaynak yerinden alınacak mı (taşıma, geri dönüşüm, yerine yazma)? Öyleyse dönüştürme sürerken kaynak
    /// uygulamada açık tutulmamalıdır: Windows açık dosyayı taşıtmaz.
    /// </summary>
    public bool MovesSource
    {
        get
        {
            var batch = _services.Settings.Batch.ForJob(Job);
            return batch.Source != SourceAction.Keep || (batch.Destination == DestinationMode.ReplaceSource && !Job.IsMerged);
        }
    }

    private Plan Current
    {
        get
        {
            if (_plan is { } cached) return cached;
            var s = SettingsNormalizer.Normalize(Job.Settings, Job.Media).Settings;
            var hasVideo = Job.Media?.HasVideo ?? true;
            var encoder = s.Video.Codec == VideoCodec.None || !hasVideo ? null : _services.Encoders.Resolve(s.Video.Codec, s.Video.Backend);
            return _plan = new Plan(s, encoder);
        }
    }

    public string FileName => Job.FileName;
    public string SourcePath => Job.SourcePath;
    public string? ThumbnailPath => Job.ThumbnailPath;
    public string LogText => Job.LogText;
    public string Command => Job.Command;

    /// <summary>Çalıştıysa gerçek komut, çalışmadıysa şimdiki ayarlarla oluşacak komut.</summary>
    public string CommandText
    {
        get
        {
            if (HasRun) return Job.Command;
            if (Job.Media is not { } m) return Loc.T("Dosya analiz edilince komut burada görünür.");
            var plan = Current;
            var args = ArgumentBuilder.Build(new BuildRequest
            {
                Media = m, Settings = plan.Settings, Encoder = plan.Encoder,
                OutputPath = System.IO.Path.GetFileNameWithoutExtension(Job.SourcePath) + (Job.IsMerged ? Core.Output.OutputPathResolver.MergedSuffix : "") + EncodeSettings.ExtensionFor(plan.Settings.Container)
            });
            return ArgSplitter.ToCommandLine("ffmpeg", args);
        }
    }

    /// <summary>Aynı komut satır sonları olmadan: geniş ve alçak ayrıntı panelinde kaydırmadan okunur.</summary>
    public string CommandLine => CommandText.Replace("\n  ", " ");

    /// <summary>
    /// Bu dosyanın şimdiki ayarları ve seçilecek kodlayıcıyla oluşacak iş; analiz bitmediyse null. Önizleme gibi
    /// araçlar, kuyruğun kullanacağı ayarların aynısını buradan alır.
    /// </summary>
    public BuildRequest? Request(string outputPath) => Job.Media is { } m
        ? new BuildRequest { Media = m, Settings = Current.Settings, Encoder = Current.Encoder, OutputPath = outputPath }
        : null;

    public string PresetName => Job.IsCustomized ? Job.Preset.Name + Loc.T(" · özel") : Job.Preset.Name;

    public string DurationText => Job.Media is { } m
        ? Format.Duration(m.Duration) + (Job.IsMerged ? Loc.T(" · {0} parça", Job.Parts.Count) : "")
        : Job.Status == JobStatus.Failed ? Loc.T("okunamadı") : Loc.T("analiz ediliyor");
    /// <summary>Kaynağın boyutu (bayt); analiz bitmediyse doğrudan diskten okunur. Sıralama da bunu kullanır.</summary>
    public long SourceBytes => Job.Media?.SizeBytes ?? new FileInfoSafe(Job.SourcePath).Length;
    public string SourceSizeText => Format.Bytes(SourceBytes);

    // ---- çıktının yeri
    /// <summary>
    /// Çıktının tam yolu: iş başladıysa gerçek yol, başlamadıysa şimdiki dışa aktarma ayarlarıyla yazılacağı yer.
    /// Kullanıcı "Başlat"a basmadan dosyanın nereye, hangi adla gideceğini görür.
    /// </summary>
    public string? OutputLocation
    {
        get
        {
            if (!string.IsNullOrEmpty(Job.OutputPath)) return Job.OutputPath;
            if (Job.Media is not { } media) return null;
            try
            {
                return Core.Output.OutputPathResolver.Resolve(new Core.Output.OutputRequest
                {
                    SourcePath = Job.SourcePath,
                    SourceRoot = Job.SourceRoot,
                    Preset = Job.Preset,
                    Settings = Current.Settings,
                    Media = media,
                    OtherParts = Job.IsMerged ? Job.Parts.Skip(1).ToList() : [],
                    Counter = Job.ListNumber
                }, _services.Settings.Batch.ForJob(Job));
            }
            catch (Exception ex) when (ex is ArgumentException or System.IO.IOException or NotSupportedException) { return null; }
        }
    }
    public string OutputFileName => OutputLocation is { } path ? System.IO.Path.GetFileName(path) : Job.Media is null ? "—" : Loc.T("(atlanacak: aynı adlı dosya var)");
    public string OutputFolder => OutputLocation is { } path ? System.IO.Path.GetDirectoryName(path) ?? "" : "";
    /// <summary>Çıktı kaynağın yerini mi alacak (dışa aktarma düzeni "Orijinalin yerine")?</summary>
    public bool ReplacesSource => _services.Settings.Batch.ForJob(Job).Destination == DestinationMode.ReplaceSource && !Job.IsMerged && !Job.IsFinished;
    public string FromText => Job.Media is { Merge: MergeMode.Filter } ? Loc.T("Farklı biçimler") : Job.Media?.ShortDescription ?? "—";

    // ---- medya ayrıntıları
    /// <summary>
    /// Kaynağın ayrıntıları: dosya, video, her ses ve altyazı parçası ayrı satırda. Analiz bitmeden boştur.
    /// Liste saklanır; satır her yenilendiğinde (ilerleme, ayar değişikliği) panel baştan kurulmasın diye.
    /// </summary>
    public IReadOnlyList<MediaDetailRow> Details => _details ??= Job.Media is { } m ? MediaDetails.Describe(m) : [];
    public bool HasDetails => Details.Count > 0;
    /// <summary>Panoya kopyalanan düz metin; ilk satır dosya adıdır.</summary>
    public string DetailsText => FileName + Environment.NewLine + MediaDetails.ToText(Details);

    // ---- birleştirilmiş iş
    public bool IsMerged => Job.IsMerged;
    /// <summary>İpucunda tek dosyanın yolu, birleştirilmiş işte bütün parçalar.</summary>
    public string SourceTooltip => Job.IsMerged ? string.Join(Environment.NewLine, Job.Parts) : Job.SourcePath;

    /// <summary>Parçalar eklenme sırasıyla: "1. gezi 1.mp4 (2 dk 10 sn)".</summary>
    public string PartsText
    {
        get
        {
            if (!Job.IsMerged) return "";
            var durations = Job.Media?.Parts;
            return string.Join(Environment.NewLine, Job.Parts.Select((p, i) =>
                $"{i + 1}. {System.IO.Path.GetFileName(p)}" + (durations is { } d && i < d.Count ? $" ({Format.Duration(d[i].Duration)})" : "")));
        }
    }

    /// <summary>Parçalar nasıl birleştirilecek ve kullanıcı bundan ne anlamalı?</summary>
    public string MergeNote => Job.Media switch
    {
        { Merge: MergeMode.Demuxer } => Loc.T("Dosyalar aynı biçimde: “Yalnızca kapsayıcı değiştir” ön ayarıyla yeniden kodlamadan, saniyeler içinde birleştirilebilir."),
        { Merge: MergeMode.Filter } m => Loc.T("Dosyalar aynı biçimde değil ({0}). Hepsi ilk dosyanın boyutuna ve kare hızına getirilip yeniden kodlanır; oranı farklı olanların kenarına siyah bant eklenir.", m.MergeDifference),
        _ => ""
    };

    public string ToText
    {
        get
        {
            var s = Current.Settings;
            var container = s.Container.ToString().ToUpperInvariant();
            if (s.Video.Codec == VideoCodec.None || Job.Media?.HasVideo == false)
                return Loc.T("{0} ses", s.Audio.Codec.ToString().ToUpperInvariant());
            var res = s.Picture.MaxHeight is int h && (Job.Media?.PrimaryVideo?.DisplayHeight ?? 0) > h ? $" {h}p" : "";
            if (s.Container == Core.Models.Container.Gif) return $"GIF{res}";
            var codec = CodecNames.Pretty(s.Video.Codec);
            var bit = s.Video.TenBit && s.Video.Codec is VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9 ? " 10-bit" : "";
            var extra = (s.ChangesSpeed ? $" {s.Speed:0.##}×" : "") + (s.Picture.CropAspect is { } aspect ? $" {aspect}" : "");
            return $"{codec}{bit}{res}{extra} · {container}";
        }
    }

    public string StatusKind => Job.Status switch
    {
        JobStatus.Running => "run",
        JobStatus.Paused => "pause",
        JobStatus.Completed => "done",
        JobStatus.Failed => "err",
        JobStatus.Analyzing => "analyze",
        JobStatus.Skipped or JobStatus.Canceled => "skip",
        _ => "queued"
    };

    public string StatusLabel => Job.Status switch
    {
        JobStatus.Analyzing => Loc.T("Analiz"),
        JobStatus.Ready => Loc.T("Hazır"),
        JobStatus.Queued => Loc.T("Sırada"),
        JobStatus.Running => Loc.T("Dönüştürülüyor"),
        JobStatus.Paused => Loc.T("Duraklatıldı"),
        JobStatus.Completed => Loc.T("Bitti"),
        JobStatus.Failed => Loc.T("Sorun var"),
        JobStatus.Canceled => Loc.T("İptal edildi"),
        JobStatus.Skipped => Loc.T("Atlandı"),
        _ => ""
    };

    public double Progress => Job.Progress;
    public string PercentText => Job.Status is JobStatus.Ready or JobStatus.Queued or JobStatus.Analyzing ? "—" : $"{Job.Progress * 100:0}%";

    public string DetailText => Job.Status switch
    {
        JobStatus.Running when Job.Phase is { } p => p,
        JobStatus.Running => (Job.Remaining is { } r ? Loc.T("{0} kaldı", Format.Duration(r)) : Loc.T("başlıyor")) + (Job.Speed > 0 ? Loc.T(" · {0}× hız", Format.Number(Job.Speed)) : ""),
        JobStatus.Paused => Loc.T("duraklatıldı"),
        JobStatus.Completed => CompletedDetail(),
        JobStatus.Failed => Loc.T("durdu"),
        JobStatus.Queued => Loc.T("sırada"),
        JobStatus.Analyzing => Loc.T("ffprobe ile okunuyor"),
        JobStatus.Skipped => Job.Error ?? Loc.T("atlandı"),
        JobStatus.Canceled => Loc.T("iptal edildi"),
        _ => Loc.T("başlatılmayı bekliyor")
    };

    private string CompletedDetail()
    {
        var took = Job.StartedAt is { } s && Job.FinishedAt is { } f ? Loc.T("{0} sürdü", Format.Duration(f - s)) : "";
        var src = Job.Media?.SizeBytes ?? 0;
        if (src > 0 && Job.OutputSize > 0)
        {
            var change = (Job.OutputSize / (double)src - 1) * 100;
            return $"{took} · {Format.Bytes(Job.OutputSize)} ({(change <= 0 ? "−" : "+")}{Math.Abs(change):0}%)";
        }
        return took;
    }

    public bool HasError => Job.Status == JobStatus.Failed && Job.Error is not null;
    /// <summary>Ne olduğu ve ne yapılabileceği, tek metin halinde.</summary>
    public string? ErrorText => Job.SuggestedFix is { Length: > 0 } hint ? $"{Job.Error?.TrimEnd().TrimEnd('.')}. {hint}" : Job.Error;

    /// <summary>Öneri tek tıkla uygulanabiliyorsa düğme gösterilir; yalnızca tavsiyeyse (disk dolu, dosya bozuk) gösterilmez.</summary>
    public bool HasFixButton => HasError && Job.FixAction != FixAction.None && (Job.FixAction != FixAction.OpenSettings || Job.Media is not null);

    public string FixLabel => Job.FixAction switch
    {
        FixAction.UseCpuEncoder => Loc.T("İşlemci kodlayıcıya geç"),
        FixAction.UseMkv => Loc.T("MKV yap"),
        FixAction.DownmixStereo => Loc.T("Stereo'ya indir"),
        FixAction.UseEightBit => Loc.T("8-bit'e geç"),
        FixAction.DropSubtitles => Loc.T("Altyazıları çıkar"),
        FixAction.ClearCustomArguments => Loc.T("Özel argümanları temizle"),
        FixAction.OpenSettings => Loc.T("Ayarları aç"),
        _ => ""
    };

    public long EstimatedBytes => Job.Media is { } m
        ? Job.Status == JobStatus.Completed ? Job.OutputSize : TargetSizeCalculator.EstimateBytes(Current.Settings, m)
        : 0;

    public string EstimatedText => Job.Status == JobStatus.Completed ? Format.Bytes(Job.OutputSize) + Loc.T(" (gerçek)") : EstimatedBytes > 0 ? "≈ " + Format.Bytes(EstimatedBytes) : "—";
    /// <summary>Çıktının kaynağa oranı (0–1): ayrıntı panelindeki ikinci boyut çubuğunun uzunluğu.</summary>
    public double SizeRatio => Job.Media?.SizeBytes is > 0 and var src ? Math.Clamp(EstimatedBytes / (double)src, 0.02, 1) : 0;
    public bool HasSizeDelta => Job.Media?.SizeBytes > 0 && EstimatedBytes > 0;
    public bool IsEstimateLarger => Job.Media?.SizeBytes is > 0 and var src && EstimatedBytes > src;
    public string SizeDeltaText
    {
        get
        {
            if (Job.Media?.SizeBytes is not (> 0 and var src) || EstimatedBytes <= 0) return "";
            var change = (EstimatedBytes / (double)src - 1) * 100;
            return $"{(change <= 0 ? "−" : "+")}{Math.Abs(change):0}%";
        }
    }

    /// <summary>Seçim çubuğunun ikinci satırı: "1,6 GB → ≈ 36 MB"; tahmin yoksa yalnızca kaynağın boyutu.</summary>
    public string SizeChangeText => HasSizeDelta ? $"{SourceSizeText} → {EstimatedText}" : SourceSizeText;
    /// <summary>Çıktı kaynağın yerini alacaksa boyutun önüne yazılan uyarı.</summary>
    public string ReplaceNote => ReplacesSource ? Loc.T("Orijinalin yerine yazılacak") + " · " : "";

    /// <summary>Çubuktaki dosya adının ipucu: çubuğa sığmayan her şey (biçim, ön ayar, etkin düzenlemeler, çıktının yeri).</summary>
    public string SummaryTooltip => string.Join(Environment.NewLine, new[]
    {
        FileName,
        $"{FromText} → {ToText}",
        PresetTooltip,
        OutputLocation is { } path ? Loc.T("Çıktı: {0}", path) : ""
    }.Where(line => line.Length > 0));

    /// <summary>Satırdaki ön ayar adının ipucu: "özel" yazıyorsa nelerin değiştiği.</summary>
    public string PresetTooltip => HasActiveBadges ? PresetName + Environment.NewLine + string.Join(" · ", ActiveBadges) : PresetName;

    /// <summary>Bu işte etkin olan öne çıkan dönüştürme / düzenleme etiketleri (kesim, kırpma, hız, filigran…).</summary>
    public IReadOnlyList<string> ActiveBadges => _badges ??= BuildActiveBadges();
    public bool HasActiveBadges => ActiveBadges.Count > 0;

    private IReadOnlyList<string> BuildActiveBadges()
    {
        var s = Current.Settings;
        var list = new List<string>();
        if (s.TrimStart is > 0 || s.TrimEnd is > 0)
        {
            var start = s.TrimStart is > 0 ? Format.Time(s.TrimStart.Value) : "0";
            var end = s.TrimEnd is > 0 ? Format.Time(s.TrimEnd.Value) : Loc.T("son");
            list.Add(Loc.T("Kesim {0}–{1}", start, end));
        }
        if (s.ChangesSpeed) list.Add(Loc.T("{0}× hız", Format.Number(s.Speed, "0.##")));
        if (s.FadeIn > 0 || s.FadeOut > 0) list.Add(Loc.T("Karartma"));
        if (s.Video.RateControl == RateControl.TargetQuality && s.Video.Codec is VideoCodec.H264 or VideoCodec.Hevc or VideoCodec.Av1 or VideoCodec.Vp9 && !EncodeSettings.IsAudioOnly(s.Container) && s.Container != Core.Models.Container.Gif)
            list.Add($"VMAF {s.Video.TargetVmaf:0}");
        if (s.Video.RateControl == RateControl.TargetSize && !EncodeSettings.IsAudioOnly(s.Container))
            list.Add(Loc.T("≤ {0} MB", Format.Number(s.Video.TargetSizeMb)));
        if (s.Picture.AutoCrop) list.Add(Loc.T("Siyah bant kırp"));
        if (s.Picture.CropAspect is { Length: > 0 } aspect) list.Add(Loc.T("{0} kırp", aspect));
        if (s.Picture.CropLeft > 0 || s.Picture.CropRight > 0 || s.Picture.CropTop > 0 || s.Picture.CropBottom > 0)
            list.Add(Loc.T("Elle kırpma"));
        if (s.Picture.Rotate != 0) list.Add($"{s.Picture.Rotate}°");
        if (s.Picture.FlipHorizontal || s.Picture.FlipVertical) list.Add(Loc.T("Ayna"));
        if (s.Picture.Watermark.IsEnabled) list.Add(Loc.T("Filigran"));
        if (s.Color.ToneMapToSdr) list.Add("HDR → SDR");
        if (s.Audio.Normalize && s.Audio.Codec is not (AudioCodec.Copy or AudioCodec.None)) list.Add(Loc.T("Ses eşitle"));
        else if (Math.Abs(s.Audio.GainDb) > 0.1 && s.Audio.Codec is not (AudioCodec.Copy or AudioCodec.None))
            list.Add($"{(s.Audio.GainDb > 0 ? "+" : "−")}{Math.Abs(s.Audio.GainDb):0} dB");
        if (s.Subtitles.Mode == SubtitleMode.BurnIn) list.Add(Loc.T("Altyazı yak"));
        if (!string.IsNullOrWhiteSpace(s.Custom.InputArgs) || !string.IsNullOrWhiteSpace(s.Custom.ExtraVideoFilter) || !string.IsNullOrWhiteSpace(s.Custom.OutputArgs))
            list.Add(Loc.T("Özel argüman"));
        return list;
    }

    /// <summary>Komut gerçekten çalıştı mı? Öyleyse şimdiki ayarlarla ne olacağı değil, ne olduğu gösterilir.</summary>
    private bool HasRun => !string.IsNullOrEmpty(Job.Command) && (Job.IsFinished || Job.Status is JobStatus.Running or JobStatus.Paused);

    /// <summary>
    /// Çalışmış işte kullanılan kodlayıcı, çalışmamış işte kullanılacak olan. İkisi farklı olabilir: ekran kartı
    /// kodlayıcısı açılmayınca iş işlemciyle sürer.
    /// </summary>
    public string EncoderText
    {
        get
        {
            var plan = Current;
            if (plan.Settings.Video.Codec == VideoCodec.None || Job.Media?.HasVideo == false) return Loc.T("Yalnızca ses");
            if (HasRun && Job.EncoderUsed is { Length: > 0 } used) return ResolvedEncoder.DisplayNameOf(used);
            return plan.Encoder?.DisplayName ?? Loc.T("Uygun kodlayıcı yok");
        }
    }

    public bool IsHardware => Current.Encoder?.IsHardware == true;

    /// <summary>Dosya henüz analiz edilmediyse boyutu doğrudan diskten oku.</summary>
    private readonly struct FileInfoSafe(string path)
    {
        public long Length { get { try { return new System.IO.FileInfo(path).Length; } catch { return 0; } } }
    }
}
