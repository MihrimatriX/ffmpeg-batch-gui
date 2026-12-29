using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Output;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// Dosyaları birleştirme: plan (aynı biçim → liste dosyası, farklı biçim → filtre), üretilen argümanlar ve çıktı adı.
/// Aynı komutlar gerçek ffmpeg ile <see cref="MergeIntegrationTests"/> içinde de çalıştırılır.
/// </summary>
public class MergeTests
{
    private static readonly EncoderCatalog Cpu = EncoderCatalog.SoftwareOnly;

    private static MediaInfo Clip(string path, int width = 1920, int height = 1080, string fps = "30/1", double seconds = 60,
        string video = "h264", string? audio = "aac", int rate = 48000, int channels = 2, string? language = null, string extra = "")
    {
        var audioJson = audio is null ? "" :
            $$""", { "index": 1, "codec_name": "{{audio}}", "codec_type": "audio", "channels": {{channels}}, "sample_rate": "{{rate}}", "bit_rate": "128000"{{(language is null ? "" : $$""", "tags": { "language": "{{language}}" }""")}} }""";
        var json = $$"""
        {
          "streams": [
            { "index": 0, "codec_name": "{{video}}", "codec_type": "video", "width": {{width}}, "height": {{height}}, "pix_fmt": "yuv420p", "avg_frame_rate": "{{fps}}" }{{audioJson}}{{extra}}
          ],
          "format": { "format_name": "mov,mp4", "duration": "{{seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}}", "size": "{{(long)(seconds * 1_000_000)}}" }
        }
        """;
        return FFprobeParser.Parse(path, json);
    }

    private static MediaInfo Song(string path, double seconds = 180, string codec = "mp3", int rate = 44100) => FFprobeParser.Parse(path, $$"""
        {
          "streams": [ { "index": 0, "codec_name": "{{codec}}", "codec_type": "audio", "channels": 2, "sample_rate": "{{rate}}", "bit_rate": "192000" } ],
          "format": { "format_name": "mp3", "duration": "{{seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}}", "size": "4000000" }
        }
        """);

    private static EncodeSettings Settings(Action<EncodeSettings>? configure = null)
    {
        var s = new EncodeSettings();
        s.Video.Backend = EncoderBackend.Cpu;
        configure?.Invoke(s);
        return s;
    }

    private static (string Args, IReadOnlyList<string> Warnings, EncodeSettings Normalized) Build(MediaInfo m, EncodeSettings settings, string output = "out.mp4", int pass = 0, string? list = null)
    {
        var normalized = SettingsNormalizer.Normalize(settings, m);
        var s = normalized.Settings;
        var args = ArgumentBuilder.Build(new BuildRequest
        {
            Media = m,
            Settings = s,
            Encoder = m.HasVideo ? Cpu.Resolve(s.Video.Codec, s.Video.Backend) : null,
            OutputPath = output,
            Pass = pass,
            PassLogFile = pass > 0 ? "log" : null,
            ConcatList = list
        });
        return (TestData.Join(args), normalized.Warnings, s);
    }

    // ------------------------------------------------------------------ plan

    [Fact]
    public void Same_format_parts_are_joined_through_a_list_and_behave_like_one_file()
    {
        var merged = MergePlan.Combine([Clip("a.mp4", seconds: 60), Clip("b.mp4", seconds: 30.5), Clip("c.mp4", seconds: 10)]);

        Assert.True(merged.IsMerged);
        Assert.Equal(MergeMode.Demuxer, merged.Merge);
        Assert.Null(merged.MergeDifference);
        Assert.Equal("a.mp4", merged.Path);
        Assert.Equal(100.5, merged.Duration.TotalSeconds, 3);
        Assert.Equal(100_500_000, merged.SizeBytes);
        Assert.Equal(3, merged.Parts.Count);
        Assert.Equal(1920, merged.PrimaryVideo!.Width);
        Assert.Single(merged.Audio);
        // Hedef boyut, tahmin ve doğrulama toplam süreyi görür
        Assert.Equal(100.5, TargetSizeCalculator.EffectiveDuration(new EncodeSettings(), merged).TotalSeconds, 3);
    }

