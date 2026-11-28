using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// Parça seçimi, kırpma, hız, karartma, filigran, GIF ve ek codec'ler için üretilen argümanlar.
/// Buradaki filtre zincirleri gerçek ffmpeg ile <see cref="FeatureIntegrationTests"/> içinde de çalıştırılır.
/// </summary>
public class TracksAndEditingTests
{
    private static readonly EncoderCatalog Cpu = EncoderCatalog.SoftwareOnly;

    /// <summary>İki ses (Türkçe 5.1, İngilizce stereo) ve üç altyazı: Türkçe PGS, İngilizce SRT, Türkçe SRT.</summary>
    private const string MultiTrackJson = """
    {
      "streams": [
        { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "avg_frame_rate": "30/1" },
        { "index": 1, "codec_name": "ac3", "codec_type": "audio", "channels": 6, "channel_layout": "5.1(side)", "sample_rate": "48000", "bit_rate": "448000",
          "tags": { "language": "tur" }, "disposition": { "default": 1 } },
        { "index": 2, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "bit_rate": "128000", "tags": { "language": "eng" } },
        { "index": 3, "codec_name": "hdmv_pgs_subtitle", "codec_type": "subtitle", "tags": { "language": "tur" } },
        { "index": 4, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "eng" } },
        { "index": 5, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "tur" } }
      ],
      "format": { "format_name": "matroska,webm", "duration": "600.0", "size": "734003200" }
    }
    """;

    private static MediaInfo Multi() => FFprobeParser.Parse("film.mkv", MultiTrackJson);

    private static EncodeSettings Cpu264(Action<EncodeSettings>? configure = null)
    {
        var s = new EncodeSettings();
        s.Video.Backend = EncoderBackend.Cpu;
        configure?.Invoke(s);
        return s;
    }

    private static (string Args, IReadOnlyList<string> Warnings) Build(MediaInfo m, EncodeSettings settings, string output = "out.mp4", CropRect? crop = null, string? sidecar = null)
    {
        var normalized = SettingsNormalizer.Normalize(settings, m);
        var s = normalized.Settings;
        var args = ArgumentBuilder.Build(new BuildRequest
        {
            Media = m,
            Settings = s,
            Encoder = m.HasVideo ? Cpu.Resolve(s.Video.Codec, s.Video.Backend) : null,
            OutputPath = output,
            Crop = crop,
            SidecarSubtitle = sidecar
        });
        return (TestData.Join(args), normalized.Warnings);
    }

    // ------------------------------------------------------------------ parça seçimi

    [Fact]
    public void Audio_by_language_keeps_only_that_language_and_makes_it_the_default_track()
    {
        var (a, w) = Build(Multi(), Cpu264(s => { s.Audio.Tracks = AudioTrackSelection.ByLanguage; s.Audio.Languages = "en"; }));

        Assert.Contains("-map 0:0 -map 0:2", a);
        Assert.DoesNotContain("-map 0:1", a);
        Assert.Contains("-disposition:a:0 default", a);
        Assert.Empty(w);
    }

    [Theory]
    [InlineData("en, tr")]
    [InlineData("ENG;TUR")]
    [InlineData("İngilizce, Türkçe")]
    [InlineData("english turkish")]
    public void Audio_languages_are_written_in_any_common_form_and_ordered_as_typed(string languages)
    {
        var (a, _) = Build(Multi(), Cpu264(s => { s.Audio.Tracks = AudioTrackSelection.ByLanguage; s.Audio.Languages = languages; }));

        // İngilizce önce yazıldı: dosyada ikinci sırada olsa da çıktıda ilk ve varsayılan parça olur.
        Assert.Contains("-map 0:0 -map 0:2 -map 0:1", a);
        Assert.Contains("-disposition:a:0 default -disposition:a:1 0", a);
    }

    [Fact]
    public void Missing_audio_language_falls_back_to_the_first_track_and_says_so()
    {
        var (a, w) = Build(Multi(), Cpu264(s => { s.Audio.Tracks = AudioTrackSelection.ByLanguage; s.Audio.Languages = "de"; }));

        Assert.Contains("-map 0:0 -map 0:1", a);
        Assert.DoesNotContain("-map 0:2", a);
        Assert.Contains(w, x => x.Contains("“de” dilinde ses yok"));
    }

