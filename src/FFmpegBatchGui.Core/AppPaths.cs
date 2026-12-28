namespace FFmpegBatchGui.Core;

/// <summary>
/// Uygulamanın diske yazdığı her şeyin yeri. Kural: uygulama yalnızca kendi klasörünün içine yazar.
/// <para>
/// Ayarlar, ön ayarlar, kuyruk, geçmiş ve küçük resimler <c>data</c> klasöründe; kodlama sırasındaki geçici dosyalar
/// (iki geçiş günlükleri, kalite araması örnekleri, önizleme kareleri) <c>data\temp</c> içinde; "FFmpeg'i indir"
/// düğmesinin kurduğu kopya <c>ffmpeg</c> klasöründe durur. %AppData%, %LocalAppData% ve %TEMP% kullanılmaz:
/// uygulamanın klasörü silindiğinde ya da başka bir diske taşındığında geride hiçbir şey kalmaz, her şey onunla gelir.
/// </para>
/// <para>
/// Tek istisna, uygulama klasörüne yazılamadığı durumdur (ör. salt okunur bir paylaşım ya da yönetici izni isteyen
/// bir klasöre elle kopyalanmışsa): uygulama açılabilsin diye eski yerine, %AppData%'ya dönülür ve Ayarlar ekranı
/// bunu söyler.
/// </para>
/// </summary>
public static class AppPaths
{
    private const string LegacyName = "FFmpegBatchGui";
    private static readonly object Gate = new();
    private static string? _data;

    /// <summary>Uygulamanın kendi klasörü (FFmpegBatchGui.exe'nin durduğu yer).</summary>
    public static string Root { get; } = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>Ayarların ve kuyruğun durduğu klasör. İlk okunuşta belirlenir; klasörü oluşturmaz.</summary>
    public static string Data
    {
        get
        {
            lock (Gate) return _data ??= CanWrite(Root) ? Path.Combine(Root, "data") : LegacyData;
        }
    }

    /// <summary>Veriler uygulamanın kendi klasöründe mi (olağan durum)?</summary>
    public static bool IsPortable => Data.StartsWith(Root, StringComparison.OrdinalIgnoreCase);

    /// <summary>Kodlama sırasındaki geçici dosyalar. Açılışta ve kapanışta temizlenir.</summary>
    public static string Temp => Path.Combine(Data, "temp");

    /// <summary>İndirilmiş, kurulmayı bekleyen yeni sürüm (bkz. <see cref="Processes.AppUpdater"/>).</summary>
    public static string Updates => Path.Combine(Data, "update");

    /// <summary>"FFmpeg'i indir" düğmesinin kurduğu kopya (<c>ffmpeg\bin\ffmpeg.exe</c>).</summary>
    public static string FFmpeg => IsPortable ? Path.Combine(Root, "ffmpeg") : LegacyFFmpeg;

    /// <summary>Eski sürümlerin veri klasörü (%AppData%\FFmpegBatchGui). Yalnızca taşıma ve yazılamayan klasör için.</summary>
    public static string LegacyData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), LegacyName);

    /// <summary>Eski sürümlerin indirdiği FFmpeg (%LocalAppData%\FFmpegBatchGui\ffmpeg).</summary>
    public static string LegacyFFmpeg => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LegacyName, "ffmpeg");

    /// <summary>Geçici klasörü (yoksa) oluşturur ve içinde verilen adla bir yol döndürür.</summary>
    public static string TempPath(string name)
    {
        Directory.CreateDirectory(Temp);
        return Path.Combine(Temp, name);
    }

    /// <summary>
    /// Geçici klasörü siler. Yalnızca başka bir kopya çalışmıyorken (açılışta tek kopya kilidi alındıktan sonra ve
    /// kapanışta) çağrılır: çöken ya da zorla kapatılan bir oturumun bıraktıkları böyle temizlenir.
    /// </summary>
    public static void CleanTemp()
    {
        try { if (Directory.Exists(Temp)) Directory.Delete(Temp, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Eski sürümlerin %AppData% ve %LocalAppData% altında bıraktığı verileri uygulamanın klasörüne taşır ve eski
    /// klasörleri siler. Hedefte veri zaten varsa (taşınmış ya da taşınabilir kopya kendi ayarlarıyla gelmiş)
    /// eskiye dokunulmaz. Hata durumunda yarım iş bırakmaz: taşınamayan dosya eski yerinde kalır.
    /// </summary>
    /// <returns>Taşınan klasörler (hiçbir şey taşınmadıysa boş).</returns>
    public static IReadOnlyList<string> MigrateLegacy() => IsPortable ? MigrateLegacy(Root, LegacyData, LegacyFFmpeg) : [];

    /// <summary>Taşımanın kendisi; klasörler verilir (testler gerçek kullanıcı klasörlerine dokunmasın diye).</summary>
    public static IReadOnlyList<string> MigrateLegacy(string root, string legacyData, string legacyFFmpeg)
    {
        var moved = new List<string>();
        if (MoveFolder(legacyData, Path.Combine(root, "data"))) moved.Add(legacyData);
        if (MoveFolder(legacyFFmpeg, Path.Combine(root, "ffmpeg"))) moved.Add(legacyFFmpeg);
        // %LocalAppData%\FFmpegBatchGui içinde yalnızca ffmpeg dururdu; boşaldıysa kendisi de kalkar.
        TryDeleteIfEmpty(Path.GetDirectoryName(legacyFFmpeg));
        return moved;
    }

    /// <summary>Kaynak klasörü, hedef yoksa (ya da boşsa) hedefe taşır. Başka diske taşımada kopyalayıp siler.</summary>
    private static bool MoveFolder(string source, string target)
    {
        try
        {
            if (!Directory.Exists(source)) return false;
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (Directory.Exists(target)) Directory.Delete(target);
            try
            {
                Directory.Move(source, target);
                return true;
            }
            catch (IOException)
            {
                // Farklı disk: Directory.Move çalışmaz. Önce tamamı kopyalanır, ancak ondan sonra kaynak silinir.
                CopyTree(source, target);
                Directory.Delete(source, recursive: true);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void CopyTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.EnumerateDirectories(source)) CopyTree(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    private static void TryDeleteIfEmpty(string? folder)
    {
        try
        {
            if (folder is not null && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Klasöre dosya yazılabiliyor mu? Küçük bir dosya oluşturup silerek denenir (izin listesi okumak yanıltır).</summary>
    private static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, ".yazma-denemesi-" + Guid.NewGuid().ToString("N")[..8]);
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