    [Theory]
    [InlineData(1280, 720, "30/1", "h264", "aac", 48000, "çözünürlük farklı: 1920×1080 ve 1280×720")]
    [InlineData(1920, 1080, "25/1", "h264", "aac", 48000, "kare hızı farklı: 30 ve 25")]
    [InlineData(1920, 1080, "30/1", "hevc", "aac", 48000, "video codec'i farklı: H.264 ve HEVC")]
    [InlineData(1920, 1080, "30/1", "h264", "ac3", 48000, "ses codec'i farklı: AAC ve AC-3")]
    [InlineData(1920, 1080, "30/1", "h264", "aac", 44100, "ses biçimi farklı")]
    [InlineData(1920, 1080, "30/1", "h264", null, 48000, "bazı dosyalarda ses yok")]
    public void Different_parts_are_brought_to_the_first_files_canvas_and_the_reason_is_named(
        int w, int h, string fps, string video, string? audio, int rate, string reason)
    {
        var merged = MergePlan.Combine([Clip("a.mp4"), Clip("b.mp4", w, h, fps, video: video, audio: audio, rate: rate)]);

        Assert.Equal(MergeMode.Filter, merged.Merge);
        Assert.StartsWith(reason, merged.MergeDifference);
        Assert.Equal((1920, 1080), (merged.PrimaryVideo!.Width, merged.PrimaryVideo.Height));
        Assert.Single(merged.Audio);
        Assert.Empty(merged.Subtitles);
    }

    [Fact]
    public void Same_codec_in_another_container_or_stream_order_is_not_copied_blindly()
    {
        // MKV'den gelen parça aynı codec'leri taşısa da paketleme farklıdır
        var mkv = FFprobeParser.Parse("b.mkv", """
        {
          "streams": [
            { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "avg_frame_rate": "30/1" },
            { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" }
          ],
          "format": { "format_name": "matroska,webm", "duration": "60.0", "size": "60000000" }
        }
        """);
        Assert.Equal("dosya türü farklı: MP4 ve MKV", MergePlan.Combine([Clip("a.mp4"), mkv]).MergeDifference);

        // Ses akışı önce gelen dosya: liste dosyası akışları sıra numarasıyla eşlediği için kopyalanamaz
        var swapped = FFprobeParser.Parse("c.mp4", """
        {
          "streams": [
            { "index": 0, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" },
            { "index": 1, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "avg_frame_rate": "30/1" }
          ],
          "format": { "format_name": "mov,mp4", "duration": "60.0", "size": "60000000" }
        }
        """);
        var merged = MergePlan.Combine([Clip("a.mp4"), swapped]);
        Assert.Equal(MergeMode.Filter, merged.Merge);
        Assert.Equal("akış düzeni farklı", merged.MergeDifference);
        // Filtre yolunda her parça kendi sıra numarasıyla okunur
        var (a, _, _) = Build(merged, Settings());
        Assert.Contains("[1:1]scale=", a);
        Assert.Contains("[1:0]aformat=", a);
    }

    [Fact]
    public void A_sideways_phone_clip_sets_the_canvas_to_what_the_viewer_sees()
    {
        var phone = FFprobeParser.Parse("telefon.mov", """
        {
          "streams": [
            { "index": 0, "codec_name": "hevc", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "avg_frame_rate": "30/1",
              "side_data_list": [ { "side_data_type": "Display Matrix", "rotation": -90 } ] },
            { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "44100" }
          ],
          "format": { "format_name": "mov", "duration": "12.0", "size": "9000000" }
        }
        """);
        var merged = MergePlan.Combine([phone, Clip("b.mp4")]);

        Assert.Equal(MergeMode.Filter, merged.Merge);
        var canvas = merged.PrimaryVideo!;
        Assert.Equal((1080, 1920, 0), (canvas.Width, canvas.Height, canvas.Rotation));
        Assert.Equal((1080, 1920), (PictureGeometry.Compute(new EncodeSettings(), canvas).Width, PictureGeometry.Compute(new EncodeSettings(), canvas).Height));
    }

    [Fact]
    public void Parts_that_cannot_be_joined_are_refused_with_the_file_named()
    {
        var mixed = Assert.Throws<InvalidOperationException>(() => MergePlan.Combine([Clip("a.mp4"), Song("şarkı.mp3")]));
        Assert.Contains("şarkı.mp3", mixed.Message);

        Assert.Throws<InvalidOperationException>(() => MergePlan.Combine([Clip("a.mp4")]));

        var nested = MergePlan.Combine([Clip("a.mp4"), Clip("b.mp4")]);
        var again = Assert.Throws<InvalidOperationException>(() => MergePlan.Combine([nested, Clip("c.mp4")]));
        Assert.Contains("ayırın", again.Message);
    }