    [Fact]
    public void Language_mode_without_languages_keeps_every_track()
    {
        var (a, w) = Build(Multi(), Cpu264(s => s.Audio.Tracks = AudioTrackSelection.ByLanguage));

        Assert.Contains("-map 0:1 -map 0:2", a);
        Assert.DoesNotContain("-disposition", a);
        Assert.Contains(w, x => x.Contains("Ses dili yazılmadı"));
    }

    [Fact]
    public void Target_size_budget_counts_only_the_selected_audio_tracks()
    {
        var m = Multi();
        var all = Cpu264();
        var english = Cpu264(s => { s.Audio.Tracks = AudioTrackSelection.ByLanguage; s.Audio.Languages = "en"; });

        Assert.Equal(320, TargetSizeCalculator.AudioKbpsTotal(all, m));
        Assert.Equal(160, TargetSizeCalculator.AudioKbpsTotal(english, m));
    }

    [Fact]
    public void Subtitle_languages_filter_what_is_copied()
    {
        var mkv = Cpu264(s => { s.Container = Container.Mkv; s.Subtitles.Languages = "tr"; });
        var (a, w) = Build(Multi(), mkv, "out.mkv");
        // MKV resim altyazıyı da taşır: Türkçe PGS (3) ve Türkçe SRT (5); İngilizce (4) alınmaz.
        Assert.Contains("-map 0:3 -map 0:5", a);
        Assert.DoesNotContain("-map 0:4", a);
        Assert.Empty(w);

        var mp4 = Cpu264(s => s.Subtitles.Languages = "tr");
        var (b, _) = Build(Multi(), mp4);
        // MP4 PGS taşıyamaz: yalnızca Türkçe SRT kalır.
        Assert.Contains("-map 0:5", b);
        Assert.DoesNotContain("-map 0:3", b);
        Assert.Contains("-c:s mov_text", b);
    }

    [Fact]
    public void Subtitle_language_that_does_not_exist_leaves_no_embedded_subtitles_and_warns()
    {
        var (a, w) = Build(Multi(), Cpu264(s => s.Subtitles.Languages = "fr"));

        Assert.Contains("-sn", a);
        Assert.Contains(w, x => x.Contains("“fr” dilinde uygun altyazı yok"));
    }

    [Fact]
    public void Burn_in_uses_the_text_subtitle_in_the_wanted_language()
    {
        var turkish = Cpu264(s => { s.Subtitles.Mode = SubtitleMode.BurnIn; s.Subtitles.Languages = "tr"; });
        var (a, _) = Build(Multi(), turkish);
        // Türkçe SRT dosyadaki üçüncü altyazı akışıdır (PGS ve İngilizce SRT'den sonra): si=2
        Assert.Contains("subtitles='film.mkv':si=2", a);

        var any = Cpu264(s => s.Subtitles.Mode = SubtitleMode.BurnIn);
        var (b, _) = Build(Multi(), any);
        // Dil yazılmadıysa ilk metin altyazı: İngilizce SRT, si=1
        Assert.Contains("subtitles='film.mkv':si=1", b);
    }

    [Theory]
    [InlineData("tur", "tr")]
    [InlineData("TR", "tr")]
    [InlineData("pt-BR", "pt")]
    [InlineData("ger", "de")]
    [InlineData("deu", "de")]
    [InlineData("xx", "xx")]
    [InlineData(null, "")]
    public void Language_codes_are_reduced_to_one_key(string? input, string expected) =>
        Assert.Equal(expected, TrackSelector.Normalize(input));

    [Fact]
    public void Track_names_shown_in_the_ui_are_readable()
    {
        Assert.Equal("Türkçe (tr)", TrackSelector.DisplayName("tur"));
        Assert.Equal("dili belirtilmemiş", TrackSelector.DisplayName("und"));
        Assert.Equal("dili belirtilmemiş", TrackSelector.DisplayName(null));
    }

    // ------------------------------------------------------------------ kırpma ve çevirme

