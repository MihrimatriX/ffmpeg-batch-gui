using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Queue;

public sealed record ExplainedError(string Message, string? Fix, bool HardwareRelated = false, FixAction Action = FixAction.None);

/// <summary>ffmpeg'in İngilizce hata satırlarını kullanıcının anlayacağı açıklamaya ve öneriye çevirir.</summary>
public static class ErrorExplainer
{
    /// <param name="AppendDetail">Kural geneldir; asıl nedeni söyleyen önceki "[bileşen] …" satırı iletiye eklenir.</param>
    private sealed record Rule(string[] Patterns, string Message, string? Fix, FixAction Action = FixAction.None, bool Hw = false, bool AppendDetail = false);

    // Sıra önemlidir: daha özgül kurallar önce gelir. Desenler bilerek dardır; "subtitle" ya da "channel layout"
    // gibi genel sözcükler ffmpeg'in olağan akış dökümünde de geçer ve yanlış teşhise yol açar.
    private static readonly Rule[] Rules =
    [
        new(["10 bit encode not supported", "10-bit encode not supported", "No 10bit capable", "Provided device doesn't support required NVENC features"],
            "Ekran kartı bu codec'te 10-bit kodlamayı desteklemiyor.", "8-bit'e geçin ya da işlemci kodlayıcıyı seçin.", FixAction.UseEightBit, true),
        new(["Driver does not support the required nvenc API version", "minimum required Nvidia driver"],
            "Ekran kartı sürücüsü bu FFmpeg sürümü için eski.", "Sürücüyü güncelleyin ya da işlemci kodlayıcıyı seçin.", FixAction.UseCpuEncoder, true),
        new(["No NVENC capable devices", "OpenEncodeSessionEx failed", "No capable devices found", "CUDA_ERROR", "Cannot load nvcuda", "Cannot load libnvidia-encode", "Cannot load nvEncodeAPI"],
            "Ekran kartı kodlayıcısı açılamadı (sürücü ya da aynı anda açılabilecek oturum sınırı).", "Ekran kartında paralel işi azaltın ya da işlemci kodlayıcıyı seçin.", FixAction.UseCpuEncoder, true),
        new(["Error initializing an MFX session", "MFX_ERR", "Failed to create Direct3D device", "AMF failed", "AMFEncoder", "DLL amfrt64.dll failed to open", "Error creating a MFX session"],
            "Donanım kodlayıcısı başlatılamadı.", "Kodlayıcıyı “işlemci” yapın ya da ekran kartı sürücüsünü güncelleyin.", FixAction.UseCpuEncoder, true),
        new(["Unknown encoder", "Encoder not found"],
            "Bu FFmpeg derlemesinde seçilen kodlayıcı yok.", "Tam (full) FFmpeg derlemesi kurun ya da başka bir codec seçin.", FixAction.OpenSettings),
        new(["not currently supported in container", "Could not find tag for codec", "codec not currently supported", "is not supported in container"],
            "Seçilen codec bu dosya türüne yazılamıyor.", "Kapsayıcıyı MKV yapın; MKV hemen her codec'i taşır.", FixAction.UseMkv),
        new(["Subtitle encoding currently only possible from text to text or bitmap to bitmap", "Subtitle codec"],
            "Altyazı bu dosya türüne çevrilemiyor (resim tabanlı altyazı olabilir).", "Altyazıları çıkarın ya da MKV seçin.", FixAction.DropSubtitles),
        new(["Invalid channel layout", "Unsupported channel layout", "Requested channel layout", "Specified channel layout"],
            "Ses kanal düzeni bu codec ya da kapsayıcı tarafından desteklenmiyor.", "Ses kanallarını stereo'ya indirin.", FixAction.DownmixStereo),
        new(["No space left on device", "There is not enough space"],
            "Diskte yer kalmadı.", "Başka bir hedef klasör seçin ya da yer açın."),
        new(["Permission denied", "Access is denied"],
            "Hedef klasöre yazma izni yok.", "Dışa aktarma ekranından başka bir hedef klasör seçin."),
        new(["No such filter"],
            "Bu FFmpeg derlemesinde gereken filtre yok.", "zscale/libvmaf içeren tam FFmpeg derlemesi kurun."),
        new(["Unrecognized option", "Option not found", "Unable to parse option value", "Error parsing options", "Error splitting the argument list", "Unable to find a suitable output format", "Error applying option"],
            "FFmpeg bir seçeneği tanımadı; özel argümanlarda ya da ek filtrede yazım hatası olabilir.", "Özel argümanları temizleyin.", FixAction.ClearCustomArguments),
        new(["No such file or directory"],
            "Kaynak dosya ya da bir yardımcı dosya bulunamadı (taşınmış ya da silinmiş olabilir).", null),
        new(["Invalid data found when processing input", "moov atom not found"],
            "Kaynak dosya bozuk ya da yarım kopyalanmış.", "Dosyayı başka bir oynatıcıda açmayı deneyin; yarım indirildiyse yeniden indirin."),
        new(["height not divisible by 2", "width not divisible by 2", "not divisible by 2"],
            "Görüntü boyutu tek sayı; kodlayıcı çift boyut istiyor.", "Çözünürlüğü değiştirin ya da otomatik kırpmayı kapatın.", FixAction.OpenSettings),
        new(["Error while opening encoder", "Could not open encoder", "Error initializing output stream"],
            "Kodlayıcı bu ayarlarla açılamadı (profil, renk derinliği ya da çözünürlük uyumsuz olabilir).", "Ayarları gözden geçirin ya da işlemci kodlayıcıyı deneyin.", FixAction.OpenSettings, AppendDetail: true),
    ];

    public static ExplainedError Explain(IReadOnlyList<string> stderrTail)
    {
        foreach (var rule in Rules)
        {
            var at = IndexOfMatch(stderrTail, rule.Patterns);
            if (at < 0) continue;
            var message = rule.Message;
            if (rule.AppendDetail && DetailBefore(stderrTail, at) is { } detail) message += " FFmpeg: " + detail;
            return new ExplainedError(message, rule.Fix, rule.Hw, rule.Action);
        }
        var last = stderrTail.LastOrDefault(l => (l.Contains("rror", StringComparison.Ordinal) || l.Contains("nvalid", StringComparison.Ordinal))
                                                 && !l.Contains("Conversion failed", StringComparison.Ordinal))
                   ?? stderrTail.LastOrDefault(l => !string.IsNullOrWhiteSpace(l))
                   ?? "Bilinmeyen hata.";
        return new ExplainedError("FFmpeg hata verdi: " + last.Trim(), "Günlüğü inceleyin ya da ayarları açın.", false, FixAction.OpenSettings);
    }

    private static int IndexOfMatch(IReadOnlyList<string> lines, string[] patterns)
    {
        for (var i = 0; i < lines.Count; i++)
            foreach (var p in patterns)
                if (lines[i].Contains(p, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>"[libx264 @ 0x55] Error setting profile high10." gibi, asıl nedeni söyleyen en yakın önceki satır.</summary>
    private static string? DetailBefore(IReadOnlyList<string> lines, int index)
    {
        for (var i = index - 1; i >= 0 && i >= index - 6; i--)
        {
            var line = lines[i].Trim();
            if (!line.StartsWith('[')) continue;
            var close = line.IndexOf(']');
            if (close > 0 && close + 1 < line.Length) return line[(close + 1)..].Trim();
        }
        return null;
    }
}