    [Fact]
    public void List_file_escapes_apostrophes_and_uses_forward_slashes()
    {
        var list = MergePlan.ListFile([@"C:\Videolar\Ali'nin düğünü 1.mp4", "/home/ayşe/bölüm 2.mp4"]);

        Assert.Equal("ffconcat version 1.0\nfile 'C:/Videolar/Ali'\\''nin düğünü 1.mp4'\nfile '/home/ayşe/bölüm 2.mp4'\n", list);
    }

    // ------------------------------------------------------------------ argümanlar: aynı biçim

    [Fact]
    public void Same_format_parts_can_be_joined_without_re_encoding()
    {
        var merged = MergePlan.Combine([Clip("a.mp4"), Clip("b.mp4")]);
        var remux = BuiltInPresets.All.First(p => p.Id == "remux-mp4").Settings.Clone();
        var (a, w, _) = Build(merged, remux, list: "/tmp/liste.txt");

        Assert.StartsWith("-f concat -safe 0 -i /tmp/liste.txt", a);
        Assert.Contains("-map 0:0 -map 0:1", a);
        Assert.Contains("-c:v copy", a);
        Assert.Contains("-c:a copy", a);
        Assert.DoesNotContain("-filter_complex", a);
        Assert.Contains("-map_chapters -1", a);
        Assert.Empty(w);
    }

    [Fact]
    public void Same_format_parts_keep_the_whole_single_file_pipeline_when_re_encoded()
    {
        var merged = MergePlan.Combine([Clip("a.mp4"), Clip("b.mp4")]);
        var (a, _, _) = Build(merged, Settings(s =>
        {
            s.TrimStart = 70; s.TrimEnd = 100;      // ikinci parçanın içinden başlar
            s.Picture.MaxHeight = 720;
            s.FadeOut = 2;
        }));

        // Liste tek giriş gibi sarılır: -ss girişten önce durur
        Assert.Contains("-f concat -safe 0 -ss 70 -i " + ArgumentBuilder.ConcatListPlaceholder, a);
        Assert.Contains("-t 30", a);
        Assert.Contains("-vf scale=-2:720", a);
        Assert.Contains("fade=t=out:st=28:d=2", a);
    }

    [Fact]
    public void Burned_in_and_sidecar_subtitles_are_dropped_for_merged_jobs()
    {
        var merged = MergePlan.Combine([Clip("a.mp4"), Clip("b.mp4")]);
        var (a, w, s) = Build(merged, Settings(x => x.Subtitles.Mode = SubtitleMode.BurnIn));

        Assert.Equal(SubtitleMode.Drop, s.Subtitles.Mode);
        Assert.False(s.Subtitles.IncludeSidecar);
        Assert.Contains(w, x => x.Contains("altyazı videoya yakılamaz"));
        Assert.DoesNotContain("subtitles=", a);
    }

    // ------------------------------------------------------------------ argümanlar: farklı biçim

    [Fact]
    public void Different_parts_are_scaled_padded_and_joined_in_one_filter_graph()
    {
        var merged = MergePlan.Combine([Clip("a.mp4"), Clip("dikey.mov", 1080, 1920, "60/1", seconds: 12.5, audio: null), Clip("c.mkv", 1280, 720, video: "vp9", audio: "opus")]);
        var (a, w, s) = Build(merged, Settings());

        Assert.StartsWith("-i a.mp4 -i dikey.mov -i c.mkv -filter_complex ", a);
        const string fit = "scale=1920:1080:force_original_aspect_ratio=decrease:force_divisible_by=2,pad=1920:1080:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=30";
        Assert.Contains($"[0:0]{fit}[v0];[0:1]aformat=sample_rates=48000:channel_layouts=stereo[a0]", a);
        // Sessiz parçaya kendi süresi kadar sessizlik
        Assert.Contains($"[1:0]{fit}[v1];anullsrc=channel_layout=stereo:sample_rate=48000,atrim=duration=12.5[a1]", a);
        Assert.Contains("[v0][a0][v1][a1][v2][a2]concat=n=3:v=1:a=1[vout][aout]", a);
        Assert.Contains("-map [vout] -map [aout]", a);
        Assert.Contains("-c:v libx264", a);
        Assert.Contains("-c:a aac", a);
        Assert.DoesNotContain("-vf", a);
        Assert.DoesNotContain("-af", a);
        Assert.DoesNotContain("-hwaccel", a);
        Assert.Empty(w);
        Assert.Equal(AudioTrackSelection.FirstOnly, s.Audio.Tracks);
    }

