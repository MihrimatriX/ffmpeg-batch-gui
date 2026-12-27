using System.Buffers.Binary;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>Önizleme: örnek penceresi, örnek ve kaynak komutları (saf) ve gerçek ffmpeg ile iki karenin üretilmesi.</summary>
public sealed class PreviewTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffbatch-oi-" + Guid.NewGuid().ToString("N"));
    private readonly FFmpegLocator _locator = new();

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private static MediaInfo Clip(double seconds, string path = "film.mkv") => FFprobeParser.Parse(path, $$"""
        {
          "streams": [
            { "index": 0, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "bit_rate": "128000" },
            { "index": 1, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "avg_frame_rate": "24/1" },
            { "index": 2, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "tur" } }
          ],
          "format": { "format_name": "matroska,webm", "duration": "{{seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}}", "size": "900000000" }
        }
        """);

    private static BuildRequest Request(MediaInfo media, Action<EncodeSettings>? configure = null, EncoderCatalog? catalog = null)
    {
        var settings = new EncodeSettings();
        settings.Video.Backend = EncoderBackend.Cpu;
        configure?.Invoke(settings);
        var s = SettingsNormalizer.Normalize(settings, media).Settings;
        return new BuildRequest
        {
            Media = media, Settings = s, OutputPath = "cikti" + EncodeSettings.ExtensionFor(s.Container),
            Encoder = (catalog ?? EncoderCatalog.SoftwareOnly).Resolve(s.Video.Codec, s.Video.Backend)
        };
    }

    // ------------------------------------------------------------ pencere ve kare

    [Theory]
    [InlineData(600, 300, 299, 2)]      // ortada: istenen an pencerenin ortasıdır
    [InlineData(600, 0, 0, 2)]          // başta: geriye taşamaz
    [InlineData(600, 600, 598, 2)]      // sonda: ileriye taşamaz
    [InlineData(1.2, 0.6, 0, 1.2)]      // iki saniyeden kısa video: tamamı
    public void Sample_window_is_centred_on_the_position_and_stays_inside_the_video(double duration, double position, double start, double length)
    {
        var window = PreviewBuilder.Window(new EncodeSettings(), Clip(duration), position);

        Assert.Equal(new SampleWindow(start, length), window);
    }

    [Fact]
    public void Sample_window_stays_inside_the_trimmed_range()
    {
        var s = new EncodeSettings { TrimStart = 100, TrimEnd = 110 };

        Assert.Equal(new SampleWindow(100, 2), PreviewBuilder.Window(s, Clip(600), 20));
        Assert.Equal(new SampleWindow(108, 2), PreviewBuilder.Window(s, Clip(600), 500));
        Assert.Equal(new SampleWindow(104, 2), PreviewBuilder.Window(s, Clip(600), 105));
        Assert.Null(PreviewBuilder.Window(new EncodeSettings(), Clip(0), 0));          // süresi bilinmeyen dosya
    }

    [Fact]
    public void The_frame_shown_is_the_one_at_the_position_and_never_past_the_end_of_the_sample()
    {
        var request = Request(Clip(600));
        var window = new SampleWindow(299, 2);
        var sample = PreviewBuilder.SampleRequest(request, window, "ornek.mp4");

        Assert.Equal(24, PreviewBuilder.FrameIndex(sample, window, 300));     // 1 sn × 24 fps
        Assert.Equal(0, PreviewBuilder.FrameIndex(sample, window, 299));
        Assert.Equal(45, PreviewBuilder.FrameIndex(sample, window, 301));     // 48 karenin sonundan pay bırakılır

        // İki kat hızda örnek yarı uzunluktadır: aynı an, çıktıda yarı uzaklıktaki karedir.
        var fast = PreviewBuilder.SampleRequest(Request(Clip(600), s => s.Speed = 2), window, "ornek.mp4");
        Assert.Equal(12, PreviewBuilder.FrameIndex(fast, window, 300));
    }

    // ------------------------------------------------------------ istekler

    [Fact]
    public void Sample_keeps_the_rate_control_of_the_job_but_sizes_a_target_size_job_by_the_whole_video()
    {
        var media = Clip(600);
        var window = new SampleWindow(299, 2);

        var quality = PreviewBuilder.SampleRequest(Request(media, s => s.Video.Quality = 27), window, "o.mp4");
        Assert.Contains("-crf 27", TestData.Join(ArgumentBuilder.Build(quality)));

        var bitrate = PreviewBuilder.SampleRequest(Request(media, s => { s.Video.RateControl = RateControl.AverageBitrate; s.Video.BitrateKbps = 3500; }), window, "o.mp4");
        var bitrateArgs = TestData.Join(ArgumentBuilder.Build(bitrate));
        Assert.Contains("-b:v 3500k", bitrateArgs);
        Assert.DoesNotContain("-pass", bitrateArgs);

        // 600 sn'lik video 100 MB'a sığacak: ses düşülünce görüntüye 1 Mbps'in biraz üstü kalır. İki saniyeye göre
        // hesaplansaydı yüzlerce Mbps çıkardı.
        var size = Request(media, s => { s.Video.RateControl = RateControl.TargetSize; s.Video.TargetSizeMb = 100; });
        var expected = TargetSizeCalculator.VideoKbps(size.Settings, media);
        var sized = PreviewBuilder.SampleRequest(size, window, "o.mp4");
        Assert.InRange(expected, 900, 1400);
        Assert.Contains($"-b:v {expected}k", TestData.Join(ArgumentBuilder.Build(sized)));
        Assert.Equal(RateControl.TargetSize, size.Settings.Video.RateControl);        // asıl işin ayarı değişmez

        // Hedef kalite henüz ölçülmedi: "kalite seviyesi"ndeki değerle.
        var target = PreviewBuilder.SampleRequest(Request(media, s => { s.Video.RateControl = RateControl.TargetQuality; s.Video.Quality = 24; }), window, "o.mp4");
        Assert.Contains("-crf 24", TestData.Join(ArgumentBuilder.Build(target)));
    }

    [Fact]
    public void Sample_is_cut_to_the_window_silent_and_on_the_frame_grid()
    {
        var sample = PreviewBuilder.SampleRequest(Request(Clip(600), s => { s.Picture.MaxHeight = 720; s.FadeIn = 2; }), new SampleWindow(299, 2), "ornek.mp4");
        var a = TestData.Join(ArgumentBuilder.Build(sample));

        Assert.StartsWith("-ss 299 -i film.mkv -t 2 ", a);
        Assert.Contains("-vf setpts=PTS-STARTPTS,scale=-2:720:flags=lanczos,fps=24 ", a);
        Assert.Contains(" -an ", a);
        Assert.DoesNotContain("fade", a);
        Assert.EndsWith("ornek.mp4", a);
    }

    [Fact]
    public void Source_frame_gets_the_framing_of_the_output_but_none_of_the_filters_that_change_the_look()
    {
        var request = Request(Clip(600), s =>
        {
            s.Picture.CropAspect = "1:1"; s.Picture.MaxHeight = 720; s.Picture.Rotate = 90; s.Picture.FlipHorizontal = true;
            s.Picture.Denoise = DenoiseLevel.Medium; s.Picture.Watermark.Path = "logo.png"; s.Picture.Deinterlace = DeinterlaceMode.Always;
            s.Custom.ExtraVideoFilter = "eq=contrast=1.2";
            s.Subtitles.Mode = SubtitleMode.BurnIn; s.Subtitles.IncludeSidecar = false;
        });
        var window = new SampleWindow(299, 2);
        var sample = PreviewBuilder.SampleRequest(request, window, "ornek.mp4");

        var args = PreviewBuilder.BeforeFrameArgs(PreviewBuilder.ReferenceRequest(sample), window, 24, "kaynak.png");

        Assert.Equal(["-ss", "299", "-t", "2", "-i", "film.mkv", "-map", "0:1", "-vf"], args.Take(9));
        Assert.Equal("setpts=PTS-STARTPTS,crop=1080:1080:420:0,scale=-2:720:flags=lanczos,transpose=1,hflip,fps=24,select='eq(n,24)',format=rgb24", args[9]);
        Assert.Equal(["-frames:v", "1", "-update", "1", "kaynak.png"], args.Skip(10));
        // Örnek ise hepsini içerir
        var encoded = TestData.Join(ArgumentBuilder.Build(sample));
        Assert.Contains("bwdif", encoded);
        Assert.Contains("hqdn3d", encoded);
        Assert.Contains("logo.png", encoded);
        Assert.Contains("eq=contrast=1.2", encoded);
        Assert.Contains("subtitles=", encoded);
    }

    [Fact]
    public void Encoded_frame_is_picked_by_its_number()
    {
        Assert.Equal(["-i", "ornek.mp4", "-map", "0:v:0", "-vf", "select='eq(n,24)',format=rgb24", "-frames:v", "1", "-update", "1", "cikti.png"],
            PreviewBuilder.AfterFrameArgs("ornek.mp4", 24, "cikti.png"));
    }

    [Fact]
    public void Preview_is_refused_with_a_reason_when_there_is_nothing_to_compare()
    {
        var media = Clip(600);

        Assert.Null(PreviewBuilder.Unavailable(Request(media)));
        Assert.Contains("kopyalanıyor", PreviewBuilder.Unavailable(Request(media, s => s.Video.Codec = VideoCodec.Copy)));
        Assert.Contains("görüntü yok", PreviewBuilder.Unavailable(Request(media, s => s.Video.Codec = VideoCodec.None)));
        Assert.Contains("çok kısa", PreviewBuilder.Unavailable(Request(Clip(0.1))));
        var joined = MergePlan.Combine([Clip(60, "a.mkv"), Clip(60, "b.mkv") with { Video = [Clip(60).Video[0] with { Width = 1280, Height = 720 }] }]);
        Assert.Equal(MergeMode.Filter, joined.Merge);
        Assert.Contains("birleştirilirken", PreviewBuilder.Unavailable(Request(joined)));
    }

    // ------------------------------------------------------------ gerçek ffmpeg

    private async Task<(int ExitCode, string Stderr)> Run(IReadOnlyList<string> args, CancellationToken ct)
    {
        var (code, _, err) = await ProcessRunner.CaptureAsync(_locator.FFmpeg!, ["-hide_banner", "-nostats", "-y", .. args], ct, TimeSpan.FromMinutes(2));
        return (code, err);
    }

    private async Task Gen(string[] args)
    {
        var (code, _, err) = await ProcessRunner.CaptureAsync(_locator.FFmpeg!, ["-hide_banner", "-y", .. args], CancellationToken.None);
        Assert.True(code == 0, err);
    }

    private static (int Width, int Height) PngSize(string path)
    {
        var header = File.ReadAllBytes(path).AsSpan(0, 24);
        return (BinaryPrimitives.ReadInt32BigEndian(header[16..]), BinaryPrimitives.ReadInt32BigEndian(header[20..]));
    }

    /// <summary>İki resmin benzerliği (SSIM×100): aynı karenin iki hali yüksek, farklı kareler düşük çıkar.</summary>
    private async Task<double> Similarity(string a, string b)
    {
        var (code, err) = await Run(["-i", a, "-i", b, "-filter_complex", "[0:v][1:v]ssim", "-f", "null", "-"], CancellationToken.None);
        Assert.True(code == 0, err);
        return QualityMetric.Ssim.Parse(err) ?? throw new Xunit.Sdk.XunitException(err);
    }

    /// <summary>
    /// Önizlemeyi üretir ve iki karenin aynı anı gösterdiğini ölçer: kodlanmış kare, kaynağın aynı sıradaki karesine
    /// komşu kareden belirgin biçimde daha çok benzemelidir. İki resim beklenen boyuttadır.
    /// </summary>
    private async Task AssertSameMoment(string name, BuildRequest request, double position, (int W, int H) size, List<string> scores)
    {
        var log = new List<string>();
        var frames = await PreviewBuilder.RenderAsync(request, position, _dir, Run, CancellationToken.None, log.Add);

        Assert.True(frames is not null, $"{name}: {string.Join(" | ", log)}");
        Assert.Equal(size, PngSize(frames.BeforePath));
        Assert.Equal(size, PngSize(frames.AfterPath));
        Assert.True(frames.SampleBytes > 0 && frames.Kbps > 0, name);
        var similarity = await Similarity(frames.AfterPath, frames.BeforePath);

        // Kaynağın komşu karesi: aynı istekle, yalnızca kare numarası bir kaydırılarak çıkarılır.
        var reference = PreviewBuilder.ReferenceRequest(PreviewBuilder.SampleRequest(request, frames.Window, "kullanılmıyor.mp4"));
        var neighbour = Path.Combine(_dir, "komşu.png");
        var (code, error) = await Run(PreviewBuilder.BeforeFrameArgs(reference, frames.Window, frames.Frame == 0 ? 1 : frames.Frame - 1, neighbour), CancellationToken.None);
        Assert.True(code == 0 && File.Exists(neighbour), error);
        var wrong = await Similarity(frames.AfterPath, neighbour);
        File.Delete(neighbour);

        scores.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name}: kare {frames.Frame}, benzerlik {similarity:0.0}, komşu kareyle {wrong:0.0}"));
        Assert.True(similarity > 80 && similarity > wrong + 15, string.Join("\n", scores));
    }

    /// <summary>
    /// Her karesi bambaşka bir kumla kaplı klipte kodlanmış kare, kaynağın aynı andaki karesine çok benzer; bir
    /// sonraki (ya da önceki) kareye ise belirgin biçimde daha az. Böylece "aynı an" iddiası komşu kareyle
    /// karşılaştırılarak sınanır. Kadraj değişse de (kırpma, döndürme, hız) iki resim aynı boyuttadır.
    /// </summary>
    [FactIfFFmpeg]
    public async Task Both_frames_show_the_same_moment_at_the_same_size()
    {
        const string picture = "testsrc2=s=640x360:d=4,noise=alls=25:allf=t";
        string[] encode = ["-c:v", "libx264", "-preset", "ultrafast", "-crf", "6", "-pix_fmt", "yuv420p"];
        var mkv = Path.Combine(_dir, "önizleme klibi.mkv");
        var broadcast = Path.Combine(_dir, "önizleme 29,97.mp4");
        await Gen(["-f", "lavfi", "-i", picture.Replace(":d=4", ":r=30:d=4"), .. encode, mkv]);
        await Gen(["-itsoffset", "0.02", "-f", "lavfi", "-i", picture.Replace(":d=4", ":r=30000/1001:d=4"), "-f", "lavfi", "-i", "sine=f=440:d=4", .. encode, "-c:a", "aac", broadcast]);

        var probe = new MediaProbe(_locator);
        var catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        var cases = new (string Name, string Source, double Position, (int W, int H) Size, Action<EncodeSettings> Configure)[]
        {
            ("ortadan", mkv, 2, (640, 360), s => s.Video.Quality = 12),
            ("en baştan", mkv, 0, (640, 360), s => s.Video.Quality = 12),
            ("en sondan, MKV çıktı", mkv, 4, (640, 360), s => { s.Video.Quality = 12; s.Container = Container.Mkv; }),
            ("29,97 ve geç başlayan görüntü", broadcast, 1.7, (640, 360), s => s.Video.Quality = 12),
            ("kırp + küçült + döndür", mkv, 2.3, (240, 240), s => { s.Video.Quality = 12; s.Picture.CropAspect = "1:1"; s.Picture.MaxHeight = 240; s.Picture.Rotate = 90; }),
            ("iki kat hız, kesik aralık", mkv, 2.5, (640, 360), s => { s.Video.Quality = 12; s.Speed = 2; s.TrimStart = 1; s.TrimEnd = 3.5; }),
            ("kare hızı yarıya", mkv, 1.2, (640, 360), s => { s.Video.Quality = 12; s.Picture.MaxFps = 15; }),
        };

        var scores = new List<string>();
        foreach (var (name, source, position, size, configure) in cases)
        {
            var media = await probe.ProbeAsync(source, CancellationToken.None);
            await AssertSameMoment(name, Request(media, configure, catalog), position, size, scores);
        }
        if (Environment.GetEnvironmentVariable("FFBATCH_TEST_VERBOSE") == "1") Console.WriteLine(string.Join("\n", scores));
        // Örnek dosyaları silinir; geriye yalnızca resimler kalır.
        Assert.All(Directory.GetFiles(_dir).Where(f => Path.GetFileName(f).StartsWith("ornek_", StringComparison.Ordinal)), f => Assert.Fail(f));
    }

    /// <summary>
    /// Asıl işin önizlemeye taşıdığı iki şey: otomatik kırpmanın bulduğu dikdörtgen (siyah bantlar iki karede de
    /// yoktur) ve aynı biçimli dosyaların liste dosyasıyla birleştirilmesi (istenen an ikinci dosyaya düşse de bulunur).
    /// </summary>
    [FactIfFFmpeg]
    public async Task Auto_crop_and_merged_files_are_previewed_like_the_real_job()
    {
        string[] encode = ["-c:v", "libx264", "-preset", "ultrafast", "-crf", "6", "-pix_fmt", "yuv420p"];
        var banded = Path.Combine(_dir, "siyah bantlı.mp4");
        var first = Path.Combine(_dir, "kayıt 1.mkv");
        var second = Path.Combine(_dir, "kayıt 2.mkv");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=640x270:r=30:d=3,noise=alls=25:allf=t,pad=640:360:0:45", .. encode, banded]);
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=3,noise=alls=25:allf=t", .. encode, first]);
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=3,noise=alls=25:allf=t:all_seed=7", .. encode, second]);

        var probe = new MediaProbe(_locator);
        var catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        var scores = new List<string>();

        // Otomatik kırpma: dikdörtgeni asıl işte olduğu gibi cropdetect bulur, önizleme onu kullanır
        var letterboxed = await probe.ProbeAsync(banded, CancellationToken.None);
        var crop = await Analyzers.DetectCropAsync(_locator.FFmpeg!, letterboxed, CancellationToken.None);
        Assert.NotNull(crop);
        Assert.InRange(crop.Height, 262, 272);
        var cropped = Request(letterboxed, s => { s.Video.Quality = 12; s.Picture.AutoCrop = true; }, catalog) with { Crop = crop };
        await AssertSameMoment("otomatik kırpma", cropped, 1.5, (crop.Width, crop.Height), scores);

        // Birleştirilmiş iki kayıt: 3 + 3 sn; 4,5. saniye ikinci dosyanın ortasıdır
        var merged = MergePlan.Combine([await probe.ProbeAsync(first, CancellationToken.None), await probe.ProbeAsync(second, CancellationToken.None)]);
        Assert.Equal(MergeMode.Demuxer, merged.Merge);
        var list = Path.Combine(_dir, "liste.txt");
        await File.WriteAllTextAsync(list, MergePlan.ListFile(merged.Parts.Select(p => p.Path)), new System.Text.UTF8Encoding(false));
        var joined = Request(merged, s => s.Video.Quality = 12, catalog) with { ConcatList = list };
        Assert.Null(PreviewBuilder.Unavailable(joined));
        await AssertSameMoment("birleştirilmiş, ikinci dosyadan", joined, 4.5, (640, 360), scores);
        await AssertSameMoment("birleştirilmiş, ek yerinden", joined, 3.0, (640, 360), scores);

        if (Environment.GetEnvironmentVariable("FFBATCH_TEST_VERBOSE") == "1") Console.WriteLine(string.Join("\n", scores));
    }

    [FactIfFFmpeg]
    public async Task Look_changing_filters_and_gif_show_up_only_in_the_encoded_frame()
    {
        var clip = Path.Combine(_dir, "düz.mp4");
        var logo = Path.Combine(_dir, "logo.png");
        await Gen(["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=3", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "10", "-pix_fmt", "yuv420p", clip]);
        await Gen(["-f", "lavfi", "-i", "color=red:s=200x80,format=rgba", "-frames:v", "1", logo]);
        var media = await new MediaProbe(_locator).ProbeAsync(clip, CancellationToken.None);
        var catalog = await EncoderCatalog.DetectAsync(_locator.FFmpeg!, CancellationToken.None);
        var log = new List<string>();

        // Filigran yalnızca çıktıda görünür: iki kare aynı boyutta ama artık birbirinin aynısı değil.
        var plain = await PreviewBuilder.RenderAsync(Request(media, s => s.Video.Quality = 14, catalog), 1.5, _dir, Run, CancellationToken.None, log.Add);
        var marked = await PreviewBuilder.RenderAsync(Request(media, s => { s.Video.Quality = 14; s.Picture.Watermark.Path = logo; s.Picture.Watermark.WidthPercent = 40; }, catalog),
            1.5, _dir, Run, CancellationToken.None, log.Add);
        Assert.True(plain is not null && marked is not null, string.Join(" | ", log));
        Assert.Equal(PngSize(marked.BeforePath), PngSize(marked.AfterPath));
        var clean = await Similarity(plain.AfterPath, plain.BeforePath);
        var stamped = await Similarity(marked.AfterPath, marked.BeforePath);
        Assert.True(clean > 97, $"{clean}");
        Assert.True(stamped < clean - 1, $"filigranlı {stamped}, filigransız {clean}");
        // Kaynak kareleri ise aynıdır: filigran kaynağa uygulanmadı.
        Assert.True(await Similarity(plain.BeforePath, marked.BeforePath) > 99.9);

        // Hedef boyut: örnek, bütün videonun bit hızıyla kodlanır (3 sn'lik video 1 MB'a sığacak).
        var sized = await PreviewBuilder.RenderAsync(Request(media, s => { s.Video.RateControl = RateControl.TargetSize; s.Video.TargetSizeMb = 1; }, catalog),
            1.5, _dir, Run, CancellationToken.None, log.Add);
        Assert.True(sized is not null, string.Join(" | ", log));
        Assert.True(await Similarity(sized.AfterPath, sized.BeforePath) > 90);
        Assert.InRange(sized.Kbps, 300, 6000);

        // GIF: palet filtreleri örnekte çalışır, kaynak karesi palete indirilmez.
        var gif = await PreviewBuilder.RenderAsync(Request(media, s => { s.Container = Container.Gif; s.Picture.MaxHeight = 180; s.Picture.MaxFps = 10; }, catalog),
            1.5, _dir, Run, CancellationToken.None, log.Add);
        Assert.True(gif is not null, string.Join(" | ", log));
        Assert.Equal((320, 180), PngSize(gif.BeforePath));
        Assert.Equal((320, 180), PngSize(gif.AfterPath));
        Assert.InRange(await Similarity(gif.AfterPath, gif.BeforePath), 60, 99.5);
    }

    [FactIfFFmpeg]
    public async Task A_failed_sample_reports_why_and_leaves_no_files()
    {
        var media = Clip(60, Path.Combine(_dir, "yok.mkv"));
        var log = new List<string>();

        var frames = await PreviewBuilder.RenderAsync(Request(media), 30, _dir, Run, CancellationToken.None, log.Add);

        Assert.Null(frames);
        Assert.StartsWith("Örnek kodlanamadı: ", Assert.Single(log));
        Assert.Empty(Directory.GetFiles(_dir));
    }
}
