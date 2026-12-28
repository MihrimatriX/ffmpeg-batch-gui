using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>Kaynak ile çıktının yan yana oynatılması: komutlar (saf) ve gerçek ffmpeg ile karelerin eşleşmesi.</summary>
public sealed class VideoComparisonTests : IAsyncLifetime
{
    private const string Noise = "noise=alls=25:allf=t";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffbatch-ks-" + Guid.NewGuid().ToString("N"));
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

    private static MediaInfo Clip(double seconds, double fps = 24) => FFprobeParser.Parse("film.mkv", string.Create(System.Globalization.CultureInfo.InvariantCulture, $$"""
        {
          "streams": [ { "index": 1, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "avg_frame_rate": "{{fps * 1000}}/1000" } ],
          "format": { "format_name": "matroska,webm", "duration": "{{seconds}}", "size": "900000000" }
        }
        """));

    private static BuildRequest Request(MediaInfo media, Action<EncodeSettings>? configure = null, string output = "cikti.mp4")
    {
        var settings = new EncodeSettings();
        settings.Video.Backend = EncoderBackend.Cpu;
        configure?.Invoke(settings);
        var s = SettingsNormalizer.Normalize(settings, media).Settings;
        return new BuildRequest { Media = media, Settings = s, OutputPath = output, Encoder = EncoderCatalog.SoftwareOnly.Resolve(s.Video.Codec, s.Video.Backend) };
    }

    // ------------------------------------------------------------ hesaplar

    [Fact]
    public void Both_videos_are_read_from_the_same_moment_in_one_command()
    {
        var pair = new ComparisonPair(Request(Clip(600), s => { s.TrimStart = 100; s.Speed = 2; s.Picture.Denoise = DenoiseLevel.Light; s.FadeIn = 3; }), "cikti.mp4", 0, 250);
        var args = TestData.Join(VideoComparison.FrameArgs(pair, 50, (640, 360), stillOnly: false));

        // Çıktının 50. saniyesi, iki kat hızda kaynağın 100 + 100. saniyesidir; ikisi de üç kare (tam 125 ms) önceden başlar.
        Assert.Contains("-ss 49.875 -t 200.125 -i cikti.mp4 -ss 199.75 -t 400.25 -i film.mkv", args);
        Assert.Equal(3, args.Split("trim=start_frame=3").Length);
        Assert.Contains("vstack=shortest=1", args);
        Assert.EndsWith("-f rawvideo -pix_fmt bgra pipe:1", args);
        Assert.DoesNotContain("hqdn3d", args);      // kaynak olduğu gibi görünür
        Assert.DoesNotContain("fade", args);

        // Puan yalnızca kodlamanın kaybını ölçer: orada kaynak da aynı filtreden geçer.
        Assert.Contains("hqdn3d", TestData.Join(VideoComparison.ScoreArgs(pair, 50, 3, QualityMetric.Ssim)));
        // Kaydırma yalnızca kaynağın atlanan kare sayısını değiştirir.
        Assert.Contains("trim=start_frame=4", TestData.Join(VideoComparison.FrameArgs(pair with { FrameShift = 1 }, 50, (640, 360), stillOnly: true)));
    }

    [Fact]
    public void Playback_is_capped_but_a_paused_frame_keeps_the_real_rate()
    {
        var pair = new ComparisonPair(Request(Clip(60, 60)), "cikti.mp4", 0, 60);

        Assert.Contains("framestep=2,", TestData.Join(VideoComparison.FrameArgs(pair, 5, (640, 360), stillOnly: false)));
        var still = TestData.Join(VideoComparison.FrameArgs(pair, 5, (640, 360), stillOnly: true));
        Assert.Contains("fps=60,", still);
        Assert.Contains("-frames:v 1", still);
    }

