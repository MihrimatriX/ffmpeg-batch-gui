using System.IO.Compression;
using System.Text.RegularExpressions;

namespace FFmpegBatchGui.Core.Processes;

/// <summary>Yayımlanmış, çalışandan yeni bir sürüm.</summary>
public sealed record AppUpdate(Version Version, string Archive, string Sha256);

/// <summary>
/// Uygulamanın kendini yenilemesi. Kurulu ve taşınabilir kopya aynı yolu izler:
/// <para>
/// 1) Son yayının <c>SHA256SUMS.txt</c> dosyası okunur; sürüm numarası, paketin adı ve sağlama toplamı oradadır.
/// 2) Yeni sürümse taşınabilir zip <c>data\update</c> içine iner, sağlama toplamı tutarsa <c>ready-&lt;sürüm&gt;</c>
/// klasörüne açılır. O ad en son verilir: klasör varsa içi tamdır.
/// 3) Uygulama bir sonraki açılışında oradaki yeni exe'yi <see cref="ApplySwitch"/> ile başlatıp kapanır. Dosyaları
/// yeni sürüm yerine koyar (<see cref="Apply"/>) ve uygulamayı açar.
/// </para>
/// <para>
/// Dosyaları çalışan kopya değil yeni sürüm değiştirir, çünkü tek dosyalık .NET programı kitaplıklarını gerektikçe kendi
/// exe'sinden okur; exe altından değiştirilirse çökebilir. Yeni sürüm açılamıyorsa da hiçbir şey değişmemiş olur.
/// </para>
/// </summary>
public sealed partial class AppUpdater
{
    public const string ApplySwitch = "--apply-update";
    public const string ExeName = "FFmpegBatchGui.exe";
    public const string DefaultBaseUrl = "https://github.com/MihrimatriX/ffmpeg-batch-gui/releases/";
    public const string ChecksumName = "SHA256SUMS.txt";

    private const string ReadyPrefix = "ready-";
    /// <summary>Kurulumu bir kez denenmiş sürümün işareti: başarısız olan güncelleme her açılışta yeniden denenmez.</summary>
    private const string TriedName = ".tried";
    private const string NewSuffix = ".update-new";
    private const string OldSuffix = ".update-old";

    private readonly HttpClient _http;
    private readonly Version _current;
    private readonly string _folder;
    private readonly string _baseUrl;

    /// <param name="folder">İndirilenlerin durduğu klasör (<see cref="AppPaths.Updates"/>).</param>
    public AppUpdater(HttpClient http, Version current, string folder, string baseUrl = DefaultBaseUrl)
    {
        _http = http;
        _current = current;
        _folder = folder;
        _baseUrl = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
    }

    [GeneratedRegex(@"^\d{1,5}\.\d{1,5}\.\d{1,5}$")]
    private static partial Regex ReleaseNumber();

    [GeneratedRegex(@"^([0-9a-fA-F]{64})\s+\*?(FFmpegBatchGui-(\d{1,5}\.\d{1,5}\.\d{1,5})-win-x64-portable\.zip)$")]
    private static partial Regex ArchiveLine();

    /// <summary>
    /// Yayımlanmış bir sürümün numarası; elle derlenen kopyada (0.1.0) ve PR paketinde (0.1.80-pr.15) null. Onlar
    /// güncellenmez: denenen kod, yayımlanmış eski sürümle değiştirilirdi.
    /// </summary>
    public static Version? ParseRelease(string? text) =>
        text is not null && ReleaseNumber().IsMatch(text) && Version.Parse(text) is { Build: > 0 } version ? version : null;

    /// <summary>Son yayın çalışandan yeniyse onu, değilse null döndürür. Sunucuya ulaşılamazsa HttpRequestException.</summary>
    public async Task<AppUpdate?> CheckAsync(CancellationToken ct)
    {
        var list = await _http.GetStringAsync(_baseUrl + "latest/download/" + ChecksumName, ct).ConfigureAwait(false);
        var line = list.Split('\n').Select(l => ArchiveLine().Match(l.Trim())).FirstOrDefault(m => m.Success)
                   ?? throw new InvalidDataException(Loc.T("Son sürümün dosya listesi okunamadı."));
        var version = Version.Parse(line.Groups[3].Value);
        return version > _current ? new AppUpdate(version, line.Groups[2].Value, line.Groups[1].Value) : null;
    }

    /// <summary>Sürüm daha önce indirilmiş ama yerine konamamış mı?</summary>
    public bool HasFailed(Version version) => File.Exists(Path.Combine(ReadyFolder(_folder, version), TriedName));

