using System.Security.Cryptography;

namespace FFmpegBatchGui.Core.Processes;

/// <summary>Sunucu yanıtını dosyaya yazar ve inerken SHA-256'sını hesaplar; FFmpeg kurulumu ve uygulama güncellemesi kullanır.</summary>
internal static class FileDownload
{
    /// <returns>İnen dosyanın SHA-256'sı (onaltılık).</returns>
    public static async Task<string> SaveAsync(HttpResponseMessage response, string path, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        var total = response.Content.Headers.ContentLength ?? 0;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (input.ConfigureAwait(false))
        {
            var output = File.Create(path);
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
        return Convert.ToHexString(sha.GetHashAndReset());
    }
}