    [Fact]
    public void Picture_and_audio_filters_follow_the_join_with_trimming_done_inside_the_graph()
    {
        var merged = MergePlan.Combine([Clip("a.mp4"), Clip("b.mp4", 1280, 720)]);
        var (a, _, _) = Build(merged, Settings(s =>
        {
            s.TrimStart = 50; s.TrimEnd = 110;
            s.Picture.MaxHeight = 720;
            s.Speed = 2;
            s.FadeIn = 1;
            s.Audio.GainDb = 3;
            s.Picture.Watermark.Path = "logo.png";
        }));

        Assert.Contains("concat=n=2:v=1:a=1[jv][ja]", a);
        Assert.Contains(";[jv]trim=start=50,setpts=PTS-STARTPTS[cv];[ja]atrim=start=50,asetpts=PTS-STARTPTS[ca]", a);
        Assert.Contains(";[cv]scale=-2:720:flags=", a);
        Assert.Contains("[base];movie='logo.png'", a);
        Assert.Contains("setpts=PTS/2,fps=30,fade=t=in:st=0:d=1[vout]", a);
        Assert.Contains(";[ca]atempo=2,volume=3dB,afade=t=in:st=0:d=1[aout]", a);
        // Girişler ayrı olduğu için -ss yok; süre çıktı tarafında sınırlanır (60 sn kaynak, 2× hız)
        Assert.DoesNotContain("-ss", a);
        Assert.Contains("-t 30", a);
    }

    [Fact]
    public void A_watermark_without_other_filters_reads_the_joined_picture_directly()
    {
        var merged = MergePlan.Combine([Clip("a.mp4"), Clip("b.mp4", 1280, 720)]);
        var (a, _, _) = Build(merged, Settings(s => s.Picture.Watermark.Path = "logo.png"));

        Assert.Contains("concat=n=2:v=1:a=1[cv][aout];movie='logo.png'", a);
        Assert.Contains("[wm];[cv][wm]overlay=", a);
        Assert.DoesNotContain("[in]", a);
        Assert.EndsWith("out.mp4", a);
    }

    [Fact]
    public void Copy_is_replaced_with_encoding_when_parts_differ()
    {
        var merged = MergePlan.Combine([Clip("a.mp4"), Clip("b.mp4", 1280, 720)]);
        var remux = BuiltInPresets.All.First(p => p.Id == "remux-mp4").Settings.Clone();
        remux.Picture.AutoCrop = true;
        var (a, w, s) = Build(merged, remux);

        Assert.Equal(VideoCodec.H264, s.Video.Codec);
        Assert.Equal(AudioCodec.Aac, s.Audio.Codec);
        Assert.False(s.Picture.AutoCrop);
        Assert.Contains(w, x => x.Contains("çözünürlük farklı: 1920×1080 ve 1280×720") && x.Contains("H.264 olarak yeniden kodlanacak"));
        Assert.Contains(w, x => x.Contains("otomatik kırpma kapatıldı"));
        Assert.DoesNotContain("copy", a);

        // WebM seçiliyse yerine konan codec de kapsayıcı kuralından geçer
        var webm = remux.Clone();
        webm.Container = Container.WebM;
        var (_, _, sw) = Build(merged, webm, "out.webm");
        Assert.Equal((VideoCodec.Vp9, AudioCodec.Opus), (sw.Video.Codec, sw.Audio.Codec));
    }