    [Fact]
    public void Aspect_crop_cuts_a_centered_vertical_window_out_of_landscape_video()
    {
        var preset = BuiltInPresets.All.First(p => p.Id == "dikey-9-16").Settings.Clone();
        preset.Video.Backend = EncoderBackend.Cpu;
        var (a, w) = Build(TestData.Sdr(), preset);

        // 1080 × 9/16 = 607,5 → 608; (1920 − 608) / 2 = 656
        Assert.Contains("-vf crop=608:1080:656:0", a);
        Assert.DoesNotContain("scale=", a); // 1080 yükseklik 1920 sınırının altında
        Assert.Empty(w);
        Assert.Equal((608, 1080), Size(preset, TestData.Sdr()));
    }

    [Fact]
    public void Manual_crop_comes_after_auto_crop_and_before_scaling()
    {
        var s = Cpu264(x => { x.Picture.CropLeft = 100; x.Picture.CropRight = 101; x.Picture.MaxHeight = 720; x.Picture.AutoCrop = true; });
        var (a, _) = Build(TestData.Sdr(), s, crop: new CropRect(1920, 800, 0, 140));

        // Otomatik kırpma 1920×800 bıraktı; elle kırpma 201 piksel daha alır ve çift sayıya iner: 1718
        Assert.Contains("-vf crop=1920:800:0:140,crop=1718:800:100:0,scale=-2:720:flags=lanczos", a);
    }

    [Fact]
    public void Crop_that_leaves_nothing_is_ignored_with_a_warning()
    {
        var s = Cpu264(x => { x.Picture.CropLeft = 1000; x.Picture.CropRight = 1000; });
        var (a, w) = Build(TestData.Sdr(), s);

        Assert.DoesNotContain("crop=", a);
        Assert.Contains(w, x => x.Contains("1920×1080 görüntüde bir şey bırakmıyor"));
    }

    [Fact]
    public void Invalid_aspect_text_is_dropped_with_a_warning()
    {
        var (a, w) = Build(TestData.Sdr(), Cpu264(x => x.Picture.CropAspect = "geniş"));

        Assert.DoesNotContain("crop=", a);
        Assert.Contains(w, x => x.Contains("geçerli bir en-boy oranı değil"));
        Assert.Equal((16, 9), PictureGeometry.ParseAspect("16:9"));
        Assert.Equal((9, 16), PictureGeometry.ParseAspect(" 9 / 16 "));
        Assert.Null(PictureGeometry.ParseAspect("0:9"));
    }

    [Fact]
    public void Phone_video_stored_sideways_is_measured_the_way_it_is_shown()
    {
        // Telefon dikey videoyu 1920×1080 saklar ve "90° çevir" notu ekler; ffmpeg filtrelerden önce çevirir.
        const string json = """
        {
          "streams": [
            { "index": 0, "codec_name": "hevc", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "avg_frame_rate": "30/1",
              "side_data_list": [ { "side_data_type": "Display Matrix", "rotation": -90 } ] },
            { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" }
          ],
          "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "12.0", "size": "30000000" }
        }
        """;
        var m = FFprobeParser.Parse("telefon.mp4", json);
        Assert.Equal(-90, m.PrimaryVideo!.Rotation);
        Assert.Equal((1080, 1920), (m.PrimaryVideo.DisplayWidth, m.PrimaryVideo.DisplayHeight));

        // Görünen yükseklik 1920 olduğu için 1080p sınırı küçültmeyi gerektirir (saklanan 1080'e bakılsaydı atlanırdı).
        var (a, _) = Build(m, Cpu264(x => x.Picture.MaxHeight = 1080));
        Assert.Contains("-vf scale=-2:1080:flags=lanczos", a);

        // Eski kayıtlarda bilgi "rotate" etiketindedir.
        var old = FFprobeParser.Parse("eski.mov", json.Replace("\"side_data_list\": [ { \"side_data_type\": \"Display Matrix\", \"rotation\": -90 } ]", "\"tags\": { \"rotate\": \"90\" }"));
        Assert.Equal(90, old.PrimaryVideo!.Rotation);
    }

    [Fact]
    public void Flips_follow_rotation()
    {
        var s = Cpu264(x => { x.Picture.Rotate = 90; x.Picture.FlipHorizontal = true; x.Picture.FlipVertical = true; });
        var (a, _) = Build(TestData.Sdr(), s);

        Assert.Contains("-vf transpose=1,hflip,vflip", a);
        Assert.Equal((1080, 1920), Size(s, TestData.Sdr()));
    }

