using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.Core.Transcoding;

public enum ResourceKind { Gpu, Cpu }

public sealed record ResolvedEncoder(string Name, EncoderBackend Backend, VideoCodec Codec)
{
    public ResourceKind Resource => Backend is EncoderBackend.Nvenc or EncoderBackend.Qsv or EncoderBackend.Amf ? ResourceKind.Gpu : ResourceKind.Cpu;
    public bool IsHardware => Resource == ResourceKind.Gpu;

    public string DisplayName => Backend switch
    {
        EncoderBackend.Nvenc => Loc.T("NVENC · ekran kartı"),
        EncoderBackend.Qsv => "Quick Sync · Intel",
        EncoderBackend.Amf => "AMF · AMD",
        _ => Name switch
        {
            "libx264" => Loc.T("x264 · işlemci"),
            "libx265" => Loc.T("x265 · işlemci"),
            "libsvtav1" => Loc.T("SVT-AV1 · işlemci"),
            "libaom-av1" => Loc.T("libaom-AV1 · işlemci"),
            "libvpx-vp9" => Loc.T("libvpx · işlemci"),
            "prores_ks" => Loc.T("ProRes · işlemci"),
            "ffv1" => Loc.T("FFV1 · işlemci"),
            "dnxhd" => Loc.T("DNxHR · işlemci"),
            "gif" => Loc.T("GIF · işlemci"),
            "copy" => Loc.T("Kopyala (yeniden kodlama yok)"),
            _ => Name
        }
    };

    /// <summary>
    /// İşin kaydettiği kodlayıcının ("libsvtav1", hedef kalitede "libsvtav1 · CRF 28") arayüzde yazılan adı.
    /// </summary>
    public static string DisplayNameOf(string encoderUsed)
    {
        var name = encoderUsed.Split(" · ")[0];
        var backend = name.EndsWith("_nvenc", StringComparison.Ordinal) ? EncoderBackend.Nvenc
            : name.EndsWith("_qsv", StringComparison.Ordinal) ? EncoderBackend.Qsv
            : name.EndsWith("_amf", StringComparison.Ordinal) ? EncoderBackend.Amf
            : EncoderBackend.Cpu;
        return new ResolvedEncoder(name, backend, VideoCodec.None).DisplayName + encoderUsed[name.Length..];
    }
}

/// <summary>
/// Hangi kodlayıcıların gerçekten çalıştığını bilir. <c>-encoders</c> listesinde görünmek yetmez:
/// sürücü yoksa ya da kart o codec'i desteklemiyorsa (ör. RTX 30'da AV1 NVENC) kodlayıcı açılmaz.
/// Bu yüzden her donanım kodlayıcısı tek karelik deneme kodlamasıyla doğrulanır.
/// </summary>
public sealed class EncoderCatalog
{
    private readonly HashSet<string> _available;
    private readonly HashSet<string> _filters;

    public EncoderCatalog(IEnumerable<string> availableEncoders, IEnumerable<string>? filters = null)
    {
        _available = new HashSet<string>(availableEncoders, StringComparer.Ordinal);
        _filters = new HashSet<string>(filters ?? [], StringComparer.Ordinal);
    }

    public IReadOnlyCollection<string> Available => _available;
    public bool Has(string encoder) => _available.Contains(encoder);

    /// <summary>Bu ffmpeg derlemesinde adı verilen filtre var mı? Filtre listesi okunamadıysa hep false.</summary>
    public bool HasFilter(string filter) => _filters.Contains(filter);

    /// <summary>
    /// "Hedef kalite" için gereken VMAF ölçümü yapılabiliyor mu? libvmaf her derlemede bulunmaz
    /// (uygulamanın indirdiği derlemede vardır; Linux dağıtımlarının paketlerinde çoğunlukla yoktur).
    /// </summary>
    public bool CanMeasureVmaf => HasFilter("libvmaf");

    /// <summary>Test ve ffmpeg bulunamadığında kullanılacak, yalnızca yazılım kodlayıcıları içeren katalog.</summary>
    public static EncoderCatalog SoftwareOnly { get; } = new(["libx264", "libx265", "libsvtav1", "libvpx-vp9", "prores_ks", "ffv1", "dnxhd", "gif",
                                                              "aac", "libopus", "flac", "libmp3lame", "ac3", "eac3", "alac", "libvorbis"]);