    [Fact]
    public void First_pass_of_a_two_pass_merge_joins_the_picture_only()
    {
        var merged = MergePlan.Combine([Clip("a.mp4"), Clip("b.mp4", 1280, 720)]);
        var discord = BuiltInPresets.All.First(p => p.Id == "discord-10mb").Settings.Clone();
        discord.Video.Backend = EncoderBackend.Cpu;
        var (a, _, _) = Build(merged, discord, pass: 1);

        Assert.Contains("concat=n=2:v=1:a=0[", a);
        Assert.DoesNotContain("[a0]", a);
        Assert.DoesNotContain("[aout]", a);
        Assert.Contains("-an", a);
        Assert.Contains("-pass:v 1", a);
    }

    [Fact]
    public void Songs_in_different_formats_are_joined_as_audio_only()
    {
        var merged = MergePlan.Combine([Song("1.mp3"), Song("2.flac", codec: "flac", rate: 48000)]);
        var mp3 = BuiltInPresets.All.First(p => p.Id == "audio-mp3").Settings.Clone();
        var (a, _, _) = Build(merged, mp3, "out.mp3");

        Assert.Equal(MergeMode.Filter, merged.Merge);
        Assert.Contains("-filter_complex [0:0]aformat=sample_rates=44100:channel_layouts=stereo[a0];[1:0]aformat=sample_rates=44100:channel_layouts=stereo[a1];[a0][a1]concat=n=2:v=0:a=1[aout]", a);
        Assert.Contains("-map [aout] -vn -c:a libmp3lame", a);
    }

    [Fact]
    public void Each_part_contributes_the_track_in_the_wanted_language()
    {
        const string second = """, { "index": 2, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "tags": { "language": "tur" } }""";
        var merged = MergePlan.Combine([Clip("a.mkv", language: "eng", extra: second), Clip("b.mkv", 1280, 720, language: "tur")]);
        var (a, _, _) = Build(merged, Settings(s => { s.Audio.Tracks = AudioTrackSelection.ByLanguage; s.Audio.Languages = "tr"; }));

        Assert.Contains("[0:2]aformat=", a);  // ilk dosyada Türkçe ikinci parça
        Assert.Contains("[1:1]aformat=", a);  // ikincide tek parça zaten Türkçe
    }

    // ------------------------------------------------------------------ çıktı adı ve kayıt

    [Fact]
    public void Merged_output_is_named_after_the_first_file_and_never_overwrites_a_part()
    {
        var preset = BuiltInPresets.All.First(p => p.Id == "remux-mp4");
        var dir = OperatingSystem.IsWindows() ? @"C:\Videolar" : "/videolar";
        var first = Path.Combine(dir, "gezi.mp4");
        var clash = Path.Combine(dir, "gezi_birlesik.mp4");
        // Çıktı, parçalarla aynı klasöre yazılıyor: çakışma ancak böyle mümkün
        var options = new BatchOptions { NameTemplate = "{ad}", Conflict = ConflictPolicy.Overwrite, Destination = DestinationMode.SingleFolder, OutputRoot = dir };

        var plain = OutputPathResolver.Resolve(new OutputRequest
        {
            SourcePath = first, Preset = preset, Settings = preset.Settings, OtherParts = [Path.Combine(dir, "gezi 2.mp4")]
        }, options, _ => false);
        Assert.Equal(clash, plain);

        // Parçalardan birinin adı tam da üretilecek ad: "üzerine yaz" seçili olsa bile kaynak ezilmez
        var guarded = OutputPathResolver.Resolve(new OutputRequest
        {
            SourcePath = first, Preset = preset, Settings = preset.Settings, OtherParts = [clash]
        }, options, p => p == clash);
        Assert.Equal(Path.Combine(dir, "gezi_birlesik_1.mp4"), guarded);
    }

    [Fact]
    public void Merged_job_shows_its_parts_and_remembers_them_in_history()
    {
        var preset = BuiltInPresets.All[0];
        var job = new ConversionJob(["/v/a.mp4", "/v/b.mp4", "/v/c.mp4"], preset);

        Assert.True(job.IsMerged);
        Assert.Equal("/v/a.mp4", job.SourcePath);
        Assert.Equal("a.mp4 + 2 dosya", job.FileName);
        Assert.Equal(["/v/a.mp4", "/v/b.mp4", "/v/c.mp4"], HistoryEntry.From(job).Parts);

        var single = new ConversionJob(["/v/a.mp4"], preset);
        Assert.False(single.IsMerged);
        Assert.Equal("a.mp4", single.FileName);
        Assert.Null(HistoryEntry.From(single).Parts);
    }
}
