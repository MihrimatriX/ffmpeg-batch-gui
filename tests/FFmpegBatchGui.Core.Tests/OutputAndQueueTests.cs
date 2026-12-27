using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Output;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Queue;

namespace FFmpegBatchGui.Core.Tests;

public class OutputPathResolverTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "Videolar");
    private static readonly Preset Web = BuiltInPresets.All.First(p => p.Id == "web-vp9");

    private static OutputRequest Req(string relative, string? root = null) => new()
    {
        SourcePath = Path.Combine(Root, relative),
        SourceRoot = root,
        Preset = Web,
        Settings = Web.Settings,
        Media = TestData.Sdr()
    };

    [Fact]
    public void Beside_source_uses_subfolder()
    {
        var o = new BatchOptions { Destination = DestinationMode.BesideSource };
        var p = OutputPathResolver.Resolve(Req(Path.Combine("Drone", "Klip.mp4")), o, _ => false);
        Assert.Equal(Path.Combine(Root, "Drone", "Dönüştürülenler", "Klip_web.webm"), p);
    }

    [Fact]
    public void Mirror_structure_keeps_relative_folders_and_transliterates()
    {
        var o = new BatchOptions
        {
            Destination = DestinationMode.MirrorStructure,
            OutputRoot = Path.Combine(Path.GetTempPath(), "Export"),
            TransliterateTurkish = true,
            SpacesToUnderscore = true
        };
        var p = OutputPathResolver.Resolve(Req(Path.Combine("Dersler", "Matematik", "Ekran Kaydı Şader.mp4"), Root), o, _ => false);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "Export", "Dersler", "Matematik", "Ekran_Kaydi_Sader_web.webm"), p);
    }

    [Fact]
    public void Overwrite_never_hits_another_job_of_the_same_queue()
    {
        var o = new BatchOptions { Destination = DestinationMode.SingleFolder, OutputRoot = Root, Conflict = ConflictPolicy.Overwrite };
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var output = Path.Combine(Root, "Klip_web.webm");
        // Önceki turun çıktısının üzerine yazılır…
        Assert.Equal(output, OutputPathResolver.Resolve(Req("Klip.mp4"), o, _ => true, reserved));
        // …ama aynı kuyruktaki Klip.mov onun yeni çıktısını silmemeli (diskteki eski _2'nin üzerine yazabilir).
        Assert.Equal(Path.Combine(Root, "Klip_web_2.webm"), OutputPathResolver.Resolve(Req("Klip.mov"), o, _ => true, reserved));

        // "Orijinalin yerine": Klip.mov'un çıktısı, kuyrukta bekleyen Klip.webm kaynağını ezmemeli.
        o.Destination = DestinationMode.ReplaceSource;
        var waiting = Path.Combine(Root, "Klip.webm");
        var r = Req("Klip.mov") with { OtherSources = [waiting] };
        Assert.Equal(Path.Combine(Root, "Klip_2.webm"), OutputPathResolver.Resolve(r, o, p => p == waiting));
    }

    [Fact]
    public void Job_with_its_own_output_folder_ignores_the_general_destination()
    {
        var o = new BatchOptions { Destination = DestinationMode.ReplaceSource, OutputRoot = "x", CpuParallel = 3 };
        var plain = new ConversionJob(Path.Combine(Root, "a.mp4"), Web);
        Assert.Same(o, o.ForJob(plain));

        var folder = Path.Combine(Root, "Gelen", "Çıktı");
        var own = o.ForJob(new ConversionJob(Path.Combine(Root, "a.mp4"), Web) { OutputFolder = folder });
        Assert.Equal(DestinationMode.SingleFolder, own.Destination);
        Assert.Equal(folder, OutputPathResolver.ResolveDirectory(Req("a.mp4"), own));
        Assert.Equal(3, own.CpuParallel);
        Assert.Equal(DestinationMode.ReplaceSource, o.Destination); // genel ayar değişmez
    }

    [Fact]
    public void Conflict_adds_number_or_skips()
    {
        var o = new BatchOptions { Destination = DestinationMode.SingleFolder, OutputRoot = Root };
        var taken = Path.Combine(Root, "Klip_web.webm");
        Assert.Equal(Path.Combine(Root, "Klip_web_2.webm"), OutputPathResolver.Resolve(Req("Klip.mp4"), o, p => p == taken));

        o.Conflict = ConflictPolicy.Skip;
        Assert.Null(OutputPathResolver.Resolve(Req("Klip.mp4"), o, p => p == taken));
    }

    [Fact]
    public void Reserved_set_prevents_two_jobs_writing_the_same_file()
    {
        var o = new BatchOptions { Destination = DestinationMode.SingleFolder, OutputRoot = Root };
        var reserved = new HashSet<string>();
        var a = OutputPathResolver.Resolve(Req(Path.Combine("A", "Klip.mp4")), o, _ => false, reserved);
        var b = OutputPathResolver.Resolve(Req(Path.Combine("B", "Klip.mp4")), o, _ => false, reserved);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Template_tokens_render_and_empty_tokens_collapse()
    {
        var o = new BatchOptions { NameTemplate = "{ad}_{çözünürlük}_{tarih:yyyyMMdd}_{sayaç:000}" };
        var r = Req("Klip.mp4") with { Counter = 7, Now = new DateTime(2026, 11, 9) };
        Assert.Equal("Klip_1080p_20261109_007", OutputPathResolver.RenderName(o.NameTemplate, r, o));
    }

    [Theory]
    [InlineData("CON", "CON_")]
    [InlineData("a:b?c", "a_b_c")]
    [InlineData("isim. ", "isim")]
    public void Sanitizes_windows_names(string input, string expected) =>
        Assert.Equal(expected, OutputPathResolver.SanitizeFileName(input));
}

