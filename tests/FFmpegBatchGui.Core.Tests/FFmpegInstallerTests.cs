using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// Uygulama içinden FFmpeg kurulumu. Ağ yerine sahte bir sunucu kullanılır; sınanan şey indirmenin kendisi değil,
/// çevresindeki güvenceler: sağlama toplamı, deneme çalıştırması, yarım kalan işin iz bırakmaması.
/// </summary>
public sealed class FFmpegInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ffbatch-kur-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private sealed class FakeServer(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var name = request.RequestUri!.Segments[^1];
            Requests.Add(name);
            return Task.FromResult(respond(name));
        }
    }

    private static byte[] Archive(params (string Path, string Content)[] files)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        return memory.ToArray();
    }

    private static byte[] GoodArchive() => Archive(
        ("ffmpeg-master-latest-win64-gpl/LICENSE.txt", "GPL"),
        ("ffmpeg-master-latest-win64-gpl/bin/ffmpeg.exe", "yeni ffmpeg"),
        ("ffmpeg-master-latest-win64-gpl/bin/ffprobe.exe", "yeni ffprobe"),
        ("ffmpeg-master-latest-win64-gpl/bin/ffplay.exe", "gereksiz"),
        // Kötü niyetli bir arşiv hedef klasörün dışına yazmayı deneyebilir.
        ("../../disari.txt", "kaçak"));

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static HttpResponseMessage Bytes(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
    private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

    private (FFmpegInstaller Installer, FakeServer Server, List<string> Tested) Create(byte[] archive, string? checksums, bool runs = true, HttpStatusCode archiveStatus = HttpStatusCode.OK)
    {
        var tested = new List<string>();
        var server = new FakeServer(name => name switch
        {
            FFmpegInstaller.ChecksumName => checksums is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Text(checksums),
            FFmpegInstaller.ArchiveName => archiveStatus == HttpStatusCode.OK ? Bytes(archive) : new HttpResponseMessage(archiveStatus),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
        var installer = new FFmpegInstaller(new HttpClient(server), "https://ornek.invalid/surum", (path, _) =>
        {
            tested.Add(File.ReadAllText(path));
            return Task.FromResult(runs);
        });
        return (installer, server, tested);
    }

    private string[] Leftovers() => Directory.Exists(_dir)
        ? Directory.GetFileSystemEntries(_dir).Select(p => Path.GetFileName(p) ?? "").Where(n => n != "bin").ToArray()
        : [];

    [Fact]
    public async Task Verified_download_is_tested_then_moved_into_place()
    {
        var archive = GoodArchive();
        var (installer, server, tested) = Create(archive, $"0000  baska.zip\n{Sha(archive)}  {FFmpegInstaller.ArchiveName}\n");
        var stages = new List<InstallProgress>();

        var result = await installer.InstallAsync(_dir, new SyncProgress(stages.Add), CancellationToken.None);

        Assert.True(result.Ok, result.Message);
        Assert.True(result.ChecksumVerified);
        Assert.Equal("yeni ffmpeg", File.ReadAllText(result.FFmpegPath!));
        Assert.Equal("yeni ffprobe", File.ReadAllText(result.FFprobePath!));
        Assert.Equal(Path.Combine(_dir, "bin", "ffmpeg.exe"), result.FFmpegPath);
        Assert.Equal(["yeni ffmpeg"], tested);                                   // yerine konmadan önce çalıştırılıp denendi
        Assert.Equal(["ffmpeg.exe", "ffprobe.exe"], Directory.GetFiles(Path.Combine(_dir, "bin")).Select(Path.GetFileName).Order());
        Assert.Empty(Leftovers());                                               // geçici klasör silindi
        Assert.False(File.Exists(Path.Combine(_dir, "..", "..", "disari.txt")));
        Assert.Equal([FFmpegInstaller.ChecksumName, FFmpegInstaller.ArchiveName], server.Requests);
        Assert.Contains(stages, s => s.Stage == "İndiriliyor" && s.Fraction == 1);
        Assert.Equal("Deneniyor", stages[^1].Stage);
    }

    [Fact]
    public async Task Checksum_mismatch_installs_nothing_and_keeps_the_working_copy()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "bin"));
        File.WriteAllText(Path.Combine(_dir, "bin", "ffmpeg.exe"), "çalışan eski sürüm");
        var (installer, _, tested) = Create(GoodArchive(), $"{new string('a', 64)}  {FFmpegInstaller.ArchiveName}\n");

        var result = await installer.InstallAsync(_dir, null, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("sağlama toplamıyla uyuşmuyor", result.Message);
        Assert.Empty(tested);                                                    // doğrulanmamış dosya hiç çalıştırılmadı
        Assert.Equal("çalışan eski sürüm", File.ReadAllText(Path.Combine(_dir, "bin", "ffmpeg.exe")));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Missing_checksum_list_still_installs_but_reports_that_the_check_was_skipped()
    {
        var (installer, _, _) = Create(GoodArchive(), checksums: null);

        var result = await installer.InstallAsync(_dir, null, CancellationToken.None);

        Assert.True(result.Ok, result.Message);
        Assert.False(result.ChecksumVerified);
        Assert.Contains("denetim atlandı", result.Message);
    }

    [Fact]
    public async Task Download_that_does_not_run_is_not_installed()
    {
        var archive = GoodArchive();
        var (installer, _, _) = Create(archive, $"{Sha(archive)}  {FFmpegInstaller.ArchiveName}", runs: false);

        var result = await installer.InstallAsync(_dir, null, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("çalıştırılamadı", result.Message);
        Assert.False(Directory.Exists(Path.Combine(_dir, "bin")));
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Archive_without_ffprobe_is_rejected()
    {
        var archive = Archive(("derleme/bin/ffmpeg.exe", "yalnız ffmpeg"));
        var (installer, _, tested) = Create(archive, checksums: null);

        var result = await installer.InstallAsync(_dir, null, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("ffprobe.exe yok", result.Message);
        Assert.Empty(tested);
        Assert.Empty(Leftovers());
    }

    [Fact]
    public async Task Server_errors_and_cancellation_are_reported_in_plain_words()
    {
        var (failing, _, _) = Create(GoodArchive(), checksums: null, archiveStatus: HttpStatusCode.ServiceUnavailable);
        var down = await failing.InstallAsync(_dir, null, CancellationToken.None);
        Assert.False(down.Ok);
        Assert.False(down.Canceled);
        Assert.Contains("503", down.Message);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var (installer, _, _) = Create(GoodArchive(), checksums: null);
        var canceled = await installer.InstallAsync(_dir, null, cts.Token);
        Assert.False(canceled.Ok);
        Assert.True(canceled.Canceled);
        Assert.Empty(Leftovers());
    }

    [Theory]
    [InlineData("abc  dosya.zip", null)]                                                    // 64 hane değil
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz  dosya.zip", null)] // onaltılık değil
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  dosya.zip", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef *./alt/dosya.zip\r", "0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  dosya.zip.sig", null)]
    public void Checksum_list_is_read_in_sha256sum_format(string list, string? expected) =>
        Assert.Equal(expected, FFmpegInstaller.ParseChecksum("# yorum\n" + list + "\n", "dosya.zip"));

    /// <summary>Progress&lt;T&gt; bildirimleri iş parçacığı havuzuna atar; testte sırayla ve hemen gelmeleri gerekir.</summary>
    private sealed class SyncProgress(Action<InstallProgress> report) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => report(value);
    }
}
