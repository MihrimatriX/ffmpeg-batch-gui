using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.App.ViewModels;
using FFmpegBatchGui.App.Views;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;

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
                // Kuyruk: her durumdan satır, yan panel her biri için ayrı ayrı
                Assert.NotNull(Find<QueueView>(window));
                foreach (var row in rows)
                {
                    main.Queue.SelectedJob = row;
                    WpfHost.Pump();
                }
                main.Queue.ToggleCommandCommand.Execute(null);
                WpfHost.Pump();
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
                main.Queue.SelectedJob = rows[0];
                WpfHost.Pump();
                var expander = FindAll<Expander>(window).Single(e => Equals(e.Header, "Medya ayrıntıları"));
                Assert.Equal(Visibility.Visible, expander.Visibility);
                Assert.False(expander.IsExpanded);          // kapalı başlar: yan panel kalabalıklaşmasın

                main.Queue.ShowDetails = true;
                WpfHost.Pump();
                Assert.True(expander.IsExpanded);
                var list = FindAll<ItemsControl>(expander).Single(i => System.Windows.Automation.AutomationProperties.GetName(i) == "Medya ayrıntıları listesi");
                Assert.Equal(["Dosya", "Video", "Ses", "Altyazı"], list.Items.Cast<MediaDetailRow>().Select(r => r.Label));
                // Satırlar gerçekten çizildi: etiket solda, ayrıntı sağda
                var texts = FindAll<TextBlock>(list).Select(t => t.Text).ToList();
                Assert.Contains("H.264 · 1920×1080 · 30 fps · 8-bit · SDR · yuv420p", texts);
                Assert.Contains("AAC · stereo · 48 kHz · 128 kbps · dili belirtilmemiş", texts);
                Assert.Contains("SRT · metin · Türkçe (tr)", texts);
                Assert.StartsWith("hazir.mp4" + Environment.NewLine + "Dosya: MP4 · 22:15 · 1,60 GB" + Environment.NewLine + "Video: H.264", rows[0].DetailsText);
                Assert.True(main.Queue.CopyDetailsCommand.CanExecute(null));

                // Açık kalır: başka dosyaya geçince o dosyanın ayrıntıları görünür
                main.Queue.SelectedJob = rows[3];
                WpfHost.Pump();
                Assert.True(expander.IsExpanded);
                Assert.Same(rows[3].Details, list.ItemsSource);
                // İlerleme ve durum değişiklikleri listeyi baştan kurdurmaz
                var before = rows[3].Details;
                rows[3].Job.Progress = 0.5;
                rows[3].Refresh();
                Assert.Same(before, rows[3].Details);

                // Analiz edilemeyen dosyada gösterilecek ayrıntı yoktur
                main.Queue.SelectedJob = rows[4];
                WpfHost.Pump();
                Assert.Equal(Visibility.Collapsed, expander.Visibility);
                Assert.Empty(rows[4].Details);

                // Analiz sonradan biterse ayrıntılar gelir
                rows[4].Job.Media = FFprobeParser.Parse(rows[4].Job.SourcePath, VideoJson);
                WpfHost.Pump();
                Assert.Equal(Visibility.Visible, expander.Visibility);
                Assert.Equal(4, list.Items.Count);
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

                // Seçim yeni satıra geçer; yan panel parça listesini gösterir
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
}
