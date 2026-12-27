using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// "Hedef kalite": arama algoritması (sahte bir puan eğrisiyle), örnek planı, örnek ve ölçüm komutları, puanın okunması.
/// Aynı komutlar gerçek ffmpeg ile <see cref="QualityIntegrationTests"/> içinde de çalıştırılır.
/// </summary>
public class QualitySearchTests
{
    private static readonly QualityScale X264 = QualityScale.For(new ResolvedEncoder("libx264", EncoderBackend.Cpu, VideoCodec.H264))!;

    private static MediaInfo Clip(double seconds, int width = 1920, int height = 1080, string path = "film.mkv") => FFprobeParser.Parse(path, $$"""
        {
          "streams": [
            { "index": 0, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" },
            { "index": 1, "codec_name": "h264", "codec_type": "video", "width": {{width}}, "height": {{height}}, "pix_fmt": "yuv420p", "avg_frame_rate": "24/1" },
            { "index": 2, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "tur" } }
          ],
          "format": { "format_name": "matroska,webm", "duration": "{{seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}}", "size": "900000000" }
        }
        """);

    private static BuildRequest Request(MediaInfo m, Action<EncodeSettings>? configure = null, string? list = null)
    {
        var settings = new EncodeSettings();
        settings.Video.Backend = EncoderBackend.Cpu;
        settings.Video.RateControl = RateControl.TargetQuality;
        configure?.Invoke(settings);
        var s = SettingsNormalizer.Normalize(settings, m).Settings;
        return new BuildRequest
        {
            Media = m,
            Settings = s,
            Encoder = EncoderCatalog.SoftwareOnly.Resolve(s.Video.Codec, s.Video.Backend),
            OutputPath = "out" + EncodeSettings.ExtensionFor(s.Container),
            ConcatList = list
        };
    }

    /// <summary>Verilen eğriyle arar; hangi değerlerin hangi sırayla denendiğini de döndürür.</summary>
    private static async Task<(QualitySearchResult? Result, List<int> Tried)> Search(Func<int, double?> curve, double target, int start = 23, QualityScale? scale = null)
    {
        var tried = new List<int>();
        var result = await QualitySearch.FindAsync(scale ?? X264, target, start, (q, _) =>
        {
            tried.Add(q);
            return Task.FromResult(curve(q) is { } score ? new QualityProbe(q, score, 1000 - q) : null);
        }, CancellationToken.None);
        return (result, tried);
    }

    // ------------------------------------------------------------------ arama

    [Theory]
    [InlineData(0.8, 93, 23)]     // tipik film: CRF başına 0,8 puan
    [InlineData(0.8, 93, 34)]     // kötü bir başlangıç değeri
    [InlineData(0.8, 93, 14)]
    [InlineData(1.6, 95, 23)]     // dik eğri: hareketli, kumlu görüntü
    [InlineData(0.3, 96, 23)]     // yatık eğri: çizgi film
    [InlineData(0.5, 80, 23)]
    public async Task Search_finds_the_smallest_file_that_still_meets_the_target(double slope, double target, int start)
    {
        double Curve(int q) => 100 - slope * (q - X264.Best);

        var (result, tried) = await Search(q => Curve(q), target, start);

        Assert.NotNull(result);
        Assert.True(result.Reached);
        Assert.True(result.Score >= target, $"seçilen {result.Quality} puanı {result.Score}");
        // Ya tam isabet (hedefin yarım puan üstünde) ya da bir sonraki değer hedefin altında kalıyor.
        Assert.True(result.Score - target <= QualitySearch.Tolerance || Curve(result.Quality + 1) < target || result.Quality == X264.Worst,
            $"{result.Quality} seçildi ama {result.Quality + 1} de yetiyordu ({Curve(result.Quality + 1)}); denenenler: {string.Join(", ", tried)}");
        Assert.InRange(tried.Count, 1, QualitySearch.MaxProbes);
        Assert.Equal(tried.Count, tried.Distinct().Count());
        Assert.All(tried, q => Assert.InRange(q, X264.Best, X264.Worst));
        Assert.Equal(1000 - result.Quality, result.Bytes);
    }

