using System.Text;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Queue;

public static class ReportWriter
{
    /// <summary>
    /// Excel'in Türkçe ayarlarında da doğru açılsın diye ; ayırıcı ve UTF-8 BOM kullanılır. Ondalık ayırıcı arayüz
    /// dilininkidir: Türkçe Excel "12.5" değerini 12 Mayıs tarihine çevirir.
    /// </summary>
    public static void WriteCsv(string path, IEnumerable<ConversionJob> jobs)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Loc.T("Kaynak;Çıktı;Ön ayar;Durum;Kaynak (MB);Çıktı (MB);Kazanç %;Süre (sn);Kodlayıcı;Hata"));
        foreach (var j in jobs)
        {
            var inMb = (j.Media?.SizeBytes ?? 0) / 1048576.0;
            var outMb = j.OutputSize / 1048576.0;
            var gain = inMb > 0 && outMb > 0 ? (1 - outMb / inMb) * 100 : 0;
            var secs = j.StartedAt is { } s && j.FinishedAt is { } f ? (f - s).TotalSeconds : 0;
            sb.AppendLine(string.Join(';',
                Esc(j.SourcePath), Esc(j.OutputPath ?? ""), Esc(j.Preset.Name), j.Status,
                inMb.ToString("0.0", Loc.Culture), outMb.ToString("0.0", Loc.Culture),
                gain.ToString("0", Loc.Culture), secs.ToString("0", Loc.Culture),
                Esc(j.EncoderUsed ?? ""), Esc(j.Error ?? "")));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string Esc(string v) => v.Contains(';') || v.Contains('"') || v.Contains('\n') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
}
