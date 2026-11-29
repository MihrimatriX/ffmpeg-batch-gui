using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

// Arayüz dili süreç genelinde tek bir ayardır (uygulamada açılışta bir kez seçilir). İngilizce arayüz testi onu
// değiştirip geri alır; o sırada başka bir sınıfın testi koşarsa Türkçe beklediği yazıyı İngilizce görür.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FFmpegBatchGui.App.Tests;

/// <summary>
/// Testler için tek bir STA iş parçacığında yaşayan WPF uygulaması. <see cref="Application"/> süreç başına
/// yalnızca bir kez oluşturulabildiği için bütün arayüz testleri bu ortak örneği kullanır.
/// Uygulamanın gerçek kaynakları (Theme.xaml, Fluent teması) yüklenir; açılışı (<see cref="TestApp"/>) çalışmaz,
/// yani %AppData% altındaki gerçek ayarlara dokunulmaz.
/// </summary>
public sealed class WpfHost : IDisposable
{
    private readonly Thread _thread;
    private readonly List<string> _bindingErrors = [];
    private readonly List<Exception> _unhandled = [];
    private Dispatcher _dispatcher = null!;

    public string DataFolder { get; } = Path.Combine(Path.GetTempPath(), "ffbg-ui-" + Guid.NewGuid().ToString("N"));

    public WpfHost()
    {
        Directory.CreateDirectory(DataFolder);
        using var ready = new ManualResetEventSlim();
        Exception? startError = null;

        _thread = new Thread(() =>
        {
            try
            {
                var app = new TestApp();
                app.InitializeComponent();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                _dispatcher = Dispatcher.CurrentDispatcher;
                // Şablon içindeki hatalar (eksik StaticResource vb.) yerleşim sırasında, dağıtıcının içinde fırlar.
                _dispatcher.UnhandledException += (_, e) =>
                {
                    lock (_unhandled) _unhandled.Add(e.Exception);
                    e.Handled = true;
                };

                // Bağlama hataları normalde yalnızca hata ayıklayıcıda görünür; testte toplanır.
                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
                PresentationTraceSources.DataBindingSource.Listeners.Add(new Collector(_bindingErrors));
            }
            catch (Exception ex) { startError = ex; }
            finally { ready.Set(); }

            if (startError is null) Dispatcher.Run();
        })
        { IsBackground = true, Name = "wpf-test" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
        if (startError is not null) throw new InvalidOperationException("Uygulama kaynakları yüklenemedi: " + startError.Message, startError);
    }

    /// <summary>Verilen işi arayüz iş parçacığında çalıştırır; içindeki istisna teste taşınır.</summary>
    public void Run(Action action) => _dispatcher.Invoke(action);

    /// <summary>Bekleyen bağlama, yerleşim ve çizim işlerini bitirir. Arayüz iş parçacığından çağrılır.</summary>
    public static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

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
        _dispatcher.InvokeShutdown();
        _thread.Join(TimeSpan.FromSeconds(10));
        try { Directory.Delete(DataFolder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Uygulamanın kaynaklarını taşıyan ama açılışını çalıştırmayan Application. WPF, Application nesnesi kurulur
    /// kurulmaz OnStartup çağrısını dağıtıcının kuyruğuna koyar (Run çağrılmasa da, dağıtıcı çalışınca işler).
    /// Asıl OnStartup burada çalışsaydı testler gerçek ayar klasörünü okur, tek kopya kilidini alır, ana pencereyi
    /// açar ve arayüz dilini Windows'un diline göre seçerdi (İngilizce Windows'ta bütün yazılar İngilizce çıkardı).
    /// </summary>
    private sealed class TestApp : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
    }

    private sealed class Collector(List<string> sink) : TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message) =>
            Add(id, message);

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args) =>
            Add(id, format is not null && args is { Length: > 0 } ? string.Format(format, args) : format);

        private void Add(int id, string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            lock (sink) sink.Add($"{id}: {message}");
        }
    }
}
