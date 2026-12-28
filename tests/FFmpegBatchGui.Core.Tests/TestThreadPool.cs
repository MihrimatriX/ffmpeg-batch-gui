using System.Runtime.CompilerServices;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// Test sürecinin iş parçacığı havuzu en baştan geniş tutulur.
/// <para>
/// Bütün testler tek süreçte ve tek havuzda paralel koşar; birçoğu bir havuz iş parçacığını bekleterek çalışır
/// (<c>NamedPipeClientStream.ConnectAsync</c> bağlanana dek birini meşgul eder). FFmpeg'li testler işlemciyi
/// doldurunca havuz, iş parçacığı başına bir saniyeye varan aralıklarla büyür: sırada bekleyen bir iş 10 saniyeyi
/// aşıp ilgisiz bir testi zaman aşımına düşürebiliyordu. Alt sınıra kadar olan iş parçacıkları beklemeden açılır.
/// Uygulamada bu sıkışma olmaz: her kopya ayrı bir süreçtir, kendi havuzu vardır.
/// </para>
/// </summary>
internal static class TestThreadPool
{
    [ModuleInitializer]
    internal static void Widen()
    {
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, 64), io);
    }
}