    private static readonly Dictionary<(VideoCodec, EncoderBackend), string> Names = new()
    {
        [(VideoCodec.H264, EncoderBackend.Cpu)] = "libx264",
        [(VideoCodec.H264, EncoderBackend.Nvenc)] = "h264_nvenc",
        [(VideoCodec.H264, EncoderBackend.Qsv)] = "h264_qsv",
        [(VideoCodec.H264, EncoderBackend.Amf)] = "h264_amf",
        [(VideoCodec.Hevc, EncoderBackend.Cpu)] = "libx265",
        [(VideoCodec.Hevc, EncoderBackend.Nvenc)] = "hevc_nvenc",
        [(VideoCodec.Hevc, EncoderBackend.Qsv)] = "hevc_qsv",
        [(VideoCodec.Hevc, EncoderBackend.Amf)] = "hevc_amf",
        [(VideoCodec.Av1, EncoderBackend.Cpu)] = "libsvtav1",
        [(VideoCodec.Av1, EncoderBackend.Nvenc)] = "av1_nvenc",
        [(VideoCodec.Av1, EncoderBackend.Qsv)] = "av1_qsv",
        [(VideoCodec.Av1, EncoderBackend.Amf)] = "av1_amf",
        [(VideoCodec.Vp9, EncoderBackend.Cpu)] = "libvpx-vp9",
        [(VideoCodec.Vp9, EncoderBackend.Qsv)] = "vp9_qsv",
        [(VideoCodec.ProRes, EncoderBackend.Cpu)] = "prores_ks",
        [(VideoCodec.Ffv1, EncoderBackend.Cpu)] = "ffv1",
        [(VideoCodec.DnxHr, EncoderBackend.Cpu)] = "dnxhd",
        [(VideoCodec.Gif, EncoderBackend.Cpu)] = "gif",
    };

    private static readonly EncoderBackend[] AutoOrder = [EncoderBackend.Nvenc, EncoderBackend.Qsv, EncoderBackend.Amf, EncoderBackend.Cpu];

    public ResolvedEncoder? Resolve(VideoCodec codec, EncoderBackend preference)
    {
        if (codec == VideoCodec.Copy) return new ResolvedEncoder("copy", EncoderBackend.Cpu, codec);
        if (codec == VideoCodec.None) return null;

        IEnumerable<EncoderBackend> order = preference == EncoderBackend.Auto ? AutoOrder : [preference, EncoderBackend.Cpu];
        foreach (var backend in order)
        {
            if (Names.TryGetValue((codec, backend), out var name) && _available.Contains(name))
                return new ResolvedEncoder(name, backend, codec);
        }
        // Küçük ("essentials") derlemelerde SVT-AV1 yoktur ama libaom vardır: daha yavaştır, dosya yine AV1'dir.
        if (codec == VideoCodec.Av1 && _available.Contains("libaom-av1"))
            return new ResolvedEncoder("libaom-av1", EncoderBackend.Cpu, codec);
        // Hiçbiri doğrulanmadıysa yazılım kodlayıcısını adıyla dene; hata ffmpeg'den anlaşılır biçimde döner.
        return Names.TryGetValue((codec, EncoderBackend.Cpu), out var fallback)
            ? new ResolvedEncoder(fallback, EncoderBackend.Cpu, codec)
            : null;
    }

    /// <summary>ffmpeg'e sorar ve donanım kodlayıcılarını deneme kodlamasıyla doğrular.</summary>
    public static async Task<EncoderCatalog> DetectAsync(string ffmpeg, CancellationToken ct)
    {
        var filterList = ProcessRunner.CaptureAsync(ffmpeg, ["-hide_banner", "-filters"], ct);
        var (_, stdout, _) = await ProcessRunner.CaptureAsync(ffmpeg, ["-hide_banner", "-encoders"], ct).ConfigureAwait(false);
        var listed = ParseEncoderList(stdout);

        var hardware = listed.Where(n => n.EndsWith("_nvenc", StringComparison.Ordinal)
                                      || n.EndsWith("_qsv", StringComparison.Ordinal)
                                      || n.EndsWith("_amf", StringComparison.Ordinal)).ToList();
        var verified = new HashSet<string>(listed.Except(hardware));

        var probes = hardware.Select(async enc =>
        {
            // 10-bit destekli kartlarda bile 8-bit nv12 en güvenli deneme biçimidir.
            string[] args = ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=black:s=256x256:r=30:d=0.2",
                             "-frames:v", "2", "-pix_fmt", "nv12", "-c:v", enc, "-f", "null", "-"];
            var (code, _, _) = await ProcessRunner.CaptureAsync(ffmpeg, args, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            return (enc, ok: code == 0);
        });
        foreach (var (enc, ok) in await Task.WhenAll(probes).ConfigureAwait(false))
            if (ok) verified.Add(enc);

        return new EncoderCatalog(verified, ParseFilterList((await filterList.ConfigureAwait(false)).Stdout));
    }

    /// <summary><c>ffmpeg -filters</c> çıktısındaki " TS. ssim   VV->V   açıklama" satırlarından adları çıkarır.</summary>
    public static List<string> ParseFilterList(string output)
    {
        var result = new List<string>();
        foreach (var raw in output.Split('\n'))
        {
            var parts = raw.TrimEnd('\r').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // Baştaki açıklama satırlarında ("T.. = Timeline support") üçüncü sözcük "->" içermez.
            if (parts.Length >= 3 && parts[2].Contains("->", StringComparison.Ordinal)) result.Add(parts[1]);
        }
        return result;
    }

    /// <summary><c>ffmpeg -encoders</c> çıktısındaki " V....D libx264  açıklama" satırlarından adları çıkarır.</summary>
    public static List<string> ParseEncoderList(string output)
    {
        var result = new List<string>();
        var started = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (!started)
            {
                if (line.TrimStart().StartsWith("------", StringComparison.Ordinal)) started = true;
                continue;
            }
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length == 6) result.Add(parts[1]);
        }
        return result;
    }
}