    [Fact]
    public async Task Typical_curve_is_solved_in_a_handful_of_probes()
    {
        var (result, tried) = await Search(q => 100 - 0.8 * (q - 12), 93);

        // 23 → 91,2 yetmez. Tipik eğimle 21 denenir (92,8: hâlâ az); iki noktadan çıkan gerçek eğim 20'yi gösterir (93,6).
        // 20 yetiyor, 21 yetmiyor: arada denenecek değer kalmadı.
        Assert.Equal([23, 21, 20], tried);
        Assert.Equal(20, result!.Quality);
        Assert.Equal(93.6, result.Score, 6);
    }

    [Fact]
    public async Task Curved_scores_are_bracketed_and_narrowed_down()
    {
        // Gerçek eğriler düz değildir: yüksek kalitede doyar, düşükte hızla düşer.
        double Curve(int q) => 99.5 - 0.02 * Math.Pow(q - 12, 2);

        var (result, tried) = await Search(q => Curve(q), 93);

        Assert.True(result!.Reached);
        Assert.Equal(30, result.Quality);                // 12 + √(6,5 / 0,02) = 30,03
        Assert.True(tried.Count <= QualitySearch.MaxProbes, string.Join(", ", tried));
    }

    [Fact]
    public async Task Unreachable_target_uses_the_best_looking_setting_and_says_so()
    {
        // Çok kumlu kaynak: en iyi ayarda bile 91'i geçmiyor.
        var (result, tried) = await Search(q => 91 - 0.5 * (q - 12), 95);

        Assert.False(result!.Reached);
        Assert.Equal(X264.Best, result.Quality);
        Assert.Equal(91, result.Score);
        Assert.Equal(X264.Best, tried[^1]);
        Assert.True(tried.Count <= 4, string.Join(", ", tried));
    }

    [Fact]
    public async Task Target_met_everywhere_ends_at_the_smallest_file_setting()
    {
        var (result, tried) = await Search(_ => 99.9, 90);

        Assert.True(result!.Reached);
        Assert.Equal(X264.Worst, result.Quality);
        Assert.True(tried.Count <= 4, string.Join(", ", tried));
    }

    [Fact]
    public async Task A_result_just_above_the_target_ends_the_search_at_once()
    {
        var (result, tried) = await Search(_ => 93.4, 93, start: 26);

        Assert.Equal([26], tried);
        Assert.Equal(26, result!.Quality);
    }

    [Fact]
    public async Task Failed_measurement_gives_up_but_keeps_what_was_already_found()
    {
        var (nothing, first) = await Search(_ => null, 93);
        Assert.Null(nothing);
        Assert.Single(first);

        // İlk deneme yeterli, ikincisi ölçülemedi: eldeki yeterli değerle devam edilir.
        var calls = 0;
        var (partial, tried) = await Search(_ => ++calls == 1 ? 97 : null, 93);
        Assert.Equal(2, tried.Count);
        Assert.True(partial!.Reached);
        Assert.Equal(23, partial.Quality);
    }

    [Fact]
    public async Task Noisy_scores_never_repeat_a_probe_or_run_forever()
    {
        var random = new Random(41);
        for (var round = 0; round < 200; round++)
        {
            var target = 85 + random.NextDouble() * 12;
            var slope = 0.2 + random.NextDouble() * 1.5;
            var (result, tried) = await Search(q => 100 - slope * (q - 12) + (random.NextDouble() - 0.5) * 1.5, target, start: 12 + random.Next(29));

            Assert.NotNull(result);
            Assert.InRange(tried.Count, 1, QualitySearch.MaxProbes);
            Assert.Equal(tried.Count, tried.Distinct().Count());
            Assert.Contains(result.Quality, tried);
        }
    }

    [Fact]
    public async Task Start_value_outside_the_scale_is_pulled_inside()
    {
        var (_, low) = await Search(_ => 93.2, 93, start: 0);
        var (_, high) = await Search(_ => 93.2, 93, start: 51);

        Assert.Equal([X264.Best], low);
        Assert.Equal([X264.Worst], high);
    }

