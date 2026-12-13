using FFmpegBatchGui.Core.Processes;
using FFmpegBatchGui.Core.Presets;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// Uygulama yalnızca kendi klasörüne yazar: veriler, geçici dosyalar ve indirilen FFmpeg oradadır; %AppData%,
/// %LocalAppData% ve %TEMP% kullanılmaz. Eski sürümlerin oralarda bıraktıkları ilk açılışta taşınır.
/// </summary>
public sealed class AppPathsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffbatch-yollar-" + Guid.NewGuid().ToString("N"));

    public AppPathsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static bool Inside(string path, string folder) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Everything_the_app_writes_lives_under_its_own_folder()
    {
        Assert.Equal(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), AppPaths.Root);
        Assert.True(AppPaths.IsPortable);
        // Ayarlar, geçici dosyalar, indirilen FFmpeg ve onları kullanan sınıfların varsayılanları
        foreach (var path in new[] { AppPaths.Data, AppPaths.Temp, AppPaths.FFmpeg, JsonStore.DefaultFolder, FFmpegInstaller.DefaultFolder, AppPaths.TempPath("deneme.txt") })
            Assert.True(Inside(path, AppPaths.Root), path);
        Assert.True(Inside(AppPaths.Temp, AppPaths.Data));

        // Sistemin geçici klasörü ve kullanıcı profili altındaki eski yerler artık hedef değil
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (appData.Length > 0) Assert.False(Inside(AppPaths.Data, appData));
        Assert.NotEqual(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(AppPaths.Temp));
    }

    [Fact]
    public void Source_code_never_reaches_for_appdata_or_the_system_temp_folder()
    {
        // Yeni yazılan bir satır farkında olmadan %TEMP%'e ya da %AppData%'ya dosya bırakmasın: bu yollar yalnızca
        // AppPaths'te (eski verileri taşımak ve yazılamayan klasöre karşı yedek olarak) geçebilir.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FFmpegBatchGui.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var separator = Path.DirectorySeparatorChar;
        string[] forbidden = ["GetTempPath", "GetTempFileName", "SpecialFolder.ApplicationData", "SpecialFolder.LocalApplicationData", "SpecialFolder.CommonApplicationData", "%APPDATA%", "%TEMP%"];

        var offenders = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}bin{separator}") && !f.Contains($"{separator}obj{separator}") && Path.GetFileName(f) != "AppPaths.cs")
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetRelativePath(root.FullName, f), Line: i + 1, Text: line)))
            .Where(x => !x.Text.TrimStart().StartsWith("//", StringComparison.Ordinal) && forbidden.Any(word => x.Text.Contains(word, StringComparison.Ordinal)))
            .Select(x => $"{x.File}:{x.Line}: {x.Text.Trim()}")
            .ToList();
        Assert.True(offenders.Count == 0, "Uygulama klasörünün dışına yazan kod:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Temp_folder_is_created_on_demand_and_removed_as_a_whole()
    {
        var file = AppPaths.TempPath("ffbatch_test_" + Guid.NewGuid().ToString("N") + ".txt");
        Assert.True(Directory.Exists(AppPaths.Temp));
        Assert.Equal(AppPaths.Temp, Path.GetDirectoryName(file));
    }

    [Fact]
    public void Data_left_by_older_versions_moves_into_the_app_folder()
    {
        var root = Path.Combine(_dir, "uygulama");
        var oldData = Path.Combine(_dir, "Roaming", "FFmpegBatchGui");
        var oldFFmpeg = Path.Combine(_dir, "Local", "FFmpegBatchGui", "ffmpeg");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(oldData, "thumbs"));
        Directory.CreateDirectory(Path.Combine(oldFFmpeg, "bin"));
        File.WriteAllText(Path.Combine(oldData, "settings.json"), "{\"language\":\"english\"}");
        File.WriteAllText(Path.Combine(oldData, "thumbs", "a.jpg"), "resim");
        File.WriteAllText(Path.Combine(oldFFmpeg, "bin", "ffmpeg.exe"), "program");

        var moved = AppPaths.MigrateLegacy(root, oldData, oldFFmpeg);

        Assert.Equal([oldData, oldFFmpeg], moved);
        Assert.Equal("{\"language\":\"english\"}", File.ReadAllText(Path.Combine(root, "data", "settings.json")));
        Assert.Equal("resim", File.ReadAllText(Path.Combine(root, "data", "thumbs", "a.jpg")));
        Assert.Equal("program", File.ReadAllText(Path.Combine(root, "ffmpeg", "bin", "ffmpeg.exe")));
        // Eski yerlerde hiçbir şey kalmaz: boşalan üst klasör de kalkar.
        Assert.False(Directory.Exists(oldData));
        Assert.False(Directory.Exists(Path.Combine(_dir, "Local", "FFmpegBatchGui")));
        // Dil ayarı taşınan dosyadan okunur (ilk açılış da doğru dilde olur).
        Assert.Equal(Models.AppLanguage.English, JsonStore.ReadLanguage(Path.Combine(root, "data")));

        // İkinci çağrı hiçbir şey yapmaz.
        Assert.Empty(AppPaths.MigrateLegacy(root, oldData, oldFFmpeg));
    }

    [Fact]
    public void Existing_data_in_the_app_folder_is_never_overwritten_by_old_data()
    {
        var root = Path.Combine(_dir, "uygulama");
        var oldData = Path.Combine(_dir, "Roaming", "FFmpegBatchGui");
        Directory.CreateDirectory(Path.Combine(root, "data"));
        Directory.CreateDirectory(oldData);
        File.WriteAllText(Path.Combine(root, "data", "settings.json"), "yeni");
        File.WriteAllText(Path.Combine(oldData, "settings.json"), "eski");

        Assert.Empty(AppPaths.MigrateLegacy(root, oldData, Path.Combine(_dir, "yok", "ffmpeg")));

        Assert.Equal("yeni", File.ReadAllText(Path.Combine(root, "data", "settings.json")));
        Assert.Equal("eski", File.ReadAllText(Path.Combine(oldData, "settings.json")));   // eskiye de dokunulmaz
    }

    [Fact]
    public void Empty_target_folder_does_not_block_the_move()
    {
        var root = Path.Combine(_dir, "uygulama");
        var oldData = Path.Combine(_dir, "Roaming", "FFmpegBatchGui");
        Directory.CreateDirectory(Path.Combine(root, "data"));   // boş klasör (ör. kurulumdan kalmış)
        Directory.CreateDirectory(oldData);
        File.WriteAllText(Path.Combine(oldData, "queue.json"), "[]");

        Assert.Single(AppPaths.MigrateLegacy(root, oldData, Path.Combine(_dir, "yok", "ffmpeg")));
        Assert.Equal("[]", File.ReadAllText(Path.Combine(root, "data", "queue.json")));
    }
}
