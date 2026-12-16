using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>Tek kopya çalışma: ilk kopya sahip olur, sonrakiler dosyalarını ona yollar.</summary>
public class SingleInstanceTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    /// <summary>Her test kendi adını kullanır: birbirine ve çalışan gerçek bir kopyaya karışmaz.</summary>
    private static string NewName() => "ffbg-test-" + Guid.NewGuid().ToString("N");

    private static async Task Until(Func<bool> done, string what)
    {
        var limit = DateTime.UtcNow + Wait;
        while (!done())
        {
            Assert.True(DateTime.UtcNow < limit, what + ": süre doldu.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public void Only_the_first_copy_is_the_owner()
    {
        var name = NewName();
        using (var first = new SingleInstance(name))
        {
            Assert.True(first.IsOwner);
            using var second = new SingleInstance(name);
            using var third = new SingleInstance(name);
            Assert.False(second.IsOwner);
            Assert.False(third.IsOwner);
            // Sahip olmayan kopya kapanınca sahiplik değişmez
            second.Dispose();
            using var fourth = new SingleInstance(name);
            Assert.False(fourth.IsOwner);
        }

        // Sahip kapanınca yeni açılan kopya sahip olur
        using var next = new SingleInstance(name);
        Assert.True(next.IsOwner);
    }

    [Fact]
    public async Task Later_copies_hand_their_files_to_the_owner()
    {
        var name = NewName();
        using var owner = new SingleInstance(name);
        var received = new ConcurrentQueue<IReadOnlyList<string>>();
        owner.Received += received.Enqueue;
        owner.Listen();
        owner.Listen();     // ikinci çağrı ikinci bir dinleyici açmaz

        string[] files = [@"C:\Videolar\Tatil 2024\çığlık – şölen.mp4", @"D:\Kayıtlar\ders (1).mkv", @"\\sunucu\paylaşım\klasör"];
        using (var second = new SingleInstance(name))
        {
            Assert.False(second.IsOwner);
            Assert.True(await second.SendAsync(files, Wait));
        }
        await Until(() => received.Count == 1, "İlk ileti");
        Assert.True(received.TryDequeue(out var first));
        Assert.Equal(files, first);

        // Dosyasız açılış: boş liste gelir ("pencereni göster")
        using (var third = new SingleInstance(name)) Assert.True(await third.SendAsync([], Wait));
        await Until(() => received.Count == 1, "Boş ileti");
        Assert.True(received.TryDequeue(out var empty));
        Assert.Empty(empty);
    }

    [Fact]
    public async Task Many_copies_started_at_once_all_get_through()
    {
        // Dosya Gezgini'nde 20 dosya seçilince 20 süreç birden başlar; hiçbirinin dosyası kaybolmamalı.
        var name = NewName();
        using var owner = new SingleInstance(name);
        var received = new ConcurrentBag<string>();
        owner.Received += paths => { foreach (var path in paths) received.Add(path); };

        var files = Enumerable.Range(1, 20).Select(i => $@"C:\Videolar\bölüm {i:00}.mkv").ToArray();

        // Gerçekte her kopya ayrı bir süreçtir; burada 20'si tek süreçte, tek iş parçacığı havuzunda çalışır.
        // NamedPipeClientStream.ConnectAsync bağlanana dek bir havuz iş parçacığını meşgul eder ve havuz yeni iş
        // parçacığını yavaş ekler. Öteki testlerin paralel koştuğu kalabalık bir CI makinesinde sahibin dinleme işi
        // (Listen → Task.Run) bu 20 göndericinin arkasında sıraya girip 10 sn'yi aşabiliyordu: 20 göndericinin
        // hepsi false dönüyordu. Test süresince havuzun alt sınırı, her "kopyaya" ve dinleyiciye hemen bir iş
        // parçacığı verecek kadar yükseltilir.
        ThreadPool.GetMinThreads(out var minWorkers, out var minIo);
        ThreadPool.SetMinThreads(Math.Max(minWorkers, files.Length * 2 + 16), minIo);
        try
        {
            var senders = files.Select(async file =>
            {
                using var copy = new SingleInstance(name);
                return await copy.SendAsync([file], Wait);
            }).ToArray();

            // Sahip, göndericiler çoktan sıraya girdikten sonra dinlemeye başlar (iki kopya aynı anda açıldığında olan budur)
            await Task.Delay(150);
            owner.Listen();

            Assert.All(await Task.WhenAll(senders), Assert.True);
            await Until(() => received.Count == files.Length, "20 dosya");
            Assert.Equal(files, received.Order());
        }
        finally
        {
            ThreadPool.SetMinThreads(minWorkers, minIo);
        }
    }

    [Fact]
    public async Task A_copy_that_cannot_reach_the_owner_gives_up_and_says_so()
    {
        var name = NewName();
        using var owner = new SingleInstance(name);     // sahip var ama dinlemiyor (örneğin kapanmak üzere)
        using var second = new SingleInstance(name);

        var started = DateTime.UtcNow;
        Assert.False(await second.SendAsync([@"C:\a.mp4"], TimeSpan.FromMilliseconds(300)));
        Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_broken_message_does_not_stop_the_owner_from_listening()
    {
        var name = NewName();
        const string user = "deneme";
        using var owner = new SingleInstance(name, user);
        var received = new ConcurrentQueue<IReadOnlyList<string>>();
        owner.Received += received.Enqueue;
        owner.Listen();

        // Kanal adı, addan ve kullanıcıdan türetilir; aynı adı kullanan yabancı bir gönderici JSON olmayan bir şey yollar
        var pipeName = name + "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(user)), 0, 8);
        await using (var raw = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await raw.ConnectAsync(Wait, CancellationToken.None);
            await raw.WriteAsync("bu bir liste değil"u8.ToArray());
        }
        // Hiçbir şey yollamadan kapanan bağlantı
        await using (var silent = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            await silent.ConnectAsync(Wait, CancellationToken.None);

        using var second = new SingleInstance(name, user);
        Assert.True(await second.SendAsync([@"C:\Videolar\film.mp4"], Wait));
        await Until(() => !received.IsEmpty, "Bozuk iletiden sonraki ileti");
        Assert.True(received.TryDequeue(out var paths));
        Assert.Equal([@"C:\Videolar\film.mp4"], paths);
        Assert.Empty(received);     // bozuk ve boş bağlantılar olay üretmedi
    }

    [Fact]
    public void Disposing_stops_listening_without_hanging()
    {
        var owner = new SingleInstance(NewName());
        owner.Listen();
        var started = DateTime.UtcNow;
        owner.Dispose();
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
    }
}
