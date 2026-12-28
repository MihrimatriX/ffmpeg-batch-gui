using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.App.ViewModels;
using FFmpegBatchGui.App.Views;
using FFmpegBatchGui.Core;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.App.Tests;

/// <summary>
/// Arayüz duman testleri. XAML'deki eksik kaynak, yanlış bağlama yolu ya da adı değişmiş komut derlemede
/// yakalanmaz; ancak ekran açılınca ortaya çıkar. Burada ana pencere gerçekten açılır, her sayfa örnek veriyle
/// gezilir ve tek bir bağlama hatası ya da istisna testi düşürür.
/// </summary>
public sealed class ShellSmokeTests(WpfHost host) : IClassFixture<WpfHost>
{
    private const string VideoJson = """
    {
      "streams": [
        { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080,
          "pix_fmt": "yuv420p", "avg_frame_rate": "30/1", "field_order": "progressive" },
        { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "bit_rate": "128000" },
        { "index": 2, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "tur" } }
      ],
      "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "1335.0", "size": "1717986918" }
    }
    """;

    private AppServices NewServices(string name) => new(new JsonStore(Path.Combine(host.DataFolder, name)));

    /// <summary>Her durumdan bir satır: hazır, dönüştürülüyor, sorunlu (düzeltme önerili), bitti, analiz edilemedi.</summary>
    private static List<JobViewModel> Fill(QueueViewModel queue, AppServices services)
    {
        var preset = services.Presets.Default(null);
        var rows = new List<JobViewModel>();

        JobViewModel Add(string file, Action<ConversionJob> setup, bool probed = true)
        {
            var job = new ConversionJob(Path.Combine("C:\\Videolar", file), preset);
            if (probed) job.Media = FFprobeParser.Parse(job.SourcePath, VideoJson);
            setup(job);
            var row = new JobViewModel(job, services);
            queue.Jobs.Add(row);
            rows.Add(row);
            return row;
        }

        Add("hazir.mp4", j => j.Status = JobStatus.Ready);
        Add("suruyor.mp4", j =>
        {
            j.Status = JobStatus.Running;
            j.Progress = 0.42; j.Fps = 87; j.Speed = 2.9; j.Remaining = TimeSpan.FromMinutes(3); j.Phase = "2. geçiş";
            j.StartedAt = DateTime.Now.AddMinutes(-2);
            j.Command = "ffmpeg -i suruyor.mp4 -c:v libx264 cikti.mp4";
            j.AppendLog("frame= 100 fps= 87");
        });
        Add("sorunlu.mp4", j =>
        {
            j.Status = JobStatus.Failed;
            j.Error = "Ekran kartı kodlayıcısı açılamadı.";
            j.SuggestedFix = "İşlemci kodlayıcıyı seçin.";
            j.FixAction = FixAction.UseCpuEncoder;
            j.StartedAt = DateTime.Now.AddMinutes(-5); j.FinishedAt = DateTime.Now.AddMinutes(-4);
            j.Command = "ffmpeg -i sorunlu.mp4 -c:v h264_nvenc cikti.mp4";
            j.AppendLog("[h264_nvenc @ 0x1] OpenEncodeSessionEx failed");
        });
        Add("bitti.mp4", j =>
        {
            j.Status = JobStatus.Completed;
            j.Progress = 1; j.OutputPath = "C:\\Videolar\\bitti_cikti.mp4"; j.OutputSize = 412_000_000; j.EncoderUsed = "libx264";
            j.StartedAt = DateTime.Now.AddMinutes(-9); j.FinishedAt = DateTime.Now.AddMinutes(-1);
            j.Command = "ffmpeg -i bitti.mp4 -c:v libx264 bitti_cikti.mp4";
        });
        Add("okunamadi.mkv", j =>
        {
            j.Status = JobStatus.Failed;
            j.Error = "Dosya okunamadı: moov atom not found";
            j.SuggestedFix = "Dosya bozuk olabilir ya da desteklenmeyen bir türde.";
        }, probed: false);
        return rows;
    }

    /// <summary>Görünen satırlar listenin genişliğine sığar: sağdan taşan satırın sütunları başlıklarla hizasını kaybeder.</summary>
    private static void AssertRowsFit(ListBox list, string where)
    {
        var items = FindAll<ListBoxItem>(list).Where(x => x.IsVisible).ToList();
        Assert.NotEmpty(items);
        Assert.All(items, x => Assert.True(x.ActualWidth <= list.ActualWidth + 0.5, $"{where}: satır {x.ActualWidth:0}, liste {list.ActualWidth:0} piksel geniş."));
    }

    /// <summary>Dosyanın sayfasını açar, sekmelerini sırayla gösterir ve kuyruğa döner.</summary>
    private static void OpenEveryTab(MainViewModel main, JobViewModel row, Action<SettingsViewModel> look)
    {
        main.Queue.OpenSettingsFor(row);
        var page = Assert.IsType<SettingsViewModel>(main.CurrentPage);
        foreach (var tab in page.Tabs.Reverse())
        {
            page.SelectedTab = tab;
            look(page);
        }
        main.GoBack();
        WpfHost.Pump();
    }

    /// <summary>Kuyruktaki ayrıntı panelini açar, bölümlerini sırayla gösterir ve kapatır.</summary>
    private static void OpenEveryDetail(QueueViewModel queue, Action look)
    {
        queue.DetailsOpen = true;
        foreach (var tab in queue.DetailTabs.Reverse())
        {
            queue.SelectedDetailTab = tab;
            look();
        }
        queue.DetailsOpen = false;
        WpfHost.Pump();
    }