public class ConcurrencyGateTests
{
    [Fact]
    public async Task Limits_parallelism_and_can_be_raised_at_runtime()
    {
        var gate = new ConcurrencyGate(1);
        await gate.WaitAsync(CancellationToken.None);
        var second = gate.WaitAsync(CancellationToken.None);
        Assert.False(second.IsCompleted);

        gate.Limit = 2;
        await second.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, gate.Active);

        var third = gate.WaitAsync(CancellationToken.None);
        gate.Release();
        await third.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, gate.Active);
    }

    [Fact]
    public async Task Canceled_waiter_does_not_take_a_slot()
    {
        var gate = new ConcurrencyGate(1);
        await gate.WaitAsync(CancellationToken.None);
        using var cts = new CancellationTokenSource();
        var waiting = gate.WaitAsync(cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        gate.Release();
        Assert.Equal(0, gate.Active);
    }
}

public class ErrorExplainerTests
{
    [Fact]
    public void Explains_nvenc_session_limit_as_hardware_error()
    {
        var e = ErrorExplainer.Explain(["[h264_nvenc @ 0x1] OpenEncodeSessionEx failed: out of memory (10)", "Conversion failed!"]);
        Assert.True(e.HardwareRelated);
        Assert.NotNull(e.Fix);
    }

    [Fact]
    public void Falls_back_to_last_error_line()
    {
        var e = ErrorExplainer.Explain(["something", "Error muxing a packet", ""]);
        Assert.Contains("Error muxing a packet", e.Message);
    }

    [Fact]
    public void Ordinary_stream_listing_is_not_mistaken_for_a_subtitle_or_layout_error()
    {
        // "Subtitle:" ve "channel layout" sözcükleri sağlıklı bir dökümde de geçer.
        var e = ErrorExplainer.Explain([
            "  Stream #0:2(tur): Subtitle: subrip (default)",
            "[aac @ 0x1] Using a PCE to encode channel layout \"5.1(side)\"",
            "[out#0/mp4 @ 0x2] Error muxing a packet",
            "Conversion failed!"]);
        Assert.Equal(FixAction.OpenSettings, e.Action);
        Assert.Contains("Error muxing a packet", e.Message);
    }

    [Fact]
    public void Encoder_open_failure_quotes_the_real_cause()
    {
        var e = ErrorExplainer.Explain([
            "[libx264 @ 0x55d] Error setting profile high10.",
            "[vost#0:0/libx264 @ 0x55e] Error while opening encoder - maybe incorrect parameters such as bit_rate, rate, width or height.",
            "Conversion failed!"]);
        Assert.Contains("Error setting profile high10.", e.Message);
    }

    [Theory]
    [InlineData("[h264_nvenc @ 0x1] 10 bit encode not supported", FixAction.UseEightBit)]
    [InlineData("[mp4 @ 0x1] Could not find tag for codec pcm_s16le in stream #1, codec not currently supported in container", FixAction.UseMkv)]
    [InlineData("Unrecognized option 'foo'.", FixAction.ClearCustomArguments)]
    [InlineData("Subtitle encoding currently only possible from text to text or bitmap to bitmap", FixAction.DropSubtitles)]
    public void Known_errors_carry_a_one_click_fix(string line, FixAction expected) =>
        Assert.Equal(expected, ErrorExplainer.Explain([line, "Conversion failed!"]).Action);
}

public class PresetTests
{
    [Fact]
    public void Clone_is_deep_and_not_builtin()
    {
        var p = BuiltInPresets.All[0];
        var c = p.Clone("Kopyam");
        c.Settings.Video.Quality = 10;
        Assert.NotEqual(p.Settings.Video.Quality, c.Settings.Video.Quality);
        Assert.False(c.BuiltIn);
        Assert.NotEqual(p.Id, c.Id);
    }

    [Fact]
    public void Library_persists_user_presets()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ffbatch-test-" + Guid.NewGuid().ToString("N"));
        var lib = new PresetLibrary(new JsonStore(dir));
        lib.Add(BuiltInPresets.All[1].Clone("Benim"));
        var again = new PresetLibrary(new JsonStore(dir));
        Assert.Contains(again.User, p => p.Name == "Benim");
        Directory.Delete(dir, true);
    }
}
