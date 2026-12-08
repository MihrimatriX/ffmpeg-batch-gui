using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.App.Services;
using FFmpegBatchGui.App.ViewModels;
using FFmpegBatchGui.App.Views;
using FFmpegBatchGui.Core;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Probing;
using FFmpegBatchGui.Core.Processes;
using Container = FFmpegBatchGui.Core.Models.Container;
using TrayIcon = FFmpegBatchGui.App.Infrastructure.TrayIcon;

namespace FFmpegBatchGui.App.Tests;

/// <summary>
/// Arayüz duman testleri. Derlenmiş bağlamalar yanlış adı derlemede yakalar; ama eksik kaynak, şablonda fırlayan
/// istisna, boş kalan komut ya da çevrilmemiş yazı ancak ekran açılınca ortaya çıkar. Burada ana pencere (ekransız)
/// gerçekten açılır, her sayfa örnek veriyle gezilir ve tek bir bağlama hatası ya da istisna testi düşürür.
/// </summary>
public sealed class ShellSmokeTests(AvaloniaHost host) : IClassFixture<AvaloniaHost>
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

    private static T? Find<T>(Visual root) where T : class => FindAll<T>(root).FirstOrDefault();

    private static IEnumerable<T> FindAll<T>(Visual root) where T : class => root.GetVisualDescendants().OfType<T>();

    private static MainWindow Show(MainViewModel main)
    {
        // Ekransız pencere: çizilir ve yerleşir ama ekranda görünmez, odak da çalmaz.
        var window = new MainWindow { DataContext = main, Width = 1440, Height = 900 };
        window.Show();
        AvaloniaHost.Pump();
        return window;
    }

    private static ListBox JobList(Window window) => FindAll<ListBox>(Find<QueueView>(window)!).Single(l => l.ContextMenu is not null);

    /// <summary>Yan paneldeki "Teknik ayrıntılar"ı açar: kodlayıcı, FFmpeg komutu ve günlük ancak o zaman çizilir.</summary>
    private static void OpenTechnicalDetails(Window window)
    {
        FindAll<Expander>(Find<QueueView>(window)!).Single(e => Equals(e.Header, Loc.T("Teknik ayrıntılar"))).IsExpanded = true;
        AvaloniaHost.Pump();
    }

    private void AssertNoErrors(string where)
    {
        var (binding, unhandled) = host.TakeErrors();
        Assert.True(unhandled.Count == 0, $"{where}: arayüzde istisna oluştu:\n" + string.Join("\n\n", unhandled.Select(e => e.ToString())));
        Assert.True(binding.Count == 0, $"{where}: bağlama hataları:\n" + string.Join("\n", binding));
    }

    /// <summary>
    /// Arka plandaki iş (ffprobe, ffmpeg, zamanlayıcı) bitene kadar arayüz iş parçacığını çalışır tutar:
    /// "await" sonrası devam eden kod bu iş parçacığına döner, test onu bekletirse hiç bitmez.
    /// </summary>
    private static void PumpUntil(Func<bool> done, int seconds, string what) =>
        Assert.True(AvaloniaHost.PumpUntil(done, TimeSpan.FromSeconds(seconds)), $"{what}: {seconds} sn içinde bitmedi.");

    /// <summary>İki resmin piksel değerlerinin ortalama farkı: 0 = aynı resim, 255 = tam zıttı.</summary>
    private static double Difference(Bitmap a, Bitmap b)
    {
        static byte[] Pixels(Bitmap bitmap)
        {
            // Çözülmüş resimler piksel başına 4 bayttır; iki resim aynı biçimde çözüldüğünden kanal sırası önemsizdir.
            var size = bitmap.PixelSize;
            var data = new byte[size.Width * size.Height * 4];
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try { bitmap.CopyPixels(new PixelRect(size), pin.AddrOfPinnedObject(), data.Length, size.Width * 4); }
            finally { pin.Free(); }
            return data;
        }

        Assert.Equal(a.Format, b.Format);
        var (x, y) = (Pixels(a), Pixels(b));
        Assert.Equal(x.Length, y.Length);
        long sum = 0;
        for (var i = 0; i < x.Length; i++) sum += Math.Abs(x[i] - y[i]);
        return (double)sum / x.Length;
    }

    [Fact]
    public void Tests_do_not_start_the_real_application()
    {
        // Açılış çalışsaydı testin açmadığı bir ana pencere durur, dil de Windows'a göre seçilmiş olurdu.
        // Her test kendi penceresini kapattığından, testler arasında açık pencere kalmamalıdır.
        host.Run(() =>
        {
            AvaloniaHost.Pump();
            Assert.Empty(host.OpenWindows.Select(w => w.GetType().Name + ": " + w.Title));
        });
        Assert.True(Loc.IsTurkish);
    }

    [Fact]
    public void Every_page_opens_with_data_and_reports_no_binding_errors()
    {
        var visited = new List<string>();
        var unnamed = new List<string>();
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
                    AvaloniaHost.Pump();
                }
                OpenTechnicalDetails(window);
                visited.Add("queue");

                // Tüm ayarlar (dosyaya özel)
                main.Queue.SelectedJob = rows[0];
                main.Queue.OpenSettingsCommand.Execute(null);
                AvaloniaHost.Pump();
                Assert.NotNull(Find<SettingsView>(window));
                visited.Add("settings");
                main.GoBack();
                AvaloniaHost.Pump();

                var expected = new Dictionary<string, Type>
                {
                    ["export"] = typeof(ExportView), ["presets"] = typeof(PresetsView),
                    ["history"] = typeof(HistoryView), ["settings"] = typeof(AppSettingsView), ["queue"] = typeof(QueueView)
                };
                foreach (var (key, view) in expected)
                {
                    main.SelectedNav = main.NavItems.First(n => n.Key == key);
                    AvaloniaHost.Pump();
                    Assert.True(FindAll<UserControl>(window).Any(view.IsInstanceOfType), $"“{key}” sayfası açılmadı.");
                    visited.Add(key);
                    // Ekran okuyucu her liste öğesini yazısıyla okumalı: içerik ToString() vermezse tür adını okur
                    // ("FFmpegBatchGui.App.ViewModels.JobViewModel", "NavItem { Key = … }").
                    unnamed.AddRange(FindAll<ListBoxItem>(window)
                        .Where(i => i.IsEffectivelyVisible)
                        .Select(i => (Type: i.Content?.GetType().Name, Name: ControlAutomationPeer.CreatePeerForElement(i).GetName()))
                        .Where(p => string.IsNullOrEmpty(p.Name) || p.Name.Contains("FFmpegBatchGui.") || p.Name.Contains(" { "))
                        .Select(p => $"{key}: {p.Type} → “{p.Name}”"));
                }

                void Go(string key)
                {
                    main.SelectedNav = main.NavItems.First(n => n.Key == key);
                    AvaloniaHost.Pump();
                }

                // Geçmiş: kayıtlar listelenir, her biri seçilince ayrıntı paneli dolar
                Go("history");
                Assert.Equal(3, main.History.Items.Count);
                foreach (var item in main.History.Items)
                {
                    main.History.Selected = item;
                    AvaloniaHost.Pump();
                }

                // Başka sayfaya gidip dönünce seçimler yerinde durmalı (eskiden sayfa değişimi seçimi siliyordu)
                var historyPick = main.History.Items[1];
                main.History.Selected = historyPick;
                Go("queue");
                main.Queue.SelectedJob = rows[1];
                AvaloniaHost.Pump();
                Go("settings");
                Go("queue");
                Assert.Same(rows[1], main.Queue.SelectedJob);
                Go("history");
                Assert.Equal(historyPick.Entry.Id, main.History.Selected?.Entry.Id);

                // Ön ayar düzenleme (yerleşik ön ayarın kopyası açılır)
                Go("presets");
                Assert.NotNull(main.Presets.Selected);
                main.Presets.EditCommand.Execute(null);
                AvaloniaHost.Pump();
                Assert.NotNull(Find<SettingsView>(window));
                visited.Add("preset-edit");
                main.GoBack();

                // Bildirim bandı
                main.ShowBanner("Deneme bildirimi", BannerKind.Warning, "Geri al", () => { });
                AvaloniaHost.Pump();
            }
            finally { window.Close(); }
        });

        AssertNoErrors("Sayfalar");
        Assert.Equal(8, visited.Count);
        Assert.True(unnamed.Count == 0, "Ekran okuyucu adı olmayan liste öğeleri:\n" + string.Join("\n", unnamed.Distinct()));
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
                AvaloniaHost.Pump();
                var list = JobList(window);
                var menu = list.ContextMenu!;

                // Menüyü gerçekten aç: şablon ya da bağlama hatası varsa toplanır
                menu.Open(list);
                AvaloniaHost.Pump();

                // Bağlama çözülemezse komut boş kalır: öğe tıklanır ama hiçbir şey olmaz.
                void Check(object? command, string label)
                {
                    total++;
                    if (command is null) missing.Add(label);
                }
                foreach (var item in menu.Items.OfType<MenuItem>())
                    Check(item.Command, item.Header?.ToString() ?? "?");
                foreach (var binding in list.KeyBindings)
                    Check(binding.Command, $"kısayol {binding.Gesture}");

                menu.Close();
                AvaloniaHost.Pump();
            }
            finally { window.Close(); }
        });

        AssertNoErrors("Sağ tık menüsü");
        Assert.True(total >= 18, $"Menü ve kısayollar beklenenden az: {total} öğe.");
        Assert.True(missing.Count == 0, "Komutu boş kalan öğeler: " + string.Join(", ", missing));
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
                var list = JobList(window);
                var selected = list.SelectedItems!;
                selected.Clear();
                selected.Add(rows[3]);
                selected.Add(rows[4]);
                AvaloniaHost.Pump();

                main.Queue.MoveCommand.Execute("top");
                AvaloniaHost.Pump();

                Assert.Equal(["bitti.mp4", "okunamadi.mkv", "hazir.mp4", "suruyor.mp4", "sorunlu.mp4"], main.Queue.Jobs.Select(j => j.FileName));
                // Kuyruk motoru sıradaki işi bu değere göre seçer
                Assert.Equal([0d, 1d, 2d, 3d, 4d], main.Queue.Jobs.Select(j => j.Job.QueuePosition));
                Assert.Equal([rows[3], rows[4]], list.SelectedItems!.Cast<JobViewModel>().OrderBy(j => main.Queue.Jobs.IndexOf(j)));

                main.Queue.MoveCommand.Execute("down");
                AvaloniaHost.Pump();
                Assert.Equal(["hazir.mp4", "bitti.mp4", "okunamadi.mkv", "suruyor.mp4", "sorunlu.mp4"], main.Queue.Jobs.Select(j => j.FileName));
                Assert.Equal(2, list.SelectedItems!.Count);

                // Süzgeç açıkken de seçim korunur (taşıma, görünümde "çıkar + ekle" olarak işlenir)
                main.Queue.SelectedFilter = main.Queue.Filters.First(f => f.Key == "err");
                AvaloniaHost.Pump();
                list.SelectedItems!.Clear();
                list.SelectedItems!.Add(rows[4]);
                AvaloniaHost.Pump();
                main.Queue.MoveCommand.Execute("bottom");
                AvaloniaHost.Pump();
                Assert.Equal("okunamadi.mkv", main.Queue.Jobs[^1].FileName);
                Assert.Equal([rows[4]], list.SelectedItems!.Cast<JobViewModel>());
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
                var list = JobList(window);
                ListBoxItem Container(JobViewModel row) => Assert.IsType<ListBoxItem>(list.ContainerFromItem(row));
                Point Inside(JobViewModel row, double fraction) =>
                    Container(row).TranslatePoint(new Point(40, Container(row).Bounds.Height * fraction), list)!.Value;
                (ListBoxItem, bool)? Target(JobViewModel row, bool after) => (Container(row), after);

                // İmleç satırın üst yarısındaysa önüne, alt yarısındaysa arkasına; son satırın altındaki boşluk "en sona"
                Assert.Equal(Target(rows[2], false), view.DropTargetAt(Inside(rows[2], 0.25)));
                Assert.Equal(Target(rows[2], true), view.DropTargetAt(Inside(rows[2], 0.75)));
                Assert.Equal(Target(rows[0], false), view.DropTargetAt(Inside(rows[0], 0.1)));
                // Listenin alt kenarı değil, son satırın altı: pencere küçükse son satır liste kenarından taşar.
                var below = Inside(rows[4], 1);
                Assert.Equal(Target(rows[4], true), view.DropTargetAt(new Point(below.X, below.Y + 6)));

                // Tek satır en başa
                Assert.True(main.Queue.MoveRows([rows[4]], rows[0], after: false));
                AvaloniaHost.Pump();
                Assert.Equal(["okunamadi.mkv", "hazir.mp4", "suruyor.mp4", "sorunlu.mp4", "bitti.mp4"], main.Queue.Jobs.Select(j => j.FileName));
                Assert.Equal([0d, 1d, 2d, 3d, 4d], main.Queue.Jobs.Select(j => j.Job.QueuePosition));   // kuyruk motorunun okuduğu sıra
                Assert.Equal([rows[4]], list.SelectedItems!.Cast<JobViewModel>());
                Assert.Same(rows[4], main.Queue.SelectedJob);

                // Aralarında başka satır olan iki satır birlikte, kendi sıralarını koruyarak
                Assert.True(main.Queue.MoveRows([rows[2], rows[0]], rows[3], after: true));
                AvaloniaHost.Pump();
                Assert.Equal(["okunamadi.mkv", "suruyor.mp4", "bitti.mp4", "hazir.mp4", "sorunlu.mp4"], main.Queue.Jobs.Select(j => j.FileName));
                Assert.Equal([rows[0], rows[2]], list.SelectedItems!.Cast<JobViewModel>().OrderBy(j => main.Queue.Jobs.IndexOf(j)));

                // Zaten durduğu yere bırakmak hiçbir şeyi değiştirmez (kuyruk boşuna kaydedilmez)
                Assert.False(main.Queue.MoveRows([rows[1]], rows[1], after: false));
                Assert.False(main.Queue.MoveRows([rows[3]], rows[1], after: true));
                Assert.False(main.Queue.MoveRows([rows[0], rows[2]], rows[2], after: false));

                // Süzgeç açıkken yer, görünen listeye göre değil asıl kuyruğa göre hesaplanır
                main.Queue.SelectedFilter = main.Queue.Filters.First(f => f.Key == "err");
                AvaloniaHost.Pump();
                Assert.True(main.Queue.MoveRows([rows[2]], rows[4], after: false));
                AvaloniaHost.Pump();
                Assert.Equal(["sorunlu.mp4", "okunamadi.mkv", "suruyor.mp4", "bitti.mp4", "hazir.mp4"], main.Queue.Jobs.Select(j => j.FileName));
                Assert.Equal([rows[2]], list.SelectedItems!.Cast<JobViewModel>());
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
    public void With_nothing_selected_format_choices_apply_to_every_file_but_removal_needs_a_selection()
    {
        host.Run(() =>
        {
            using var services = NewServices("hepsi");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var editable = rows.Where(r => r.CanEdit).ToList();
            Assert.True(editable.Count >= 2);
            var unused = main.Queue.Presets.Where(p => rows.All(r => !ReferenceEquals(r.Job.Preset, p))).Take(2).ToList();

            // Seçim yok: yan paneldeki ön ayar listedeki düzenlenebilir bütün dosyalara uygulanır
            main.Queue.ClearSelectionCommand.Execute(null);
            Assert.True(main.Queue.IsAllFiles);
            main.Queue.SelectedPreset = unused[0];
            Assert.All(editable, r => Assert.Same(unused[0], r.Job.Preset));

            // Geri alınamayan iş seçim ister: seçim yokken Sil hiçbir dosyayı kaldırmaz
            main.Queue.RemoveSelectedCommand.Execute(null);
            Assert.Equal(rows.Count, main.Queue.Jobs.Count);

            // Tek dosya seçiliyken yalnızca o değişir
            main.Queue.SelectedJob = editable[0];
            Assert.False(main.Queue.IsAllFiles);
            main.Queue.SelectedPreset = unused[1];
            Assert.Same(unused[1], editable[0].Job.Preset);
            Assert.All(editable.Skip(1), r => Assert.Same(unused[0], r.Job.Preset));

            // Seçim kalkınca dosyalar artık farklı ön ayarlarda: liste boş kalır, kalite kartları gizlenir
            main.Queue.ClearSelectionCommand.Execute(null);
            Assert.Null(main.Queue.SelectedPreset);
            Assert.True(main.Queue.IsMixedPresets);
            Assert.False(main.Queue.ShowQuality);
        });
        AssertNoErrors("Tüm dosyalar");
    }

    [Fact]
    public void Detailed_settings_on_the_main_screen_write_one_change_to_every_target_file()
    {
        host.Run(() =>
        {
            using var services = NewServices("ayrintili");
            var main = new MainViewModel(services);
            var rows = Fill(main.Queue, services);
            var editable = rows.Where(r => r.CanEdit).ToList();
            Assert.True(editable.Count >= 2);
            var window = Show(main);
            try
            {
                SettingItemViewModel Row(string label) => main.Queue.Editor.Sections.SelectMany(s => s.All).First(i => i.Label == label);
                void Pick(string label, object? value) => Row(label).SelectedOption = Row(label).Options.First(o => Equals(o.Value, value));

                // Dosyalar birbirinden farklı: toplu değişiklik yalnızca değiştirilen ayarı yazmalı, gerisini ezmemeli
                main.Queue.ClearSelectionCommand.Execute(null);
                editable[0].Job.Settings.Audio.BitrateKbps = 192;
                editable[1].Job.Settings.Audio.BitrateKbps = 96;

                // Seçim yok: çözünürlük düzenlenebilir bütün dosyalara yazılır
                Pick("Çözünürlük", 720);
                Assert.All(editable, r => Assert.Equal(720, r.Job.Settings.Picture.MaxHeight));
                Assert.All(editable, r => Assert.True(r.Job.IsCustomized));
                Assert.Equal(192, editable[0].Job.Settings.Audio.BitrateKbps);
                Assert.Equal(96, editable[1].Job.Settings.Audio.BitrateKbps);

                // Tek dosya seçiliyken yalnızca o değişir; panel seçili dosyanın değerini gösterir
                main.Queue.SelectedJob = editable[1];
                Pick("Çözünürlük", 480);
                Assert.Equal(480, editable[1].Job.Settings.Picture.MaxHeight);
                Assert.Equal(720, editable[0].Job.Settings.Picture.MaxHeight);
                main.Queue.SelectedJob = editable[0];
                Assert.Equal(720, Row("Çözünürlük").SelectedOption!.Value);

                // Ekrandaki panel, seçili bölümün satırlarını çizer
                AvaloniaHost.Pump();
                var list = FindAll<ItemsControl>(Find<QueueView>(window)!).Single(i => AutomationProperties.GetName(i) == "Ayrıntılı ayarlar");
                Assert.True(list.ItemCount > 0);
                Assert.Equal(main.Queue.Editor.SelectedSection!.Visible.Count, list.ItemCount);

                // Satırdaki × düğmesi seçime bakmadan yalnızca o dosyayı kaldırır
                main.Queue.ClearSelectionCommand.Execute(null);
                main.Queue.RemoveJobCommand.Execute(editable[1]);
                Assert.DoesNotContain(editable[1], main.Queue.Jobs);
                Assert.Equal(rows.Count - 1, main.Queue.Jobs.Count);
            }
            finally { window.Close(); }
        });
        AssertNoErrors("Ayrıntılı ayarlar");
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
                AvaloniaHost.Pump();
                var expander = FindAll<Expander>(window).Single(e => Equals(e.Header, "Medya ayrıntıları"));
                Assert.True(expander.IsVisible);
                Assert.False(expander.IsExpanded);          // kapalı başlar: yan panel kalabalıklaşmasın

                main.Queue.ShowDetails = true;
                AvaloniaHost.Pump();
                Assert.True(expander.IsExpanded);
                var list = FindAll<ItemsControl>(expander).Single(i => AutomationProperties.GetName(i) == "Medya ayrıntıları listesi");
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
                AvaloniaHost.Pump();
                Assert.True(expander.IsExpanded);
                Assert.Same(rows[3].Details, list.ItemsSource);
                // İlerleme ve durum değişiklikleri listeyi baştan kurdurmaz
                var before = rows[3].Details;
                rows[3].Job.Progress = 0.5;
                rows[3].Refresh();
                Assert.Same(before, rows[3].Details);

                // Analiz edilemeyen dosyada gösterilecek ayrıntı yoktur
                main.Queue.SelectedJob = rows[4];
                AvaloniaHost.Pump();
                Assert.False(expander.IsVisible);
                Assert.Empty(rows[4].Details);

                // Analiz sonradan biterse ayrıntılar gelir
                rows[4].Job.Media = FFprobeParser.Parse(rows[4].Job.SourcePath, VideoJson);
                AvaloniaHost.Pump();
                Assert.True(expander.IsVisible);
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
                AvaloniaHost.Pump();
                var page = Assert.IsType<SettingsViewModel>(Find<SettingsView>(window)!.DataContext);

                SettingItemViewModel? Row(string label) => page.Sections.SelectMany(s => s.Visible).FirstOrDefault(i => i.Label == label);
                void Pick(string label, object value)
                {
                    var row = Row(label) ?? throw new InvalidOperationException($"“{label}” satırı görünmüyor.");
                    row.SelectedOption = row.Options.First(o => Equals(o.Value, value));
                    AvaloniaHost.Pump();
                }

                // Kaynaktaki parçalar özet kartında yazar: "Dile göre" seçiminde ne yazılacağını gösterir.
                Assert.Contains("Altyazı: Türkçe (tr)", page.TracksText);

                // Filigran: dosya seçilmeden yalnızca dosya satırı, seçilince konum ve boyut satırları
                Assert.NotNull(Row("Logo dosyası"));
                Assert.Null(Row("Konum"));
                Row("Logo dosyası")!.TextValue = "C:\\Logolar\\kanal.png";
                AvaloniaHost.Pump();
                Assert.NotNull(Row("Konum"));
                Assert.NotNull(Row("Görünürlük"));
                Assert.Contains("movie=", page.CommandPreview);
                Row("Boyut")!.SliderValue = 25;
                AvaloniaHost.Pump();
                Row("Logo dosyası")!.ClearCommand.Execute(null);
                AvaloniaHost.Pump();
                Assert.Null(Row("Konum"));
                Assert.DoesNotContain("movie=", page.CommandPreview);

                // Dile göre ses seçimi
                Assert.Null(Row("Ses dilleri"));
                Pick("Ses parçaları", AudioTrackSelection.ByLanguage);
                Row("Ses dilleri")!.TextValue = "tr";
                AvaloniaHost.Pump();
                Assert.Contains(page.Warnings, w => w.Contains("“tr” dilinde ses yok")); // örnek dosyanın sesi dilsiz

                // Hız, kırpma, ses düzeyi
                Pick("Hız", 2.0);
                Pick("Orana göre kırp", "9:16");
                Pick("Ses düzeyi", 6.0);
                Row("Soldan kırp")!.NumberText = "40";
                AvaloniaHost.Pump();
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
                AvaloniaHost.Pump();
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
                AvaloniaHost.Pump();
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
                var list = JobList(window);
                void Pick(params JobViewModel[] picked)
                {
                    list.SelectedItems!.Clear();
                    foreach (var row in picked) list.SelectedItems!.Add(row);
                    AvaloniaHost.Pump();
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
                AvaloniaHost.Pump();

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
                Assert.Equal([merged], list.SelectedItems!.Cast<JobViewModel>());

                // Tüm ayarlar ekranı parçaları ve birleştirme biçimini yazar
                main.Queue.OpenSettingsCommand.Execute(null);
                AvaloniaHost.Pump();
                var page = Assert.IsType<SettingsViewModel>(Find<SettingsView>(window)!.DataContext);
                Assert.Contains("Birleştirme: 2 dosya, aynı biçimde", page.TracksText);
                Assert.Contains("2. bitti.mp4", page.TracksText);
                main.GoBack();
                AvaloniaHost.Pump();

                // Dışa aktarma önizlemesi birleşik adı gösterir
                main.SelectedNav = main.NavItems.First(n => n.Key == "export");
                AvaloniaHost.Pump();
                Assert.Contains("hazir_birlesik", main.Export.Preview[0].Output);
                main.SelectedNav = main.NavItems.First(n => n.Key == "queue");
                AvaloniaHost.Pump();

                // Ayır: dosyalar eski yerlerine, işin ayarlarıyla ayrı satırlar olarak döner
                main.Queue.SplitSelectedCommand.Execute(null);
                AvaloniaHost.Pump();
                Assert.Equal(["hazir.mp4", "bitti.mp4", "suruyor.mp4", "sorunlu.mp4", "okunamadi.mkv"], main.Queue.Jobs.Select(j => j.FileName));
                Assert.All(main.Queue.Jobs.Take(2), j => Assert.Equal(JobStatus.Ready, j.Job.Status));
                Assert.All(main.Queue.Jobs.Take(2), j => Assert.Equal(720, j.Job.Settings.Picture.MaxHeight));
                Assert.False(main.Queue.IsMergedSelected);
                Assert.Equal(2, list.SelectedItems!.Count);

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
                AvaloniaHost.Pump();
                Assert.Same(main.Queue, main.CurrentPage);
                Assert.Contains("analiz edilmiş olması gerekir", main.BannerText);

                main.Queue.SelectedJob = rows[0];
                main.Queue.OpenPreviewCommand.Execute(null);
                var page = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                AvaloniaHost.Pump();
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
                Assert.False(view.FindControl<ScrollViewer>("Scroller")!.IsVisible);
                Assert.Contains(FindAll<TextBlock>(view), text => text.Text == page.Status && text.IsEffectivelyVisible);

                // Düğmeler: gerçek boyut ve yenile kare yokken de bir şey bozmaz
                var toggle = view.FindControl<ToggleSwitch>("ActualSize")!;
                toggle.IsChecked = true;
                AvaloniaHost.Pump();
                toggle.IsChecked = false;
                view.Split = 0.3;
                AvaloniaHost.Pump();
                Assert.True(page.RenderCommand.CanExecute(null));

                page.BackCommand.Execute(null);
                AvaloniaHost.Pump();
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
                AvaloniaHost.Pump();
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
                AvaloniaHost.Pump();
                var view = Find<PreviewView>(window)!;
                var scroller = view.FindControl<ScrollViewer>("Scroller")!;
                Assert.False(scroller.IsVisible);             // kare gelene kadar yalnızca "kodlanıyor" yazısı

                PumpUntil(() => !page.IsBusy, 180, "İlk önizleme");
                Assert.True(page.HasFrames, "Önizleme oluşmadı: " + page.Status);
                Assert.Equal("", page.Status);
                var before = Assert.IsAssignableFrom<Bitmap>(page.Before);
                var after = Assert.IsAssignableFrom<Bitmap>(page.After);
                Assert.Equal(new PixelSize(640, 360), after.PixelSize);
                Assert.Equal(new PixelSize(640, 360), before.PixelSize);
                Assert.StartsWith("640×360 · bu sahnede görüntü ≈ ", page.Info);
                Assert.EndsWith(" kbps · x264 · işlemci · CRF 20", page.Info);

                // Ekranda: iki resim üst üste, aynı boyutta; çıktı yalnızca çizginin sağında görünür
                var stage = view.FindControl<Panel>("Stage")!;
                var beforeImage = view.FindControl<Image>("BeforeImage")!;
                var afterImage = view.FindControl<Image>("AfterImage")!;
                var divider = view.FindControl<Panel>("Divider")!;
                Assert.True(scroller.IsVisible);
                Assert.Same(before, beforeImage.Source);
                Assert.Same(after, afterImage.Source);
                var (width, height) = (stage.Bounds.Width, stage.Bounds.Height);
                Assert.True(width > 100 && height > 50, $"Karşılaştırma alanı boş: {width}×{height}");
                Assert.InRange(width / height, 640.0 / 360 - 0.02, 640.0 / 360 + 0.02);     // sığdırırken oran korunur
                // İki resim de alanı doldurur (yuvarlama payı: bir piksel), yani çizginin iki yanı aynı ölçektedir
                foreach (var image in new[] { beforeImage, afterImage })
                {
                    Assert.InRange(image.Bounds.Width, width - 1.5, width + 0.01);
                    Assert.InRange(image.Bounds.Height, height - 1.5, height + 0.01);
                }
                Assert.Null(beforeImage.Clip);

                Rect Shown() => Assert.IsType<RectangleGeometry>(afterImage.Clip).Rect;
                Assert.Equal(0.5, view.Split);
                Assert.Equal(Math.Round(width / 2), Shown().X);
                Assert.Equal(width, Shown().Right, 3);
                Assert.Equal(height, Shown().Height, 3);
                view.Split = 0.25;
                Assert.Equal(Math.Round(width * 0.25), Shown().X);
                Assert.Equal(Shown().X - divider.Width / 2, divider.Margin.Left);
                view.Split = 7;                                   // sınırın dışına sürüklenirse kenarda kalır
                Assert.Equal(1, view.Split);
                Assert.Equal(0, Shown().Width);
                view.Split = -3;
                Assert.Equal(0, Shown().X);
                Assert.Equal(width, Shown().Width, 3);
                view.Split = 0.5;

                // Gerçek boyut: bir resim pikseli bir ekran pikseli (ekran ölçeği ne olursa olsun), çizgi yerinde kalır
                var toggle = view.FindControl<ToggleSwitch>("ActualSize")!;
                var scale = TopLevel.GetTopLevel(view)!.RenderScaling;
                toggle.IsChecked = true;
                AvaloniaHost.Pump();
                Assert.InRange(afterImage.Bounds.Width * scale, 639, 641);
                Assert.InRange(afterImage.Bounds.Height * scale, 359, 361);
                Assert.InRange(beforeImage.Bounds.Width * scale, 639, 641);
                Assert.Equal(ScrollBarVisibility.Auto, scroller.HorizontalScrollBarVisibility);
                Assert.Equal(ScrollBarVisibility.Auto, scroller.VerticalScrollBarVisibility);
                Assert.Equal(Math.Round(stage.Bounds.Width / 2), Shown().X);
                toggle.IsChecked = false;
                AvaloniaHost.Pump();
                Assert.True(double.IsNaN(afterImage.Width) && afterImage.Stretch == Stretch.Uniform);
                Assert.Equal(ScrollBarVisibility.Disabled, scroller.HorizontalScrollBarVisibility);
                Assert.InRange(stage.Bounds.Width / stage.Bounds.Height, 640.0 / 360 - 0.02, 640.0 / 360 + 0.02);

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
                var second = Assert.IsAssignableFrom<Bitmap>(page.Before);
                Assert.Same(second, beforeImage.Source);

                // İki yarı aynı anı gösterir: kaynak karesi kodlanmış kareye, 1,5 sn önceki kaynak karesinden çok daha yakındır
                var same = Difference(before, after);
                var other = Difference(before, second);
                Assert.True(same < other / 2, $"Kaynak ile çıktı aynı kare değil gibi: fark {same:0.00}, başka anla fark {other:0.00}.");
                Assert.True(Difference(second, (Bitmap)page.After!) < other / 2, "İkinci önizlemede kaynak ile çıktı aynı kare değil.");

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
                AvaloniaHost.Pump();
                Assert.True(window.IsVisible);
                Assert.False(window.IsInTray);
                window.WindowState = WindowState.Normal;
                AvaloniaHost.Pump();

                // Ayar açık: küçültünce gizlenir, ilk seferde nerede olduğunu söyler; simgeye tıklamak geri getirir
                main.AppSettings.MinimizeToTray = true;
                window.WindowState = WindowState.Minimized;
                AvaloniaHost.Pump();
                Assert.False(window.IsVisible);
                Assert.True(window.IsInTray);
                Assert.Equal("FFmpeg Batch GUI tepside", Assert.Single(toasts).Title);
                Assert.True(toasts[0].EvenWhenActive);
                window.RestoreFromTray();
                AvaloniaHost.Pump();
                Assert.True(window.IsVisible);
                Assert.False(window.IsInTray);
                Assert.Equal(WindowState.Normal, window.WindowState);

                // İkinci gizlemede aynı ipucu yinelenmez
                window.WindowState = WindowState.Minimized;
                AvaloniaHost.Pump();
                Assert.False(window.IsVisible);
                Assert.Single(toasts);
                window.RestoreFromTray();
                AvaloniaHost.Pump();

                // Simge kapatılırsa (ayar) pencere artık gizlenmez: geri getirecek bir şey kalmazdı
                main.AppSettings.ShowTrayIcon = false;
                Assert.False(tray.IsVisible);
                window.WindowState = WindowState.Minimized;
                AvaloniaHost.Pump();
                Assert.True(window.IsVisible);
                window.WindowState = WindowState.Normal;
                main.AppSettings.ShowTrayIcon = true;
                Assert.True(tray.IsVisible);
                AvaloniaHost.Pump();

                // Dönüştürme sürerken kapatmak: ayar açıksa pencere kapanmaz, tepsiye gider (onay penceresi açılmaz)
                main.AppSettings.CloseToTray = true;
                main.Queue.IsRunning = true;
                Assert.True(main.CloseToTray && window.TrayAvailable());   // değilse Close() onay penceresi açar ve test takılır
                window.Close();
                AvaloniaHost.Pump();
                Assert.False(window.IsVisible);
                Assert.True(window.IsInTray);
                Assert.Contains(window, host.OpenWindows);                  // pencere yok edilmedi
                window.RestoreFromTray();
                AvaloniaHost.Pump();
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
            var app = Application.Current!;
            try
            {
                static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
                void Go(string key)
                {
                    main.SelectedNav = main.NavItems.First(n => n.Key == key);
                    AvaloniaHost.Pump();
                }

                var settings = main.AppSettings;
                var (darkText, lightText) = (Color.FromRgb(0xF2, 0xF2, 0xF4), Color.FromRgb(0x1A, 0x1A, 0x1E));

                // Açılış: koyu
                Assert.True(AppTheme.IsDark);
                Assert.Equal(ThemeChoice.Dark, settings.SelectedTheme?.Value);
                Assert.Equal(darkText, ColorOf(window.Foreground));
                var darkShell = ColorOf(window.Background);

                // Ayarlar sayfasındaki seçiciden "Açık"
                Go("settings");
                Assert.Equal(["Koyu", "Açık", "Windows ile aynı"], settings.ThemeOptions.Select(o => o.Label));
                var picker = FindAll<ListBox>(window).Single(l => ReferenceEquals(l.ItemsSource, settings.ThemeOptions));
                Assert.Equal(0, picker.SelectedIndex);
                picker.SelectedIndex = 1;
                AvaloniaHost.Pump();

                // Aynı pencere, yeniden açılmadan, açık renklere geçti; seçim kaydedildi
                Assert.False(AppTheme.IsDark);
                Assert.Equal(ThemeVariant.Light, app.ActualThemeVariant);
                Assert.Equal(lightText, ColorOf(window.Foreground));
                Assert.NotEqual(darkShell, ColorOf(window.Background));
                Assert.Equal(Color.FromRgb(0xF3, 0xF3, 0xF6), ColorOf(window.Background));
                Assert.Equal(ThemeChoice.Light, services.Settings.Theme);
                Assert.Equal(ThemeChoice.Light, services.Store.Load("settings.json", () => new AppSettings()).Theme);
                // Sayfadaki bir başlık da (stilden okunan renk) değişti
                var title = FindAll<TextBlock>(Find<AppSettingsView>(window)!).First(text => text.Text == "Ayarlar");
                Assert.Equal(lightText, ColorOf(title.Foreground));

                // Açık temada her sayfa: kuyruk (her durumdan satır), dosya ayarları, önizleme, öteki sayfalar, bildirim bandı
                Go("queue");
                foreach (var row in rows)
                {
                    main.Queue.SelectedJob = row;
                    AvaloniaHost.Pump();
                }
                main.Queue.SelectedJob = rows[0];
                main.Queue.OpenSettingsCommand.Execute(null);
                AvaloniaHost.Pump();
                Assert.NotNull(Find<SettingsView>(window));
                main.GoBack();
                AvaloniaHost.Pump();

                main.Queue.OpenPreviewCommand.Execute(null);
                var page = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                AvaloniaHost.Pump();
                PumpUntil(() => !page.IsBusy, 60, "Açık temada önizleme");
                // Açıklama kutusu her temada koyudur; yazısı da paletten değil, hep açık renktir
                var status = FindAll<TextBlock>(Find<PreviewView>(window)!).First(text => text.Text == page.Status && text.IsEffectivelyVisible);
                Assert.Equal(Color.FromRgb(0xE4, 0xE4, 0xE8), ColorOf(status.Foreground));
                main.GoBack();
                AvaloniaHost.Pump();

                foreach (var key in new[] { "export", "presets", "history", "settings" }) Go(key);
                main.ShowBanner("Deneme bildirimi", BannerKind.Warning, "Geri al", () => { });
                AvaloniaHost.Pump();

                // "Windows ile aynı": tema seçimi Avalonia'ya bırakılır, o da Windows'un ayarını izler
                picker.SelectedIndex = 2;
                AvaloniaHost.Pump();
                Assert.Equal(ThemeChoice.System, services.Settings.Theme);
                Assert.Equal(ThemeVariant.Default, app.RequestedThemeVariant);

                // Yeniden koyu: her şey ilk haline döner
                picker.SelectedIndex = 0;
                AvaloniaHost.Pump();
                Assert.True(AppTheme.IsDark);
                Assert.Equal(ThemeVariant.Dark, app.ActualThemeVariant);
                Assert.Equal(darkText, ColorOf(window.Foreground));
                Assert.Equal(darkShell, ColorOf(window.Background));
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
                    AvaloniaHost.Pump();
                    var view = Find<AppSettingsView>(window)!;
                    var toggle = FindAll<ToggleSwitch>(view).Single(c => AutomationProperties.GetName(c) == "Sağ tık menüsüne ekle");

                    Assert.False(toggle.IsChecked);
                    toggle.IsChecked = true;
                    AvaloniaHost.Pump();
                    Assert.Equal(ExplorerMenuState.On, explorer.State);
                    Assert.Equal("", main.AppSettings.ExplorerMenuNote);

                    toggle.IsChecked = false;
                    AvaloniaHost.Pump();
                    Assert.Equal(ExplorerMenuState.Off, explorer.State);

                    // Menü başka bir kopyaya bağlıyken anahtar kapalı görünür ve nedeni yazar; açınca bu kopyaya bağlanır
                    new ExplorerMenu(root, @"D:\Baska\FFmpegBatchGui.exe").Register();
                    Assert.False(main.AppSettings.ExplorerMenuOn);
                    Assert.Contains(@"D:\Baska\FFmpegBatchGui.exe", main.AppSettings.ExplorerMenuNote);
                    main.AppSettings.ExplorerMenuOn = true;
                    AvaloniaHost.Pump();
                    Assert.Equal(ExplorerMenuState.On, explorer.State);
                    Assert.True(toggle.IsChecked);
                    Assert.Equal("", main.AppSettings.ExplorerMenuNote);

                    // Sürüm satırı derlemenin sürüm numarasını taşır (elle yazılmış sabit bir metin değil)
                    Assert.Matches(@"^FFmpeg Batch GUI \d+\.\d+\.\d+", main.AppSettings.AppVersion);
                    Assert.Contains(FindAll<TextBlock>(view), text => text.Inlines?.OfType<Run>().Any(run => run.Text == main.AppSettings.AppVersion) == true);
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
    private static IEnumerable<string?> VisibleTexts(Visual root)
    {
        static IEnumerable<string?> MenuTexts(IEnumerable<object?> items)
        {
            foreach (var item in items.OfType<MenuItem>())
            {
                if (item.Header is string header) yield return header;
                if (ToolTip.GetTip(item) is string tip) yield return tip;
                foreach (var deeper in MenuTexts(item.Items)) yield return deeper;
            }
        }

        foreach (var node in root.GetVisualDescendants().Prepend(root))
        {
            switch (node)
            {
                case TextBlock block:
                    yield return block.Text;
                    foreach (var run in block.Inlines?.OfType<Run>() ?? []) yield return run.Text;
                    break;
                case TextBox box:
                    yield return box.Text;
                    yield return box.PlaceholderText;
                    break;
                case HeaderedContentControl { Header: string header }: yield return header; break;
                case HeaderedItemsControl { Header: string header }: yield return header; break;
            }
            if (node is ContentControl { Content: string content }) yield return content;
            if (node is ComboBox combo)
            {
                foreach (var item in combo.Items)
                {
                    if (item is string text) { yield return text; continue; }
                    foreach (var property in item!.GetType().GetProperties().Where(p => p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0))
                        if (property.GetValue(item) is string value) yield return value;
                }
            }
            if (node is not Control control) continue;
            if (ToolTip.GetTip(control) is string tooltip) yield return tooltip;
            yield return AutomationProperties.GetName(control);
            if (control.ContextMenu is { } menu)
                foreach (var text in MenuTexts(menu.Items)) yield return text;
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
            AvaloniaHost.Pump();
            var before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
            // Uygulamanın açılışta yaptığı: dil, ilk pencere kurulmadan önce bir kez seçilir (Program.Main)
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
                        AvaloniaHost.Pump();
                        foreach (var text in VisibleTexts(window).OfType<string>().Where(t => t.Length > 0)) shown.Add(text);
                    }
                    void Go(string key)
                    {
                        main.SelectedNav = main.NavItems.First(n => n.Key == key);
                        Collect();
                    }

                    // Kuyruk: her durumdan satır ve her biri için yan panel
                    Collect();
                    foreach (var row in rows)
                    {
                        main.Queue.SelectedJob = row;
                        Collect();
                    }
                    OpenTechnicalDetails(window);
                    Collect();

                    // Dosyaya özel ayarlar: basit ve uzman kip
                    main.Queue.SelectedJob = rows[0];
                    main.Queue.OpenSettingsCommand.Execute(null);
                    Collect();
                    var settings = Assert.IsType<SettingsViewModel>(Find<SettingsView>(window)!.DataContext);
                    settings.ExpertMode = !settings.ExpertMode;
                    Collect();
                    main.GoBack();
                    AvaloniaHost.Pump();

                    // Önizleme: kaynak dosya diskte olmadığından kare gelmez, nedeni yazar
                    main.Queue.SelectedJob = rows[0];
                    main.Queue.OpenPreviewCommand.Execute(null);
                    var preview = Assert.IsType<PreviewViewModel>(main.CurrentPage);
                    PumpUntil(() => !preview.IsBusy, 60, "İngilizce önizleme");
                    Collect();
                    preview.BackCommand.Execute(null);
                    AvaloniaHost.Pump();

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

        Assert.Equal(["Queue", "Save location", "Presets", "History", "Settings"], nav);
        Assert.True(shown.Count > 200, $"Yalnızca {shown.Count} yazı toplandı; tarama bozulmuş olabilir.");
        // Her yoldan gelen yazıdan birer örnek: XAML'deki metin, düğme içeriği, ipucu, ekran okuyucu adı, başlık,
        // sağ tık menüsü, görünüm modeli ve çekirdekteki tablo
        foreach (var expected in new[]
                 {
                     "Appearance", "Language", "Same as Windows", "Dark", "Light", "Add files", "Start converting", "Save to", "Convert now", "Back",
                     "Add to the right-click menu", "Media details", "Remove from the queue", "Clear history", "Ready", "Expert", "Show window"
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
}