    private static (int, int) Size(EncodeSettings s, MediaInfo m)
    {
        var g = PictureGeometry.Compute(SettingsNormalizer.Normalize(s, m).Settings, m.PrimaryVideo!);
        return (g.Width, g.Height);
    }

    // ------------------------------------------------------------------ hız, karartma, ses düzeyi

    [Fact]
    public void Double_speed_halves_the_duration_and_keeps_pitch_and_frame_rate()
    {
        var s = Cpu264(x => { x.Speed = 2; x.TrimStart = 10; x.TrimEnd = 70; x.Subtitles.Mode = SubtitleMode.Drop; });
        var m = TestData.Sdr();
        var (a, w) = Build(m, s);

        Assert.StartsWith("-ss 10 -i oyun.mp4 -t 30", a);     // 60 sn kaynak → 30 sn çıktı
        Assert.Contains("-vf setpts=PTS/2,fps=30", a);
        Assert.Contains("-af atempo=2", a);
        Assert.Contains("-map_chapters -1", a);                // bölüm işaretleri yanlış saniyeye düşerdi
        Assert.Empty(w);
        Assert.Equal(30, TargetSizeCalculator.EffectiveDuration(SettingsNormalizer.Normalize(s, m).Settings, m).TotalSeconds, 3);
    }

    [Fact]
    public void Speed_change_drops_soft_subtitles_because_their_timing_cannot_follow()
    {
        var (a, w) = Build(Multi(), Cpu264(x => x.Speed = 1.5));

        Assert.Contains("-sn", a);
        Assert.DoesNotContain("-c:s", a);
        Assert.Contains(w, x => x.Contains("altyazıların zamanı kayar"));
    }

    [Fact]
    public void Speed_is_refused_when_a_stream_is_copied()
    {
        var s = Cpu264(x => { x.Speed = 2; x.Audio.Codec = AudioCodec.Copy; });
        var (a, w) = Build(TestData.Sdr(), s);

        Assert.DoesNotContain("setpts", a);
        Assert.DoesNotContain("atempo", a);
        Assert.Contains(w, x => x.Contains("Hız değişikliği yeniden kodlama gerektirir"));
    }

    [Theory]
    [InlineData(4, "atempo=2,atempo=2")]
    [InlineData(3, "atempo=2,atempo=1.5")]
    [InlineData(1.5, "atempo=1.5")]
    [InlineData(0.5, "atempo=0.5")]
    [InlineData(0.25, "atempo=0.5,atempo=0.5")]
    public void Tempo_is_split_into_steps_the_filter_handles_well(double speed, string expected) =>
        Assert.Equal(expected, string.Join(",", ArgumentBuilder.TempoFilters(speed)));

    [Fact]
    public void Out_of_range_speed_is_clamped()
    {
        var r = SettingsNormalizer.Normalize(Cpu264(x => { x.Speed = 20; x.Subtitles.Mode = SubtitleMode.Drop; }), TestData.Sdr());
        Assert.Equal(4, r.Settings.Speed);
        Assert.Contains(r.Warnings, x => x.Contains("0,25× ile 4×"));

        Assert.Equal(1, SettingsNormalizer.Normalize(Cpu264(x => x.Speed = 0), null).Settings.Speed);
        Assert.Equal(1, SettingsNormalizer.Normalize(Cpu264(x => x.Speed = double.NaN), null).Settings.Speed);
    }

    [Fact]
    public void Fades_are_timed_against_the_output_duration()
    {
        var s = Cpu264(x => { x.FadeIn = 1.5; x.FadeOut = 2; x.TrimStart = 100; x.TrimEnd = 160; });
        var (a, _) = Build(TestData.Sdr(), s);

        // 60 sn'lik bölüm: kapanış 58. saniyede başlar. Ses ve görüntü birlikte kararır.
        Assert.Contains("-vf fade=t=in:st=0:d=1.5,fade=t=out:st=58:d=2", a);
        Assert.Contains("-af afade=t=in:st=0:d=1.5,afade=t=out:st=58:d=2", a);
    }

