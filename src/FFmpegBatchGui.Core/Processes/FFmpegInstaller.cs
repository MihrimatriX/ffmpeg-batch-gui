using System.IO.Compression;
using System.Security.Cryptography;

namespace FFmpegBatchGui.Core.Processes;

public sealed record InstallProgress(string Stage, long BytesDone = 0, long BytesTotal = 0)
{
    /// <summary>0–1 arası; sunucu boyut bildirmediyse null.</summary>
    public double? Fraction => BytesTotal > 0 ? Math.Clamp(BytesDone / (double)BytesTotal, 0, 1) : null;
}

public sealed record InstallResult(bool Ok, string Message, string? FFmpegPath = null, string? FFprobePath = null, bool ChecksumVerified = false, bool Canceled = false);

/// <summary>
/// FFmpeg'i indirip kullanıcının veri klasörüne kurar; yönetici izni ve PATH değişikliği gerekmez.
/// Dosya önce geçici bir klasöre iner, sağlama toplamı denetlenir, <c>ffmpeg -version</c> ile denenir ve ancak
/// ondan sonra yerine taşınır: yarıda kalan ya da bozuk bir indirme çalışan kurulumu bozamaz.
/// </summary>
public sealed class FFmpegInstaller
{
    /// <summary>BtbN GPL derlemesi: x264, x265, SVT-AV1, libvpx, zimg (zscale), libvmaf, NVENC/QSV/AMF içerir.</summary>
    public const string ArchiveName = "ffmpeg-master-latest-win64-gpl.zip";
    public const string ChecksumName = "checksums.sha256";
    public const string DefaultBaseUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/";

    /// <summary>%LocalAppData%\FFmpegBatchGui\ffmpeg; <see cref="FFmpegLocator"/> burayı da arar.</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FFmpegBatchGui", "ffmpeg");

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly Func<string, CancellationToken, Task<bool>> _selfTest;

    /// <param name="selfTest">İndirilen ffmpeg'in çalıştığını doğrular. Testlerde gerçek süreç yerine sahtesi verilir.</param>
    public FFmpegInstaller(HttpClient http, string baseUrl = DefaultBaseUrl, Func<string, CancellationToken, Task<bool>>? selfTest = null)
    {
        _http = http;
        _baseUrl = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        _selfTest = selfTest ?? RunsAsync;
    }