    private static T? Find<T>(DependencyObject root) where T : DependencyObject => FindAll<T>(root).FirstOrDefault();

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in FindAll<T>(child)) yield return deeper;
        }
    }

    private static MainWindow Show(MainViewModel main)
    {
        // Ekranın dışında, odağı çalmadan açılır; yine de gerçek bir pencere olduğundan şablonlar ve bağlamalar çalışır.
        var window = new MainWindow
        {
            DataContext = main, Width = 1440, Height = 900,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0,
            ShowInTaskbar = false, ShowActivated = false
        };
        window.Show();
        WpfHost.Pump();
        return window;
    }

    private void AssertNoErrors(string where)
    {
        var (binding, unhandled) = host.TakeErrors();
        Assert.True(unhandled.Count == 0, $"{where}: arayüzde istisna oluştu:\n" + string.Join("\n\n", unhandled.Select(e => e.ToString())));

        // 4 = "Cannot find source for binding" (şablonlar kurulurken geçici olarak görülür),
        // DisconnectedItem = sanallaştırmanın geri dönüştürdüğü satır. İkisi de gerçek hata değildir.
        var real = binding.Where(b => !b.StartsWith("4:", StringComparison.Ordinal)
                                      && !b.Contains("DisconnectedItem", StringComparison.Ordinal)
                                      && !b.Contains("MS.Internal.NamedObject", StringComparison.Ordinal)).ToList();
        Assert.True(real.Count == 0, $"{where}: bağlama hataları:\n" + string.Join("\n", real));
    }

    /// <summary>
    /// Arka plandaki iş (ffprobe, ffmpeg, zamanlayıcı) bitene kadar arayüz iş parçacığını çalışır tutar:
    /// "await" sonrası devam eden kod bu iş parçacığına döner, test onu bekletirse hiç bitmez.
    /// </summary>
    private static void PumpUntil(Func<bool> done, int seconds, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(seconds), $"{what}: {seconds} sn içinde bitmedi.");
            WpfHost.Pump();
            Thread.Sleep(15);
        }
        WpfHost.Pump();
    }

    /// <summary>İki resmin piksel değerlerinin ortalama farkı: 0 = aynı resim, 255 = tam zıttı.</summary>
    private static double Difference(BitmapSource a, BitmapSource b)
    {
        static byte[] Pixels(BitmapSource source)
        {
            var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var data = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(data, bgra.PixelWidth * 4, 0);
            return data;
        }

        var (x, y) = (Pixels(a), Pixels(b));
        Assert.Equal(x.Length, y.Length);
        long sum = 0;
        for (var i = 0; i < x.Length; i++) sum += Math.Abs(x[i] - y[i]);
        return (double)sum / x.Length;
    }

    [Fact]
    public void Tests_do_not_start_the_real_application()
    {
        // Açılış çalışsaydı ekranda testin açmadığı bir ana pencere durur, dil de Windows'a göre seçilmiş olurdu.
        // Her test kendi penceresini kapattığından, testler arasında açık pencere kalmamalıdır.
        host.Run(() =>
        {
            WpfHost.Pump();
            Assert.Empty(Application.Current.Windows.Cast<Window>().Select(w => w.GetType().Name + ": " + w.Title));
        });
        Assert.True(Loc.IsTurkish);
    }

    [Fact]
    public void Every_page_opens_with_data_and_reports_no_binding_errors()
    {
        var visited = new List<string>();
        host.Run(() =>
        {
            using var services = NewServices("sayfalar");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            foreach (var row in rows.Where(r => r.Job.IsFinished)) services.History.Add(row.Job);

            var window = Show(main);
            try
            {
                // Kuyruk: her durumdan satır; her birinin kendi sayfası, bütün sekmeleriyle
                Assert.NotNull(Find<QueueView>(window));
                foreach (var row in rows)
                {
                    main.Queue.SelectedJob = row;
                    WpfHost.Pump();
                    OpenEveryTab(main, row, _ => WpfHost.Pump());
                    OpenEveryDetail(main.Queue, WpfHost.Pump);
                }
                visited.Add("queue");

                // Tüm ayarlar (dosyaya özel)
                main.Queue.SelectedJob = rows[0];
                main.Queue.OpenSettingsCommand.Execute(null);
                WpfHost.Pump();
                Assert.NotNull(Find<SettingsView>(window));
                visited.Add("settings");
                main.GoBack();
                WpfHost.Pump();

                var expected = new Dictionary<string, Type>
                {
                    ["export"] = typeof(ExportView), ["presets"] = typeof(PresetsView),
                    ["history"] = typeof(HistoryView), ["settings"] = typeof(AppSettingsView), ["queue"] = typeof(QueueView)
                };
                foreach (var (key, view) in expected)
                {
                    main.SelectedNav = main.NavItems.First(n => n.Key == key);
                    WpfHost.Pump();
                    Assert.True(FindAll<UserControl>(window).Any(view.IsInstanceOfType), $"“{key}” sayfası açılmadı.");
                    visited.Add(key);
                }

                void Go(string key)
                {
                    main.SelectedNav = main.NavItems.First(n => n.Key == key);
                    WpfHost.Pump();
                }

                // Geçmiş: kayıtlar listelenir, her biri seçilince ayrıntı paneli dolar
                Go("history");
                Assert.Equal(3, main.History.Items.Count);
                foreach (var item in main.History.Items)
                {
                    main.History.Selected = item;
                    WpfHost.Pump();
                }

                // Başka sayfaya gidip dönünce seçimler yerinde durmalı (eskiden sayfa değişimi seçimi siliyordu)
                var historyPick = main.History.Items[1];
                main.History.Selected = historyPick;
                Go("queue");
                main.Queue.SelectedJob = rows[1];
                WpfHost.Pump();
                Go("settings");
                Go("queue");
                Assert.Same(rows[1], main.Queue.SelectedJob);
                Go("history");
                Assert.Equal(historyPick.Entry.Id, main.History.Selected?.Entry.Id);

                // Ön ayar düzenleme (yerleşik ön ayarın kopyası açılır)
                Go("presets");
                Assert.NotNull(main.Presets.Selected);
                main.Presets.EditCommand.Execute(null);
                WpfHost.Pump();
                Assert.NotNull(Find<SettingsView>(window));
                visited.Add("preset-edit");
                main.GoBack();

                // Bildirim bandı
                main.ShowBanner("Deneme bildirimi", BannerKind.Warning, "Geri al", () => { });
                WpfHost.Pump();
            }
            finally { window.Close(); }
        });

        AssertNoErrors("Sayfalar");
        Assert.Equal(8, visited.Count);
    }

    [Fact]
    public void Basic_and_expert_switch_always_shows_which_mode_is_on()
    {
        host.Run(() =>
        {
            using var services = NewServices("basit-uzman");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                ListBox Switch() => FindAll<ListBox>(Find<SettingsView>(window)!).Single(l => l.Items.Count == 2 && l.Items[0] is ListBoxItem);
                void Check(string when, bool expert)
                {
                    WpfHost.Pump();
                    var view = Find<SettingsView>(window)!;
                    var page = Assert.IsType<SettingsViewModel>(view.DataContext);
                    var items = FindAll<ListBoxItem>(Switch()).Select(i => (Text: (string)i.Content, i.IsSelected)).ToList();
                    Assert.True(page.ExpertMode == expert, when + ": kip yanlış.");
                    Assert.Equal([("Basit", !expert), ("Uzman", expert)], items);
                }

                main.Queue.SelectedJob = rows[0];
                main.Queue.OpenSettingsCommand.Execute(null);
                Check("Açılınca", expert: false);
                var settings = (SettingsViewModel)Find<SettingsView>(window)!.DataContext;
                settings.ExpertMode = true;
                Check("Uzman'a geçince", expert: true);
                settings.ExpertMode = false;
                Check("Basit'e dönünce", expert: false);

                // Fareyle seçim
                ((ListBoxItem)Switch().Items[1]).IsSelected = true;
                Check("Uzman'a tıklayınca", expert: true);
                main.GoBack();
                WpfHost.Pump();
                main.Queue.OpenSettingsCommand.Execute(null);
                Check("Yeniden açınca", expert: true);
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Basit / Uzman");
    }

    [Fact]
    public void Settings_of_one_file_can_be_applied_to_the_selected_files_or_the_whole_queue()
    {
        host.Run(() =>
        {
            using var services = NewServices("hepsine-uygula");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services); // hazır, dönüştürülüyor, sorunlu, bitti, okunamadı
            var (source, running, failed, done) = (rows[0], rows[1], rows[2], rows[3]);
            var second = new JobViewModel(new ConversionJob("C:\\Videolar\\ikinci.mov", services.Presets.Find("instagram-reels")!)
                { Media = FFprobeParser.Parse("C:\\Videolar\\ikinci.mov", VideoJson), Status = JobStatus.Ready }, services);
            second.Job.Settings.TrimStart = 7;
            main.Queue.Jobs.Add(second);
            var window = Show(main);
            try
            {
                SettingsViewModel Open(params JobViewModel[] selection)
                {
                    main.Queue.SelectedJob = source;
                    WpfHost.Pump();
                    main.Queue.SetSelection(selection);
                    main.Queue.OpenSettingsCommand.Execute(null);
                    WpfHost.Pump();
                    return Assert.IsType<SettingsViewModel>(main.CurrentPage);
                }

                source.Job.Settings.Video.Codec = VideoCodec.Hevc;
                source.Job.Settings.Video.Quality = 21;
                source.Job.Settings.Audio.BitrateKbps = 256;
                source.Job.Settings.TrimStart = 12;
                source.Job.Settings.TrimEnd = 30;
                source.MarkEdited();

                // Yalnızca seçililer
                var oldPreset = second.Job.Preset;
                var page = Open(source, second);
                Assert.True(page.CanApplyToSelected);
                page.ApplyToSelectedCommand.Execute(null);
                WpfHost.Pump();
                Assert.Equal((VideoCodec.Hevc, 21, 256), (second.Job.Settings.Video.Codec, second.Job.Settings.Video.Quality, second.Job.Settings.Audio.BitrateKbps));
                Assert.Equal((7d, null), (second.Job.Settings.TrimStart, second.Job.Settings.TrimEnd)); // kendi kesimi
                Assert.Same(source.Job.Preset, second.Job.Preset); // çıktı adındaki etiket de aynı
                Assert.NotEqual(VideoCodec.Hevc, failed.Job.Settings.Video.Codec);

                // Geri al
                main.BannerActionCommand.Execute(null);
                WpfHost.Pump();
                Assert.Same(oldPreset, second.Job.Preset);
                Assert.NotEqual(256, second.Job.Settings.Audio.BitrateKbps);
                main.GoBack();

                // Bütün kuyruk: sorunlu dosya da yeni ayarla hazır olur; süren ve bitmiş dosyaya dokunulmaz
                page = Open(source);
                Assert.False(page.CanApplyToSelected);
                page.ApplyToAllCommand.Execute(null);
                WpfHost.Pump();
                Assert.Equal(VideoCodec.Hevc, second.Job.Settings.Video.Codec);
                Assert.Equal((VideoCodec.Hevc, JobStatus.Ready), (failed.Job.Settings.Video.Codec, failed.Job.Status));
                Assert.Null(failed.Job.Settings.TrimEnd);
                Assert.NotEqual(VideoCodec.Hevc, running.Job.Settings.Video.Codec);
                Assert.Equal(JobStatus.Completed, done.Job.Status);
                Assert.NotSame(source.Job.Settings, second.Job.Settings); // sonradan birini değiştirmek ötekini etkilemez
                main.GoBack();
                WpfHost.Pump();

                // Çoklu seçimde ön ayar değiştirmek de kesimi korur
                main.Queue.SetSelection([source, second]);
                main.Queue.SelectedPreset = services.Presets.Find("youtube-1080-h264");
                Assert.Equal((7d, 12d), (second.Job.Settings.TrimStart, source.Job.Settings.TrimStart));
                Assert.Equal(source.Job.Preset, second.Job.Preset);
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Hepsine uygula");
    }

    [Fact]
    public void Preset_box_still_shows_the_preset_after_visiting_another_page()
    {
        // Sayfa değişirken ön ayar listesi boşaltılıp yeniden dolduruluyordu; açılır liste o an seçimini bırakıyor,
        // aynı ön ayar geri gelince de yeniden seçmiyordu: kutu boş görünüyordu (seçim modelde yerindeyken).
        host.Run(() =>
        {
            using var services = NewServices("onayar-kutusu");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                main.Queue.SelectedJob = rows[0];
                WpfHost.Pump();
                var box = FindAll<ComboBox>(Find<QueueView>(window)!).Single(c => ReferenceEquals(c.ItemsSource, main.Queue.PresetsView));
                Assert.Same(rows[0].Job.Preset, box.SelectionBoxItem);

                void Check(string after)
                {
                    WpfHost.Pump();
                    Assert.True(box.SelectedIndex >= 0, $"{after}: ön ayar kutusunda seçili öğe kalmadı.");
                    Assert.Same(rows[0].Job.Preset, box.SelectionBoxItem);
                    Assert.Same(rows[0].Job.Preset, main.Queue.SelectedPreset);
                }

                // "Tüm ayarlar"a girip çıkmak (dönüşte ön ayarlar yeniden okunur)
                main.Queue.OpenSettingsCommand.Execute(null);
                WpfHost.Pump();
                main.GoBack();
                Check("Tüm ayarlar'dan dönünce");

                // Başka sayfalara gidip dönmek
                foreach (var key in new[] { "presets", "export", "history", "settings" })
                {
                    main.SelectedNav = main.NavItems.First(n => n.Key == key);
                    WpfHost.Pump();
                    main.SelectedNav = main.NavItems.First(n => n.Key == "queue");
                    Check($"“{key}” sayfasından dönünce");
                }

                // Yeni bir ön ayar eklenince liste büyür, seçim yerinde kalır
                main.SelectedNav = main.NavItems.First(n => n.Key == "presets");
                WpfHost.Pump();
                var before = main.Queue.Presets.Count;
                main.Presets.DuplicateCommand.Execute(null);
                main.SelectedNav = main.NavItems.First(n => n.Key == "queue");
                Check("Ön ayar çoğaltılınca");
                Assert.Equal(before + 1, main.Queue.Presets.Count);
                Assert.Equal(before + 1, box.Items.Count);
            }
            finally { window.Close(); }
        });

        AssertNoErrors("Ön ayar kutusu");
    }

    [Fact]
    public void Sorting_the_queue_changes_the_processing_order_and_keeps_the_selection()
    {
        host.Run(() =>
        {
            using var services = NewServices("siralama");
            var main = new MainViewModel(services);
            var preset = services.Presets.Default(null);
            JobViewModel Add(string file, long bytes, double seconds)
            {
                var job = new ConversionJob(Path.Combine("C:\\Videolar", file), preset) { Status = JobStatus.Ready };
                job.Media = FFprobeParser.Parse(job.SourcePath, VideoJson) with { SizeBytes = bytes, Duration = TimeSpan.FromSeconds(seconds) };
                var row = new JobViewModel(job, services);
                main.Queue.Jobs.Add(row);
                return row;
            }
            var b10 = Add("Bölüm 10.mkv", 300, 50);
            var b2 = Add("Bölüm 2.mkv", 900, 10);
            var a = Add("açılış.mp4", 100, 30);
            var window = Show(main);
            try
            {
                main.Queue.SelectedJob = b2;
                main.Queue.SetSelection([b2]);
                WpfHost.Pump();

                void Expect(string key, params JobViewModel[] order)
                {
                    main.Queue.SortCommand.Execute(key);
                    WpfHost.Pump();
                    Assert.Equal(order.Select(j => j.FileName), main.Queue.Jobs.Select(j => j.FileName));
                    // Motor sıradaki işi bu değere göre seçer: liste yalnızca görünüş değil, işlem sırasıdır.
                    Assert.Equal(Enumerable.Range(0, order.Length).Select(i => (double)i), main.Queue.Jobs.Select(j => j.Job.QueuePosition));
                    Assert.Same(b2, main.Queue.SelectedJob);
                }

                Expect("name", a, b2, b10);        // sayılar sayı olarak: "Bölüm 2", "Bölüm 10"dan önce
                Expect("size", b2, b10, a);        // büyük önce
                Expect("size-asc", a, b10, b2);
                Expect("duration", b2, a, b10);    // kısa önce

                b10.Job.Status = JobStatus.Completed;
                a.Job.Status = JobStatus.Failed;
                Expect("status", b2, a, b10);      // bekleyen, sorunlu, biten

                // Menü, düğmenin içinde tanımlı ve her satırı var olan komuta bağlı
                var button = FindAll<Button>(Find<QueueView>(window)!).Single(x => x.ContextMenu is not null);
                var keys = button.ContextMenu!.Items.OfType<MenuItem>().Select(i => (string)i.CommandParameter).ToList();
                Assert.Equal(["name", "folder", "size", "size-asc", "duration", "status"], keys);
            }
            finally { window.Close(); }
        });

        AssertNoErrors("Sıralama");
    }

    [Fact]
    public void Cut_points_can_be_typed_as_minutes_and_seconds()
    {
        (string Text, double Seconds)[] valid = [("90", 90), ("90,5", 90.5), ("1:30", 90), ("1:02:03", 3723), ("0:05.25", 5.25), ("12:00", 720)];
        foreach (var (text, seconds) in valid)
        {
            Assert.True(Format.TryParseTime(text, out var parsed), text);
            Assert.Equal(seconds, parsed, 3);
        }
        // 1:75 bir yazım hatasıdır (75 saniye olmaz); harf, eksi ve dört bölüm de okunmaz.
        foreach (var text in new[] { "1:75", "abc", "-5", "1:2:3:4", "1::2", "" })
            Assert.False(Format.TryParseTime(text, out _), text);

        Assert.Equal("12,5", Format.Time(12.5));
        Assert.Equal("1:30", Format.Time(90));
        Assert.Equal("1:02:03", Format.Time(3723));
        Assert.Equal("2:05.25", Format.Time(125.25));

        host.Run(() =>
        {
            using var services = NewServices("kesim");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                main.Queue.SelectedJob = rows[0];
                main.Queue.OpenSettingsCommand.Execute(null);
                WpfHost.Pump();
                var page = Assert.IsType<SettingsViewModel>(Find<SettingsView>(window)!.DataContext);
                var start = page.Sections.SelectMany(s => s.Visible).First(i => i.Label == "Başlangıç");

                start.NumberText = "1:30";
                Assert.Equal(90, rows[0].Job.Settings.TrimStart);
                Assert.Equal("1:30", start.NumberText);
                Assert.Contains("-ss 90", page.CommandPreview.Replace("\n", " "));

                start.NumberText = "45";
                Assert.Equal(45, rows[0].Job.Settings.TrimStart);
                Assert.Equal("45", start.NumberText);

                start.NumberText = "1:75";   // okunamayan yazı ayarı değiştirmez
                Assert.Equal(45, rows[0].Job.Settings.TrimStart);

                start.NumberText = "";
                Assert.Null(rows[0].Job.Settings.TrimStart);
            }
            finally { window.Close(); }
        });

        AssertNoErrors("Kesim anı");
    }

    [Fact]
    public void Output_location_is_shown_before_the_conversion_starts()
    {
        host.Run(() =>
        {
            using var services = NewServices("cikti-yeri");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                var row = rows[0];   // C:\Videolar\hazir.mp4, varsayılan ön ayar
                main.Queue.SelectedJob = row;
                WpfHost.Pump();

                // Varsayılan düzen: kaynağın yanındaki alt klasör, ad şablonuyla
                var o = services.Settings.Batch;
                Assert.Equal(Path.Combine("C:\\Videolar", o.BesideSourceFolderName), row.OutputFolder);
                Assert.StartsWith("hazir_", row.OutputFileName);
                Assert.False(row.ReplacesSource);

                // Çıktının yeri dosyanın sayfasındadır: "Sonuç" kartında adı, "Dosya bilgisi"nde tam yolu
                string Bar() => string.Join('|', FindAll<TextBlock>((DependencyObject)Find<QueueView>(window)!.FindName("SelectionBar"))
                    .Where(t => t.IsVisible).Select(t => new System.Windows.Documents.TextRange(t.ContentStart, t.ContentEnd).Text));
                void PageShows(params string[] texts)
                {
                    OpenEveryTab(main, row, page =>
                    {
                        WpfHost.Pump();
                        var expected = page.ShowSettings ? row.OutputFileName : page.ShowInfo ? row.OutputLocation : null;
                        foreach (var text in expected is null ? [] : texts.Prepend(expected))
                            Assert.Contains(FindAll<TextBlock>(Find<SettingsView>(window)!), t => t.Text == text && t.IsVisible);
                    });
                }
                PageShows();
                Assert.Contains(row.SizeChangeText, Bar());
                Assert.DoesNotContain("Orijinalin yerine", Bar());
                Assert.Contains(row.OutputLocation!, row.SummaryTooltip);

                // Dışa aktarma sayfasında düzen değişir; kuyruğa dönünce seçim çubuğu uyarır, dosyanın sayfası yenisini gösterir
                main.SelectedNav = main.NavItems.First(n => n.Key == "export");
                WpfHost.Pump();
                main.Export.SelectedDestination = main.Export.DestinationOptions.First(x => Equals(x.Value, DestinationMode.ReplaceSource));
                Assert.True(main.Export.IsReplace);
                Assert.False(main.Export.UsesNaming);
                main.SelectedNav = main.NavItems.First(n => n.Key == "queue");
                WpfHost.Pump();

                var ext = EncodeSettings.ExtensionFor(row.Job.Settings.Container);
                Assert.Equal("hazir" + ext, row.OutputFileName);
                Assert.Equal("C:\\Videolar", row.OutputFolder);
                Assert.True(row.ReplacesSource);
                Assert.Contains("Orijinalin yerine yazılacak", Bar());
                PageShows("Orijinalin yerine yazılacak");

                // Biten işte gerçek çıktı yolu gösterilir
                var done = rows.First(r => r.Job.Status == JobStatus.Completed);
                Assert.Equal(Path.GetFileName(done.Job.OutputPath), done.OutputFileName);
                Assert.False(done.ReplacesSource);
            }
            finally { window.Close(); }
        });

        AssertNoErrors("Çıktının yeri");
    }

    [Fact]
    public void Queue_menu_and_shortcuts_point_at_commands_that_exist()
    {
        var missing = new List<string>();
        var total = 0;
        host.Run(() =>
        {
            using var services = NewServices("menu");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                main.Queue.SelectedJob = rows[0];
                WpfHost.Pump();
                var list = FindAll<ListBox>(Find<QueueView>(window)!).Single(l => l.ContextMenu is not null);
                var menu = list.ContextMenu!;

                // Bağlama yolundaki ad, görünüm modelinde gerçekten var mı? (Menü açılmadan da denetlenebilir.)
                void Check(DependencyObject target, DependencyProperty property, string label)
                {
                    total++;
                    var path = BindingOperations.GetBinding(target, property)?.Path?.Path;
                    if (path is null || typeof(QueueViewModel).GetProperty(path) is null) missing.Add($"{label} → {path ?? "bağlama yok"}");
                }
                foreach (var item in menu.Items.OfType<MenuItem>())
                    Check(item, MenuItem.CommandProperty, item.Header?.ToString() ?? "?");
                foreach (InputBinding binding in list.InputBindings)
                    Check(binding, InputBinding.CommandProperty, binding.Gesture is KeyGesture k ? $"kısayol {k.Modifiers}+{k.Key}" : "kısayol");

                // Menüyü gerçekten aç: şablon ya da bağlama hatası varsa toplanır
                menu.PlacementTarget = list;
                menu.IsOpen = true;
                WpfHost.Pump();
                menu.IsOpen = false;
                WpfHost.Pump();
            }
            finally { window.Close(); }
        });

        AssertNoErrors("Sağ tık menüsü");
        Assert.True(total >= 18, $"Menü ve kısayollar beklenenden az: {total} öğe.");
        Assert.True(missing.Count == 0, "Var olmayan komuta bağlı öğeler: " + string.Join(", ", missing));
    }

    [Fact]
    public void Moving_rows_updates_engine_order_and_keeps_the_selection()
    {
        host.Run(() =>
        {
            using var services = NewServices("sira");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                var list = FindAll<ListBox>(Find<QueueView>(window)!).Single(l => l.ContextMenu is not null);
                list.SelectedItems.Clear();
                list.SelectedItems.Add(rows[3]);
                list.SelectedItems.Add(rows[4]);
                WpfHost.Pump();

                main.Queue.MoveCommand.Execute("top");
                WpfHost.Pump();

                Assert.Equal(["bitti.mp4", "okunamadi.mkv", "hazir.mp4", "suruyor.mp4", "sorunlu.mp4"], main.Queue.Jobs.Select(j => j.FileName));
                // Kuyruk motoru sıradaki işi bu değere göre seçer
                Assert.Equal([0d, 1d, 2d, 3d, 4d], main.Queue.Jobs.Select(j => j.Job.QueuePosition));
                Assert.Equal([rows[3], rows[4]], list.SelectedItems.Cast<JobViewModel>().OrderBy(j => main.Queue.Jobs.IndexOf(j)));

                main.Queue.MoveCommand.Execute("down");
                WpfHost.Pump();
                Assert.Equal(["hazir.mp4", "bitti.mp4", "okunamadi.mkv", "suruyor.mp4", "sorunlu.mp4"], main.Queue.Jobs.Select(j => j.FileName));
                Assert.Equal(2, list.SelectedItems.Count);

                // Süzgeç açıkken de seçim korunur (taşıma, görünümde "çıkar + ekle" olarak işlenir)
                main.Queue.SelectedFilter = main.Queue.Filters.First(f => f.Key == "err");
                WpfHost.Pump();
                list.SelectedItems.Clear();
                list.SelectedItems.Add(rows[4]);
                WpfHost.Pump();
                main.Queue.MoveCommand.Execute("bottom");
                WpfHost.Pump();
                Assert.Equal("okunamadi.mkv", main.Queue.Jobs[^1].FileName);
                Assert.Equal([rows[4]], list.SelectedItems.Cast<JobViewModel>());
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Sıralama");
    }

    [Fact]
    public void Queue_keeps_the_page_and_the_selection_bar_fits_every_window_size()
    {
        host.Run(() =>
        {
            using var services = NewServices("secim-cubugu");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            // Derleme makinesinin ekranı küçüktür: içerik, boyutu sınırlamayan bir tuvalde denenir.
            var content = (FrameworkElement)window.Content;
            window.Content = null;
            window.Content = new Canvas { Children = { content } };
            try
            {
                QueueView view = null!;
                ListBox list = null!;
                FrameworkElement bar = null!;
                ComboBox presetBox = null!, qualityBox = null!;
                Rect Bounds(FrameworkElement e) => e.TransformToAncestor(view).TransformBounds(new Rect(e.RenderSize));

                void CheckBar(string where)
                {
                    WpfHost.Pump();
                    var (listBox, barBox) = (Bounds(list), Bounds(bar));
                    Assert.True(barBox.Top >= listBox.Bottom - 0.5 && barBox.Bottom <= view.ActualHeight, $"{where}: çubuk listenin altında değil ya da pencereden taşıyor.");
                    Assert.Equal(60, barBox.Height, 1.0);   // seçim gezdikçe liste zıplamaz
                    AssertRowsFit(list, where);

                    // Düğmeler ve kutular çubuğun içinde, üst üste binmeden ve kırpılmadan yan yana durur
                    var controls = FindAll<Control>(bar).Where(c => c.IsVisible && c is Button or ComboBox).OrderBy(c => Bounds(c).Left).ToList();
                    Assert.True(controls.Count >= 3, $"{where}: çubukta {controls.Count} denetim var.");
                    var right = barBox.Left;
                    foreach (var control in controls)
                    {
                        var box = Bounds(control);
                        var name = AutomationProperties.GetName(control);
                        Assert.True(box.Left >= right - 0.5, $"{where}: “{name}” solundakinin üstüne biniyor.");
                        Assert.True(control.ActualWidth >= control.DesiredSize.Width - control.Margin.Left - control.Margin.Right - 0.5, $"{where}: “{name}” kırpıldı.");
                        right = box.Right;
                    }
                    Assert.True(right <= barBox.Right, $"{where}: eylemler çubuktan taşıyor.");

                    // Kalan yer dosyanın adına yeter
                    var title = FindAll<TextBlock>(bar).First(t => t.IsVisible && t.Text == (main.Queue.IsMultiSelected ? main.Queue.SelectionText : main.Queue.SelectedJob!.FileName));
                    Assert.True(((FrameworkElement)title.Parent).ActualWidth >= 110, $"{where}: ada {((FrameworkElement)title.Parent).ActualWidth:0} piksel kaldı.");
                }

                foreach (var (width, height, least) in new[] { (1440d, 900d, 560d), (1280d, 720d, 390d), (2560d, 1400d, 1050d), (window.MinWidth, window.MinHeight, 310d) })
                {
                    // Pencere başka sayfadayken boyut değiştirir. Kuyruğun ekranı saklandığı için satırların eski ölçüsü kalmış olabilir.
                    main.NavigateByKey("settings");
                    (content.Width, content.Height) = (width, height);
                    WpfHost.Pump();
                    main.NavigateByKey("queue");
                    WpfHost.Pump();
                    view = Find<QueueView>(window)!;
                    list = FindAll<ListBox>(view).Single(l => l.ContextMenu is not null);
                    bar = (FrameworkElement)view.FindName("SelectionBar");
                    presetBox = (ComboBox)view.FindName("PresetBox");
                    qualityBox = (ComboBox)view.FindName("QualityBox");

                    foreach (var row in rows)
                    {
                        main.Queue.SelectedJob = row;
                        CheckBar($"{width}×{height}, {row.FileName}");
                        Assert.True(list.ActualHeight >= (main.Queue.FFmpegMissing ? least - 60 : least), $"{width}×{height}: listeye {list.ActualHeight:0} piksel kaldı.");
                    }
                    list.SelectedItems.Clear();
                    foreach (var row in rows.Take(3)) list.SelectedItems.Add(row);
                    CheckBar($"{width}×{height}, çoklu seçim");
                    // Süre ancak sığdığı genişlikte yazar; yazan metin de yarım kalmaz
                    var totals = bar.ActualWidth < 1480 ? main.Queue.MultiSelectionSize : main.Queue.MultiSelectionDetail;
                    var detail = Assert.Single(FindAll<TextBlock>(bar), x => x.IsVisible && x.Text == totals);
                    if (width >= 1440)
                    {
                        var whole = new TextBlock { Text = detail.Text, FontFamily = detail.FontFamily, FontSize = detail.FontSize, FontWeight = detail.FontWeight };
                        whole.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.True(whole.DesiredSize.Width <= detail.ActualWidth + 1, $"{width}×{height}: \"{detail.Text}\" {detail.ActualWidth:0} piksele sığmıyor.");
                    }
                    list.SelectedItems.Clear();
                }

                // Kapalı kutularda yalnızca ad yazar; açıklama açılan listededir
                main.Queue.SelectedJob = rows[0];
                WpfHost.Pump();
                var preset = rows[0].Job.Preset;
                Assert.Same(preset, presetBox.SelectedItem);
                Assert.Contains(FindAll<TextBlock>(presetBox), x => x.Text == preset.Name);
                Assert.DoesNotContain(FindAll<TextBlock>(presetBox), x => x.Text == preset.Description);
                Assert.Equal(4, qualityBox.Items.Count);
                qualityBox.SelectedIndex = 0;
                WpfHost.Pump();
                Assert.Equal(main.Queue.QualityLevels[0].Value, rows[0].Job.Settings.Video.Quality);
                Assert.True(rows[0].IsCustomized);

                // Dönüştürülmekte olan dosyanın ayarı değiştirilemez: kutular soluktur. Dosya bitince kendiliğinden açılır.
                Assert.True(presetBox.IsEnabled);
                main.Queue.SelectedJob = rows[1];
                WpfHost.Pump();
                Assert.False(presetBox.IsEnabled);
                Assert.True(main.Queue.HasActiveSelection);
                rows[1].Job.Status = JobStatus.Completed;
                PumpUntil(() => presetBox.IsEnabled && !main.Queue.HasActiveSelection, 10, "Biten dosyanın kutuları");

                // Ön ayarları farklı dosyalar: kutu birinin adını yazmaz, seçilen ön ayar hepsine uygulanır
                var other = services.Presets.Find("youtube-1080-h264")!;
                rows[2].Job.ApplyPreset(other);
                list.SelectedItems.Clear();
                foreach (var row in new[] { rows[0], rows[2], rows[3] }) list.SelectedItems.Add(row);
                WpfHost.Pump();
                Assert.Null(presetBox.SelectedItem);
                Assert.False(qualityBox.IsVisible);
                Assert.Contains(FindAll<TextBlock>(bar), x => x.IsVisible && x.Text == "Farklı ön ayarlar");
                presetBox.SelectedItem = other;
                WpfHost.Pump();
                Assert.All(new[] { rows[0], rows[2], rows[3] }, r => Assert.Same(other, r.Job.Preset));
                Assert.Same(other, presetBox.SelectedItem);
                Assert.True(qualityBox.IsVisible);
                Assert.DoesNotContain(FindAll<TextBlock>(bar), x => x.IsVisible && x.Text == "Farklı ön ayarlar");
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Seçim çubuğu");
    }

    [Fact]
    public void Details_panel_opens_on_demand_and_leaves_the_queue_in_view()
    {
        host.Run(() =>
        {
            using var services = NewServices("ayrinti-paneli");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            var content = (FrameworkElement)window.Content;
            window.Content = null;
            window.Content = new Canvas { Children = { content } };
            WpfHost.Pump();
            try
            {
                var queue = main.Queue;
                var view = Find<QueueView>(window)!;
                var list = FindAll<ListBox>(view).Single(l => l.ContextMenu is not null);
                T Named<T>(string name) where T : FrameworkElement => (T)view.FindName(name);
                var (panel, bar, toggle, edge) = (Named<Border>("DetailPanel"), Named<Border>("SelectionBar"), Named<Button>("DetailsToggle"), Named<Thumb>("PanelEdge"));
                Rect Bounds(FrameworkElement e) => e.TransformToAncestor(view).TransformBounds(new Rect(e.RenderSize));
                void Resize(double width, double height)
                {
                    (content.Width, content.Height) = (width, height);
                    WpfHost.Pump();
                }
                void Drag(double change)
                {
                    edge.RaiseEvent(new DragDeltaEventArgs(0, change));
                    WpfHost.Pump();
                    edge.RaiseEvent(new DragCompletedEventArgs(0, change, false));
                    WpfHost.Pump();
                }

                // İlk açılışta kapalıdır; açan düğme seçim olmasa da çubukta durur
                Assert.False(services.Settings.QueueDetailsOpen);
                Assert.False(panel.IsVisible);
                Assert.False(edge.IsVisible);
                queue.SelectedJob = null;
                WpfHost.Pump();
                Assert.True(toggle.IsVisible);

                foreach (var (width, height, leastList) in new[] { (1440d, 900d, 300d), (1280d, 720d, 199d), (2560d, 1400d, 780d), (window.MinWidth, window.MinHeight, 140d) })
                {
                    var where = $"{width}×{height}";
                    Resize(width, height);
                    var (closedList, closedBar) = (list.ActualHeight, Bounds(bar));

                    // Listenin sonundaki satır seçiliyken açılır: panel onu örtmez, çubuk ve düğme yerinden oynamaz
                    queue.SelectedJob = rows[^1];
                    list.ScrollIntoView(rows[^1]);
                    WpfHost.Pump();
                    toggle.Command.Execute(null);
                    WpfHost.Pump();
                    Assert.True(panel.IsVisible, $"{where}: panel açılmadı.");
                    Assert.Equal(closedBar, Bounds(bar));
                    Assert.True(list.ActualHeight >= (queue.FFmpegMissing ? leastList - 60 : leastList), $"{where}: panel açıkken listeye {list.ActualHeight:0} piksel kaldı.");
                    Assert.True(panel.ActualHeight >= 148, $"{where}: panel {panel.ActualHeight:0} piksel.");
                    Assert.True(Bounds(panel).Top >= Bounds(list).Bottom - 0.5 && Bounds(panel).Bottom <= Bounds(bar).Top + 0.5, $"{where}: panel listenin ya da çubuğun üstüne biniyor.");
                    var selected = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(rows[^1]);
                    Assert.True(Bounds(selected).Top < Bounds(list).Bottom - 40 && Bounds(selected).Bottom > Bounds(list).Top, $"{where}: seçili satır görünmüyor.");

                    // Her bölümün içeriği panelin içinde kalır, düğmeleri kırpılmaz
                    foreach (var row in rows)
                    {
                        queue.SelectedJob = row;
                        foreach (var tab in queue.DetailTabs)
                        {
                            queue.SelectedDetailTab = tab;
                            WpfHost.Pump();
                            var inside = Bounds(panel);
                            foreach (var control in FindAll<Control>(panel).Where(c => c.IsVisible && c is Button or TextBox or ListBox))
                            {
                                var box = Bounds(control);
                                Assert.True(box.Left >= inside.Left && box.Right <= inside.Right + 0.5, $"{where}, {row.FileName}, {tab.Label}: “{AutomationProperties.GetName(control)}” panelden taşıyor.");
                                Assert.True(control.ActualWidth >= control.DesiredSize.Width - control.Margin.Left - control.Margin.Right - 0.5, $"{where}, {row.FileName}, {tab.Label}: “{AutomationProperties.GetName(control)}” kırpıldı.");
                            }
                        }
                    }
                    queue.SelectedDetailTab = queue.DetailTabs[0];

                    toggle.Command.Execute(null);
                    WpfHost.Pump();
                    Assert.False(panel.IsVisible);
                    Assert.Equal(closedList, list.ActualHeight, 0.5);
                    queue.SelectedJob = null;
                }

                // Kenarından sürüklenince büyür; sonuna kadar çekilse de listeye üç satır kalır
                Resize(1440, 900);
                queue.DetailsOpen = true;
                queue.SelectedJob = rows[0];
                WpfHost.Pump();
                Assert.Equal(240, panel.ActualHeight, 1.0);
                Drag(-60);
                Assert.Equal(300, panel.ActualHeight, 1.0);
                Drag(-5000);
                Assert.Equal(200, list.ActualHeight, 1.5);
                var tallest = panel.ActualHeight;
                Drag(20);   // sınırın ötesine çekilen pay birikmedi: kenar hemen geri gelir
                Assert.Equal(tallest - 20, panel.ActualHeight, 1.0);
                Drag(5000);
                Assert.Equal(148, panel.ActualHeight, 1.0);
                edge.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(edge)!, 0, Key.Up) { RoutedEvent = Keyboard.KeyDownEvent });
                WpfHost.Pump();
                Assert.Equal(172, panel.ActualHeight, 1.0);

                // Pencere küçülünce panel daralır, büyüyünce kullanıcının verdiği yüksekliğe döner
                Drag(-148);
                Assert.Equal(320, panel.ActualHeight, 1.0);
                Resize(1280, 720);
                Assert.True(panel.ActualHeight < 320 && list.ActualHeight >= (queue.FFmpegMissing ? 100 : 199), $"Panel {panel.ActualHeight:0}, liste {list.ActualHeight:0} piksel.");
                Resize(1440, 900);
                Assert.Equal(320, panel.ActualHeight, 1.0);

                // Özet: ön ayar, kodlayıcı, çıktının yeri ve boyut; hepsi seçimle değişir
                IEnumerable<string> Texts() => FindAll<TextBlock>(panel).Where(t => t.IsVisible).Select(t => t.Text);
                foreach (var row in new[] { rows[0], rows[3] })
                {
                    queue.SelectedJob = row;
                    WpfHost.Pump();
                    foreach (var text in new[] { row.FileName, row.PresetName, row.EncoderText, row.OutputFileName, row.OutputFolder, row.SourceSizeText, row.EstimatedText, row.SizeDeltaText })
                        Assert.Contains(text, Texts());
                }

                // Çalışmış işte planlanan değil, gerçekten kullanılan kodlayıcı yazar (ekran kartından işlemciye geçilmiş olabilir)
                rows[3].Job.EncoderUsed = "h264_nvenc";
                rows[3].Refresh();
                WpfHost.Pump();
                Assert.Contains("NVENC · ekran kartı", Texts());

                // Günlük canlı akar ve sonu görünür; başka dosyaya geçince onun günlüğü gelir
                queue.SelectedJob = rows[1];
                queue.SelectedDetailTab = queue.DetailTabs.First(t => t.Key == "log");
                for (var i = 0; i < 200; i++) rows[1].Job.AppendLog("satır " + i);
                WpfHost.Pump();
                var log = FindAll<TextBox>(panel).Single(t => t.IsVisible);
                Assert.EndsWith("satır 199", log.Text.TrimEnd());
                Assert.True(log.VerticalOffset > 0 && log.VerticalOffset >= log.ExtentHeight - log.ViewportHeight - 8, "Günlüğün sonu görünmüyor.");
                queue.SelectedJob = rows[2];
                WpfHost.Pump();
                Assert.Equal(rows[2].LogText, FindAll<TextBox>(panel).Single(t => t.IsVisible).Text);
                queue.SelectedJob = rows[0];
                WpfHost.Pump();
                Assert.Contains(Texts(), t => t.StartsWith("Günlük henüz boş", StringComparison.Ordinal));

                // "Geniş aç" aynı bölümü dosyanın sayfasında gösterir
                queue.OpenDetailPageCommand.Execute(null);
                WpfHost.Pump();
                Assert.True(Assert.IsType<SettingsViewModel>(main.CurrentPage).ShowLog);
                main.GoBack();
                WpfHost.Pump();
                Assert.True(panel.IsVisible);

                // Birden çok dosya: sekmelerin yerine ön ayarların dökümü ve toplam boyut
                var other = services.Presets.Find("youtube-1080-h264")!;
                rows[2].Job.ApplyPreset(other);
                list.SelectedItems.Clear();
                foreach (var row in rows.Take(3)) list.SelectedItems.Add(row);
                WpfHost.Pump();
                Assert.False(Named<ListBox>("DetailTabList").IsVisible);
                foreach (var text in new[] { "3 dosya seçili", "2 dosya", "1 dosya", rows[0].PresetName, other.Name, queue.SelectionTotals.SourceSizeText, queue.SelectionTotals.EstimatedText })
                    Assert.Contains(text, Texts());

                // Seçim yok: ne yapılacağı yazar, panel yine kapatılabilir
                list.SelectedItems.Clear();
                WpfHost.Pump();
                Assert.Contains(Texts(), t => t.StartsWith("Ayrıntılarını görmek için", StringComparison.Ordinal));
                Assert.True(toggle.IsVisible);
            }
            finally { window.Close(); }
        });

        // Açık kaldığı ve verilen yükseklik bir sonraki açılışta hatırlanır
        host.Run(() =>
        {
            using var services = NewServices("ayrinti-paneli");
            Assert.True(services.Settings.QueueDetailsOpen);
            Assert.Equal(320, services.Settings.QueueDetailsHeight, 1.0);
            var main = new MainViewModel(services);
            Assert.True(main.Queue.DetailsOpen);
            Assert.Equal(320, main.Queue.DetailsHeight, 1.0);
        });
        AssertNoErrors("Ayrıntı paneli");
    }

    [Fact]
    public void File_page_keeps_the_settings_read_only_while_converting_and_shows_the_log()
    {
        host.Run(() =>
        {
            using var services = NewServices("dosya-sayfasi");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                // Dönüştürülmekte olan dosya: sayfa günlükle açılır, günlük sayfayı doldurur ve canlı akar
                main.Queue.SelectedJob = rows[1];
                main.Queue.OpenRowSettingsCommand.Execute(rows[1]);
                WpfHost.Pump();
                var view = Find<SettingsView>(window)!;
                var page = Assert.IsType<SettingsViewModel>(view.DataContext);
                Assert.True(page.ShowLog);
                var log = FindAll<TextBox>(view).Single(t => AutomationProperties.GetName(t) == "FFmpeg günlüğü");
                Assert.True(log.IsVisible);
                Assert.True(log.ActualHeight > view.ActualHeight * 0.6 && log.ActualWidth > view.ActualWidth * 0.9, $"Günlük {log.ActualWidth:0}×{log.ActualHeight:0} piksel.");
                for (var i = 0; i < 200; i++) rows[1].Job.AppendLog("satır " + i);
                WpfHost.Pump();
                Assert.EndsWith("satır 199", log.Text.TrimEnd());
                Assert.True(log.VerticalOffset > 0 && log.VerticalOffset >= log.ExtentHeight - log.ViewportHeight - 8, "Günlüğün sonu görünmüyor.");
                // Kullanıcı yukarı kaydırdıysa yeni satırlar onu yerinden oynatmaz
                log.ScrollToHome();
                WpfHost.Pump();
                rows[1].Job.AppendLog("bir satır daha");
                WpfHost.Pump();
                Assert.Equal(0, log.VerticalOffset, 1.0);

                // Ayarları okunur ama değiştirilemez; dosya bitince açılır
                var sections = (ItemsControl)view.FindName("SectionList");
                page.OpenTab("settings");
                WpfHost.Pump();
                Assert.False(log.IsVisible);
                Assert.True(sections.IsVisible);
                Assert.False(sections.IsEnabled);

                // En küçük pencerede bölüm menüsü kayar; kaydırma çubuğu Basit / Uzman düğmesinin üstüne binmez
                (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
                WpfHost.Pump();
                var modes = (FrameworkElement)view.FindName("ModeSwitch");
                DependencyObject menu = modes;
                while (menu is not ScrollViewer) menu = VisualTreeHelper.GetParent(menu);
                foreach (var scroll in FindAll<System.Windows.Controls.Primitives.ScrollBar>(menu).Where(b => b.IsVisible && b.Orientation == Orientation.Vertical))
                    Assert.True(modes.TransformToAncestor(view).Transform(new Point(modes.ActualWidth, 0)).X <= scroll.TransformToAncestor(view).Transform(new Point(0, 0)).X,
                        "Kaydırma çubuğu Basit / Uzman düğmesinin üstüne biniyor.");

                rows[1].Job.Status = JobStatus.Completed;
                WpfHost.Pump();
                Assert.True(sections.IsEnabled);

                // Arama kutusu ayar arar: başka sekmedeyken yazılınca sonuçlar görünür
                page.OpenTab("info");
                page.SearchText = "keyint";
                Assert.True(page.ShowSettings);
                main.GoBack();
                WpfHost.Pump();

                // Hiç çalışmamış dosya ayarlarla açılır; günlüğü boştur ve nedeni yazar
                main.Queue.SelectedJob = rows[0];
                main.Queue.OpenSettingsCommand.Execute(null);
                WpfHost.Pump();
                view = Find<SettingsView>(window)!;
                page = Assert.IsType<SettingsViewModel>(view.DataContext);
                Assert.True(page.ShowSettings);
                Assert.Equal("hazir.mp4", page.Title);
                Assert.True(((ItemsControl)view.FindName("SectionList")).IsEnabled);
                Assert.Contains(FindAll<TextBlock>(view), x => x.IsVisible && x.Text == rows[0].OutputFileName);
                page.OpenTab("log");
                WpfHost.Pump();
                Assert.Contains(FindAll<TextBlock>(view), x => x.IsVisible && x.Text.StartsWith("Günlük henüz boş", StringComparison.Ordinal));
                main.GoBack();
                WpfHost.Pump();

                // Hata şeridindeki düğme, başka satır seçiliyken de o satırın günlüğünü açar
                main.Queue.OpenLogCommand.Execute(rows[2]);
                page = Assert.IsType<SettingsViewModel>(main.CurrentPage);
                Assert.Same(rows[2], page.Job);
                Assert.True(page.ShowLog);
                main.GoBack();

                // Ön ayar düzenlenirken dosya yoktur: sekmeler görünmez
                main.NavigateByKey("presets");
                main.Presets.Selected = main.Presets.Presets.First();
                main.Presets.DuplicateCommand.Execute(null);
                main.Presets.EditCommand.Execute(null);
                WpfHost.Pump();
                view = Find<SettingsView>(window)!;
                page = Assert.IsType<SettingsViewModel>(view.DataContext);
                Assert.False(page.HasJob);
                Assert.DoesNotContain(FindAll<ListBox>(view), l => l.IsVisible && ReferenceEquals(l.ItemsSource, page.Tabs));
                Assert.True(((ItemsControl)view.FindName("SectionList")).IsEnabled);
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Dosyanın sayfası");
    }

    [Fact]
    public void Dragged_rows_land_before_or_after_the_row_under_the_pointer()
    {
        host.Run(() =>
        {
            using var services = NewServices("surukle");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                var view = Find<QueueView>(window)!;
                var list = FindAll<ListBox>(view).Single(l => l.ContextMenu is not null);
                ListBoxItem Container(JobViewModel row) => (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
                Point Inside(JobViewModel row, double fraction) =>
                    Container(row).TransformToAncestor(list).Transform(new Point(40, Container(row).ActualHeight * fraction));

                // İmleç satırın üst yarısındaysa önüne, alt yarısındaysa arkasına; son satırın altındaki boşluk "en sona"
                Assert.Equal((Container(rows[2]), false), view.DropTargetAt(Inside(rows[2], 0.25)));
                Assert.Equal((Container(rows[2]), true), view.DropTargetAt(Inside(rows[2], 0.75)));
                Assert.Equal((Container(rows[0]), false), view.DropTargetAt(Inside(rows[0], 0.1)));
                // Listenin alt kenarı değil, son satırın altı: pencere küçükse son satır liste kenarından taşar.
                var below = Inside(rows[4], 1);
                Assert.Equal((Container(rows[4]), true), view.DropTargetAt(new Point(below.X, below.Y + 6)));

                // Tek satır en başa
                Assert.True(main.Queue.MoveRows([rows[4]], rows[0], after: false));
                WpfHost.Pump();
                Assert.Equal(["okunamadi.mkv", "hazir.mp4", "suruyor.mp4", "sorunlu.mp4", "bitti.mp4"], main.Queue.Jobs.Select(j => j.FileName));
                Assert.Equal([0d, 1d, 2d, 3d, 4d], main.Queue.Jobs.Select(j => j.Job.QueuePosition));   // kuyruk motorunun okuduğu sıra
                Assert.Equal([rows[4]], list.SelectedItems.Cast<JobViewModel>());
                Assert.Same(rows[4], main.Queue.SelectedJob);

                // Aralarında başka satır olan iki satır birlikte, kendi sıralarını koruyarak
                Assert.True(main.Queue.MoveRows([rows[2], rows[0]], rows[3], after: true));
                WpfHost.Pump();
                Assert.Equal(["okunamadi.mkv", "suruyor.mp4", "bitti.mp4", "hazir.mp4", "sorunlu.mp4"], main.Queue.Jobs.Select(j => j.FileName));
                Assert.Equal([rows[0], rows[2]], list.SelectedItems.Cast<JobViewModel>().OrderBy(j => main.Queue.Jobs.IndexOf(j)));

                // Zaten durduğu yere bırakmak hiçbir şeyi değiştirmez (kuyruk boşuna kaydedilmez)
                Assert.False(main.Queue.MoveRows([rows[1]], rows[1], after: false));
                Assert.False(main.Queue.MoveRows([rows[3]], rows[1], after: true));
                Assert.False(main.Queue.MoveRows([rows[0], rows[2]], rows[2], after: false));

                // Süzgeç açıkken yer, görünen listeye göre değil asıl kuyruğa göre hesaplanır
                main.Queue.SelectedFilter = main.Queue.Filters.First(f => f.Key == "err");
                WpfHost.Pump();
                Assert.True(main.Queue.MoveRows([rows[2]], rows[4], after: false));
                WpfHost.Pump();
                Assert.Equal(["sorunlu.mp4", "okunamadi.mkv", "suruyor.mp4", "bitti.mp4", "hazir.mp4"], main.Queue.Jobs.Select(j => j.FileName));
                Assert.Equal([rows[2]], list.SelectedItems.Cast<JobViewModel>());
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Sürükleme");
    }

    [Fact]
    public void One_click_fix_applies_to_the_row_whose_button_was_pressed()
    {
        host.Run(() =>
        {
            using var services = NewServices("duzelt");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var failed = rows[2];
            failed.Job.Settings.Video.Backend = EncoderBackend.Nvenc;

            // Başka bir satır seçiliyken sorunlu satırın düğmesine basılır
            main.Queue.SelectedJob = rows[0];
            main.Queue.ApplyFixCommand.Execute(failed);

            Assert.Equal(EncoderBackend.Cpu, failed.Job.Settings.Video.Backend);
            Assert.Equal(JobStatus.Ready, failed.Job.Status);
            Assert.Null(failed.Job.Error);
            Assert.True(failed.Job.IsCustomized);
            Assert.Equal(JobStatus.Ready, rows[0].Job.Status);
        });
        AssertNoErrors("Düzeltme");
    }

    [Fact]
    public void Media_details_list_every_track_of_the_selected_file()
    {
        host.Run(() =>
        {
            using var services = NewServices("ayrintilar");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                ItemsControl? Details() => FindAll<ItemsControl>(window).SingleOrDefault(i => AutomationProperties.GetName(i) == "Medya ayrıntıları listesi" && i.IsVisible);
                void Open(JobViewModel row)
                {
                    if (main.CurrentPage is SettingsViewModel) main.GoBack();
                    main.Queue.SelectedJob = row;
                    main.Queue.OpenInfoCommand.Execute(null);
                    WpfHost.Pump();
                }

                Assert.Null(Details());   // kuyruk sayfasında yer kaplamaz
                Open(rows[0]);
                var list = Assert.IsType<ItemsControl>(Details());
                Assert.Equal(["Dosya", "Video", "Ses", "Altyazı"], list.Items.Cast<MediaDetailRow>().Select(r => r.Label));
                // Satırlar gerçekten çizildi: etiket solda, ayrıntı sağda
                var texts = FindAll<TextBlock>(list).Select(t => t.Text).ToList();
                Assert.Contains("H.264 · 1920×1080 · 30 fps · 8-bit · SDR · yuv420p", texts);
                Assert.Contains("AAC · stereo · 48 kHz · 128 kbps · dili belirtilmemiş", texts);
                Assert.Contains("SRT · metin · Türkçe (tr)", texts);
                Assert.StartsWith("hazir.mp4" + Environment.NewLine + "Dosya: MP4 · 22:15 · 1,60 GB" + Environment.NewLine + "Video: H.264", rows[0].DetailsText);
                Assert.True(Assert.IsType<SettingsViewModel>(main.CurrentPage).CopyDetailsCommand.CanExecute(null));
                // Dosyanın ve çıktının tam yolu da yazar
                Assert.Contains(FindAll<TextBlock>(window), x => x.IsVisible && x.Text == rows[0].SourcePath);
                Assert.Contains(FindAll<TextBlock>(window), x => x.IsVisible && x.Text == rows[0].OutputLocation);

                // İlerleme ve durum değişiklikleri listeyi baştan kurdurmaz
                Open(rows[3]);
                Assert.Same(rows[3].Details, Assert.IsType<ItemsControl>(Details()).ItemsSource);
                var before = rows[3].Details;
                rows[3].Job.Progress = 0.5;
                rows[3].Refresh();
                Assert.Same(before, rows[3].Details);

                // Analiz edilemeyen dosyada gösterilecek ayrıntı yoktur
                Open(rows[4]);
                Assert.Null(Details());
                Assert.Contains(FindAll<TextBlock>(window), x => x.IsVisible && x.Text == "Bu dosyanın ayrıntıları okunamadı ya da henüz okunmadı.");
                Assert.Empty(rows[4].Details);

                // Analiz sonradan biterse ayrıntılar açık sayfaya gelir
                rows[4].Job.Media = FFprobeParser.Parse(rows[4].Job.SourcePath, VideoJson);
                WpfHost.Pump();
                Assert.Equal(4, Assert.IsType<ItemsControl>(Details()).Items.Count);
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Medya ayrıntıları");
    }

    [Fact]
    public void Settings_page_shows_only_the_rows_that_apply_to_the_chosen_file_type()
    {
        host.Run(() =>
        {
            using var services = NewServices("ayarlar");
            services.Settings.ExpertMode = true; // her satır ve her şablon (dosya seçici dahil) kurulsun
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                main.Queue.SelectedJob = rows[0];
                main.Queue.OpenSettingsCommand.Execute(null);
                WpfHost.Pump();
                var page = Assert.IsType<SettingsViewModel>(Find<SettingsView>(window)!.DataContext);

                SettingItemViewModel? Row(string label) => page.Sections.SelectMany(s => s.Visible).FirstOrDefault(i => i.Label == label);
                void Pick(string label, object value)
                {
                    var row = Row(label) ?? throw new InvalidOperationException($"“{label}” satırı görünmüyor.");
                    row.SelectedOption = row.Options.First(o => Equals(o.Value, value));
                    WpfHost.Pump();
                }

                // Kaynaktaki parçalar özet kartında yazar: "Dile göre" seçiminde ne yazılacağını gösterir.
                Assert.Contains("Altyazı: Türkçe (tr)", page.TracksText);

                // Filigran: dosya seçilmeden yalnızca dosya satırı, seçilince konum ve boyut satırları
                Assert.NotNull(Row("Logo dosyası"));
                Assert.Null(Row("Konum"));
                Row("Logo dosyası")!.TextValue = "C:\\Logolar\\kanal.png";
                WpfHost.Pump();
                Assert.NotNull(Row("Konum"));
                Assert.NotNull(Row("Görünürlük"));
                Assert.Contains("movie=", page.CommandPreview);
                Row("Boyut")!.SliderValue = 25;
                WpfHost.Pump();
                Row("Logo dosyası")!.ClearCommand.Execute(null);
                WpfHost.Pump();
                Assert.Null(Row("Konum"));
                Assert.DoesNotContain("movie=", page.CommandPreview);

                // Dile göre ses seçimi
                Assert.Null(Row("Ses dilleri"));
                Pick("Ses parçaları", AudioTrackSelection.ByLanguage);
                Row("Ses dilleri")!.TextValue = "tr";
                WpfHost.Pump();
                Assert.Contains(page.Warnings, w => w.Contains("“tr” dilinde ses yok")); // örnek dosyanın sesi dilsiz

                // Hız, kırpma, ses düzeyi
                Pick("Hız", 2.0);
                Pick("Orana göre kırp", "9:16");
                Pick("Ses düzeyi", 6.0);
                Row("Soldan kırp")!.NumberText = "40";
                WpfHost.Pump();
                Assert.Contains("setpts=PTS/2", page.CommandPreview);
                Assert.Contains("volume=6dB", page.CommandPreview);
                Assert.Contains("crop=", page.CommandPreview);

                // Hedef kalite: VMAF satırı gelir; kalite seviyesi ve iki geçiş satırları gider, komut tek geçişte kalır
                Assert.Null(Row("Hedef VMAF"));
                Pick("Kalite kontrolü", RateControl.TargetQuality);
                Assert.NotNull(Row("Hedef VMAF"));
                Assert.Null(Row("Kalite seviyesi"));
                Assert.Null(Row("İki geçişli kodlama"));
                Row("Hedef VMAF")!.SliderValue = 95;
                WpfHost.Pump();
                Assert.Equal(95, Row("Hedef VMAF")!.SliderValue);
                Assert.Contains(page.Warnings, w => w.Contains("ölçülerek bulunur") || w.Contains("libvmaf"));
                Assert.DoesNotContain("-pass", page.CommandPreview);
                Assert.DoesNotContain("-b:v 6000k", page.CommandPreview);
                Pick("Kalite kontrolü", RateControl.ConstantQuality);
                Assert.NotNull(Row("Kalite seviyesi"));
                Assert.Null(Row("Hedef VMAF"));

                // DNxHR profili yalnızca DNxHR seçiliyken
                Assert.Null(Row("DNxHR profili"));
                Pick("Codec", VideoCodec.DnxHr);
                Assert.NotNull(Row("DNxHR profili"));
                Assert.Null(Row("Kalite seviyesi"));
                Assert.Contains("dnxhr_hq", page.CommandPreview);

                // GIF: ses ve codec satırları kaybolur, GIF'e özgü olanlar gelir
                Pick("Dosya türü", Container.Gif);
                Assert.NotNull(Row("GIF kalitesi"));
                Assert.NotNull(Row("GIF döngüsü"));
                Assert.Null(Row("Codec"));
                Assert.Null(Row("Ses parçaları"));
                Assert.Null(Row("DNxHR profili"));
                Assert.NotNull(Row("Çözünürlük"));
                Assert.Contains("palettegen", page.CommandPreview);
                Assert.Contains(page.Warnings, w => w.Contains("kare hızı 15"));

                // Arama uzman satırlarını da bulur
                page.SearchText = "filigran";
                WpfHost.Pump();
                Assert.NotNull(Row("Logo dosyası"));
                Assert.Null(Row("Çözünürlük"));
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Ayarlar");
    }

    [Fact]
    public void Merging_rows_makes_one_job_and_splitting_brings_them_back()
    {
        host.Run(() =>
        {
            using var services = NewServices("birlestir");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                var list = FindAll<ListBox>(Find<QueueView>(window)!).Single(l => l.ContextMenu is not null);
                void Pick(params JobViewModel[] picked)
                {
                    list.SelectedItems.Clear();
                    foreach (var row in picked) list.SelectedItems.Add(row);
                    WpfHost.Pump();
                }

                // Tek satır seçiliyken düğme görünmez; komut neden çalışmadığını söyler
                Pick(rows[0]);
                Assert.False(main.Queue.CanMerge);
                main.Queue.MergeSelectedCommand.Execute(null);
                Assert.Contains("en az iki dosya", main.BannerText);

                // Dönüştürülmekte olan satır birleştirilemez
                Pick(rows[0], rows[1]);
                Assert.True(main.Queue.CanMerge);
                Assert.Equal("2 dosyayı tek dosyada birleştir", main.Queue.MergeLabel);
                main.Queue.MergeSelectedCommand.Execute(null);
                Assert.Equal(5, main.Queue.Jobs.Count);
                Assert.Contains("Önce durdurun", main.BannerText);

                // Okunamayan dosya da birleştirilemez
                Pick(rows[0], rows[4]);
                main.Queue.MergeSelectedCommand.Execute(null);
                Assert.Equal(5, main.Queue.Jobs.Count);

                // "hazir" ile "bitti": seçim sırası ters olsa da listedeki sırayla eklenirler, ayarlar ilk satırdan gelir
                rows[0].Job.Settings.Picture.MaxHeight = 720;
                Pick(rows[3], rows[0]);
                main.Queue.MergeSelectedCommand.Execute(null);
                Assert.Contains("tek işte birleştirildi", main.BannerText);
                WpfHost.Pump();

                Assert.Equal(4, main.Queue.Jobs.Count);
                var merged = main.Queue.Jobs[0];
                Assert.Equal("hazir.mp4 + 1 dosya", merged.FileName);
                Assert.True(merged.IsMerged);
                Assert.Equal(JobStatus.Ready, merged.Job.Status);
                Assert.Equal(720, merged.Job.Settings.Picture.MaxHeight);
                Assert.Equal(2670, merged.Job.Media!.Duration.TotalSeconds, 1);
                Assert.Contains("2 parça", merged.DurationText);
                Assert.Contains("1. hazir.mp4", merged.PartsText);
                Assert.Contains("2. bitti.mp4", merged.PartsText);
                Assert.Contains("aynı biçimde", merged.MergeNote);
                var command = merged.CommandText.Replace("\n  ", " ");
                Assert.Contains("-f concat -safe 0", command);
                Assert.Contains("hazir_birlesik.mp4", command);

                // Seçim yeni satıra geçer
                Assert.Same(merged, main.Queue.SelectedJob);
                Assert.True(main.Queue.IsMergedSelected);
                Assert.False(main.Queue.CanMerge);
                Assert.Equal([merged], list.SelectedItems.Cast<JobViewModel>());

                // Tüm ayarlar ekranı parçaları ve birleştirme biçimini yazar
                main.Queue.OpenSettingsCommand.Execute(null);
                WpfHost.Pump();
                var page = Assert.IsType<SettingsViewModel>(Find<SettingsView>(window)!.DataContext);
                Assert.Contains("Birleştirme: 2 dosya, aynı biçimde", page.TracksText);
                Assert.Contains("2. bitti.mp4", page.TracksText);
                main.GoBack();
                WpfHost.Pump();

                // Dışa aktarma önizlemesi birleşik adı gösterir
                main.SelectedNav = main.NavItems.First(n => n.Key == "export");
                WpfHost.Pump();
                Assert.Contains("hazir_birlesik", main.Export.Preview[0].Output);
                main.SelectedNav = main.NavItems.First(n => n.Key == "queue");
                WpfHost.Pump();

                // Ayır: dosyalar eski yerlerine, işin ayarlarıyla ayrı satırlar olarak döner
                main.Queue.SplitSelectedCommand.Execute(null);
                WpfHost.Pump();
                Assert.Equal(["hazir.mp4", "bitti.mp4", "suruyor.mp4", "sorunlu.mp4", "okunamadi.mkv"], main.Queue.Jobs.Select(j => j.FileName));
                Assert.All(main.Queue.Jobs.Take(2), j => Assert.Equal(JobStatus.Ready, j.Job.Status));
                Assert.All(main.Queue.Jobs.Take(2), j => Assert.Equal(720, j.Job.Settings.Picture.MaxHeight));
                Assert.False(main.Queue.IsMergedSelected);
                Assert.Equal(2, list.SelectedItems.Count);

                // Birleştirilmemiş satırda "Ayır" bir şey bozmaz
                main.Queue.SplitSelectedCommand.Execute(null);
                Assert.Equal(5, main.Queue.Jobs.Count);
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Birleştirme");
    }

    [Fact]
    public void Preview_opens_from_the_queue_and_says_why_when_there_is_no_picture()
    {
        host.Run(() =>
        {
            using var services = NewServices("onizleme-yok");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var window = Show(main);
            try
            {
                // Analiz edilemeyen dosya: sayfa açılmaz, nedeni bantta yazar
                main.Queue.SelectedJob = rows[4];
                main.Queue.OpenPreviewCommand.Execute(null);
                WpfHost.Pump();
                Assert.Same(main.Queue, main.CurrentPage);
                Assert.Contains("analiz edilmiş olması gerekir", main.BannerText);

                main.Queue.SelectedJob = rows[0];
                main.Queue.OpenPreviewCommand.Execute(null);
                var page = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                WpfHost.Pump();
                var view = Find<PreviewView>(window);
                Assert.NotNull(view);
                Assert.Same(page, view.DataContext);
                Assert.True(main.CanGoBack);
                Assert.Equal("hazir.mp4 önizlemesi", page.Title);
                Assert.StartsWith("Ön ayar: ", page.Subtitle);

                // 22:15'lik dosyada kaydırıcı baştan sona gider, ortada başlar
                Assert.Equal((0, 1335, 667.5), (page.Minimum, page.Maximum, page.Position));
                Assert.Equal("11:07 / 22:15", page.PositionText);
                Assert.True(page.CanSeek);
                var slider = Find<Slider>(view)!;
                Assert.Equal((0, 1335, 667.5), (slider.Minimum, slider.Maximum, slider.Value));

                // Kaynak dosya diskte yok (FFmpeg de olmayabilir): kare gelmez, neden ekranın ortasında yazar
                PumpUntil(() => !page.IsBusy, 60, "Olmayan dosyanın önizlemesi");
                Assert.False(page.HasFrames);
                Assert.True(page.HasStatus);
                Assert.Equal(Visibility.Collapsed, ((ScrollViewer)view.FindName("Scroller")).Visibility);
                Assert.Contains(FindAll<TextBlock>(view), text => text.Text == page.Status && text.IsVisible);

                // Düğmeler: gerçek boyut ve yenile kare yokken de bir şey bozmaz
                var toggle = (CheckBox)view.FindName("ActualSize");
                toggle.IsChecked = true;
                WpfHost.Pump();
                toggle.IsChecked = false;
                view.Split = 0.3;
                WpfHost.Pump();
                Assert.True(page.RenderCommand.CanExecute(null));

                page.BackCommand.Execute(null);
                WpfHost.Pump();
                Assert.Same(main.Queue, main.CurrentPage);
                Assert.False(main.CanGoBack);
                Assert.NotNull(Find<QueueView>(window));

                // Kesim yapılmışsa kaydırıcı yalnızca dönüştürülecek aralığı gezer
                rows[3].Job.Settings.TrimStart = 100;
                rows[3].Job.Settings.TrimEnd = 400;
                main.Queue.SelectedJob = rows[3];
                main.Queue.OpenPreviewCommand.Execute(null);
                var trimmed = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                Assert.NotSame(page, trimmed);
                Assert.Equal((100, 400, 250), (trimmed.Minimum, trimmed.Maximum, trimmed.Position));
                Assert.Equal("4:10 / 6:40", trimmed.PositionText);
                PumpUntil(() => !trimmed.IsBusy, 60, "Kesilmiş dosyanın önizlemesi");

                // Menüden başka sayfaya geçince de önizleme kapanır, geri düğmesi kalmaz
                main.SelectedNav = main.NavItems.First(n => n.Key == "history");
                WpfHost.Pump();
                Assert.Same(main.History, main.CurrentPage);
                Assert.False(main.CanGoBack);
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Önizleme (kare yok)");
    }

    [FactIfFFmpeg]
    public void Preview_shows_the_source_frame_beside_the_encoded_one()
    {
        host.Run(() =>
        {
            using var services = NewServices("onizleme");
            var ffmpeg = services.Locator.FFmpeg!;
            var folder = Path.Combine(host.DataFolder, "önizleme klipleri");
            Directory.CreateDirectory(folder);
            var clip = Path.Combine(folder, "örnek klip.mp4");
            var made = Task.Run(() => ProcessRunner.CaptureAsync(ffmpeg,
                ["-hide_banner", "-y", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=6", "-f", "lavfi", "-i", "sine=f=440:d=6:sample_rate=48000",
                 "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", clip],
                CancellationToken.None, TimeSpan.FromMinutes(2))).GetAwaiter().GetResult();
            Assert.True(made.ExitCode == 0 && File.Exists(clip), "Test klibi üretilemedi:\n" + made.Stderr);

            var main = new MainViewModel(services);
            var window = Show(main);
            try
            {
                // Dosya gerçek yoldan eklenir: tarama, ffprobe analizi, küçük resim
                var adding = main.Queue.AddPathsAsync([clip], services.Presets.Find("youtube-1080-h264"));
                PumpUntil(() => adding.IsCompleted, 90, "Dosya analizi");
                var row = Assert.Single(adding.GetAwaiter().GetResult());
                Assert.True(row.Job.Media is not null, "Dosya analiz edilemedi: " + row.Job.Error);
                main.Queue.SelectedJob = row;

                main.Queue.OpenPreviewCommand.Execute(null);
                var page = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                Assert.True(page.IsBusy);                     // ilk önizleme kendiliğinden başlar
                Assert.Equal("Örnek kodlanıyor…", page.Status);
                Assert.Equal(3, page.Position, 1);            // 6 sn'lik klibin ortası
                WpfHost.Pump();
                var view = Find<PreviewView>(window)!;
                var scroller = (ScrollViewer)view.FindName("Scroller");
                Assert.Equal(Visibility.Collapsed, scroller.Visibility);      // kare gelene kadar yalnızca "kodlanıyor" yazısı

                PumpUntil(() => !page.IsBusy, 180, "İlk önizleme");
                Assert.True(page.HasFrames, "Önizleme oluşmadı: " + page.Status);
                Assert.Equal("", page.Status);
                var before = Assert.IsAssignableFrom<BitmapSource>(page.Before);
                var after = Assert.IsAssignableFrom<BitmapSource>(page.After);
                Assert.Equal((640, 360), (after.PixelWidth, after.PixelHeight));
                Assert.Equal((640, 360), (before.PixelWidth, before.PixelHeight));
                Assert.StartsWith("640×360 · bu sahnede görüntü ≈ ", page.Info);
                Assert.EndsWith(" kbps · x264 · işlemci · CRF 20", page.Info);

                // Ekranda: iki resim üst üste, aynı boyutta; çıktı yalnızca çizginin sağında görünür
                var stage = (Grid)view.FindName("Stage");
                var beforeImage = (Image)view.FindName("BeforeImage");
                var afterImage = (Image)view.FindName("AfterImage");
                var divider = (FrameworkElement)view.FindName("Divider");
                Assert.Equal(Visibility.Visible, scroller.Visibility);
                Assert.Same(before, beforeImage.Source);
                Assert.Same(after, afterImage.Source);
                Assert.True(stage.ActualWidth > 100 && stage.ActualHeight > 50, $"Karşılaştırma alanı boş: {stage.ActualWidth}×{stage.ActualHeight}");
                Assert.InRange(stage.ActualWidth / stage.ActualHeight, 640.0 / 360 - 0.02, 640.0 / 360 + 0.02);     // sığdırırken oran korunur
                // İki resim de alanı doldurur (yuvarlama payı: bir piksel), yani çizginin iki yanı aynı ölçektedir
                foreach (var image in new[] { beforeImage, afterImage })
                {
                    Assert.InRange(image.ActualWidth, stage.ActualWidth - 1.5, stage.ActualWidth + 0.01);
                    Assert.InRange(image.ActualHeight, stage.ActualHeight - 1.5, stage.ActualHeight + 0.01);
                }
                Assert.Null(beforeImage.Clip);

                Rect Shown() => Assert.IsType<RectangleGeometry>(afterImage.Clip).Rect;
                Assert.Equal(0.5, view.Split);
                Assert.Equal(Math.Round(stage.ActualWidth / 2), Shown().X);
                Assert.Equal(stage.ActualWidth, Shown().Right, 3);
                Assert.Equal(stage.ActualHeight, Shown().Height, 3);
                view.Split = 0.25;
                Assert.Equal(Math.Round(stage.ActualWidth * 0.25), Shown().X);
                Assert.Equal(Shown().X - divider.Width / 2, divider.Margin.Left);
                view.Split = 7;                                   // sınırın dışına sürüklenirse kenarda kalır
                Assert.Equal(1, view.Split);
                Assert.Equal(0, Shown().Width);
                view.Split = -3;
                Assert.Equal(0, Shown().X);
                Assert.Equal(stage.ActualWidth, Shown().Width, 3);
                view.Split = 0.5;

                // Gerçek boyut: bir resim pikseli bir ekran pikseli (ekran ölçeği ne olursa olsun), çizgi yerinde kalır
                var toggle = (CheckBox)view.FindName("ActualSize");
                var dpi = VisualTreeHelper.GetDpi(view);
                toggle.IsChecked = true;
                WpfHost.Pump();
                Assert.InRange(afterImage.ActualWidth * dpi.DpiScaleX, 639, 641);
                Assert.InRange(afterImage.ActualHeight * dpi.DpiScaleY, 359, 361);
                Assert.InRange(beforeImage.ActualWidth * dpi.DpiScaleX, 639, 641);
                Assert.Equal(ScrollBarVisibility.Auto, scroller.HorizontalScrollBarVisibility);
                Assert.Equal(ScrollBarVisibility.Auto, scroller.VerticalScrollBarVisibility);
                Assert.Equal(Math.Round(stage.ActualWidth / 2), Shown().X);
                toggle.IsChecked = false;
                WpfHost.Pump();
                Assert.True(double.IsNaN(afterImage.Width) && afterImage.Stretch == Stretch.Uniform);
                Assert.Equal(ScrollBarVisibility.Disabled, scroller.HorizontalScrollBarVisibility);
                Assert.InRange(stage.ActualWidth / stage.ActualHeight, 640.0 / 360 - 0.02, 640.0 / 360 + 0.02);

                // Kaydırıcı başka bir ana çekilince, el durduktan sonra o an için yeni kareler gelir
                var slider = Find<Slider>(view)!;
                Assert.Equal(page.Position, slider.Value);
                Assert.InRange(slider.Maximum, 5.9, 6.2);
                slider.Value = 1.5;
                Assert.Equal(1.5, page.Position);
                Assert.StartsWith("0:01 / 0:0", page.PositionText);
                Assert.False(page.IsBusy);                        // hemen değil: sürüklerken her adımda kodlama başlamaz
                PumpUntil(() => !ReferenceEquals(page.Before, before) && !page.IsBusy, 180, "İkinci önizleme");
                Assert.True(page.HasFrames, "İkinci önizleme oluşmadı: " + page.Status);
                var second = Assert.IsAssignableFrom<BitmapSource>(page.Before);
                Assert.Same(second, beforeImage.Source);

                // İki yarı aynı anı gösterir: kaynak karesi kodlanmış kareye, 1,5 sn önceki kaynak karesinden çok daha yakındır
                var same = Difference(before, after);
                var other = Difference(before, second);
                Assert.True(same < other / 2, $"Kaynak ile çıktı aynı kare değil gibi: fark {same:0.00}, başka anla fark {other:0.00}.");
                Assert.True(Difference(second, (BitmapSource)page.After!) < other / 2, "İkinci önizlemede kaynak ile çıktı aynı kare değil.");

                // Süren kodlama sayfadan çıkınca bırakılır; sonradan biten iş ekrana bir şey yazmaz
                var running = page.RenderAsync();
                Assert.True(page.IsBusy);
                page.BackCommand.Execute(null);
                Assert.False(page.IsBusy);
                Assert.Same(main.Queue, main.CurrentPage);
                PumpUntil(() => running.IsCompleted, 60, "Önizlemenin bırakılması");
                Assert.Same(second, page.Before);
                Assert.False(page.IsBusy);
                Assert.NotNull(Find<QueueView>(window));
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Önizleme");
    }

    [FactIfFFmpeg]
    public void Old_and_new_video_play_in_sync_before_and_after_the_conversion()
    {
        host.Run(() =>
        {
            using var services = NewServices("karsilastirma");
            services.Settings.Batch.Notify = false;
            var detecting = services.DetectEncodersAsync();
            PumpUntil(() => detecting.IsCompleted, 90, "Kodlayıcı denetimi");
            var clip = MakeClip(services, "karşılaştırma klibi.mp4", "testsrc2=s=640x360:r=30:d=6");
            var main = new MainViewModel(services);
            var window = Show(main);
            try
            {
                var adding = main.Queue.AddPathsAsync([clip], services.Presets.Find("youtube-1080-h264"));
                PumpUntil(() => adding.IsCompleted, 90, "Dosya analizi");
                var row = Assert.Single(adding.GetAwaiter().GetResult());
                main.Queue.SelectedJob = row;

                // 1. Henüz dönüştürülmemiş dosya: bölüm şimdi kodlanır ve döngüde oynar
                main.Queue.OpenCompareCommand.Execute(null);
                var page = Assert.IsType<CompareViewModel>(main.CurrentPage);
                Assert.True(main.CanGoBack);
                Assert.True(page.IsBusy);
                Assert.False(page.CanFollow);
                PumpUntil(() => page.HasFrames || (!page.IsBusy && page.HasStatus), 180, "İlk karşılaştırma");
                Assert.True(page.HasFrames, "Karşılaştırma açılmadı: " + page.Status);
                Assert.Equal("Yeni (şimdi kodlandı)", page.AfterLabel);
                Assert.Equal((640, 360), (page.Before!.PixelWidth, page.After!.PixelHeight));
                Assert.True(page.IsPlaying);
                var first = new WriteableBitmap(page.Before);
                PumpUntil(() => page.Position > 1, 60, "Oynatma");
                Assert.True(Difference(page.Before, page.After) < Difference(first, page.Before) / 2, "Eski ile yeni aynı kare değil gibi.");

                // Kare kare: durur, bir kare ilerler, iki taraf yine aynı karededir
                page.PlayPauseCommand.Execute(null);
                PumpUntil(() => !page.IsPlaying, 30, "Duraklatma");
                var stopped = page.Position;
                page.StepForwardCommand.Execute(null);
                Assert.Equal(stopped + 1 / 30.0, page.Position, 6);

                // Görünüm: yan yana iki resim ya da bölme çizgisi
                var view = Find<CompareView>(window)!;
                var side = (FrameworkElement)view.FindName("SideBySide");
                var stage = (FrameworkElement)view.FindName("Stage");
                Assert.Equal((Visibility.Visible, Visibility.Collapsed), (side.Visibility, stage.Visibility));
                page.LayoutIndex = 1;
                WpfHost.Pump();
                Assert.Equal((Visibility.Collapsed, Visibility.Visible), (side.Visibility, stage.Visibility));
                view.Split = 0.25;
                Assert.Equal(Math.Round(stage.ActualWidth * 0.25), ((RectangleGeometry)((Image)view.FindName("AfterImage")).Clip).Rect.X);

                page.BackCommand.Execute(null);
                WpfHost.Pump();
                Assert.Same(main.Queue, main.CurrentPage);
                Assert.False(page.IsPlaying);
                PumpUntil(() => Directory.GetDirectories(AppPaths.Temp, "ffbatch_karsilastir_*").Length == 0, 30, "Geçici bölümlerin silinmesi");

                // 2. Dönüştürülmüş dosya: yeni taraf çıktının kendisidir
                var run = main.Queue.StartJobsAsync([row], quiet: true);
                PumpUntil(() => run.IsCompleted, 180, "Dönüştürme");
                Assert.True(row.IsCompleted, row.Job.Error);
                main.Queue.OpenCompareCommand.Execute(row);
                page = Assert.IsType<CompareViewModel>(main.CurrentPage);
                PumpUntil(() => page.HasFrames || (!page.IsBusy && page.HasStatus), 120, "Çıktının karşılaştırılması");
                Assert.True(page.HasFrames, "Karşılaştırma açılmadı: " + page.Status);
                Assert.Equal("Yeni (çıktı)", page.AfterLabel);
                Assert.StartsWith("Eski: ", page.Info);
                PumpUntil(() => !page.IsPlaying, 60, "Videonun sonu");
                Assert.InRange(page.Position, 5.5, 6.1);
                Assert.Equal("", page.Status);

                // Puan: ölçüldükçe çubuklar eklenir, en kötüsü işaretlidir; tıklayınca o ana gidilir
                if (services.Encoders.CanMeasureVmaf)
                {
                    page.ScoreCommand.Execute(null);
                    Assert.True(page.IsScoring);
                    PumpUntil(() => !page.IsScoring, 180, "VMAF ölçümü");
                    Assert.Equal(3, page.Bars.Count);
                    Assert.Single(page.Bars, b => b.IsWorst);
                    Assert.StartsWith("Ortalama VMAF ", page.ScoreText);
                    page.GoToCommand.Execute(page.Bars[1]);
                    Assert.Equal(page.Bars[1].At, page.Position);
                    WpfHost.Pump();
                }
                main.SelectedNav = main.NavItems.First(n => n.Key == "history");
                WpfHost.Pump();
                Assert.False(main.CanGoBack);
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Karşılaştırma");
    }

    [FactIfFFmpeg]
    public void Comparison_never_holds_a_source_that_the_running_job_will_move()
    {
        host.Run(() =>
        {
            using var services = NewServices("karsilastirma-tasima");
            var clip = MakeClip(services, "taşınacak klip.mp4", "testsrc2=s=320x180:r=30:d=6");
            var main = new MainViewModel(services);
            var window = Show(main);
            try
            {
                var adding = main.Queue.AddPathsAsync([clip], services.Presets.Find("youtube-1080-h264"));
                PumpUntil(() => adding.IsCompleted, 90, "Dosya analizi");
                var row = Assert.Single(adding.GetAwaiter().GetResult());
                main.Queue.OpenCompareCommand.Execute(row);
                var page = Assert.IsType<CompareViewModel>(main.CurrentPage);
                PumpUntil(() => page.IsPlaying && page.HasFrames, 120, "Karşılaştırma");

                // Sayfa açıkken kuyruk başladı ve kaynak iş bitince arşive taşınacak: oynatma bırakılır
                services.Settings.Batch.Source = SourceAction.MoveToArchive;
                row.Job.Status = JobStatus.Running;
                PumpUntil(() => !page.IsPlaying, 30, "Kaynağın bırakılması");
                Assert.Contains("iş bitince açılır", page.Status);
                PumpUntil(() =>
                {
                    try { using var _ = File.Open(clip, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
                    catch (IOException) { return false; }
                }, 15, "Kaynağın serbest kalması");

                // Kaynak yerinde kalacaksa dönüştürme sürerken de bakılabilir; bölüm kodlamanın geldiği yerden alınır
                services.Settings.Batch.Source = SourceAction.Keep;
                row.Job.Progress = 0.5;
                Assert.True(page.CanFollow);
                page.Following = true;
                PumpUntil(() => page.IsPlaying, 120, "Kodlamayı izleme");
                Assert.True(page.Following);
                page.BackCommand.Execute(null);
                row.Job.Status = JobStatus.Ready;
                WpfHost.Pump();
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Karşılaştırma (taşınacak kaynak)");
    }

    private string MakeClip(AppServices services, string name, string picture)
    {
        var folder = Path.Combine(host.DataFolder, "karşılaştırma klipleri");
        Directory.CreateDirectory(folder);
        var clip = Path.Combine(folder, name);
        var made = Task.Run(() => ProcessRunner.CaptureAsync(services.Locator.FFmpeg!,
            ["-hide_banner", "-y", "-f", "lavfi", "-i", picture, "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", clip],
            CancellationToken.None, TimeSpan.FromMinutes(2))).GetAwaiter().GetResult();
        Assert.True(made.ExitCode == 0 && File.Exists(clip), "Test klibi üretilemedi:\n" + made.Stderr);
        return clip;
    }

    [Fact]
    public void Tray_menu_and_tooltip_follow_the_queue()
    {
        host.Run(() =>
        {
            using var services = NewServices("tepsi");
            var main = new MainViewModel(services);
            var shown = 0;
            var exits = 0;
            IReadOnlyList<TrayMenuItem> Menu() => main.TrayMenu(() => shown++, () => exits++);

            // Varsayılan: simge açık, pencereyi gizleyen iki seçenek kapalı
            Assert.True(main.TrayEnabled);
            Assert.False(main.MinimizeToTray);
            Assert.False(main.CloseToTray);

            // Boş kuyruk: başlatılacak bir şey yok
            Assert.Equal(["Pencereyi göster", "", "Kuyruğu başlat", "", "Çıkış"], Menu().Select(m => m.Text));
            Assert.False(Menu()[2].Enabled);
            Assert.True(Menu()[0].Default);
            Assert.True(Menu()[1].IsSeparator);

            // Dosyalar gelince: hazır olan ve yeniden denenebilecek sorunlu dosya sayılır (analiz edilemeyen sayılmaz)
            Fill(main.Queue, services);
            Assert.Equal("Kuyruğu başlat (2 dosya)", Menu()[2].Text);
            Assert.True(Menu()[2].Enabled);

            Menu()[0].Run!();
            Menu()[^1].Run!();
            Assert.Equal((1, 1), (shown, exits));

            // Çalışırken: başlat yerine duraklat ve durdur
            main.Queue.IsRunning = true;
            Assert.Equal(["Pencereyi göster", "", "Duraklat", "Durdur", "", "Çıkış"], Menu().Select(m => m.Text));
            main.Queue.IsPaused = true;
            Assert.Equal("Devam et", Menu()[2].Text);
            Assert.StartsWith("FFmpeg Batch GUI\nDuraklatıldı · %", main.TrayText);
            main.Queue.IsPaused = false;
            main.Queue.IsRunning = false;

            // Ayarlar sayfasındaki anahtarlar kaydedilir ve simgeye haber verir
            var changes = 0;
            main.TraySettingsChanged += () => changes++;
            main.AppSettings.MinimizeToTray = true;
            main.AppSettings.CloseToTray = true;
            Assert.True(main.MinimizeToTray && main.CloseToTray);
            Assert.Equal(2, changes);
            main.AppSettings.CloseToTray = true;                      // değişmeyen ayar yeniden kaydedilmez
            Assert.Equal(2, changes);
            using (var reloaded = NewServices("tepsi")) Assert.True(reloaded.Settings.MinimizeToTray && reloaded.Settings.CloseToTray);

            // Simge kapatılınca ona bağlı iki seçenek de geçersizdir: pencere gizlenip kaybolmasın
            main.AppSettings.ShowTrayIcon = false;
            Assert.False(main.TrayEnabled || main.MinimizeToTray || main.CloseToTray);
            Assert.True(main.AppSettings.MinimizeToTray);              // tercih saklanır, simge açılınca geri gelir
            main.AppSettings.ShowTrayIcon = true;
            Assert.True(main.MinimizeToTray);
        });
        AssertNoErrors("Tepsi menüsü");
    }

    [Fact]
    public void Tray_icon_hides_and_restores_the_window()
    {
        host.Run(() =>
        {
            using var services = NewServices("tepsi-pencere");
            var main = new MainViewModel(services);
            Fill(main.Queue, services);
            var window = Show(main);
            var toasts = new List<TrayToast>();
            main.ToastRequested += toasts.Add;
            TrayIcon? tray = null;
            try
            {
                // Simge kurulur: ipucu kuyruğun özetidir, menü görünüm modelinden gelir
                tray = new TrayIcon(main, window.RestoreFromTray, window.ExitFromTray, () => window.IsVisible && window.IsActive);
                Assert.True(tray.IsVisible);
                Assert.StartsWith("FFmpeg Batch GUI\n", tray.Text);
                Assert.True(tray.Text.Length <= TrayIcon.MaxTextLength);
                Assert.Equal(["Pencereyi göster", "", "Kuyruğu başlat (2 dosya)", "", "Çıkış"], tray.RebuildMenu());
                Assert.Equal(5, tray.RebuildMenu().Count);                 // yeniden kurulunca satırlar birikmez

                // Ayar kapalıyken küçültmek pencereyi gizlemez
                window.TrayAvailable = () => tray.IsVisible;
                window.WindowState = WindowState.Minimized;
                WpfHost.Pump();
                Assert.True(window.IsVisible);
                Assert.False(window.IsInTray);
                window.WindowState = WindowState.Normal;
                WpfHost.Pump();

                // Ayar açık: küçültünce gizlenir, ilk seferde nerede olduğunu söyler; simgeye tıklamak geri getirir
                main.AppSettings.MinimizeToTray = true;
                window.WindowState = WindowState.Minimized;
                WpfHost.Pump();
                Assert.False(window.IsVisible);
                Assert.True(window.IsInTray);
                Assert.Equal("FFmpeg Batch GUI tepside", Assert.Single(toasts).Title);
                Assert.True(toasts[0].EvenWhenActive);
                window.RestoreFromTray();
                WpfHost.Pump();
                Assert.True(window.IsVisible);
                Assert.False(window.IsInTray);
                Assert.Equal(WindowState.Normal, window.WindowState);

                // İkinci gizlemede aynı ipucu yinelenmez
                window.WindowState = WindowState.Minimized;
                WpfHost.Pump();
                Assert.False(window.IsVisible);
                Assert.Single(toasts);
                window.RestoreFromTray();
                WpfHost.Pump();

                // Simge kapatılırsa (ayar) pencere artık gizlenmez: geri getirecek bir şey kalmazdı
                main.AppSettings.ShowTrayIcon = false;
                Assert.False(tray.IsVisible);
                window.WindowState = WindowState.Minimized;
                WpfHost.Pump();
                Assert.True(window.IsVisible);
                window.WindowState = WindowState.Normal;
                main.AppSettings.ShowTrayIcon = true;
                Assert.True(tray.IsVisible);
                WpfHost.Pump();

                // Dönüştürme sürerken kapatmak: ayar açıksa pencere kapanmaz, tepsiye gider (onay penceresi açılmaz)
                main.AppSettings.CloseToTray = true;
                main.Queue.IsRunning = true;
                Assert.True(main.CloseToTray && window.TrayAvailable());   // değilse Close() onay penceresi açar ve test takılır
                window.Close();
                WpfHost.Pump();
                Assert.False(window.IsVisible);
                Assert.True(window.IsInTray);
                Assert.NotNull(PresentationSource.FromVisual(window));     // pencere yok edilmedi
                window.RestoreFromTray();
                WpfHost.Pump();
                Assert.True(window.IsVisible);

                // İpucu çalışırken ilerlemeyi yazar; çok uzun metin Windows sınırına kırpılır
                main.Queue.RunningPill = "2 iş sürüyor · %42";
                main.Queue.SummaryText = "5 dosya · 2 tanesi aynı anda dönüştürülüyor · yaklaşık 12 dk kaldı";
                Assert.Equal("FFmpeg Batch GUI\n2 iş sürüyor · %42 · yaklaşık 12 dk kaldı", tray.Text);
                main.Queue.RunningPill = new string('x', 300);
                Assert.Equal(TrayIcon.MaxTextLength, tray.Text.Length);
                Assert.EndsWith("…", tray.Text);
                main.Queue.RunningPill = "";

                // Kuyruk bitince gelen bildirim isteği simgeye ulaşır (pencere öndeyken gösterilmez, hata da vermez)
                tray.Show(new TrayToast("Kuyruk bitti", "3 başarılı · 12 dk", Warning: false));
                tray.Show(new TrayToast("Kuyruk bitti", "2 başarılı, 1 sorunlu", Warning: true, EvenWhenActive: true));
            }
            finally
            {
                // Onay penceresi testte asla açılmamalı: kuyruk "çalışmıyor" sayılır ve soru atlanır.
                main.Queue.IsRunning = false;
                window.SkipCloseConfirmation = true;
                tray?.Dispose();
                window.Close();
            }
            Assert.False(tray!.IsVisible);
        });
        AssertNoErrors("Tepsi simgesi");
    }

    [Fact]
    public void Light_theme_recolours_the_open_window_without_reopening_it()
    {
        host.Run(() =>
        {
            using var services = NewServices("tema");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            foreach (var row in rows.Where(r => r.Job.IsFinished)) services.History.Add(row.Job);
            var window = Show(main);
            try
            {
                static Color ColorOf(Brush? brush) => Assert.IsType<SolidColorBrush>(brush).Color;
                // Uygulamanın kendi paleti: Fluent teması kendi sözlüğünü ayrıca ekler, o sayılmaz
                string[] Palettes() => [.. Application.Current.Resources.MergedDictionaries
                    .Select(d => d.Source?.OriginalString ?? "").Where(s => s.Contains("Themes/Colors."))];
                void Go(string key)
                {
                    main.SelectedNav = main.NavItems.First(n => n.Key == key);
                    WpfHost.Pump();
                }

                var root = Assert.IsType<Grid>(window.FindName("Root"));
                var settings = main.AppSettings;
                var (darkText, lightText) = (Color.FromRgb(0xF3, 0xF5, 0xF8), Color.FromRgb(0x15, 0x1A, 0x21));

                // Açılış: koyu
                Assert.True(AppTheme.IsDark);
                Assert.Equal(ThemeChoice.Dark, settings.SelectedTheme?.Value);
                Assert.EndsWith("Colors.Dark.xaml", Assert.Single(Palettes()));
                Assert.Equal(darkText, ColorOf(window.Foreground));
                var darkShell = ColorOf(root.Background);

                // Ayarlar sayfasındaki seçiciden "Açık"
                Go("settings");
                Assert.Equal(["Koyu", "Açık", "Windows ile aynı"], settings.ThemeOptions.Select(o => o.Label));
                var picker = FindAll<ListBox>(window).Single(l => ReferenceEquals(l.ItemsSource, settings.ThemeOptions));
                Assert.Equal(0, picker.SelectedIndex);
                picker.SelectedIndex = 1;
                WpfHost.Pump();

                // Aynı pencere, yeniden açılmadan, açık renklere geçti; seçim kaydedildi
                Assert.False(AppTheme.IsDark);
                Assert.Equal(ThemeMode.Light, Application.Current.ThemeMode);
                Assert.EndsWith("Colors.Light.xaml", Assert.Single(Palettes()));
                Assert.Equal(lightText, ColorOf(window.Foreground));
                Assert.NotEqual(darkShell, ColorOf(root.Background));
                Assert.Equal(Color.FromRgb(0xED, 0xF0, 0xF5), ColorOf(root.Background) with { A = 0xFF });   // Mica varsa yarı saydamdır
                Assert.Equal(ThemeChoice.Light, services.Settings.Theme);
                Assert.Equal(ThemeChoice.Light, services.Store.Load("settings.json", () => new AppSettings()).Theme);
                // Sayfadaki bir başlık da (şablonun içinden okunan renk) değişti
                var title = FindAll<TextBlock>(Find<AppSettingsView>(window)!).First(text => text.Text == "Ayarlar");
                Assert.Equal(lightText, ColorOf(title.Foreground));

                // Açık temada her sayfa: kuyruk (her durumdan satır), dosya ayarları, önizleme, öteki sayfalar, bildirim bandı
                Go("queue");
                foreach (var row in rows)
                {
                    main.Queue.SelectedJob = row;
                    WpfHost.Pump();
                }
                main.Queue.SelectedJob = rows[0];
                main.Queue.OpenSettingsCommand.Execute(null);
                WpfHost.Pump();
                Assert.NotNull(Find<SettingsView>(window));
                main.GoBack();
                WpfHost.Pump();

                main.Queue.OpenPreviewCommand.Execute(null);
                var page = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                WpfHost.Pump();
                PumpUntil(() => !page.IsBusy, 60, "Açık temada önizleme");
                // Açıklama kutusu her temada koyudur; yazısı da paletten değil, hep açık renktir
                var status = FindAll<TextBlock>(Find<PreviewView>(window)!).First(text => text.Text == page.Status && text.IsVisible);
                Assert.Equal(Color.FromRgb(0xE4, 0xE4, 0xE8), ColorOf(status.Foreground));
                main.GoBack();
                WpfHost.Pump();

                foreach (var key in new[] { "export", "presets", "history", "settings" }) Go(key);
                main.ShowBanner("Deneme bildirimi", BannerKind.Warning, "Geri al", () => { });
                WpfHost.Pump();

                // "Windows ile aynı": Windows'un ayarı neyse o
                picker.SelectedIndex = 2;
                WpfHost.Pump();
                Assert.Equal(ThemeChoice.System, services.Settings.Theme);
                Assert.Equal(AppTheme.SystemPrefersDark(), AppTheme.IsDark);
                Assert.Equal(AppTheme.IsDark ? ThemeMode.Dark : ThemeMode.Light, Application.Current.ThemeMode);
                Assert.EndsWith(AppTheme.IsDark ? "Colors.Dark.xaml" : "Colors.Light.xaml", Assert.Single(Palettes()));

                // Yeniden koyu: her şey ilk haline döner
                picker.SelectedIndex = 0;
                WpfHost.Pump();
                Assert.True(AppTheme.IsDark);
                Assert.Equal(ThemeMode.Dark, Application.Current.ThemeMode);
                Assert.EndsWith("Colors.Dark.xaml", Assert.Single(Palettes()));
                Assert.Equal(darkText, ColorOf(window.Foreground));
                Assert.Equal(darkShell, ColorOf(root.Background));
                Assert.Equal(darkText, ColorOf(title.Foreground));
            }
            finally
            {
                // Uygulama nesnesi bütün testlerin ortağıdır: öteki testler koyu temada sürsün
                AppTheme.Apply(ThemeChoice.Dark);
                window.Close();
            }
        });
        AssertNoErrors("Açık tema");
    }

    [Fact]
    public void Settings_page_switches_the_explorer_menu_and_shows_the_version()
    {
        // Gerçek sağ tık menüsü yerine geçici bir kayıt defteri anahtarı: makinenin menüsüne dokunulmaz
        var root = @"Software\FFmpegBatchGui.Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            host.Run(() =>
            {
                var explorer = new ExplorerMenu(root, @"C:\Programlar\FFmpegBatchGui.exe");
                using var services = new AppServices(new JsonStore(Path.Combine(host.DataFolder, "gezgin"))) { Explorer = explorer };
                var main = new MainViewModel(services);
                var window = Show(main);
                try
                {
                    main.SelectedNav = main.NavItems.First(n => n.Key == "settings");
                    WpfHost.Pump();
                    var view = Find<AppSettingsView>(window)!;
                    var toggle = FindAll<CheckBox>(view).Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == "Sağ tık menüsüne ekle");

                    Assert.False(toggle.IsChecked);
                    toggle.IsChecked = true;
                    WpfHost.Pump();
                    Assert.Equal(ExplorerMenuState.On, explorer.State);
                    Assert.Equal("", main.AppSettings.ExplorerMenuNote);

                    toggle.IsChecked = false;
                    WpfHost.Pump();
                    Assert.Equal(ExplorerMenuState.Off, explorer.State);

                    // Menü başka bir kopyaya bağlıyken anahtar kapalı görünür ve nedeni yazar; açınca bu kopyaya bağlanır
                    new ExplorerMenu(root, @"D:\Baska\FFmpegBatchGui.exe").Register();
                    Assert.False(main.AppSettings.ExplorerMenuOn);
                    Assert.Contains(@"D:\Baska\FFmpegBatchGui.exe", main.AppSettings.ExplorerMenuNote);
                    main.AppSettings.ExplorerMenuOn = true;
                    WpfHost.Pump();
                    Assert.Equal(ExplorerMenuState.On, explorer.State);
                    Assert.True(toggle.IsChecked);
                    Assert.Equal("", main.AppSettings.ExplorerMenuNote);

                    // Sürüm satırı derlemenin sürüm numarasını taşır (elle yazılmış sabit bir metin değil)
                    Assert.Matches(@"^FFmpeg Batch GUI \d+\.\d+\.\d+", main.AppSettings.AppVersion);
                    Assert.Contains(FindAll<TextBlock>(view), text => text.Inlines.OfType<System.Windows.Documents.Run>().Any(run => run.Text == main.AppSettings.AppVersion));
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
        AssertNoErrors("Dosya Gezgini ayarı");
    }

    /// <summary>
    /// Pencerede o an duran yazılar: görünen metinler, üstüne gelince çıkan ipuçları, ekran okuyucu adları, sağ tık
    /// menüleri ve açılır listelerin (açılmadan önce ekranda olmayan) seçenekleri.
    /// </summary>
    private static IEnumerable<string> VisibleTexts(DependencyObject root)
    {
        static IEnumerable<string> MenuTexts(ItemsControl menu)
        {
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                if (item.Header is string header) yield return header;
                if (item.ToolTip is string tip) yield return tip;
                foreach (var deeper in MenuTexts(item)) yield return deeper;
            }
        }

        foreach (var node in FindAll<DependencyObject>(root).Prepend(root))
        {
            switch (node)
            {
                case TextBlock block: yield return block.Text; break;
                case TextBox box: yield return box.Text; break;
                case HeaderedContentControl { Header: string header }: yield return header; break;
                case HeaderedItemsControl { Header: string header }: yield return header; break;
            }
            if (node is ContentControl { Content: string content }) yield return content;
            if (node is ComboBox combo)
            {
                foreach (var item in combo.Items)
                {
                    if (item is string text) { yield return text; continue; }
                    foreach (var property in item.GetType().GetProperties().Where(p => p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0))
                        if (property.GetValue(item) is string value) yield return value;
                }
            }
            if (node is not FrameworkElement element) continue;
            switch (element.ToolTip)
            {
                case string tip: yield return tip; break;
                case ToolTip { Content: string tip }: yield return tip; break;
            }
            yield return AutomationProperties.GetName(element);
            if (element.ContextMenu is { } menu)
                foreach (var text in MenuTexts(menu)) yield return text;
        }
    }

    [Fact]
    public void English_interface_leaves_no_turkish_text_on_any_page()
    {
        var shown = new HashSet<string>(StringComparer.Ordinal);
        var data = new List<string> { "Türkçe", "ı→i, ş→s" };     // dil seçeneğinin kendi adı ve harf çevirme örneği
        string[] nav = [];
        var translated = new Dictionary<string, string>(StringComparer.Ordinal);
        host.Run(() =>
        {
            WpfHost.Pump();
            var before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
            // Uygulamanın açılışta yaptığı: dil, ilk pencere kurulmadan önce bir kez seçilir (App.OnStartup)
            Loc.Use(AppLanguage.English);
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = Loc.Culture;
                using var services = NewServices("ingilizce");
                var main = new MainViewModel(services);
                var rows = Fill(main.Queue, services);
                // Fill'in satırlara yazdığı Türkçe hata ve aşama metinleri dosyanın verisidir, arayüz yazısı değil
                data.AddRange(rows.SelectMany(r => new[] { r.Job.Error, r.Job.SuggestedFix, r.Job.Phase }).OfType<string>().Where(s => s.Length > 0));
                foreach (var row in rows.Where(r => r.Job.IsFinished)) services.History.Add(row.Job);
                nav = [.. main.NavItems.Select(n => n.Label)];

                var window = Show(main);
                try
                {
                    void Collect()
                    {
                        WpfHost.Pump();
                        foreach (var text in VisibleTexts(window)) shown.Add(text);
                    }
                    void Go(string key)
                    {
                        main.SelectedNav = main.NavItems.First(n => n.Key == key);
                        Collect();
                    }

                    // Kuyruk: seçim yokken, her durumdan satır seçiliyken ve her birinin sayfasındaki bütün sekmeler
                    Collect();
                    foreach (var row in rows)
                    {
                        main.Queue.SelectedJob = row;
                        Collect();
                        OpenEveryTab(main, row, _ => Collect());
                        OpenEveryDetail(main.Queue, Collect);
                    }

                    // Ayrıntı paneli: birden çok dosya seçiliyken ve seçim yokken
                    var rowList = FindAll<ListBox>(Find<QueueView>(window)!).Single(l => l.ContextMenu is not null);
                    main.Queue.DetailsOpen = true;
                    foreach (var row in rows) rowList.SelectedItems.Add(row);
                    Collect();
                    rowList.SelectedItems.Clear();
                    Collect();
                    main.Queue.DetailsOpen = false;

                    // Dosyaya özel ayarlar: basit ve uzman kip
                    main.Queue.SelectedJob = rows[0];
                    main.Queue.OpenSettingsCommand.Execute(null);
                    Collect();
                    var settings = Assert.IsType<SettingsViewModel>(Find<SettingsView>(window)!.DataContext);
                    settings.ExpertMode = !settings.ExpertMode;
                    Collect();
                    main.GoBack();
                    WpfHost.Pump();

                    // Önizleme: kaynak dosya diskte olmadığından kare gelmez, nedeni yazar
                    main.Queue.SelectedJob = rows[0];
                    main.Queue.OpenPreviewCommand.Execute(null);
                    var preview = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                    PumpUntil(() => !preview.IsBusy, 60, "İngilizce önizleme");
                    Collect();
                    preview.BackCommand.Execute(null);
                    WpfHost.Pump();
                    main.Queue.OpenCompareCommand.Execute(rows[0]);
                    var compare = Assert.IsType<CompareViewModel>(main.CurrentPage);
                    PumpUntil(() => !compare.IsBusy, 60, "İngilizce karşılaştırma");
                    Collect();
                    compare.BackCommand.Execute(null);
                    WpfHost.Pump();

                    Go("export");
                    Go("presets");
                    foreach (var preset in main.Presets.Presets.Take(6).ToList())
                    {
                        main.Presets.Selected = preset;
                        Collect();
                    }
                    Go("history");
                    foreach (var item in main.History.Items)
                    {
                        main.History.Selected = item;
                        Collect();
                    }
                    Go("settings");
                    // Windows Türkçe olan bir makinede "yeniden açınca değişir" notu iki dilde birden yazar
                    if (main.AppSettings.LanguageNote.Length > 0) data.Add(main.AppSettings.LanguageNote);
                    Go("queue");

                    // Tepsi simgesinin menüsü ve üstüne gelince çıkan yazı pencerenin dışındadır
                    foreach (var item in main.TrayMenu(() => { }, () => { })) shown.Add(item.Text);
                    shown.Add(main.TrayText);

                    // Çevirisi olan bir Türkçe metin ekranda aynen duruyorsa çevrilmeden yazılmıştır (Türkçeye özgü
                    // harf taşımayan “Kuyruk”, “Tamam” gibi yazılar ancak böyle yakalanır)
                    foreach (var text in shown.Where(Loc.HasTranslation)) translated[text] = Loc.Translate(text);
                }
                finally { window.Close(); }
            }
            finally
            {
                Loc.Use(AppLanguage.Turkish);
                (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = before;
            }
        });
        AssertNoErrors("İngilizce arayüz");
        Assert.True(Loc.IsTurkish);

        Assert.Equal(["Queue", "Export", "Presets", "History", "Settings"], nav);
        Assert.True(shown.Count > 200, $"Yalnızca {shown.Count} yazı toplandı; tarama bozulmuş olabilir.");
        // Her yoldan gelen yazıdan birer örnek: XAML'deki metin, düğme içeriği, ipucu, ekran okuyucu adı,
        // sağ tık menüsü, görünüm modeli ve çekirdekteki tablo
        foreach (var expected in new[]
                 {
                     "Appearance", "Language", "Same as Windows", "Dark", "Light", "Add files", "Start all", "Convert now", "Back",
                     "Add to the right-click menu", "File info", "Page of the file", "Remove from the queue", "Clear history", "Ready", "Expert", "Show window"
                 })
            Assert.True(shown.Contains(expected), $"“{expected}” yazısı İngilizce arayüzde hiçbir sayfada görünmedi.");

        // Çekirdekteki tablolar da dile uyar: örnek dosyanın altyazısı “Türkçe (tr)” değil “Turkish (tr)” görünür
        Assert.Contains(shown, text => text.Contains("Turkish (tr)", StringComparison.Ordinal));

        var turkishLetters = new Regex("[çğıöşüÇĞİÖŞÜ]");
        var leftovers = shown
            .Where(text =>
            {
                var rest = data.Aggregate(text, (t, known) => t.Replace(known, "", StringComparison.Ordinal));
                return turkishLetters.IsMatch(rest) || (translated.TryGetValue(text, out var english) && english != text && rest.Length > 0);
            })
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(leftovers.Count == 0, $"İngilizce arayüzde Türkçe kalan {leftovers.Count} yazı:\n" + string.Join("\n", leftovers.Select(t => "  " + t.ReplaceLineEndings(" ⏎ "))));
    }

    [Fact]
    public void Upgraded_ux_workflows_work_across_every_page_without_binding_errors()
    {
        using var services = NewServices("ux-workflows");
        host.Run(() =>
        {
            var main = new MainViewModel(services);
            var window = Show(main);
            try
            {
                // 1. Dışa aktarma: kuyruk boşken bile örnek dosya önizlemesi üretilir; şablon sıfırlanır; orijinal ipucu dinamiktir
                main.NavigateByKey("export");
                WpfHost.Pump();
                Assert.Single(main.Export.Preview);
                Assert.False(main.Export.IsCustomTemplate);
                main.Export.NameTemplate = "{ad}_custom";
                Assert.True(main.Export.IsCustomTemplate);
                main.Export.ResetTemplateCommand.Execute(null);
                Assert.False(main.Export.IsCustomTemplate);
                var keepHint = main.Export.ReplaceOriginalsHint;
                main.Export.SelectedSource = main.Export.SourceOptions.First(o => Equals(o.Value, SourceAction.RecycleBin));
                Assert.NotEqual(keepHint, main.Export.ReplaceOriginalsHint);
                WpfHost.Pump();

                // 2. Kuyruk: aktif değişiklik rozetleri, süzgeç eşleşmeme durumu, çoklu seçim ve ön ayara sıfırlama
                main.NavigateByKey("queue");
                var rows = Fill(main.Queue, services);
                WpfHost.Pump();

                var ready = rows[0];
                ready.Job.Settings.TrimStart = 5;
                ready.Job.Settings.TrimEnd = 30;
                ready.Job.Settings.Picture.AutoCrop = true;
                ready.MarkEdited();
                main.Queue.SelectedJob = ready;
                WpfHost.Pump();
                Assert.True(ready.HasActiveBadges);
                Assert.True(ready.IsCustomized);
                Assert.True(main.Queue.ShowResetPreset);
                Assert.True(main.Queue.HasRetryableFailed);

                main.Queue.SearchText = "bulunmayan-dosya-xyz";
                WpfHost.Pump();
                Assert.True(main.Queue.HasNoMatches);
                main.Queue.ClearFiltersCommand.Execute(null);
                WpfHost.Pump();
                Assert.False(main.Queue.HasNoMatches);

                main.Queue.SetSelection([rows[0], rows[1]]);
                WpfHost.Pump();
                Assert.True(main.Queue.IsMultiSelected);
                main.Queue.ClearSelectionCommand.Execute(null);
                WpfHost.Pump();
                Assert.False(main.Queue.IsMultiSelected);

                main.Queue.SelectedJob = ready;
                main.Queue.ResetToPresetCommand.Execute(null);
                WpfHost.Pump();
                Assert.False(ready.IsCustomized);

                // 3. Tüm ayarlar: seçenek etiketiyle arama, değişiklik noktası, değişiklikleri geri alma ve önizleme geçişi
                main.Queue.OpenSettingsCommand.Execute(null);
                WpfHost.Pump();
                var settings = Assert.IsType<SettingsViewModel>(main.CurrentPage);
                settings.SearchText = "Opus";
                WpfHost.Pump();
                Assert.False(settings.NoResults);
                settings.ClearSearchCommand.Execute(null);
                WpfHost.Pump();
                Assert.False(settings.HasChangesFromOpen);
                var autoCrop = settings.Sections.SelectMany(s => s.All).First(i => i.Def.Flag.Contains("cropdetect", StringComparison.Ordinal));
                autoCrop.BoolValue = true;
                WpfHost.Pump();
                Assert.True(settings.HasChangesFromOpen);
                Assert.Contains(settings.Sections, s => s.HasChanges);
                settings.RevertChangesCommand.Execute(null);
                WpfHost.Pump();
                Assert.False(ready.Job.Settings.Picture.AutoCrop);
                Assert.False(settings.HasChangesFromOpen);

                Assert.True(settings.CanPreview);
                settings.OpenPreviewCommand.Execute(null);
                WpfHost.Pump();
                var previewFromSettings = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                Assert.False(previewFromSettings.CanOpenSettings);
                main.GoBack();
                WpfHost.Pump();
                main.GoBack();
                WpfHost.Pump();

                main.Queue.OpenPreviewCommand.Execute(null);
                WpfHost.Pump();
                var previewFromQueue = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                Assert.True(previewFromQueue.CanOpenSettings);
                main.GoBack();
                WpfHost.Pump();

                // 4. Ön ayarlar: arama, teknik özet, kuyruğa uygulama ve silmede geri al
                main.NavigateByKey("presets");
                WpfHost.Pump();
                Assert.NotEmpty(main.Presets.SpecRows);
                Assert.True(main.Presets.CanApplyToQueue);
                main.Presets.SearchText = "MP4";
                WpfHost.Pump();
                Assert.False(main.Presets.HasNoMatches);
                main.Presets.SearchText = "olmayan-on-ayar-xyz";
                WpfHost.Pump();
                Assert.True(main.Presets.HasNoMatches);
                main.Presets.ClearSearchCommand.Execute(null);
                WpfHost.Pump();

                var beforeCount = main.Presets.Presets.Count;
                main.Presets.DuplicateCommand.Execute(null);
                WpfHost.Pump();
                Assert.Equal(beforeCount + 1, main.Presets.Presets.Count);
                main.Presets.ApplyToQueueCommand.Execute(null);
                WpfHost.Pump();
                main.Presets.DeleteCommand.Execute(null);
                WpfHost.Pump();
                Assert.Equal(beforeCount, main.Presets.Presets.Count);
                Assert.NotNull(main.BannerActionLabel);
                main.BannerActionCommand.Execute(null);
                WpfHost.Pump();
                Assert.Equal(beforeCount + 1, main.Presets.Presets.Count);

                // 5. Geçmiş: durum süzgeçleri ve sıfır eşleşme durumu
                foreach (var row in rows.Where(r => r.Job.IsFinished)) services.History.Add(row.Job);
                main.NavigateByKey("history");
                WpfHost.Pump();
                Assert.True(main.History.HasHistory);
                Assert.Equal(3, main.History.Filters[0].Count);
                Assert.Equal(1, main.History.Filters[1].Count);
                Assert.Equal(2, main.History.Filters[2].Count);
                main.History.SelectedFilter = main.History.Filters[3];
                WpfHost.Pump();
                Assert.True(main.History.HasNoMatches);
                main.History.ClearFiltersCommand.Execute(null);
                WpfHost.Pump();
                Assert.Equal(3, main.History.Items.Count);

                // 6. Ayarlar: klavye kısayolları listesi ve VMAF durum metni
                main.NavigateByKey("settings");
                WpfHost.Pump();
                Assert.NotEmpty(main.AppSettings.Shortcuts);
                Assert.False(string.IsNullOrWhiteSpace(main.AppSettings.VmafStatusText));
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Yeni UX akışları");
    }

    [Fact]
    public void Watch_rule_can_have_its_own_output_folder()
    {
        host.Run(() =>
        {
            using var services = NewServices("izleme-ciktisi");
            var rule = new WatchFolderRule { Folder = "C:\\Videolar\\Gelen", PresetId = services.Settings.DefaultPresetId, Enabled = false };
            services.Settings.WatchFolders.Add(rule);
            var main = new MainViewModel(services);
            var window = Show(main);
            try
            {
                main.NavigateByKey("export");
                WpfHost.Pump();
                var row = Assert.Single(main.Export.WatchRules);
                Assert.False(row.HasOutputFolder);
                row.OutputFolder = "C:\\Videolar\\Hazır";
                WpfHost.Pump();
                Assert.True(row.HasOutputFolder);
                Assert.Equal("C:\\Videolar\\Hazır", row.OutputText);
                Assert.Equal("C:\\Videolar\\Hazır", services.Store.Load("settings.json", () => new AppSettings()).WatchFolders.Single().OutputFolder);

                // Kuraldan gelen iş, genel düzen ne olursa olsun bu klasöre yazılır; dosyanın sayfası da orayı gösterir.
                services.Settings.Batch.Destination = DestinationMode.ReplaceSource;
                var source = "C:\\Videolar\\Gelen\\klip.mp4";
                var job = new ConversionJob(source, services.Presets.Default(null))
                {
                    OutputFolder = rule.OutputFolder, Media = FFprobeParser.Parse(source, VideoJson), Status = JobStatus.Ready
                };
                var vm = new JobViewModel(job, services);
                Assert.Equal("C:\\Videolar\\Hazır", vm.OutputFolder);
                Assert.False(vm.ReplacesSource);

                row.ClearOutputCommand.Execute(null);
                WpfHost.Pump();
                Assert.False(row.HasOutputFolder);

                // Aynı adlı yeni kayıt gelince bitmiş eski satır yolu kapatmaz; bekleyen satıra dokunulmaz.
                main.Queue.Jobs.Add(vm);
                main.Queue.ForgetFinished(source);
                Assert.Single(main.Queue.Jobs);
                job.Status = JobStatus.Completed;
                main.Queue.ForgetFinished(source.ToUpperInvariant());
                Assert.Empty(main.Queue.Jobs);
            }
            finally { window.Close(); }
        });
        AssertNoErrors("İzleme kuralının çıktı klasörü");
    }

    [Fact]
    public void Capture_screenshots_when_requested()
    {
        var outDir = Environment.GetEnvironmentVariable("FFMPEG_BATCH_GUI_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(outDir)) return;

        Directory.CreateDirectory(outDir);
        using var services = NewServices("ekran-goruntuleri");
        host.Run(() =>
        {
            if (services.Locator.IsAvailable)
                Task.Run(services.DetectEncodersAsync).GetAwaiter().GetResult();

            var watchPreset = services.Settings.DefaultPresetId;
            services.Settings.WatchFolders.Add(new WatchFolderRule { Folder = "D:\\Kamera\\Gelen", PresetId = watchPreset });
            services.Settings.WatchFolders.Add(new WatchFolderRule { Folder = "D:\\Ekran kayıtları", PresetId = "youtube-1080-h264", OutputFolder = "E:\\Arşiv\\Ekran kayıtları" });

            var main = new MainViewModel(services);
            var window = Show(main);
            // Görüntü iki kat çözünürlükte çizilir; yazı da pencerenin %200 ölçekte kullandığı kiple yerleşsin.
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Ideal);
            // Windows pencereyi ekrandan büyük yapmaz ve derleme makinesinin ekranı küçüktür. İçerik, boyutu
            // sınırlamayan bir tuvale alınır; görüntüler her makinede uygulamanın varsayılan boyutunda çıkar.
            var content = (FrameworkElement)window.Content;
            window.Content = null;
            content.Width = 1440;
            content.Height = 900;
            window.Content = new Canvas { Children = { content } };
            try
            {
                static void Settle()
                {
                    WpfHost.Pump();
                    Thread.Sleep(240);
                    WpfHost.Pump();
                }

                void Snap(string fileName, bool jpeg = false, bool light = false)
                {
                    Settle();
                    var root = (FrameworkElement)window.FindName("Root");
                    var w = Math.Max(1, (int)Math.Round(root.ActualWidth));
                    var h = Math.Max(1, (int)Math.Round(root.ActualHeight));
                    var rtb = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32); // yüksek çözünürlüklü ekranda da net dursun
                    // Başlık çubuğu ve şerit saydamdır (arkasında Mica durur); görüntüde yerine Mica'nın temel rengi konur.
                    var backdrop = new DrawingVisual();
                    using (var dc = backdrop.RenderOpen())
                        dc.DrawRectangle(new SolidColorBrush(light ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x20, 0x20, 0x20)), null, new Rect(0, 0, w, h));
                    rtb.Render(backdrop);
                    rtb.Render(root);
                    BitmapEncoder enc = jpeg ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(rtb));
                    using var fs = File.Create(Path.Combine(outDir, fileName));
                    enc.Save(fs);
                }

                string MakeThumb(string name, byte r1, byte g1, byte b1, byte r2, byte g2, byte b2)
                {
                    const int w = 320, h = 180;
                    var pixels = new byte[w * h * 4];
                    for (var y = 0; y < h; y++)
                    {
                        var ty = y / (double)(h - 1);
                        for (var x = 0; x < w; x++)
                        {
                            var tx = x / (double)(w - 1);
                            var wave = 0.5 + 0.5 * Math.Sin((tx * 3.2 + ty * 2.1) * Math.PI);
                            var t = Math.Clamp(0.55 * tx + 0.25 * ty + 0.2 * wave, 0, 1);
                            var idx = (y * w + x) * 4;
                            pixels[idx + 0] = (byte)(b1 + (b2 - b1) * t);
                            pixels[idx + 1] = (byte)(g1 + (g2 - g1) * t);
                            pixels[idx + 2] = (byte)(r1 + (r2 - r1) * t);
                            pixels[idx + 3] = 255;
                        }
                    }
                    var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
                    var path = Path.Combine(host.DataFolder, name + ".png");
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bmp));
                    using var fs = File.Create(path);
                    png.Save(fs);
                    return path;
                }

                var av1 = services.Presets.Find("youtube-4k-av1") ?? services.Presets.Default(null);
                var reels = services.Presets.Find("instagram-reels") ?? av1;
                var steam = services.Presets.Find("steam-h264") ?? av1;

                JobViewModel AddRow(string file, Preset preset, string? thumb, Action<ConversionJob> setup, bool probed = true)
                {
                    var job = new ConversionJob(Path.Combine("C:\\Videolar", file), preset);
                    if (probed) job.Media = FFprobeParser.Parse(job.SourcePath, VideoJson);
                    job.ThumbnailPath = thumb;
                    setup(job);
                    var row = new JobViewModel(job, services);
                    main.Queue.Jobs.Add(row);
                    return row;
                }

                var t1 = MakeThumb("t1", 28, 175, 245, 196, 65, 225);
                var t2 = MakeThumb("t2", 34, 197, 94, 245, 158, 11);
                var t3 = MakeThumb("t3", 99, 102, 241, 236, 72, 153);
                var t4 = MakeThumb("t4", 20, 184, 166, 250, 204, 21);
                var t5 = MakeThumb("t5", 14, 165, 233, 56, 189, 248);
                var t6 = MakeThumb("t6", 249, 115, 22, 168, 85, 247);

                var kapadokya = AddRow("Tatil 2024 - Kapadokya balon turu.mp4", av1, t1, j =>
                {
                    j.Status = JobStatus.Ready;
                    j.Settings.TrimStart = 12;
                    j.Settings.TrimEnd = 195;
                    j.Settings.Picture.AutoCrop = true;
                    j.Settings.Audio.Normalize = true;
                });
                kapadokya.MarkEdited();
                AddRow("Düğün klibi (son kurgu).mov", av1, t2, j =>
                {
                    j.Status = JobStatus.Running;
                    j.Progress = 0.42; j.Fps = 87; j.Speed = 2.9; j.Remaining = TimeSpan.FromMinutes(3); j.Phase = "2. geçiş";
                    j.StartedAt = DateTime.Now.AddMinutes(-2);
                    j.Command = "ffmpeg -i \"C:\\Videolar\\Düğün klibi (son kurgu).mov\" -c:v libsvtav1 -crf 28 cikti.mp4";
                    j.AppendLog("frame= 4820 fps= 87.2 q=28.0 size= 94208kB time=00:02:40.66 bitrate=4802.1kbits/s speed=2.9x");
                });
                var failed = AddRow("Ekran kaydı 2024-11-03.mkv", av1, t3, j =>
                {
                    j.Status = JobStatus.Failed;
                    j.Error = "Ekran kartı kodlayıcısı açılamadı.";
                    j.SuggestedFix = "İşlemci kodlayıcıyı seçin.";
                    j.FixAction = FixAction.UseCpuEncoder;
                    j.StartedAt = DateTime.Now.AddMinutes(-6); j.FinishedAt = DateTime.Now.AddMinutes(-5);
                    j.Command = "ffmpeg -i \"C:\\Videolar\\Ekran kaydı 2024-11-03.mkv\" -c:v av1_nvenc cikti.mp4";
                    j.AppendLog("[av1_nvenc @ 0x000001] OpenEncodeSessionEx failed: unsupported device (2)");
                });
                var done = AddRow("Röportaj_ham.mp4", av1, t4, j =>
                {
                    j.Status = JobStatus.Completed;
                    j.Progress = 1; j.OutputPath = "C:\\Videolar\\Dönüştürülenler\\Röportaj_ham_youtube.mp4";
                    j.OutputSize = 412_000_000; j.EncoderUsed = "libsvtav1";
                    j.StartedAt = DateTime.Now.AddMinutes(-9); j.FinishedAt = DateTime.Now.AddMinutes(-1);
                    j.Command = "ffmpeg -i \"C:\\Videolar\\Röportaj_ham.mp4\" -c:v libsvtav1 -crf 28 -c:a libopus -b:a 192k \"C:\\Videolar\\Dönüştürülenler\\Röportaj_ham_youtube.mp4\"";
                    j.AppendLog("video:398421kB audio:13112kB subtitle:0kB muxing overhead: 0.14%");
                });
                AddRow("GoPro GX010042.mp4", reels, t5, j => j.Status = JobStatus.Queued);
                AddRow("Konser - 4K HDR.mkv", steam, t6, j => j.Status = JobStatus.Ready);
                var broken = AddRow("okunamadi.mkv", av1, null, j =>
                {
                    j.Status = JobStatus.Failed;
                    j.Error = "Dosya okunamadı: moov atom not found";
                    j.SuggestedFix = "Dosya bozuk olabilir ya da desteklenmeyen bir türde.";
                }, probed: false);

                main.Queue.SelectedJob = kapadokya;
                main.Queue.RefreshAfterReturn();

                // 1. Kuyruk (Koyu tema)
                Snap("kuyruk.png");

                // 2. Kuyruk (Açık tema)
                AppTheme.Apply(ThemeChoice.Light);
                Snap("kuyruk-acik-tema.png", light: true);
                AppTheme.Apply(ThemeChoice.Dark);

                // Seçim çubuğunun öteki halleri: bitmiş dosya, çoklu seçim
                main.Queue.SelectedJob = done;
                Snap("kuyruk-biten.png");
                var rowList = FindAll<ListBox>(Find<QueueView>(window)!).Single(l => l.ContextMenu is not null);
                foreach (var row in main.Queue.Jobs.Take(3)) rowList.SelectedItems.Add(row);
                Snap("kuyruk-coklu.png");
                main.Queue.DetailsOpen = true;
                Snap("panel-coklu.png");
                rowList.SelectedItems.Clear();
                main.Queue.SelectedJob = kapadokya;

                // Ayrıntı paneli açıkken: dört bölüm, açık tema
                Snap("panel-ozet.png");
                foreach (var (tab, row) in new[] { ("info", kapadokya), ("command", done), ("log", done) })
                {
                    main.Queue.SelectedJob = row;
                    main.Queue.SelectedDetailTab = main.Queue.DetailTabs.First(t => t.Key == tab);
                    Snap($"panel-{tab}.png");
                }
                main.Queue.SelectedDetailTab = main.Queue.DetailTabs[0];
                main.Queue.SelectedJob = done;
                AppTheme.Apply(ThemeChoice.Light);
                Snap("panel-acik-tema.png", light: true);
                AppTheme.Apply(ThemeChoice.Dark);
                main.Queue.DetailsOpen = false;
                main.Queue.SelectedJob = kapadokya;
                Settle();

                // Açılan ön ayar ve kalite listeleri ayrı birer pencerededir; kendi resimleri alınır
                foreach (var (box, file) in new[] { ("PresetBox", "liste-on-ayar.png"), ("QualityBox", "liste-kalite.png") })
                {
                    var combo = (ComboBox)Find<QueueView>(window)!.FindName(box);
                    combo.IsDropDownOpen = true;
                    Settle();
                    if (combo.Template.FindName("PART_Popup", combo) is System.Windows.Controls.Primitives.Popup { IsOpen: true, Child: FrameworkElement { ActualWidth: > 0 } list })
                    {
                        var picture = new RenderTargetBitmap((int)(list.ActualWidth + 24) * 2, (int)(list.ActualHeight + 24) * 2, 192, 192, PixelFormats.Pbgra32);
                        picture.Render(list);
                        var png = new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(picture));
                        using var stream = File.Create(Path.Combine(outDir, file));
                        png.Save(stream);
                    }
                    combo.IsDropDownOpen = false;
                    WpfHost.Pump();
                }

                // 3. Dosyanın sayfası: ayarlar, dosya bilgisi, günlük
                main.Queue.OpenSettingsCommand.Execute(null);
                Snap("tum-ayarlar.png");
                ((SettingsViewModel)main.CurrentPage).OpenTab("info");
                Snap("dosya-bilgisi.png");
                main.GoBack();
                main.Queue.OpenLogCommand.Execute(done);
                Snap("dosya-gunluk.png");
                main.GoBack();
                main.Queue.OpenSettingsFor(main.Queue.Jobs.First(j => j.Job.Status == JobStatus.Running), "settings");
                Snap("dosya-ayarlar-kilitli.png");
                main.GoBack();
                main.Queue.SelectedJob = kapadokya;

                // 4. Dışa aktarma
                main.NavigateByKey("export");
                Snap("disa-aktarma.png");
                WpfHost.Pump();
                if (Find<ExportView>(window) is { } exportView && Find<ScrollViewer>(exportView) is { } exportScroll)
                {
                    exportScroll.ScrollToEnd();
                    Snap("izlenen-klasorler.png");
                }

                // 5. Ön ayarlar (hem ★ varsayılan hem Özel rozeti görünür)
                main.NavigateByKey("presets");
                main.Presets.Selected = av1;
                main.Presets.DuplicateCommand.Execute(null);
                main.Presets.Selected = av1;
                Snap("on-ayarlar.png");

                // 6. Geçmiş (tamamlanan kayıt seçili: boyut karşılaştırması, süre, komut ve günlük)
                services.History.Add(broken.Job);
                services.History.Add(failed.Job);
                services.History.Add(done.Job);
                main.NavigateByKey("history");
                main.History.Selected = main.History.Items.FirstOrDefault(i => i.Entry.Status == JobStatus.Completed) ?? main.History.Items.FirstOrDefault();
                Snap("gecmis.png");

                // 7. Ayarlar (üst + klavye kısayolları)
                main.NavigateByKey("settings");
                Snap("ayarlar.png");
                if (Find<AppSettingsView>(window) is { } appView && Find<ScrollViewer>(appView) is { } sv)
                {
                    sv.ScrollToEnd();
                    Snap("ayarlar-kisayollar.png");
                    sv.ScrollToHome();
                }

                // En küçük pencere: seçim çubuğunda kutular daralır, düğme adları gizlenir; Ayarlar tek sütuna iner.
                // Seçili satır dönüştürülüyor: çubukta "Durdur" görünür, kutular soluktur.
                (content.Width, content.Height) = (window.MinWidth, window.MinHeight);
                Snap("ayarlar-dar.png");
                main.NavigateByKey("queue");
                main.Queue.SelectedJob = main.Queue.Jobs.First(j => j.Job.Status == JobStatus.Running);
                Snap("kuyruk-dar.png");
                AssertRowsFit(rowList, "En küçük pencere");
                main.Queue.SelectedJob = kapadokya;
                Snap("kuyruk-dar-hazir.png");
                main.Queue.DetailsOpen = true;
                Snap("panel-dar.png");
                main.Queue.DetailsOpen = false;
                main.Queue.OpenSettingsCommand.Execute(null);
                Snap("tum-ayarlar-dar.png");
                main.GoBack();
                (content.Width, content.Height) = (1440, 900);
                WpfHost.Pump();

                // 8. Önizleme (gerçek FFmpeg Mandelbrot klibi ile)
                if (services.Locator.FFmpeg is { } ffmpeg)
                {
                    var clip = Path.Combine(host.DataFolder, "clip.mp4");
                    var made = Task.Run(() => ProcessRunner.CaptureAsync(ffmpeg,
                        ["-hide_banner", "-y", "-f", "lavfi", "-i", "mandelbrot=s=1280x720:r=30:maxiter=100", "-t", "6",
                         "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", clip],
                        CancellationToken.None, TimeSpan.FromMinutes(2))).GetAwaiter().GetResult();
                    if (made.ExitCode == 0 && File.Exists(clip))
                    {
                        main.NavigateByKey("queue");
                        var adding = main.Queue.AddPathsAsync([clip], services.Presets.Find("youtube-1080-h264") ?? av1);
                        PumpUntil(() => adding.IsCompleted, 90, "Önizleme klibi analizi");
                        var clipRow = adding.GetAwaiter().GetResult().FirstOrDefault();
                        if (clipRow is not null)
                        {
                            main.Queue.SelectedJob = clipRow;
                            main.Queue.OpenPreviewCommand.Execute(null);
                            var preview = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                            PumpUntil(() => !preview.IsBusy, 180, "Önizleme karesi");
                            if (preview.HasFrames)
                            {
                                if (Find<PreviewView>(window) is { } pv) pv.Split = 0.5;
                                Snap("onizleme.jpg", jpeg: true);
                            }
                            preview.BackCommand.Execute(null);

                            // 9. Eski ve yeni video yan yana (dönüştürülmüş dosya, VMAF varsa puan şeridiyle)
                            var detecting = services.DetectEncodersAsync();
                            PumpUntil(() => detecting.IsCompleted, 90, "Kodlayıcı denetimi");
                            services.Settings.Batch.Notify = false;
                            var converting = main.Queue.StartJobsAsync([clipRow], quiet: true);
                            PumpUntil(() => converting.IsCompleted, 180, "Klibin dönüştürülmesi");
                            main.CloseBannerCommand.Execute(null);
                            main.Queue.OpenCompareCommand.Execute(clipRow);
                            var compare = Assert.IsType<CompareViewModel>(main.CurrentPage);
                            PumpUntil(() => compare.Position > 2 || (!compare.IsBusy && compare.HasStatus), 120, "Karşılaştırma");
                            compare.PlayPauseCommand.Execute(null);
                            if (compare.ScoreCommand.CanExecute(null))
                            {
                                compare.ScoreCommand.Execute(null);
                                PumpUntil(() => !compare.IsScoring, 180, "VMAF ölçümü");
                            }
                            Snap("karsilastirma.jpg", jpeg: true);
                            compare.LayoutIndex = 1;
                            Snap("karsilastirma-cizgi.jpg", jpeg: true);
                            compare.BackCommand.Execute(null);
                        }
                    }
                }
            }
            finally
            {
                AppTheme.Apply(ThemeChoice.Dark);
                window.Close();
            }
        });
        AssertNoErrors("Ekran görüntüleri");
    }
}