    [Fact]
    public void Fades_longer_than_the_clip_are_dropped()
    {
        var s = Cpu264(x => { x.FadeIn = 5; x.FadeOut = 5; x.TrimEnd = 8; });
        var (a, w) = Build(TestData.Sdr(), s);

        Assert.DoesNotContain("fade=", a);
        Assert.Contains(w, x => x.Contains("karartması toplamı videodan uzun"));
    }

    [Fact]
    public void Gain_is_applied_unless_loudness_normalisation_is_on()
    {
        var (a, _) = Build(TestData.Sdr(), Cpu264(x => x.Audio.GainDb = 6));
        Assert.Contains("-af volume=6dB", a);

        var (b, _) = Build(TestData.Sdr(), Cpu264(x => { x.Audio.GainDb = -3; x.Audio.Normalize = true; }));
        Assert.DoesNotContain("volume=", b);
        Assert.Contains("loudnorm", b);

        var (c, w) = Build(TestData.Sdr(), Cpu264(x => { x.Audio.GainDb = 6; x.Audio.Codec = AudioCodec.Copy; }));
        Assert.DoesNotContain("-af", c);
        Assert.Contains(w, x => x.Contains("ses düzeyi değiştirilemez"));
    }

    // ------------------------------------------------------------------ filigran

    [Fact]
    public void Watermark_is_sized_from_the_output_width_and_overlaid_after_scaling()
    {
        var s = Cpu264(x => { x.Picture.MaxHeight = 720; x.Picture.Watermark.Path = "logo.png"; });
        var (a, _) = Build(TestData.Sdr(), s);

        // 1280 genişliğin %15'i = 192; kenar boşluğu %2 = 26 piksel. format=auto 10-bit videoyu korur.
        Assert.Contains("-vf scale=-2:720:flags=lanczos[base];movie='logo.png',scale=192:-1,format=rgba[wm];[base][wm]overlay=W-w-26:H-h-26:format=auto", a);
    }

    [Fact]
    public void Watermark_alone_feeds_the_video_straight_into_the_overlay()
    {
        var s = Cpu264(x =>
        {
            x.Picture.Watermark.Path = @"C:\Logolar\kanal logo.png";
            x.Picture.Watermark.Position = WatermarkPosition.TopLeft;
            x.Picture.Watermark.Opacity = 50;
            x.Picture.Watermark.WidthPercent = 10;
            x.FadeIn = 1;
        });
        var (a, _) = Build(TestData.Sdr(), s);

        // Sürücü harfindeki iki nokta filtre için kaçırılır; karartma logoyu da karartsın diye en sondadır.
        Assert.Contains(@"-vf movie='C\:/Logolar/kanal logo.png',scale=192:-1,format=rgba,colorchannelmixer=aa=0.5[wm];[in][wm]overlay=38:38:format=auto,fade=t=in:st=0:d=1", a);
    }

    [Fact]
    public void Watermark_is_reported_as_impossible_when_video_is_copied()
    {
        var s = Cpu264(x => { x.Video.Codec = VideoCodec.Copy; x.Picture.Watermark.Path = "logo.png"; });
        var (a, w) = Build(TestData.Sdr(), s);

        Assert.DoesNotContain("movie=", a);
        Assert.Contains(w, x => x.Contains("filigran"));
    }

    // ------------------------------------------------------------------ GIF

    [Fact]
    public void Gif_preset_builds_its_palette_from_the_video_and_carries_no_audio()
    {
        var s = BuiltInPresets.All.First(p => p.Id == "gif-480").Settings.Clone();
        s.TrimStart = 5;
        s.TrimEnd = 9;
        var (a, w) = Build(TestData.Sdr(), s, "out.gif");

        Assert.StartsWith("-ss 5 -i oyun.mp4 -t 4 -map 0:0 ", a);
        Assert.Contains("-vf scale=-2:480:flags=lanczos,fps=15,split[g1][g2];[g1]palettegen=stats_mode=diff[pal];[g2][pal]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle", a);
        Assert.Contains("-c:v gif -loop 0", a);
        Assert.Contains("-an", a);
        Assert.Contains("-sn", a);
        Assert.DoesNotContain("-pix_fmt", a);
        Assert.DoesNotContain("-movflags", a);
        Assert.DoesNotContain("-map_chapters", a);
        Assert.EndsWith("out.gif", a);
        Assert.Empty(w);
        Assert.Equal(".gif", EncodeSettings.ExtensionFor(Container.Gif));
    }

