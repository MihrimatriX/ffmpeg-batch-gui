using System.IO;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Logging;
using Avalonia.Threading;

// Arayüz dili süreç genelinde tek bir ayardır (uygulamada açılışta bir kez seçilir). İngilizce arayüz testi onu
// değiştirip geri alır; o sırada başka bir sınıfın testi koşarsa Türkçe beklediği yazıyı İngilizce görür.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FFmpegBatchGui.App.Tests;

/// <summary>
/// Testler için ekransız (headless) çalışan Avalonia uygulaması. <see cref="Application"/> süreç başına yalnızca bir
/// kez kurulabildiği için bütün arayüz testleri bu ortak örneği kullanır. Uygulamanın gerçek kaynakları (App.axaml:
/// Fluent teması, palet, stiller) yüklenir ve gerçek Skia ile çizilir; açılış (<see cref="App.RunStartup"/>)
/// çalışmaz: %AppData% altındaki gerçek ayarlara dokunulmaz, ana pencere açılmaz, dil Türkçe kalır.
/// </summary>
public sealed partial class AvaloniaHost : IDisposable
{
    private readonly HeadlessUnitTestSession _session;
    private readonly List<string> _bindingErrors = [];
    private readonly List<Exception> _unhandled = [];

    public string DataFolder { get; } = Path.Combine(Path.GetTempPath(), "ffbg-ui-" + Guid.NewGuid().ToString("N"));

    /// <summary>Açık pencereler. Yalnızca arayüz iş parçacığından okunur.</summary>
    public HashSet<Window> OpenWindows { get; } = [];

    /// <summary>Oturumun kurduğu uygulama: <see cref="HeadlessUnitTestSession"/> bu adı arar.</summary>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        // Gerçek çizim: önizleme testleri kodlanmış karenin piksellerini karşılaştırır.
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    public AvaloniaHost()
    {
        Directory.CreateDirectory(DataFolder);
        App.RunStartup = false;
        _session = HeadlessUnitTestSession.StartNew(typeof(AvaloniaHost));
        Run(() =>
        {
            // Şablon içindeki hatalar yerleşim sırasında, dağıtıcının içinde fırlar.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                lock (_unhandled) _unhandled.Add(e.Exception);
                e.Handled = true;
            };
            // Bağlama hataları normalde yalnızca günlüğe yazılır ve ekranda boş bir alan olarak kalır; testte toplanır.
            Logger.Sink = new Collector(_bindingErrors);
            Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => OpenWindows.Add(window));
            Window.WindowClosedEvent.AddClassHandler<Window>((window, _) => OpenWindows.Remove(window));
        });
    }

    /// <summary>Verilen işi arayüz iş parçacığında çalıştırır; içindeki istisna teste taşınır.</summary>
    public void Run(Action action) => _session.Dispatch(action, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Bekleyen bağlama, yerleşim ve çizim işlerini bitirir. Arayüz iş parçacığından çağrılır.</summary>
    public static void Pump()
    {
        // İki kare: ilk karedeki yerleşimin doğurduğu işler (ör. yeni satırların Loaded olayı) ikincisinde biter.
        for (var frame = 0; frame < 2; frame++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Koşul tutana ya da süre dolana kadar dağıtıcının gerçek döngüsünü çalıştırır: arka plandaki işin "await"
    /// sonrası devamı da, zamanlayıcılar (ör. önizlemenin kaydırıcı beklemesi) da ancak döngüde işler;
    /// <see cref="Pump"/> yalnızca kuyruktaki işleri çalıştırır. Arayüz iş parçacığından çağrılır.
    /// </summary>
    public static bool PumpUntil(Func<bool> done, TimeSpan timeout)
    {
        var frame = new DispatcherFrame();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var poll = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Background, (_, _) =>
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (done() || clock.Elapsed > timeout) frame.Continue = false;
        });
        poll.Start();
        Dispatcher.UIThread.PushFrame(frame);
        poll.Stop();
        Pump();
        return done();
    }

    /// <summary>Şimdiye kadar toplanan hatalar; okununca sıfırlanır.</summary>
    public (IReadOnlyList<string> Binding, IReadOnlyList<Exception> Unhandled) TakeErrors()
    {
        List<string> binding;
        List<Exception> unhandled;
        lock (_bindingErrors) { binding = [.. _bindingErrors]; _bindingErrors.Clear(); }
        lock (_unhandled) { unhandled = [.. _unhandled]; _unhandled.Clear(); }
        return (binding, unhandled);
    }

    public void Dispose()
    {
        _session.Dispose();
        try { Directory.Delete(DataFolder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Bağlama alanındaki uyarı ve hatalar ile her alandaki hatalar.</summary>
    private sealed partial class Collector(List<string> sink) : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area) =>
            level >= LogEventLevel.Error || (level >= LogEventLevel.Warning && area == LogArea.Binding);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
            Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (!IsEnabled(level, area)) return;
            // "{Property}" yer tutucuları sırayla değerlerle doldurulur.
            var i = 0;
            var text = Placeholder().Replace(messageTemplate, m => i < propertyValues.Length ? $"{propertyValues[i++]}" : m.Value);
            // Yolun ortası boş (ör. seçili satır yokken SelectedJob.X): alan boş kalır, hata değildir.
            // Avalonia bunu FallbackValue verilse de yazar.
            if (text.Contains(": Value is null.", StringComparison.Ordinal)) return;
            lock (sink) sink.Add($"{area}/{level}: {text} ({source?.GetType().Name})");
        }

        [GeneratedRegex(@"\{\w+\}")]
        private static partial Regex Placeholder();
    }
}