    [Fact]
    public async Task Cancellation_stops_the_search()
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => QualitySearch.FindAsync(X264, 93, 23, (q, _) =>
        {
            cts.Cancel();
            return Task.FromResult<QualityProbe?>(new QualityProbe(q, 99, 1));
        }, cts.Token));
    }

    [Theory]
    [InlineData("libx264", EncoderBackend.Cpu, "CRF", 12, 40)]
    [InlineData("libx265", EncoderBackend.Cpu, "CRF", 12, 40)]
    [InlineData("libsvtav1", EncoderBackend.Cpu, "CRF", 16, 56)]
    [InlineData("libaom-av1", EncoderBackend.Cpu, "CRF", 16, 56)]
    [InlineData("libvpx-vp9", EncoderBackend.Cpu, "CRF", 14, 54)]
    [InlineData("hevc_nvenc", EncoderBackend.Nvenc, "CQ", 14, 44)]
    [InlineData("h264_qsv", EncoderBackend.Qsv, "ICQ", 14, 44)]
    [InlineData("h264_amf", EncoderBackend.Amf, "QP", 14, 44)]
    [InlineData("av1_amf", EncoderBackend.Amf, "QP", 40, 200)]
    public void Every_lossy_encoder_has_a_quality_scale(string name, EncoderBackend backend, string label, int best, int worst) =>
        Assert.Equal(new QualityScale(label, best, worst), QualityScale.For(new ResolvedEncoder(name, backend, VideoCodec.H264)));

    [Theory]
    [InlineData("prores_ks")]
    [InlineData("ffv1")]
    [InlineData("dnxhd")]
    [InlineData("gif")]
    [InlineData("copy")]
    public void Encoders_without_a_quality_setting_have_no_scale(string name) =>
        Assert.Null(QualityScale.For(new ResolvedEncoder(name, EncoderBackend.Cpu, VideoCodec.ProRes)));

    // ------------------------------------------------------------------ örnek planı

    [Fact]
    public void Short_clip_is_tested_whole()
    {
        var samples = QualitySearch.PlanSamples(new EncodeSettings(), Clip(12.5));

        Assert.Equal([new SampleWindow(0, 12.5)], samples);
    }

    [Theory]
    [InlineData(25, 2)]
    [InlineData(300, 2)]       // 5 dk
    [InlineData(1500, 4)]      // 25 dk
    [InlineData(7200, 6)]      // 2 saat: en çok altı örnek
    public void Samples_are_spread_evenly_and_never_touch_the_ends(double seconds, int expected)
    {
        var samples = QualitySearch.PlanSamples(new EncodeSettings(), Clip(seconds));

        Assert.Equal(expected, samples.Count);
        Assert.All(samples, x => Assert.Equal(QualitySearch.SampleSeconds, x.Duration));
        Assert.True(samples[0].Start > 0);
        Assert.True(samples[^1].Start + samples[^1].Duration < seconds);
        for (var i = 1; i < samples.Count; i++)
            Assert.True(samples[i].Start >= samples[i - 1].Start + samples[i - 1].Duration, "örnekler üst üste biniyor");
        // Eşit aralık: baştaki boşluk ile sondaki boşluk aynıdır.
        Assert.Equal(samples[0].Start, seconds - samples[^1].Start - samples[^1].Duration, 2);
    }

    [Fact]
    public void Samples_stay_inside_the_part_being_converted()
    {
        var s = new EncodeSettings { TrimStart = 600, TrimEnd = 900 };

        var samples = QualitySearch.PlanSamples(s, Clip(3600));

        Assert.Equal(2, samples.Count);
        Assert.All(samples, x => Assert.InRange(x.Start, 600, 900 - x.Duration));
    }

    [Fact]
    public void Unknown_duration_gives_no_samples()
    {
        Assert.Empty(QualitySearch.PlanSamples(new EncodeSettings(), Clip(0)));
        Assert.Empty(QualitySearch.PlanSamples(new EncodeSettings { TrimStart = 50 }, Clip(50.2)));
    }

    // ------------------------------------------------------------------ komutlar

    [Fact]
    public void Sample_is_encoded_with_the_same_filters_and_encoder_options_but_silent_and_at_the_tried_quality()
    {
        var request = Request(Clip(3600), s =>
        {
            s.Picture.MaxHeight = 720; s.Picture.Denoise = DenoiseLevel.Light;
            s.Video.Quality = 23; s.Video.KeyframeSeconds = 2; s.Video.Tune = "film";
            s.FadeIn = 2; s.FadeOut = 2;
            s.Audio.Normalize = true;
            s.TrimStart = 100; s.TrimEnd = 2000;
        });

        var sample = QualitySearch.SampleRequest(request, new SampleWindow(733.5, 8), 27, "ornek.mp4");
        var a = TestData.Join(ArgumentBuilder.Build(sample));

        Assert.StartsWith("-ss 733.5 -i film.mkv -t 8 -map 0:1 ", a);
        // Karartma yok. Kareler sıfırdan başlayan sabit ızgaraya oturtulur; ölçümde kaynak da aynı ızgaraya oturur.
        Assert.Contains("-vf setpts=PTS-STARTPTS,scale=-2:720:flags=lanczos,hqdn3d=1.5:1.5:6:6,fps=24 ", a);
        Assert.Contains("-c:v libx264 -preset medium -crf 27 -tune film -g 48 -pix_fmt yuv420p", a);
        Assert.Contains(" -an -sn ", a);
        Assert.DoesNotContain("0:0", a);          // ses eşlenmez
        Assert.DoesNotContain("loudnorm", a);
        Assert.DoesNotContain("fade", a);
        Assert.Contains("-map_metadata -1 -map_chapters -1", a);
        Assert.DoesNotContain("faststart", a);
        Assert.EndsWith("ornek.mp4", a);
        // Asıl işin ayarlarına dokunulmaz
        Assert.Equal(23, request.Settings.Video.Quality);
        Assert.Equal(RateControl.TargetQuality, request.Settings.Video.RateControl);
        Assert.Equal(100, request.Settings.TrimStart);
    }

    [Fact]
    public void Burned_in_subtitles_stay_in_the_sample_because_they_are_part_of_the_picture()
    {
        var request = Request(Clip(600), s => { s.Subtitles.Mode = SubtitleMode.BurnIn; s.Subtitles.IncludeSidecar = false; });

        var sample = QualitySearch.SampleRequest(request, new SampleWindow(200, 8), 20, "ornek.mp4");
        var a = TestData.Join(ArgumentBuilder.Build(sample));

        // Altyazı filtresi dosyadaki asıl zamana bakar: örneğin başladığı saniye kadar kaydırılır.
        Assert.Contains("setpts=PTS+200/TB,subtitles='film.mkv':si=0,setpts=PTS-200/TB", a);
    }

    [Fact]
    public void Only_samples_are_put_on_the_frame_grid_and_a_speed_change_does_not_repeat_it()
    {
        var request = Request(Clip(600), s => s.Speed = 2);

        var job = TestData.Join(ArgumentBuilder.Build(request));
        var sample = TestData.Join(ArgumentBuilder.Build(QualitySearch.SampleRequest(request, new SampleWindow(0, 8), 20, "ornek.mp4")));

        // Asıl kodlamanın zaman damgalarına dokunulmaz.
        Assert.Contains("-vf setpts=PTS/2,fps=24 ", job);
        Assert.DoesNotContain("STARTPTS", job);
        // Hız değişikliği zaten aynı kare hızına oturtur; ikinci bir fps eklenmez.
        Assert.Contains("-vf setpts=PTS-STARTPTS,setpts=PTS/2,fps=24 ", sample);
    }

    [Theory]
    [InlineData(30, "30")]
    [InlineData(25, "25")]
    [InlineData(29.97002997, "30000/1001")]
    [InlineData(23.976, "24000/1001")]
    [InlineData(59.94, "60000/1001")]
    [InlineData(12.5, "12.5")]
    [InlineData(29.83, "29.83")]
    [InlineData(0, "30")]
    public void Frame_rates_are_written_so_that_broadcast_rates_stay_exact(double fps, string expected) =>
        Assert.Equal(expected, ArgumentBuilder.RateText(fps));

    [Fact]
    public void Measurement_runs_the_source_through_the_same_filters_and_compares_at_full_hd()
    {
        var request = Request(Clip(3600), s => { s.Picture.MaxHeight = 720; s.Picture.CropAspect = "4:3"; });
        var window = new SampleWindow(733.5, 8);
        var sample = QualitySearch.SampleRequest(request, window, 27, "ornek.mp4");

        var args = QualitySearch.MeasureArgs(sample, window, "ornek.mp4", QualityMetric.Vmaf(8));

        Assert.Equal(["-i", "ornek.mp4", "-ss", "733.5", "-t", "8", "-i", "film.mkv", "-filter_complex"], args.Take(9));
        // 1440×1080'e kırpılıp 960×720'ye küçültülen görüntü, 1080p ekranda izlenir gibi 1440×1080'de karşılaştırılır.
        Assert.Equal("[0:v]setpts=PTS-STARTPTS,fps=24,scale=1440:1080:flags=bicubic,format=yuv420p[d];"
                     + "[1:1]setpts=PTS-STARTPTS,crop=1440:1080:240:0,scale=-2:720:flags=lanczos,fps=24,scale=1440:1080:flags=bicubic,format=yuv420p[r];"
                     + "[d][r]libvmaf=shortest=1:n_threads=8", args[9]);
        Assert.Equal(["-an", "-sn", "-f", "null", "-"], args.Skip(10));
    }

    [Fact]
    public void Measurement_without_filters_reads_the_source_directly_and_keeps_ten_bit()
    {
        var request = Request(Clip(600, 3840, 2160), s => { s.Video.Codec = VideoCodec.Hevc; s.Video.TenBit = true; s.Container = Container.Mkv; });
        var window = new SampleWindow(0, 8);
        var sample = QualitySearch.SampleRequest(request, window, 24, "ornek.mkv");

        var args = QualitySearch.MeasureArgs(sample, window, "ornek.mkv", QualityMetric.Vmaf(4));

        Assert.DoesNotContain("-ss", args);
        Assert.Equal("[0:v]setpts=PTS-STARTPTS,fps=24,scale=3840:2160:flags=bicubic,format=yuv420p10le[d];"
                     + "[1:1]setpts=PTS-STARTPTS,fps=24,scale=3840:2160:flags=bicubic,format=yuv420p10le[r];"
                     + "[d][r]libvmaf=shortest=1:n_threads=4", args[args.IndexOf("-filter_complex") + 1]);
    }

    [Fact]
    public void Watermark_graph_keeps_its_own_labels_inside_the_measurement()
    {
        var request = Request(Clip(600), s => s.Picture.Watermark.Path = "logo.png");
        var window = new SampleWindow(100, 8);
        var sample = QualitySearch.SampleRequest(request, window, 24, "ornek.mp4");

        var graph = QualitySearch.MeasureArgs(sample, window, "ornek.mp4", QualityMetric.Ssim)[9];

        Assert.Contains(";[1:1]setpts=PTS-STARTPTS[base];movie='logo.png',scale=288:-1,format=rgba[wm];[base][wm]overlay=W-w-38:H-h-38:format=auto,fps=24,scale=", graph);
        Assert.EndsWith("[r];[d][r]ssim=shortest=1", graph);
    }

    [Fact]
    public void Joined_same_format_files_are_sampled_through_the_list_file()
    {
        var a = Clip(60, path: "a.mp4");
        var merged = MergePlan.Combine([a, Clip(60, path: "b.mp4")]);
        Assert.Equal(MergeMode.Demuxer, merged.Merge);
        var request = Request(merged, list: "liste.txt");
        var window = new SampleWindow(70, 8);       // ikinci dosyanın içinde

        var sample = QualitySearch.SampleRequest(request, window, 24, "ornek.mp4");
        var encode = TestData.Join(ArgumentBuilder.Build(sample));
        var measure = TestData.Join(QualitySearch.MeasureArgs(sample, window, "ornek.mp4", QualityMetric.Vmaf(2)));

        Assert.StartsWith("-f concat -safe 0 -ss 70 -i liste.txt -t 8 ", encode);
        Assert.StartsWith("-i ornek.mp4 -f concat -safe 0 -ss 70 -t 8 -i liste.txt ", measure);
    }

    [Theory]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(3840, 2160, 3840, 2160)]
    [InlineData(1280, 720, 1920, 1080)]
    [InlineData(640, 360, 1920, 1080)]
    [InlineData(960, 720, 1440, 1080)]       // 4:3
    [InlineData(1280, 536, 1920, 804)]       // sinema oranı: genişlik sınırlar
    [InlineData(1080, 1920, 1080, 1920)]     // dikey video zaten yeterince büyük
    [InlineData(405, 721, 606, 1080)]        // tek sayılar çifte yuvarlanır
    [InlineData(0, 0, 1920, 1080)]
    public void Small_pictures_are_compared_as_if_watched_full_screen(int width, int height, int expectedWidth, int expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight), QualitySearch.ComparisonSize(width, height));

    // ------------------------------------------------------------------ ölçüm çıktısı

    [Fact]
    public void Scores_are_read_from_ffmpeg_output()
    {
        const string vmaf = """
            [Parsed_libvmaf_6 @ 000001f3c0a4e2c0] VMAF score: 91.000000
            frame=  192 fps= 61 q=-0.0 size=N/A time=00:00:08.00 bitrate=N/A speed=2.5x
            [Parsed_libvmaf_6 @ 000001f3c0a4e2c0] VMAF score: 93.412345
            """;
        const string ssim = "[Parsed_ssim_7 @ 0x55bc36c12100] SSIM Y:0.874219 (9.003865) U:0.860192 (8.544671) V:0.866914 (8.758678) All:0.870664 (8.882804)";

        Assert.Equal(93.412345, QualityMetric.ParseVmaf(vmaf)!.Value, 6);
        Assert.Equal(87.0664, QualityMetric.ParseSsim(ssim)!.Value, 4);
        Assert.Null(QualityMetric.ParseVmaf("[libvmaf @ 0x1] could not load model"));
        Assert.Null(QualityMetric.ParseVmaf(ssim));
        Assert.Null(QualityMetric.ParseSsim(""));
    }

    [Fact]
    public void Filter_list_tells_whether_vmaf_can_be_measured()
    {
        const string output = """
            Filters:
              T.. = Timeline support
              .S. = Slice threading
              ..C = Command support
              A = Audio input/output
              V = Video input/output
              N = Dynamic number and/or type of input/output
              | = Source or sink filter
             ... abench            A->A       Benchmark part of a filtergraph.
             TS. libvmaf           VV->V      Calculate the VMAF between two video streams.
             ..C scale             V->V       Scale the input video size and/or convert the image format.
             ... vmafmotion        V->V       Calculate the VMAF Motion score.
             ... nullsrc           |->V       Null video source, return unprocessed video frames.
            """;

        var filters = EncoderCatalog.ParseFilterList(output);

        Assert.Equal(["abench", "libvmaf", "scale", "vmafmotion", "nullsrc"], filters);
        Assert.True(new EncoderCatalog(["libx264"], filters).CanMeasureVmaf);
        Assert.NotNull(QualityMetric.BestFor(new EncoderCatalog(["libx264"], filters)));
        // vmafmotion başka bir filtredir; libvmaf'ın yerini tutmaz.
        Assert.False(new EncoderCatalog(["libx264"], ["scale", "vmafmotion"]).CanMeasureVmaf);
        Assert.False(EncoderCatalog.SoftwareOnly.CanMeasureVmaf);
        Assert.Null(QualityMetric.BestFor(EncoderCatalog.SoftwareOnly));
    }

    // ------------------------------------------------------------------ ayarlar

    [Fact]
    public void Target_quality_encodes_by_quality_value_in_a_single_pass()
    {
        var request = Request(Clip(600), s => { s.Video.Quality = 26; s.Video.TwoPass = true; });

        var a = TestData.Join(ArgumentBuilder.Build(request));

        Assert.Contains("-c:v libx264 -preset medium -crf 26 ", a);
        Assert.DoesNotContain("-b:v", a);
        Assert.DoesNotContain("-pass", a);
        Assert.False(request.Settings.Video.UsesBitrate);
    }

    [Theory]
    [InlineData(VideoCodec.ProRes)]
    [InlineData(VideoCodec.DnxHr)]
    [InlineData(VideoCodec.Ffv1)]
    [InlineData(VideoCodec.Copy)]
    public void Codecs_without_a_quality_setting_quietly_ignore_target_quality(VideoCodec codec)
    {
        var s = new EncodeSettings { Container = Container.Mkv };
        s.Video.Codec = codec;
        s.Video.RateControl = RateControl.TargetQuality;

        var r = SettingsNormalizer.Normalize(s, Clip(600));

        Assert.Equal(RateControl.ConstantQuality, r.Settings.Video.RateControl);
        Assert.DoesNotContain(r.Warnings, w => w.Contains("hedef kalite", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Gif_ignores_target_quality_too()
    {
        var s = new EncodeSettings { Container = Container.Gif };
        s.Video.RateControl = RateControl.TargetQuality;

        Assert.Equal(RateControl.ConstantQuality, SettingsNormalizer.Normalize(s, Clip(10)).Settings.Video.RateControl);
    }

    [Fact]
    public void Joining_different_formats_falls_back_to_the_quality_level_with_a_warning()
    {
        var merged = MergePlan.Combine([Clip(60, path: "a.mp4"), Clip(60, 1280, 720, "b.mp4")]);
        Assert.Equal(MergeMode.Filter, merged.Merge);
        var s = new EncodeSettings();
        s.Video.RateControl = RateControl.TargetQuality;

        var r = SettingsNormalizer.Normalize(s, merged);

        Assert.Equal(RateControl.ConstantQuality, r.Settings.Video.RateControl);
        Assert.Contains(r.Warnings, w => w.Contains("hedef kalite aranamaz"));
    }

    [Theory]
    [InlineData(double.NaN, 93)]
    [InlineData(150, 99)]
    [InlineData(10, 70)]
    [InlineData(95, 95)]
    public void Target_score_is_kept_in_a_sensible_range(double input, double expected)
    {
        var s = new EncodeSettings();
        s.Video.TargetVmaf = input;

        Assert.Equal(expected, SettingsNormalizer.Normalize(s, null).Settings.Video.TargetVmaf);
    }

    [Fact]
    public void Target_quality_survives_saving_and_loading()
    {
        var s = new EncodeSettings();
        s.Video.RateControl = RateControl.TargetQuality;
        s.Video.TargetVmaf = 95;

        var copy = s.Clone();

        Assert.Equal(RateControl.TargetQuality, copy.Video.RateControl);
        Assert.Equal(95, copy.Video.TargetVmaf);
    }

    [Fact]
    public void Size_estimate_scales_the_samples_up_to_the_converted_part()
    {
        var result = new QualitySearchResult(27, 93.2, true, Bytes: 4_000_000, Probes: []);
        IReadOnlyList<SampleWindow> samples = [new(100, 8), new(200, 8)];

        // 16 sn örnek 4 MB tuttu → 1600 sn'lik video 400 MB
        Assert.Equal(400_000_000, QualitySearch.EstimateVideoBytes(result, samples, new EncodeSettings(), Clip(1600)));
        Assert.Equal(100_000_000, QualitySearch.EstimateVideoBytes(result, samples, new EncodeSettings { TrimStart = 100, TrimEnd = 500 }, Clip(1600)));
    }
}
