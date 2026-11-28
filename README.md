# FFmpeg Batch GUI

FFmpeg tabanlı, Windows için toplu video / ses dönüştürücü. Sade bir kuyruk ekranı; ihtiyaç olduğunda **her FFmpeg ayarına** ulaşılan “Tüm ayarlar” ekranı.

- **WPF + .NET 10**, MVVM (CommunityToolkit.Mvvm), Windows 11 Fluent teması, uygulamaya gömülü başlık çubuğu, Mica, Snap Layouts
- **FFmpeg ayrı süreç olarak** çalışır: FFmpeg çökse de uygulama çökmez, FFmpeg sürümü exe değiştirilerek güncellenir, GPL kod uygulamaya bağlanmaz

## Özellikler

| | |
|---|---|
| Kuyruk | Sürükle bırak, klasör tarama (alt klasörler), ffprobe analizi, küçük resim, süzgeçler, çoklu seçim, sağ tık menüsü, kalıcı kuyruk (kapanıp açılınca geri gelir) |
| Hızlı ayarlar | Ön ayar seçimi, 4 isimli kalite seviyesi (her biri tahmini boyutla), boyut karşılaştırması, kullanılacak kodlayıcı, komut önizleme |
| Tüm ayarlar | 50+ ayar, şemadan üretilir; **Basit / Uzman** modu; arama FFmpeg bayrak adlarıyla da çalışır (`keyint`, `loudnorm`, `-bf`); her satırda karşılık gelen bayrak; canlı komut ve uyarılar |
| Kodlayıcılar | NVENC, Quick Sync, AMF, x264, x265, SVT-AV1, libvpx-VP9, ProRes, FFV1, kopyalama. Donanım kodlayıcıları açılışta **tek karelik deneme kodlamasıyla doğrulanır** |
| Kalite | Sabit kalite (CRF/CQ), ortalama bit hızı, **hedef boyut** (iki geçiş), 10-bit, HDR koruma, HDR → SDR ton eşleme |
| Görüntü | Ölçekleme, kare hızı sınırı, **otomatik siyah bant kırpma** (5 noktadan cropdetect), döndürme, deinterlace, gürültü azaltma |
| Ses | AAC/Opus/MP3/FLAC/PCM/kopya, kanal indirme, **iki geçişli loudnorm** (EBU R128) |
| Altyazı | Koru (kapsayıcıya uygun codec'e çevrilir; PGS MP4'e yazılmaz), kaldır, videoya yak, yanındaki .srt/.ass'ı ekle |
| Dışa aktarma | Kaynağın yanına / tek klasör / klasör yapısını koru, ad şablonu (`{ad}_{önayar}_{tarih}`), Türkçe karakter çevirisi, çakışma politikası |
| Toplu işlem | Ekran kartı ve işlemci için **ayrı paralel iş sınırı** (çalışırken değiştirilebilir), sıra, hata politikası (işlemciyle yeniden dene), disk alanı kontrolü, düşük öncelik, duraklat/devam |
| Güvenlik | Çıktı önce `.part` olarak yazılır, ffprobe ile doğrulanır, sonra adlandırılır; takılan FFmpeg 2 dk sonra durdurulur; Windows Job Object ile uygulama çökse bile FFmpeg arkada kalmaz |
| Bitince | Ses + görev çubuğu bildirimi, görev çubuğunda ilerleme, çıktı klasörünü aç, CSV rapor, kaynağı arşive taşı / Geri Dönüşüm Kutusu, uyku / kapat |
| İzlenen klasörler | Klasöre düşen yeni video, kopyalanması bitince kendiliğinden kuyruğa eklenip dönüştürülür |

## Kurulum ve çalıştırma