    public async Task<InstallResult> InstallAsync(string targetFolder, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        string? work = null;
        try
        {
            Directory.CreateDirectory(targetFolder);
            work = Path.Combine(targetFolder, "indirme-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(work);

            progress?.Report(new InstallProgress(Loc.T("Bağlanılıyor")));
            var expected = await TryGetExpectedHashAsync(ct).ConfigureAwait(false);

            var zip = Path.Combine(work, ArchiveName);
            string actual;
            using (var response = await _http.GetAsync(_baseUrl + ArchiveName, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    return new InstallResult(false, Loc.T("İndirme başarısız: sunucu {0} yanıtını verdi. Biraz sonra yeniden deneyin ya da FFmpeg'i elle indirip klasörünü seçin.", (int)response.StatusCode));

                var total = response.Content.Headers.ContentLength ?? 0;
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using (input.ConfigureAwait(false))
                {
                    var output = File.Create(zip);
                    await using (output.ConfigureAwait(false))
                    {
                        var buffer = new byte[128 * 1024];
                        long done = 0;
                        long lastReport = 0;
                        int read;
                        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                        {
                            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                            sha.AppendData(buffer, 0, read);
                            done += read;
                            // Her megabaytta bir bildirim yeter; daha sıkı olursa arayüz boğulur.
                            if (done - lastReport >= 1024 * 1024)
                            {
                                lastReport = done;
                                progress?.Report(new InstallProgress(Loc.T("İndiriliyor"), done, total));
                            }
                        }
                        progress?.Report(new InstallProgress(Loc.T("İndiriliyor"), done, Math.Max(total, done)));
                    }
                }
                actual = Convert.ToHexString(sha.GetHashAndReset());
            }

            if (expected is not null && !expected.Equals(actual, StringComparison.OrdinalIgnoreCase))
                return new InstallResult(false, Loc.T("İndirilen dosya yayımlanan sağlama toplamıyla uyuşmuyor (bozuk ya da yarım inmiş olabilir). Hiçbir şey kurulmadı; yeniden deneyin."));

            progress?.Report(new InstallProgress(Loc.T("Açılıyor")));
            string[] tools = ["ffmpeg.exe", "ffprobe.exe"];
            using (var archive = ZipFile.OpenRead(zip))
            {
                foreach (var tool in tools)
                {
                    // Arşivdeki yol asla dosya sistemi yolu olarak kullanılmaz: yalnızca adı eşleşen girdi, sabit bir ada açılır.
                    var entry = archive.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("/bin/" + tool, StringComparison.OrdinalIgnoreCase))
                                ?? archive.Entries.FirstOrDefault(e => e.Name.Equals(tool, StringComparison.OrdinalIgnoreCase));
                    if (entry is null) return new InstallResult(false, Loc.T("İndirilen arşivde {0} yok. Hiçbir şey kurulmadı.", tool));
                    ct.ThrowIfCancellationRequested();
                    entry.ExtractToFile(Path.Combine(work, tool), overwrite: true);
                }
            }

            progress?.Report(new InstallProgress(Loc.T("Deneniyor")));
            if (!await _selfTest(Path.Combine(work, tools[0]), ct).ConfigureAwait(false))
                return new InstallResult(false, Loc.T("İndirilen FFmpeg çalıştırılamadı (virüsten koruma engellemiş olabilir). Hiçbir şey kurulmadı."));

            var bin = Path.Combine(targetFolder, "bin");
            Directory.CreateDirectory(bin);
            foreach (var tool in tools) File.Move(Path.Combine(work, tool), Path.Combine(bin, tool), overwrite: true);

            return new InstallResult(true,
                expected is not null ? Loc.T("FFmpeg indirildi, sağlama toplamı doğrulandı ve kuruldu.") : Loc.T("FFmpeg indirildi ve kuruldu (sağlama toplamı listesi alınamadığı için bu denetim atlandı)."),
                Path.Combine(bin, tools[0]), Path.Combine(bin, tools[1]), ChecksumVerified: expected is not null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new InstallResult(false, Loc.T("İndirme iptal edildi."), Canceled: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new InstallResult(false, Loc.T("Sunucuya ulaşılamadı: ") + ex.Message + Loc.T(" İnternet bağlantınızı denetleyin."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Çalışan bir dönüştürme ffmpeg.exe'yi kilitliyorsa File.Move buraya düşer.
            return new InstallResult(false, Loc.T("Dosyalar yerine yazılamadı: ") + ex.Message + Loc.T(" Dönüştürme sürüyorsa bitmesini bekleyin."));
        }
        finally
        {
            if (work is not null)
            {
                try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* bir sonraki açılışta elle silinebilir */ }
            }
        }
    }

    /// <summary>Yayımlanan listeden arşivin SHA-256'sı. Liste yoksa ya da arşiv listede geçmiyorsa null (denetim atlanır).</summary>
    private async Task<string?> TryGetExpectedHashAsync(CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(_baseUrl + ChecksumName, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return ParseChecksum(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), ArchiveName);
        }
        catch (HttpRequestException) { return null; }
    }

    /// <summary>"&lt;64 hex&gt;  dosya-adı" satırlarından istenen dosyanınkini bulur (sha256sum biçimi; ad başında "*" olabilir).</summary>
    public static string? ParseChecksum(string list, string fileName)
    {
        foreach (var raw in list.Split('\n'))
        {
            var parts = raw.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var name = parts[^1].TrimStart('*');
            if (name.Contains('/')) name = name[(name.LastIndexOf('/') + 1)..];
            if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase) && parts[0].Length == 64 && parts[0].All(Uri.IsHexDigit))
                return parts[0];
        }
        return null;
    }

    private static async Task<bool> RunsAsync(string ffmpeg, CancellationToken ct)
    {
        try
        {
            var (code, stdout, _) = await ProcessRunner.CaptureAsync(ffmpeg, ["-hide_banner", "-version"], ct, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            return code == 0 && stdout.Contains("ffmpeg version", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }
}