    [Fact]
    public void Choosing_gif_as_file_type_is_enough_and_warns_about_what_makes_it_huge()
    {
        // Kullanıcı yalnızca dosya türünü GIF yaptı: codec, ses ve altyazı ayarları eski halinde.
        var s = new EncodeSettings { Container = Container.Gif };
        s.Video.TenBit = true;
        var r = SettingsNormalizer.Normalize(s, TestData.Hdr());

        Assert.Equal(VideoCodec.Gif, r.Settings.Video.Codec);
        Assert.Equal(AudioCodec.None, r.Settings.Audio.Codec);
        Assert.Equal(SubtitleMode.Drop, r.Settings.Subtitles.Mode);
        Assert.Equal(15, r.Settings.Picture.MaxFps);
        Assert.True(r.Settings.Color.ToneMapToSdr); // HDR renkleri 256 renge ton eşlemeden inmez
        Assert.Contains(r.Warnings, x => x.Contains("kare hızı 15"));
        Assert.Contains(r.Warnings, x => x.Contains("çok büyük olur"));
        Assert.Contains(r.Warnings, x => x.Contains("252 saniye"));

        var (a, _) = Build(TestData.Hdr(), s, "out.gif");
        Assert.Contains("tonemap=tonemap=hable", a);
        Assert.Contains("palettegen", a);
        Assert.DoesNotContain("-hwaccel", a);
    }

    [Fact]
    public void Small_gif_uses_fewer_colours_and_plays_once_when_asked()
    {
        var s = BuiltInPresets.All.First(p => p.Id == "gif-480").Settings.Clone();
        s.Video.GifQuality = GifQuality.Small;
        s.Video.GifLoop = false;
        var (a, _) = Build(TestData.Sdr(), s, "out.gif");

        Assert.Contains("palettegen=max_colors=64", a);
        Assert.Contains("-loop -1", a);
    }

    [Theory]
    [InlineData(VideoCodec.DnxHr)]
    [InlineData(VideoCodec.ProRes)]
    [InlineData(VideoCodec.Ffv1)]
    [InlineData(VideoCodec.Copy)]
    public void Choosing_gif_wins_over_a_codec_picked_earlier(VideoCodec earlier)
    {
        // Codec satırı GIF seçiliyken gizlidir; önceki seçim dosya türünü MOV ya da MKV'ye geri çevirmemelidir.
        var s = new EncodeSettings { Container = Container.Gif };
        s.Video.Codec = earlier;
        var r = SettingsNormalizer.Normalize(s, TestData.Sdr());

        Assert.Equal(Container.Gif, r.Settings.Container);
        Assert.Equal(VideoCodec.Gif, r.Settings.Video.Codec);
        Assert.DoesNotContain(r.Warnings, x => x.Contains("kapsayıcı"));

        var (a, _) = Build(TestData.Sdr(), s, "out.gif");
        Assert.Contains("palettegen", a);
        Assert.Contains("-c:v gif", a);
    }

    [Fact]
    public void Leaving_gif_for_another_file_type_gives_a_normal_video_with_sound()
    {
        // GIF ön ayarından başlayıp dosya türünü MP4 yapan kullanıcı yine GIF ya da sessiz bir dosya almamalı.
        var s = BuiltInPresets.All.First(p => p.Id == "gif-480").Settings.Clone();
        s.Container = Container.Mp4;
        var r = SettingsNormalizer.Normalize(s, TestData.Sdr());

        Assert.Equal(Container.Mp4, r.Settings.Container);
        Assert.Equal(VideoCodec.H264, r.Settings.Video.Codec);
        Assert.NotEqual(AudioCodec.None, r.Settings.Audio.Codec);

        // Eski bir kayıtta codec GIF olarak kalmış olsa bile seçilen dosya türü geçerlidir.
        var stale = new EncodeSettings { Container = Container.Mkv };
        stale.Video.Codec = VideoCodec.Gif;
        var fixedUp = SettingsNormalizer.Normalize(stale, TestData.Sdr());
        Assert.Equal(Container.Mkv, fixedUp.Settings.Container);
        Assert.Equal(VideoCodec.H264, fixedUp.Settings.Video.Codec);
    }