    /// <summary>Paketi indirir, doğrular ve kurulmaya hazır hale getirir. Sağlama toplamı tutmazsa InvalidDataException.</summary>
    public async Task DownloadAsync(AppUpdate update, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        Discard();
        Directory.CreateDirectory(_folder);
        var zip = Path.Combine(_folder, "download.zip");
        var unpacked = Path.Combine(_folder, "unpacked");
        try
        {
            // Son yayın bu arada değişmiş olabilir; paket listedeki sürümün adresinden alınır.
            using (var response = await _http.GetAsync($"{_baseUrl}download/v{update.Version}/{update.Archive}", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var actual = await FileDownload.SaveAsync(response, zip, progress, ct).ConfigureAwait(false);
                if (!actual.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Loc.T("İndirilen dosya yayımlanan sağlama toplamıyla uyuşmuyor."));
            }

            progress?.Report(new InstallProgress(Loc.T("Açılıyor")));
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, unpacked), ct).ConfigureAwait(false);
            // Zip'in içinde tek bir "FFmpeg Batch GUI" klasörü vardır.
            var exe = Directory.EnumerateFiles(unpacked, ExeName, SearchOption.AllDirectories).FirstOrDefault()
                      ?? throw new InvalidDataException(Loc.T("İndirilen arşivde {0} yok. Hiçbir şey kurulmadı.", ExeName));
            Directory.Move(Path.GetDirectoryName(exe)!, ReadyFolder(_folder, update.Version));
        }
        finally
        {
            TryDelete(zip);
            TryDeleteFolder(unpacked);
        }
    }

    /// <summary>İndirilmiş ne varsa siler (yeni bir indirmeden önce ya da kullanıcı güncellemeyi kapatınca).</summary>
    public void Discard() => TryDeleteFolder(_folder);

    /// <summary>
    /// Açılışta çağrılır: kurulmayı bekleyen, çalışandan yeni bir sürüm varsa exe'sinin yolunu verir ve denendi diye
    /// işaretler. Kurulmuş ya da eskimiş sürümün artıklarını siler.
    /// </summary>
    public static string? TakeReady(string folder, Version current)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            foreach (var ready in Directory.EnumerateDirectories(folder, ReadyPrefix + "*").ToList())
            {
                var exe = Path.Combine(ready, ExeName);
                if (ParseRelease(Path.GetFileName(ready)[ReadyPrefix.Length..]) is not { } version || version <= current || !File.Exists(exe))
                {
                    TryDeleteFolder(ready);
                    continue;
                }
                var tried = Path.Combine(ready, TriedName);
                if (File.Exists(tried)) continue;
                File.WriteAllText(tried, "");
                return exe;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Deneme yapılamadan vazgeçildi (o sırada başka bir kopya açıldı): bir sonraki açılışta yeniden denensin.</summary>
    public static void Untake(string readyFolder) => TryDelete(Path.Combine(readyFolder, TriedName));

    /// <summary>
    /// Yeni sürümün dosyalarını uygulamanın klasörüne koyar. Önce hepsi yanına kopyalanır; yer kalmaması gibi uzun süren
    /// işin hataları burada çıkar ve çalışan sürüme dokunulmamış olur. Sonra adlar değiştirilir; biri bile
    /// değiştirilemezse hepsi geri alınır. Kullanıcının verilerine (<c>data</c>, <c>ffmpeg</c>) dokunulmaz: pakette yokturlar.
    /// </summary>
    public static void Apply(string source, string target)
    {
        // Exe en son değişir: iş yarıda kesilirse eski exe yerinde durur.
        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(source, f))
            .Where(f => f != TriedName)
            .OrderBy(f => f.Equals(ExeName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var swapped = new Stack<string>();
        try
        {
            foreach (var file in files)
            {
                var path = Path.Combine(target, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(Path.Combine(source, file), path + NewSuffix, overwrite: true);
            }
            foreach (var file in files)
            {
                var path = Path.Combine(target, file);
                Retry(() => File.Delete(path + OldSuffix));
                swapped.Push(path);
                // Kullanımdaki bir dosya silinemez ama adı değiştirilebilir.
                if (File.Exists(path)) Retry(() => File.Move(path, path + OldSuffix));
                Retry(() => File.Move(path + NewSuffix, path));
            }
        }
        catch
        {
            foreach (var path in swapped)
                if (File.Exists(path + OldSuffix)) Retry(() => File.Move(path + OldSuffix, path, overwrite: true));
            CleanLeftovers(target);
            throw;
        }
        CleanLeftovers(target);
    }

    /// <summary>Dosya değişiminden kalanları siler. O an silinemeyen (kapanmakta olan sürecin dosyası) sonraki açılışta silinir.</summary>
    public static void CleanLeftovers(string target)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1 };
            foreach (var suffix in new[] { NewSuffix, OldSuffix })
                foreach (var file in Directory.EnumerateFiles(target, "*" + suffix, options).ToList())
                    TryDelete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string ReadyFolder(string folder, Version version) => Path.Combine(folder, ReadyPrefix + version);

    /// <summary>Virüs taraması ya da kapanmakta olan süreç dosyayı kısa süre tutabilir.</summary>
    private static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300);
            }
        }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
