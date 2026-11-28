namespace FFmpegBatchGui.Core.Queue;

public sealed record ExplainedError(string Message, string? Fix, bool HardwareRelated = false);

/// <summary>ffmpeg'in İngilizce hata satırlarını kullanıcının anlayacağı açıklamaya ve öneriye çevirir.</summary>
public static class ErrorExplainer
{
    private static readonly (string[] Patterns, string Message, string? Fix, bool Hw)[] Rules =
    [
        (["No NVENC capable devices", "OpenEncodeSessionEx failed", "No capable devices found", "CUDA_ERROR", "Cannot load nvcuda", "Cannot load libnvidia-encode"],
            "Ekran kartı kodlayıcısı açılamadı (sürücü ya da aynı anda açılabilecek oturum sınırı).", "Ekran kartında paralel işi azaltın ya da işlemci kodlayıcıyı seçin.", true),
        (["Error initializing an MFX session", "MFX_ERR", "Failed to create Direct3D device", "AMF failed", "AMFEncoder"],
            "Donanım kodlayıcısı başlatılamadı.", "Kodlayıcıyı “işlemci” yapın ya da ekran kartı sürücüsünü güncelleyin.", true),
        (["Unknown encoder", "Encoder not found"],
            "Bu FFmpeg derlemesinde seçilen kodlayıcı yok.", "Tam (full) FFmpeg derlemesi kurun ya da başka bir codec seçin.", false),
        (["not currently supported in container", "Could not find tag for codec", "codec not currently supported"],
            "Seçilen codec bu dosya türüne yazılamıyor.", "Kapsayıcıyı MKV yapın; MKV hemen her codec'i taşır.", false),
        (["Invalid channel layout", "Unsupported channel layout", "channel layout"],
            "Ses kanal düzeni bu codec ya da kapsayıcı tarafından desteklenmiyor.", "Ses kanallarını stereo'ya indirin.", false),
        (["No space left on device", "There is not enough space"],
            "Diskte yer kalmadı.", "Başka bir hedef klasör seçin ya da yer açın.", false),
        (["Permission denied", "Access is denied"],
            "Hedef klasöre yazma izni yok.", "Başka bir hedef klasör seçin.", false),
        (["No such filter: 'zscale'", "No such filter: 'libvmaf'", "No such filter"],
            "Bu FFmpeg derlemesinde gereken filtre yok.", "zscale/libvmaf içeren tam FFmpeg derlemesi kurun.", false),
        (["Invalid data found when processing input", "moov atom not found", "End of file"],
            "Kaynak dosya bozuk ya da yarım kopyalanmış.", "Dosyayı başka bir oynatıcıda açmayı deneyin; yarım indirildiyse yeniden indirin.", false),
        (["Subtitle encoding currently only possible from text to text", "Subtitle codec", "subtitle"],
            "Altyazı bu dosya türüne çevrilemiyor (resim tabanlı altyazı olabilir).", "Altyazıyı videoya yakın ya da MKV seçin.", false),
        (["height not divisible by 2", "width not divisible by 2", "not divisible by 2"],
            "Görüntü boyutu tek sayı; kodlayıcı çift boyut istiyor.", "Çözünürlüğü değiştirin ya da otomatik kırpmayı kapatın.", false),
    ];

    public static ExplainedError Explain(IReadOnlyList<string> stderrTail)
    {
        foreach (var rule in Rules)
        {
            if (stderrTail.Any(l => rule.Patterns.Any(p => l.Contains(p, StringComparison.OrdinalIgnoreCase))))
                return new ExplainedError(rule.Message, rule.Fix, rule.Hw);
        }
        var last = stderrTail.LastOrDefault(l => l.Contains("rror", StringComparison.Ordinal) || l.Contains("nvalid", StringComparison.Ordinal))
                   ?? stderrTail.LastOrDefault(l => !string.IsNullOrWhiteSpace(l))
                   ?? "Bilinmeyen hata.";
        return new ExplainedError("FFmpeg hata verdi: " + last.Trim(), null);
    }
}
