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
    private static readonly Localized<Rule[]> RuleTable = new(() =>
    [
        new(["10 bit encode not supported", "10-bit encode not supported", "No 10bit capable", "Provided device doesn't support required NVENC features"],
            Loc.T("Ekran kartı bu codec'te 10-bit kodlamayı desteklemiyor."), Loc.T("8-bit'e geçin ya da işlemci kodlayıcıyı seçin."), FixAction.UseEightBit, true),
        new(["Driver does not support the required nvenc API version", "minimum required Nvidia driver"],
            Loc.T("Ekran kartı sürücüsü bu FFmpeg sürümü için eski."), Loc.T("Sürücüyü güncelleyin ya da işlemci kodlayıcıyı seçin."), FixAction.UseCpuEncoder, true),
        new(["No NVENC capable devices", "OpenEncodeSessionEx failed", "No capable devices found", "CUDA_ERROR", "Cannot load nvcuda", "Cannot load libnvidia-encode", "Cannot load nvEncodeAPI"],
            Loc.T("Ekran kartı kodlayıcısı açılamadı (sürücü ya da aynı anda açılabilecek oturum sınırı)."), Loc.T("Ekran kartında paralel işi azaltın ya da işlemci kodlayıcıyı seçin."), FixAction.UseCpuEncoder, true),
        new(["Error initializing an MFX session", "MFX_ERR", "Failed to create Direct3D device", "AMF failed", "AMFEncoder", "DLL amfrt64.dll failed to open", "Error creating a MFX session"],
            Loc.T("Donanım kodlayıcısı başlatılamadı."), Loc.T("Kodlayıcıyı “işlemci” yapın ya da ekran kartı sürücüsünü güncelleyin."), FixAction.UseCpuEncoder, true),
        new(["Unknown encoder", "Encoder not found"],
            Loc.T("Bu FFmpeg derlemesinde seçilen kodlayıcı yok."), Loc.T("Tam (full) FFmpeg derlemesi kurun ya da başka bir codec seçin."), FixAction.OpenSettings),
        new(["not currently supported in container", "Could not find tag for codec", "codec not currently supported", "is not supported in container"],
            Loc.T("Seçilen codec bu dosya türüne yazılamıyor."), Loc.T("Kapsayıcıyı MKV yapın; MKV hemen her codec'i taşır."), FixAction.UseMkv),
        new(["Subtitle encoding currently only possible from text to text or bitmap to bitmap", "Subtitle codec"],
            Loc.T("Altyazı bu dosya türüne çevrilemiyor (resim tabanlı altyazı olabilir)."), Loc.T("Altyazıları çıkarın ya da MKV seçin."), FixAction.DropSubtitles),
        new(["Invalid channel layout", "Unsupported channel layout", "Requested channel layout", "Specified channel layout"],
            Loc.T("Ses kanal düzeni bu codec ya da kapsayıcı tarafından desteklenmiyor."), Loc.T("Ses kanallarını stereo'ya indirin."), FixAction.DownmixStereo),
        new(["No space left on device", "There is not enough space"],
            Loc.T("Diskte yer kalmadı."), Loc.T("Başka bir hedef klasör seçin ya da yer açın.")),
        new(["Permission denied", "Access is denied"],
            Loc.T("Hedef klasöre yazma izni yok."), Loc.T("Dışa aktarma ekranından başka bir hedef klasör seçin.")),
        new(["No such filter"],
            Loc.T("Bu FFmpeg derlemesinde gereken filtre yok."), Loc.T("zscale/libvmaf içeren tam FFmpeg derlemesi kurun.")),
        new(["Unrecognized option", "Option not found", "Unable to parse option value", "Error parsing options", "Error splitting the argument list", "Unable to find a suitable output format", "Error applying option"],
            Loc.T("FFmpeg bir seçeneği tanımadı; özel argümanlarda ya da ek filtrede yazım hatası olabilir."), Loc.T("Özel argümanları temizleyin."), FixAction.ClearCustomArguments),
        new(["No such file or directory"],
            Loc.T("Kaynak dosya ya da bir yardımcı dosya bulunamadı (taşınmış ya da silinmiş olabilir)."), null),
        new(["Invalid data found when processing input", "moov atom not found"],
            Loc.T("Kaynak dosya bozuk ya da yarım kopyalanmış."), Loc.T("Dosyayı başka bir oynatıcıda açmayı deneyin; yarım indirildiyse yeniden indirin.")),
        new(["height not divisible by 2", "width not divisible by 2", "not divisible by 2"],
            Loc.T("Görüntü boyutu tek sayı; kodlayıcı çift boyut istiyor."), Loc.T("Çözünürlüğü değiştirin ya da otomatik kırpmayı kapatın."), FixAction.OpenSettings),
        new(["Error while opening encoder", "Could not open encoder", "Error initializing output stream"],
            Loc.T("Kodlayıcı bu ayarlarla açılamadı (profil, renk derinliği ya da çözünürlük uyumsuz olabilir)."), Loc.T("Ayarları gözden geçirin ya da işlemci kodlayıcıyı deneyin."), FixAction.OpenSettings, AppendDetail: true),
    ]);

    public static ExplainedError Explain(IReadOnlyList<string> stderrTail)
    {
        foreach (var rule in RuleTable.Value)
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
                   ?? Loc.T("Bilinmeyen hata.");
        return new ExplainedError(Loc.T("FFmpeg hata verdi: ") + last.Trim(), Loc.T("Günlüğü inceleyin ya da ayarları açın."), false, FixAction.OpenSettings);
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