Gereken: Windows 10/11, [.NET 10 SDK](https://dotnet.microsoft.com/download), FFmpeg.

```powershell
git clone <repo> FFmpegBatchGui
cd FFmpegBatchGui
dotnet build
# FFmpeg'i uygulamanın yanına indir (BtbN GPL derlemesi: zimg, libvmaf, SVT-AV1, NVENC/QSV/AMF dahil)
powershell -ExecutionPolicy Bypass -File tools\get-ffmpeg.ps1
dotnet run --project src/FFmpegBatchGui.App
```

FFmpeg şu sırayla aranır: Ayarlar'da seçilen klasör → uygulama klasörü (`ffmpeg\bin`) → `PATH`.

Tek dosya yayın:

```powershell
dotnet publish src/FFmpegBatchGui.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

## Proje yapısı

```
src/
  FFmpegBatchGui.Core/          # Arayüzden bağımsız, test edilebilir çekirdek (net10.0)
    Models/                     # EncodeSettings, Preset, BatchOptions, ConversionJob, MediaInfo
    Probing/                    # FFprobeParser (saf), MediaProbe (ffprobe, küçük resim, doğrulama)
    Transcoding/                # ArgumentBuilder, SettingsNormalizer, EncoderCatalog, ProgressParser,
                                # TargetSizeCalculator, Analyzers (loudnorm, cropdetect), ArgSplitter
    Output/                     # OutputPathResolver (klasör modları, şablon, çakışma)
    Queue/                      # BatchEngine, ConcurrencyGate, ErrorExplainer, ReportWriter, WatchFolderService
    Processes/                  # ProcessRunner (iptal, takılma bekçisi), Job Object, duraklat/devam
    Presets/                    # Yerleşik ön ayarlar, JSON deposu
  FFmpegBatchGui.App/           # WPF arayüzü (net10.0-windows)
    Themes/Theme.xaml           # Tasarım tokenları ve kontrol stilleri
    ViewModels/                 # Main, Queue, Settings (şemadan), Export, Presets, History, AppSettings
    Views/                      # XAML ekranları
    Infrastructure/             # WindowHelper (Mica, Snap Layouts), dönüştürücüler
tests/FFmpegBatchGui.Core.Tests # 46 test: birim + gerçek FFmpeg ile uçtan uca
tools/get-ffmpeg.ps1
```

**Akış:** dosya eklenir → `MediaProbe` ffprobe JSON'unu `MediaInfo`'ya çevirir → kullanıcı ayarları `SettingsNormalizer` ile kapsayıcıya uygun hale getirilir (ör. WebM'de AAC → Opus, uyarıyla) → `EncoderCatalog` doğrulanmış en iyi kodlayıcıyı seçer → `BatchEngine` işi ekran kartı ya da işlemci kapısından geçirir → ölçüm geçişleri (kırpma, loudnorm) → `ArgumentBuilder` argüman listesini üretir (asla kabuk dizesi değil) → `ProcessRunner` FFmpeg'i `-progress pipe:1` ile çalıştırır → `ProgressParser` ilerlemeyi okur → `.part` dosyası doğrulanıp adlandırılır.

**Yeni ayar eklemek:** `EncodeSettings`'e alan → `ArgumentBuilder`'da karşılığı → `SettingsSchema.Build()`'e bir satır. “Tüm ayarlar” ekranı, arama ve Basit/Uzman ayrımı kendiliğinden gelir.

## Testler

```powershell
dotnet test
```

46 test. `IntegrationTests`, PATH'te FFmpeg varsa gerçek dosyalar üretip 9 ön ayarla kuyruğu çalıştırır (iki geçişli loudnorm, altyazı yakma, yanındaki .srt'yi MKV'ye ekleme, klasör yapısını koruma + Türkçe karakter çevirisi, CSV rapor, VP9 iki geçişli hedef boyut, otomatik kırpma, iptal). FFmpeg yoksa bu testler atlanır.

## Yol haritası

- [ ] Çalışan kuyruğa canlı ekleme (şu an yeni dosyalar bir sonraki “Başlat”ta işlenir)
- [ ] Yan yana önizleme (kaynak / çıktı karesi, kaydırıcıyla)
- [ ] VMAF hedefli kalite (ab-av1 benzeri örnek kodlamayla CRF arama)
- [ ] Explorer sağ tık menüsü (“FFmpeg Batch GUI ile dönüştür”)
- [ ] Windows bildirimleri (toast) ve sistem tepsisi
- [ ] İngilizce arayüz (resx)

## Lisans notu

Uygulama FFmpeg'i ayrı bir program olarak çağırır, FFmpeg kodunu içermez. GPL FFmpeg derlemesini uygulamayla birlikte dağıtacaksanız FFmpeg lisansına uyun (kaynak kodu bağlantısı vb.).