    [Fact]
    public void Panel_fits_the_limit_without_enlarging()
    {
        Assert.Equal((1280, 720), VideoComparison.PanelSize(Request(Clip(60)), 1280, 720));
        Assert.Equal((1920, 1080), VideoComparison.PanelSize(Request(Clip(60)), 3840, 2160));
        Assert.Equal((404, 720), VideoComparison.PanelSize(Request(Clip(60), s => s.Picture.Rotate = 90), 1280, 720));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 100)]
    [InlineData(299, 292)]      // sona taşmaz
    public void Segment_starts_at_the_position_and_stays_inside(double position, double start) =>
        Assert.Equal((start, VideoComparison.SegmentSeconds), VideoComparison.Segment(Request(Clip(600), s => s.Speed = 2), position));

    [Fact]
    public void Encoding_position_follows_the_pass_being_run()
    {
        Assert.Equal(150, VideoComparison.EncodingPosition(Request(Clip(600)), 0.25), 6);

        var twoPass = Request(Clip(600), s => { s.Video.Codec = VideoCodec.H264; s.Video.RateControl = RateControl.AverageBitrate; s.Video.TwoPass = true; });
        Assert.Equal(300, VideoComparison.EncodingPosition(twoPass, 0.25), 6);
        Assert.Equal(300, VideoComparison.EncodingPosition(twoPass, 0.75), 6);
    }

    [Fact]
    public void Scores_cover_a_short_video_and_sample_a_long_one_without_the_faded_ends()
    {
        var small = VideoComparison.PlanScores(new ComparisonPair(Request(Clip(10)), "c.mp4", 0, 10));
        Assert.Equal([0, 2, 4, 6, 8], small.Select(x => x.Start));
        Assert.All(small, x => Assert.Equal(2, x.Duration));

        var large = VideoComparison.PlanScores(new ComparisonPair(Request(Clip(3600), s => { s.FadeIn = 5; s.FadeOut = 5; }), "c.mp4", 0, 3600));
        Assert.Equal(VideoComparison.MaxScores, large.Count);
        Assert.True(large[0].Start >= 5 && large[^1].Start + large[^1].Duration <= 3595);
        Assert.Empty(VideoComparison.PlanScores(new ComparisonPair(Request(Clip(1)), "c.mp4", 0, 0.1)));
    }

    [Fact]
    public void Missing_source_is_explained()
    {
        Assert.Contains("artık yerinde değil", VideoComparison.Unavailable(Request(Clip(60))));
        Assert.Contains("kopyalanıyor", VideoComparison.Unavailable(Request(Clip(60), s => s.Video.Codec = VideoCodec.Copy)));
    }

    // ------------------------------------------------------------ gerçek ffmpeg

    private async Task<(int ExitCode, string Stderr)> Run(IReadOnlyList<string> args, CancellationToken ct)
    {
        var (code, _, err) = await ProcessRunner.CaptureAsync(_locator.FFmpeg!, ["-hide_banner", "-nostats", "-y", .. args], ct, TimeSpan.FromMinutes(2));
        return (code, err);
    }

    private async Task Must(IReadOnlyList<string> args)
    {
        var (code, err) = await Run(args, CancellationToken.None);
        Assert.True(code == 0, err);
    }

    /// <summary>Üst yarı (kaynak) ile alt yarının (çıktı) ortalama farkı: aynı karede küçük, komşu karede büyüktür.</summary>
    private async Task<List<double>> Differences(ComparisonPair pair, double position, bool still, int take = 9)
    {
        var size = VideoComparison.PanelSize(pair.Job, 640, 360);
        var half = size.Width * size.Height * 4;
        var list = new List<double>();
        using var enough = new CancellationTokenSource();
        try
        {
            var result = await RawFrameReader.ReadAsync(_locator.FFmpeg!, VideoComparison.FrameArgs(pair, position, size, still), half * 2, (_, frame, _) =>
            {
                long sum = 0;
                for (var i = 1; i < half; i += 4) sum += Math.Abs(frame[i] - frame[half + i]);
                list.Add(sum / (half / 4.0));
                if (list.Count >= take) enough.Cancel();
                return Task.CompletedTask;
            }, enough.Token);
            Assert.True(result.ExitCode == 0, result.Error);
        }
        catch (OperationCanceledException) { }
        Assert.NotEmpty(list);
        return list;
    }

    [FactIfFFmpeg]
    public async Task Every_frame_shows_the_same_moment_on_both_sides_of_a_finished_output()
    {
        string[] encode = ["-c:v", "libx264", "-preset", "ultrafast", "-crf", "6", "-pix_fmt", "yuv420p", "-g", "60"];
        var mkv = Path.Combine(_dir, "eski video.mkv");
        var broadcast = Path.Combine(_dir, "eski 29,97.mp4");
        await Task.WhenAll(
            Must(["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=4," + Noise, .. encode, mkv]),
            Must(["-itsoffset", "0.02", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=30000/1001:d=4," + Noise, "-f", "lavfi", "-i", "sine=f=440:d=4", .. encode, "-c:a", "aac", broadcast]));
        var probe = new MediaProbe(_locator);
        var cases = new (string Name, string Source, Action<EncodeSettings> Configure)[]
        {
            ("düz", mkv, _ => { }),
            ("kesik, MP4", broadcast, s => s.TrimStart = 1.21),
            ("kesik, MKV", broadcast, s => { s.TrimStart = 1.21; s.TrimEnd = 3.8; s.Container = Container.Mkv; }),
            ("iki kat hız", mkv, s => { s.Speed = 2; s.TrimStart = 0.5; }),
            ("kare hızı yarıya", mkv, s => { s.Picture.MaxFps = 15; s.TrimStart = 0.51; }),
            ("hızlı, 29,97, kesik", broadcast, s => { s.Speed = 1.25; s.TrimStart = 0.7; }),
            ("kırp + döndür", broadcast, s => { s.Picture.CropAspect = "1:1"; s.Picture.Rotate = 90; }),
        };

        var report = new List<string>();
        foreach (var (name, source, configure) in cases)
        {
            var media = await probe.ProbeAsync(source, CancellationToken.None);
            var output = Path.Combine(_dir, "yeni video.mkv");
            var job = Request(media, s => { s.Video.Codec = VideoCodec.H264; s.Video.Quality = 12; s.Video.Speed = SpeedPreset.Fast; configure(s); }, output);
            await Must(ArgumentBuilder.Build(job));
            Assert.Null(VideoComparison.Unavailable(job));

            var pair = await VideoComparison.AlignAsync(new ComparisonPair(job, output, 0, VideoComparison.OutputSeconds(job)), Run, CancellationToken.None);
            var wrong = (await Differences(pair with { FrameShift = pair.FrameShift + 1 }, 1, still: false, take: 3)).Min();
            foreach (var (position, still) in new[] { (0.0, false), (1.0, false), (1.37, true), (1.4, true) })
            {
                var worst = (await Differences(pair, position, still)).Max();
                report.Add($"{name} @{position}: kayma {pair.FrameShift}, en kötü fark {worst:0.0}, komşu kare {wrong:0.0}");
                Assert.True(worst < wrong * 0.6, string.Join("\n", report));
            }
        }
    }

    [FactIfFFmpeg]
    public async Task A_segment_encoded_now_matches_the_source_and_is_scored_piece_by_piece()
    {
        var source = Path.Combine(_dir, "kaynak.mp4");
        await Must(["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=12," + Noise, "-c:v", "libx264", "-preset", "ultrafast", "-crf", "6", "-pix_fmt", "yuv420p", source]);
        var media = await new MediaProbe(_locator).ProbeAsync(source, CancellationToken.None);
        var job = Request(media, s => { s.Video.Codec = VideoCodec.H264; s.Video.Quality = 14; });
        var (start, length) = VideoComparison.Segment(job, 2.513);
        var file = Path.Combine(_dir, "bölüm.mp4");
        await Must(ArgumentBuilder.Build(VideoComparison.SegmentRequest(job, start, length, file)));

        var pair = await VideoComparison.AlignAsync(new ComparisonPair(job, file, start, length), Run, CancellationToken.None);
        var good = (await Differences(pair, start + 3, still: false)).Max();
        var wrong = (await Differences(pair with { FrameShift = pair.FrameShift + 1 }, start + 3, still: false, take: 3)).Min();
        Assert.True(good < wrong * 0.6, $"{good} / {wrong}");

        var live = new List<ComparisonScore>();
        var scores = await VideoComparison.ScoreAsync(pair, QualityMetric.Ssim, Run, live.Add, CancellationToken.None);
        Assert.Equal(4, scores.Count);
        Assert.Equal(scores, live);
        Assert.All(scores, x => Assert.InRange(x.Score, 80, 100));
    }

    [FactIfFFmpeg]
    public async Task Playback_ends_with_the_video_and_an_error_is_reported()
    {
        var source = Path.Combine(_dir, "kısa.mp4");
        await Must(["-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=2", "-c:v", "libx264", "-pix_fmt", "yuv420p", source]);
        var media = await new MediaProbe(_locator).ProbeAsync(source, CancellationToken.None);
        var pair = new ComparisonPair(Request(media), source, 0, 2);

        Assert.InRange((await Differences(pair, 1, still: false, take: 1000)).Count, 28, 31);
        Assert.Single(await Differences(pair, 1, still: true));

        var broken = pair with { File = Path.Combine(_dir, "yok.mp4") };
        var result = await RawFrameReader.ReadAsync(_locator.FFmpeg!, VideoComparison.FrameArgs(broken, 0, (320, 180), false), 320 * 180 * 8, (_, _, _) => Task.CompletedTask, CancellationToken.None);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal(0, result.Frames);
        Assert.Contains("yok.mp4", result.Error);
    }

    /// <summary>
    /// Chocolatey ve Scoop'ta asıl ffmpeg, başlattığımız aracının çocuğudur; aracı tam o sırada öldürülürse çocuk ayakta
    /// kalabilir. Okuyucu borunun kendi ucunu kapatmazsa çocuk yazarken asılı kalır ve geçici dosyaları açık tutar.
    /// </summary>
    [FactIfFFmpeg]
    public async Task Canceled_playback_releases_an_ffmpeg_that_outlived_its_launcher()
    {
        var ended = Path.Combine(_dir, "bitti.txt");
        var ffmpeg = $"\"{_locator.FFmpeg}\" -nostdin -v error -f lavfi -i testsrc2=s=64x64:r=30 -f rawvideo -pix_fmt bgra pipe:1";
        string launcher;
        if (OperatingSystem.IsWindows())
        {
            launcher = Path.Combine(_dir, "araci.cmd");
            await File.WriteAllTextAsync(Path.Combine(_dir, "asil.cmd"), $"@{ffmpeg}\r\n@echo x> \"%~dp0bitti.txt\"\r\n");
            await File.WriteAllTextAsync(launcher, "@start \"\" /b cmd /c \"%~dp0asil.cmd\"\r\n");
        }
        else
        {
            launcher = Path.Combine(_dir, "araci.sh");
            await File.WriteAllTextAsync(launcher, $"#!/bin/sh\n( {ffmpeg}; echo x > \"{ended}\" ) &\n");
            File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RawFrameReader.ReadAsync(launcher, [], 64 * 64 * 4, async (n, _, _) =>
        {
            if (n == 3) await cts.CancelAsync();
        }, cts.Token));

        for (var i = 0; i < 100 && !File.Exists(ended); i++) await Task.Delay(100);
        Assert.True(File.Exists(ended), "Okuma iptal edildi ama ffmpeg hâlâ çalışıyor.");
    }

    [FactIfFFmpeg]
    public async Task Old_video_is_found_after_the_output_took_its_place()
    {
        var source = Path.Combine(_dir, "film.mp4");
        await Must(["-f", "lavfi", "-i", "testsrc2=s=320x180:r=30:d=2", "-c:v", "libx264", "-pix_fmt", "yuv420p", source]);
        var preset = new Preset { Id = "t", Name = "t", Settings = new EncodeSettings { Container = Container.Mp4 } };
        preset.Settings.Video.Codec = VideoCodec.H264;
        preset.Settings.Video.Backend = EncoderBackend.Cpu;
        var job = new ConversionJob(source, preset) { Status = JobStatus.Ready };

        await new BatchEngine(_locator, new MediaProbe(_locator), () => EncoderCatalog.SoftwareOnly)
            .RunAsync([job], new BatchOptions { Destination = DestinationMode.ReplaceSource });

        Assert.True(job.Status == JobStatus.Completed, $"{job.Status}: {job.Error}");
        Assert.Equal(source, job.OutputPath);
        Assert.True(job.SourceSetAside);
        Assert.True(File.Exists(job.SourceMovedTo));
        Assert.NotEqual(source, job.SourceMovedTo);
        job.ResetForRun();
        Assert.False(job.SourceSetAside);
    }
}