    // ------------------------------------------------------------------ ek codec'ler

    [Fact]
    public void Dnxhr_goes_to_mov_with_the_pixel_format_its_profile_needs()
    {
        var hq = BuiltInPresets.All.First(p => p.Id == "dnxhr-hq").Settings.Clone();
        var (a, w) = Build(TestData.Sdr(), hq, "out.mov");
        Assert.Contains("-c:v dnxhd -profile:v dnxhr_hq -pix_fmt yuv422p", a);
        Assert.Contains("-c:a pcm_s16le", a);
        Assert.DoesNotContain("-crf", a);
        Assert.DoesNotContain("-movflags", a);
        Assert.Empty(w);

        var hqx = hq.Clone();
        hqx.Video.DnxHrProfile = DnxHrProfile.Hqx;
        hqx.Video.KeyframeSeconds = 2;   // yalnızca anahtar kare içeren codec'te anlamsız
        hqx.Container = Container.Mp4;   // DNxHR MP4'e yazılamaz
        var r = SettingsNormalizer.Normalize(hqx, TestData.Sdr());
        Assert.Equal(Container.Mov, r.Settings.Container);
        Assert.Contains(r.Warnings, x => x.Contains("DNxHR yalnızca MOV/MKV"));
        var (b, _) = Build(TestData.Sdr(), hqx, "out.mov");
        Assert.Contains("-profile:v dnxhr_hqx -pix_fmt yuv422p10le", b);
        Assert.DoesNotContain("-g ", b);
    }

    [Fact]
    public void Ac3_caps_bitrate_and_folds_seven_one_down_to_five_one()
    {
        const string json = """
        {
          "streams": [
            { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "avg_frame_rate": "24/1" },
            { "index": 1, "codec_name": "truehd", "codec_type": "audio", "channels": 8, "channel_layout": "7.1", "sample_rate": "48000" }
          ],
          "format": { "format_name": "matroska,webm", "duration": "100.0", "size": "100000000" }
        }
        """;
        var m = FFprobeParser.Parse("film.mkv", json);
        var s = Cpu264(x => { x.Container = Container.Mkv; x.Audio.Codec = AudioCodec.Ac3; x.Audio.BitrateKbps = 1000; });
        var (a, _) = Build(m, s, "out.mkv");

        Assert.Contains("-c:a ac3 -b:a 640k", a);
        Assert.Contains("-af aformat=channel_layouts=5.1|stereo|mono", a);

        // TrueHD MP4'e kopyalanamaz: iş başlamadan AAC'ye çevrilir.
        var copy = Cpu264(x => x.Audio.Codec = AudioCodec.Copy);
        var (b, w) = Build(m, copy);
        Assert.Contains("-c:a aac", b);
        Assert.Contains(w, x => x.Contains("TrueHD ses MP4'e kopyalanamaz"));
    }

    [Theory]
    [InlineData(Container.Mp4, AudioCodec.Vorbis, AudioCodec.Aac)]
    [InlineData(Container.Mov, AudioCodec.Opus, AudioCodec.Aac)]
    [InlineData(Container.Mov, AudioCodec.Flac, AudioCodec.Aac)]
    [InlineData(Container.Mov, AudioCodec.Alac, AudioCodec.Alac)]
    [InlineData(Container.WebM, AudioCodec.Vorbis, AudioCodec.Vorbis)]
    [InlineData(Container.WebM, AudioCodec.Ac3, AudioCodec.Opus)]
    [InlineData(Container.M4a, AudioCodec.Alac, AudioCodec.Alac)]
    [InlineData(Container.M4a, AudioCodec.Eac3, AudioCodec.Aac)]
    [InlineData(Container.Mkv, AudioCodec.Eac3, AudioCodec.Eac3)]
    [InlineData(Container.Mp4, AudioCodec.Eac3, AudioCodec.Eac3)]
    public void Audio_codec_is_corrected_only_where_the_container_cannot_carry_it(Container container, AudioCodec chosen, AudioCodec expected)
    {
        var s = new EncodeSettings { Container = container };
        if (container == Container.WebM) s.Video.Codec = VideoCodec.Vp9;
        s.Audio.Codec = chosen;
        var r = SettingsNormalizer.Normalize(s, TestData.Sdr());

        Assert.Equal(expected, r.Settings.Audio.Codec);
        Assert.Equal(chosen != expected, r.Warnings.Count > 0);
    }

    [Theory]
    [InlineData(Container.Mov, "opus", AudioCodec.Aac)]
    [InlineData(Container.Mov, "pcm_s24le", AudioCodec.Copy)]
    [InlineData(Container.Mp4, "wmav2", AudioCodec.Aac)]
    [InlineData(Container.Mp4, "dts", AudioCodec.Copy)]
    [InlineData(Container.Mp4, "eac3", AudioCodec.Copy)]
    [InlineData(Container.Mp3, "aac", AudioCodec.Mp3)]
    [InlineData(Container.Mp3, "mp3", AudioCodec.Copy)]
    [InlineData(Container.Wav, "pcm_s16le", AudioCodec.Copy)]
    [InlineData(Container.Flac, "alac", AudioCodec.Flac)]
    [InlineData(Container.Mkv, "truehd", AudioCodec.Copy)]
    public void Audio_copy_is_replaced_by_encoding_only_when_the_source_codec_cannot_be_written(Container container, string sourceCodec, AudioCodec expected)
    {
        var m = FFprobeParser.Parse("kaynak.mkv", TestData.SdrJson.Replace("\"codec_name\": \"aac\"", $"\"codec_name\": \"{sourceCodec}\""));
        var s = new EncodeSettings { Container = container };
        s.Audio.Codec = AudioCodec.Copy;
        var r = SettingsNormalizer.Normalize(s, m);

        Assert.Equal(expected, r.Settings.Audio.Codec);
        Assert.Equal(expected != AudioCodec.Copy, r.Warnings.Any(x => x.Contains("kopyalanamaz")));
    }

    [Fact]
    public void New_presets_are_valid_as_shipped()
    {
        foreach (var id in new[] { "dikey-9-16", "dnxhr-hq", "gif-480", "hedef-kalite-hevc" })
        {
            var preset = BuiltInPresets.All.Single(p => p.Id == id);
            var r = SettingsNormalizer.Normalize(preset.Settings, TestData.Sdr());
            Assert.True(r.Warnings.Count == 0 || id == "gif-480", $"{id}: {string.Join(" | ", r.Warnings)}");
        }
        Assert.Equal(BuiltInPresets.All.Count, BuiltInPresets.All.Select(p => p.Id).Distinct().Count());
        // Dosya adına yazılan ek, yeni ön ayarlarda başka hiçbir ön ayarla çakışmamalı.
        foreach (var tag in new[] { "dikey", "dnxhr", "gif", "kalite" })
            Assert.Single(BuiltInPresets.All, p => p.Tag == tag);
    }

    [Fact]
    public void Settings_saved_before_these_options_existed_still_load_with_neutral_defaults()
    {
        const string old = """{ "container": "Mkv", "video": { "codec": "Hevc" }, "audio": { "codec": "Opus", "tracks": "FirstOnly" } }""";
        var s = System.Text.Json.JsonSerializer.Deserialize<EncodeSettings>(old, Json.Options)!;

        Assert.Equal(1, s.Speed);
        Assert.Equal(0, s.FadeIn);
        Assert.Equal("", s.Audio.Languages);
        Assert.False(s.Picture.Watermark.IsEnabled);
        Assert.Null(s.Picture.CropAspect);
        Assert.False(s.ChangesSpeed);

        // Yeni alanlar kopyalamada (JSON gidiş-dönüş) kaybolmaz.
        s.Picture.Watermark.Path = "logo.png";
        s.Speed = 1.5;
        s.Picture.CropAspect = "1:1";
        var copy = s.Clone();
        Assert.Equal("logo.png", copy.Picture.Watermark.Path);
        Assert.Equal(1.5, copy.Speed);
        Assert.Equal("1:1", copy.Picture.CropAspect);
    }
}
