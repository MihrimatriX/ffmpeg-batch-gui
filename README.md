# FFmpeg Batch GUI

**[Tanıtım ve indirme sayfası](https://mihrimatrix.github.io/ffmpeg-batch-gui/)** · **[English](https://mihrimatrix.github.io/ffmpeg-batch-gui/en.html)**

FFmpeg tabanlı, Windows için toplu video / ses dönüştürücü. Sade bir kuyruk ekranı; ihtiyaç olduğunda **her FFmpeg ayarına** ulaşılan “Tüm ayarlar” ekranı.

- **WPF + .NET 10**, MVVM (CommunityToolkit.Mvvm), kendi tasarım sistemi (koyu ve açık tema), uygulamaya gömülü başlık çubuğu, Mica, Snap Layouts
- **FFmpeg ayrı süreç olarak** çalışır: FFmpeg çökse de uygulama çökmez, FFmpeg sürümü exe değiştirilerek güncellenir, GPL kod uygulamaya bağlanmaz

![Kuyruk ekranı: dosya listesi, altında seçili dosyanın ön ayar ve kalite çubuğu](docs/ekran/kuyruk.png)

| Tüm ayarlar | Önizleme |
|---|---|
| ![Tüm ayarlar ekranı](docs/ekran/tum-ayarlar.png) | ![Kaynak ve çıktı karesinin karşılaştırıldığı önizleme](docs/ekran/onizleme.jpg) |
| **Dışa aktarma** | **Açık tema** |
| ![Dışa aktarma ve toplu işlem ayarları](docs/ekran/disa-aktarma.png) | ![Kuyruk ekranı, açık tema](docs/ekran/kuyruk-acik-tema.png) |

## Arşivi küçültmek

Uygulamanın asıl kullanım amacı: eldeki bir video arşivini **en çok sıkıştırma ve en az kalite kaybıyla** yeniden kodlamak. Bunun için dört parça birlikte çalışır:

1. **Kalite ölçülerek bulunur.** “Arşiv küçültme” ön ayarları sabit bir CRF kullanmaz: her videodan kısa örnekler kodlanır, kaynakla karşılaştırılır (VMAF) ve kaynaktan ayırt edilemeyen kaliteyi (VMAF 95) veren **en küçük** değer seçilir. Sabit değer kimi videoda gereksiz büyük dosya, kimi videoda gözle görülür bozulma verir.
2. **Karşılığı yoksa kodlanmaz.** Dışa aktarma › *Arşivi küçültme* › “Yeterince küçülmeyen dosyada orijinali koru” açıkken çıktı kaynaktan en az seçilen oranda (varsayılan %10) küçük değilse silinir ve kaynak olduğu gibi kalır; dosya “Atlandı” olur. Hedef kalite ön ayarlarında bu, ölçümün hemen ardından, saatler sürecek kodlama başlamadan anlaşılır. Sonuç hatırlanır: aynı dosya aynı ayarlarla bir daha kuyruğa girerse yeniden kodlanmadan atlanır (yine de denemek için satırda “Şimdi dönüştür”).
3. **Zaten verimli olan atlanır.** “Zaten verimli kodlanmış dosyaları atla” açıkken kaynağı hedefle aynı ya da daha yeni codec'te olan dosya (HEVC → HEVC, AV1 → HEVC) hiç kodlanmaz. Aynı klasör ikinci kez eklendiğinde uygulamanın kendi çıktıları ve sakladığı orijinaller (`ad.orijinal.uzantı`, arşiv klasörü) kuyruğa hiç alınmaz; kaç dosyanın ayrıldığı söylenir ve istenirse “Yine de ekle” ile eklenirler. Arşiv böylece parça parça, günlere yayılarak işlenebilir.
4. **Yerinde değiştirilir.** Hedef düzeni “Orijinalin yerine” seçilirse çıktı kaynağın klasörüne, kaynağın adıyla yazılır (yalnızca uzantı değişebilir). Çıktı önce `.part` olarak yazılır ve **her zaman** ffprobe ile doğrulanır; orijinal ancak ondan sonra kenara çekilir: “Orijinaller” ayarına göre Geri Dönüşüm Kutusu'na ya da arşiv klasörüne gider, “Olduğu gibi bırak” seçiliyse aynı klasörde `ad.orijinal.uzantı` adıyla kalır. Hiçbir durumda kalıcı olarak silinmez; orijinal o sırada başka bir programda açıksa kapanması kısa bir süre beklenir, yine de kenara çekilemiyorsa ona dokunulmaz ve kodlanmış dosya yanında başka bir adla (`ad_2.uzantı`) bırakılır.

| Ön ayar | Ne zaman |
|---|---|
| **Arşiv küçültme · AV1 (en küçük dosya)** | En çok yer kazandıran seçenek: SVT-AV1, 10-bit, işlemciyle. Yavaştır. AV1'i oynatamayan eski televizyon ve telefonlarda açılmaz |
| **Arşiv küçültme · HEVC (her cihazda oynar)** | x265, 10-bit, işlemciyle. AV1'den biraz büyük, hemen her cihazda oynar |
| **Arşiv küçültme · hızlı (ekran kartı)** | NVENC / Quick Sync / AMF ile kat kat hızlı; aynı kalitede dosya işlemciyle kodlanandan büyük olur. Çok büyük arşivlerde süre önemliyse |

Üçünde de ses **yeniden kodlanmaz** (kayıplıdan kayıplıya çevirmek yer kazandırmadan kalite götürür); bütün ses parçaları, altyazılar, bölümler, ekler ve dosya tarihleri korunur; çıktı MKV'dir. Videoya gömülü **kapak resmi ve kamera telemetrisi (GPS gibi veri akışları) taşınmaz**; böyle bir dosyada “Tüm ayarlar” ekranı ve işin günlüğü bunu söyler.

Önerilen kurulum: Ön ayarlar'da ön ayarı “Varsayılan yap” → Dışa aktarma'da “Orijinalin yerine”, iki arşiv anahtarı ve “Orijinaller: Geri Dönüşüm Kutusu’na gönder” → arşiv klasörünü kuyruğa sürükle → “Sırala › Boyuta göre (büyük önce)” (en çok yer en büyük dosyalardan kazanılır) → Tümünü başlat. Önce birkaç dosyada deneyip sonucu Önizleme ile (`Ctrl+P`) kaynakla yan yana karşılaştırmak iyi olur.

## Arayüz

- **Gezinme şeridi** solda, dardır (simge ve adı); yer dosya listesine kalır. Ayarlar şeridin en altındadır. Arama başlık çubuğundadır (`Ctrl+K`) ve açık olan sayfayı arar: kuyrukta dosya, “Tüm ayarlar”da ayar, geçmişte kayıt.
- **Kuyruk** sayfası dosya listesinindir: küçük resim, kaynak, çıktı, ilerleme ve durum sütunlarıyla liste, sayfada kalan bütün yeri kullanır. Altındaki tek satırlık **seçim çubuğu** seçili dosyanın en sık değişen iki ayarını (ön ayar, kalite) ve eylemlerini taşır: Tüm ayarlar, Önizle, Karşılaştır, Şimdi dönüştür (dönüştürülürken Durdur, bitince Çıktıyı göster). Birden çok dosya seçiliyse aynı çubuk hepsine uygulanır; birleştirme ve kaldırma da oradadır. Boş kuyrukta bütün alan bırakma bölgesidir; dışarıdan dosya sürüklenirken ekranın tamamı “buraya bırakın” diye işaretlenir.
- **Ayrıntı paneli** kapalı başlar; seçim çubuğundaki “Ayrıntılar” düğmesi ya da `Ctrl+D` ile listenin altında açılır, seçim gezdikçe içeriği değişir. Dört bölümü vardır: **Özet** (ön ayar, kodlayıcı, çıktının yeri, boyut karşılaştırması), **Dosya bilgisi**, **FFmpeg komutu** ve canlı akan **Günlük**; birden çok dosya seçiliyken ön ayarların dökümünü ve toplam boyutu gösterir. Üst kenarı sürüklenerek yüksekliği değişir, listeye en az üç satır kalır; açık olup olmadığı ve yüksekliği hatırlanır.
- **Dosyanın sayfası** satıra çift tıklayınca ya da “Tüm ayarlar” ile açılır ve üç sekmesi vardır: **Ayarlar** (yanında sonuç özeti ve FFmpeg komutu), **Dosya bilgisi** ve **Günlük** (sayfanın bütün yüksekliğinde, dönüştürme sürerken canlı akar). Dönüştürülmekte olan dosyanın ayarları okunur ama değiştirilemez.
- **Ayar ekranları** aynı düzendedir: solda ayarın adı ve bir satırlık açıklaması, sağda denetimi. Seçenek sayısı azsa hepsi yan yana görünür (tek tıkla seçilir), çoksa açılır listedir.
- **Bildirimler** altta, ortada belirir; sayfanın düğmelerini örtmez.
- **Çıktının yeri** başlatmadan önce görülür: dosyanın sayfasında “Sonuç” kartında ve “Dosya bilgisi” sekmesinde, kuyrukta ise ayrıntı panelinde ve seçim çubuğundaki adın ipucunda yazar. Orijinalin yerine yazılacaksa çubukta ayrıca uyarılır.
- **Sırala** düğmesi kuyruğu ada, klasöre, boyuta, süreye ya da duruma göre dizer. Liste işlem sırasıdır: sıralamak dönüştürme sırasını da değiştirir. Adlardaki sayılar Dosya Gezgini'ndeki gibi sayı olarak sıralanır (“Bölüm 2”, “Bölüm 10”dan önce).
- **Kesim anları** saniye olarak (`90`) ya da `1:30` / `1:02:03` biçiminde yazılabilir.
- **Klavye**: her denetime `Tab` ile ulaşılır ve odak halkası görünür; kuyruktaki kısayollar sağ tık menüsünde yazar.

## Özellikler

| | |
|---|---|
| Kuyruk | Sürükle bırak, klasör tarama (alt klasörler), ffprobe analizi, küçük resim, süzgeçler, çoklu seçim, sağ tık menüsü, **satırları sürükleyerek sıralama** (birkaç satır birlikte taşınır; çizgi bırakılacak yeri gösterir), kalıcı kuyruk (kapanıp açılınca geri gelir) |
| Canlı kuyruk | Kuyruk çalışırken **dosya eklenir**, sıra değiştirilir (`Alt+↑/↓`, `Alt+Home/End`), tek dosya başlatılır (`Ctrl+Enter`) ya da durdurulur, bekleyen dosyanın ayarı değiştirilir |
| Hızlı ayarlar | Ön ayar seçimi, 4 isimli kalite seviyesi (her biri tahmini boyutla), boyut karşılaştırması, kullanılacak kodlayıcı, komut önizleme |
| Tüm ayarlar | 70+ ayar, şemadan üretilir; **Basit / Uzman** modu; arama FFmpeg bayrak adlarıyla da çalışır (`keyint`, `loudnorm`, `-bf`); her satırda karşılık gelen bayrak; canlı komut ve uyarılar; tek tıkla **seçili dosyalara ya da bütün kuyruğa aynı ayarlar** (her dosyanın kendi kesim noktası korunur, geri alınabilir) |
| Kodlayıcılar | NVENC, Quick Sync, AMF, x264, x265, SVT-AV1 (yoksa libaom), libvpx-VP9, ProRes, **DNxHR**, FFV1, kopyalama. Donanım kodlayıcıları açılışta **tek karelik deneme kodlamasıyla doğrulanır** |
| Kalite | Sabit kalite (CRF/CQ), ortalama bit hızı, **hedef boyut** (iki geçiş), **hedef kalite** (VMAF), 10-bit, HDR koruma, HDR → SDR ton eşleme |
| Hedef kalite | CRF sayısı yerine görmek istediğiniz kaliteyi (VMAF 80–99) söylersiniz. Videodan kısa örnekler farklı değerlerle kodlanıp kaynakla karşılaştırılır ve o puanı tutturan **en küçük dosyayı veren değer** bulunur (çoğu videoda 3–4 deneme); asıl kodlama onunla yapılır. İşlemci ve ekran kartı kodlayıcılarının hepsinde çalışır. FFmpeg'de `libvmaf` yoksa ya da ölçüm başarısız olursa iş durmaz, “Kalite seviyesi” kullanılır |
| Medya ayrıntıları | Dosyanın sayfasındaki “Dosya bilgisi” sekmesinde: dosya (kapsayıcı, süre, boyut), video (codec ve profil, çözünürlük, kare hızı, bit derinliği, **SDR / HDR**, geçmeli tarama, telefon videolarında döndürme), **her ses parçası** (codec, kanal, bit hızı, dil, başlık) ve **her altyazı** (biçim, metin mi resim mi, dil, zorunlu) ayrı satırda; bölüm işaretleri, kapak resmi ve ekler de görünür. Birleştirilmiş işte parçalar tek tek listelenir. Düz metin olarak panoya kopyalanır |
| Önizleme | Dönüştürmeden önce sonucu görürsünüz (`Ctrl+P`): videonun seçtiğiniz anından **iki saniyelik bir örnek asıl ayarlarla kodlanır**, kaynak karesi ile kodlanmış kare **aynı kadrajda üst üste** gösterilir ve aradaki çizgi sürüklenerek karşılaştırılır. Kırpma, ölçek ve döndürme iki yarıda da aynıdır; gürültü azaltma, filigran, yakılan altyazı ve kodlamanın etkisi yalnızca “Çıktı” yarısında görünür. **Gerçek boyut (1:1)** görünümü bir resim pikselini bir ekran pikseline oturtur. Kaydırıcıyla başka bir ana geçilir; o sahnenin bit hızı da yazar |
| Karşılaştırma | Eski ve yeni video **yan yana, aynı karede oynar** (`Ctrl+E`; bölme çizgili görünüm de var). Bitmiş dosyada yeni taraf çıktının kendisidir. Bitmemiş dosyada 8 saniyelik bölüm şimdiki ayarlarla o an kodlanıp döngüde oynar; dönüştürme sürüyorsa **kodlamanın geldiği yeri izler**. Duraklatınca kareler tam çözünürlükte gelir, kare kare ilerlenir. **Kaliteyi ölç** videoyu bölüm bölüm VMAF ile puanlar: puanlar ölçüldükçe görünür, en kötü yere tıklayıp gidilir. Ses çalınmaz |
| Görüntü | Ölçekleme, kare hızı sınırı, **otomatik siyah bant kırpma** (5 noktadan cropdetect), **orana göre kırpma** (9:16, 1:1, 4:5…), elle kırpma, döndürme, ayna / baş aşağı çevirme, deinterlace, gürültü azaltma. Telefonun yan sakladığı dikey videolar göründüğü boyutla hesaplanır |
| Düzenleme | **Hız** (0,25×–4×, ses perdesi korunur), açılış / kapanış **karartması** (görüntü ve ses birlikte), **filigran** (PNG logo: konum, boyut, görünürlük; 10-bit videoyu bozmaz) |
| Birleştirme | Seçili dosyalar **tek çıktıda uç uca eklenir** (Ctrl+M). Aynı biçimdeyseler (kameranın böldüğü kayıtlar) **yeniden kodlamadan**, saniyeler içinde; farklıysalar ilk dosyanın boyutuna ve kare hızına getirilip (oran korunur, boşluk siyah bantla dolar) yeniden kodlanarak. Sessiz parçaya sessizlik eklenir; kesim, hız, karartma ve filigran birleşmiş görüntüye uygulanır. “Ayır” ile geri alınır |
| GIF | Dosya türünü GIF yapmak yeter: palet videonun kendisinden üretilir (`palettegen` + `paletteuse`), üç kalite seviyesi, döngü seçimi; çok büyük olacak ayarlar önceden uyarılır |
| Ses | AAC, Opus, MP3, **AC-3, E-AC-3, Vorbis**, FLAC, **ALAC**, PCM, kopya; **dile göre parça seçimi** (`tr, en` yazılır; ilk dil varsayılan parça olur), kanal indirme, ses düzeyi (dB), **iki geçişli loudnorm** (EBU R128). Kapsayıcıya yazılamayan codec (MOV'da Opus, MP4'e kopyalanan TrueHD…) iş başlamadan düzeltilir |
| Altyazı | Koru (kapsayıcıya uygun codec'e çevrilir; PGS MP4'e yazılmaz), kaldır, videoya yak, yanındaki .srt/.ass'ı ekle; **dile göre seçim** (korurken de yakarken de) |
| Dışa aktarma | Kaynağın yanına / tek klasör / klasör yapısını koru, ad şablonu (`{ad}_{önayar}_{tarih}`), Türkçe karakter çevirisi, çakışma politikası |
| Toplu işlem | Ekran kartı ve işlemci için **ayrı paralel iş sınırı**: her biri 1–8 dosya, çalışırken değiştirilebilir (en çok 16 dosya aynı anda). Her dosyanın yüzdesi, hızı ve kalan süresi satırında; toplam ilerleme başlık çubuğunda, görev çubuğunda ve tepsi simgesinde, sıra, hata politikası (işlemciyle yeniden dene), disk alanı kontrolü, düşük öncelik, duraklat/devam |
| Hatalar | FFmpeg hataları arayüzün dilinde açıklanır; çoğu için **tek tıkla düzeltme** (işlemci kodlayıcıya geç, MKV yap, 8-bit'e geç, stereo'ya indir, altyazıyı çıkar, özel argümanları temizle) |
| Geçmiş | Biten, iptal edilen ve sorunlu işler komutu ve günlüğüyle **kalıcı** tutulur (`history.json`); çıktıyı göster, o zamanki ön ayar ve dosyaya özel ayarlarla yeniden kuyruğa ekle. Son 1000 iş listelenir (günlük son 300'ünde); toplam kazanç silinen eski kayıtları da sayar |
| Tepsi ve bildirimler | Saatin yanındaki simge ilerlemeyi pencere kapalıyken de gösterir: üstüne gelince kaç işin sürdüğü ve ne kadar kaldığı yazar, tıklayınca pencere açılır, sağ tık menüsünden kuyruk **başlatılır, duraklatılır, durdurulur**. İstenirse pencere küçültülünce tepsiye gizlenir ve dönüştürme sürerken kapatılınca **tepside devam eder**. Kuyruk bittiğinde pencere önde değilse **Windows bildirimi** gelir; bildirime tıklamak pencereyi açar |
| Görünüm | **Koyu ve açık tema**, ya da Windows'un uygulama rengi ayarı neyse o (ayar değişince uygulama da değişir). Ayarlar'dan seçilir, pencere yeniden açılmadan hemen uygulanır. İki palette de yazı ile zemin arasındaki karşıtlık WCAG AA düzeyindedir (yazıda en az 4,5:1) |
| Dil | **Türkçe ve İngilizce arayüz.** İlk açılışta Windows'un dilini izler (Türkçe Windows'ta Türkçe, başka her dilde İngilizce); Ayarlar › Görünüm'den değiştirilir ve uygulama yeniden açılınca geçerli olur. Ekranlar, hata açıklamaları, yerleşik ön ayarlar, varsayılan klasör adı ve ad şablonu, sayı ve tarih biçimi, tepsi menüsü ve Dosya Gezgini'ndeki satır dile uyar. Türkçe arayüzle kaydedilmiş ad şablonu (`{ad}_{önayar}`) İngilizce arayüzde de çalışır, tersi de |
| Windows ile bütünleşme | **Tek kopya çalışır:** uygulama açıkken bir dosya “Birlikte aç” ile ya da sağ tık menüsünden gönderilirse ikinci pencere açılmaz, dosya açık pencerenin kuyruğuna eklenir. Ayarlar'dan (ya da kurulumda) Dosya Gezgini'nin sağ tık menüsüne **“FFmpeg Batch GUI ile dönüştür”** eklenir: video ve ses dosyalarında, klasörlerde görünür, birkaç dosya birlikte seçilebilir. Yalnızca geçerli kullanıcıya yazılır; uygulama taşınırsa kayıt kendiliğinden düzelir |
| Güvenlik | Çıktı önce `.part` olarak yazılır, ffprobe ile doğrulanır, sonra adlandırılır; takılan FFmpeg 2 dk sonra durdurulur; Windows Job Object ile uygulama çökse bile FFmpeg arkada kalmaz. Duraklatma ve düşük öncelik bütün süreç ağacına uygulanır; böylece FFmpeg Chocolatey ya da Scoop ile (aracı program üzerinden) kurulu olsa da çalışır |
| Bitince | Ses + görev çubuğu bildirimi, görev çubuğunda ilerleme, çıktı klasörünü aç, CSV rapor, kaynağı arşive taşı / Geri Dönüşüm Kutusu, uyku / kapat (kuyruğu siz durdurursanız uygulanmaz). Kuyruk çalışırken Windows bilgisayarı kendiliğinden uyutmaz |
| İzlenen klasörler | Klasöre düşen yeni video (ya da taşınan klasörün içindekiler), kopyalanması bitince kendiliğinden kuyruğa eklenip dönüştürülür. Her klasörün ön ayarı ve istenirse **kendi çıktı klasörü** vardır. Uygulama kapalıyken gelen dosyalar bir sonraki açılışta bulunur (klasör ilk kez izlenirken içinde duranlar sayılmaz). Çıktı izlenen klasörün içine düşse de yeniden dönüştürülmez; takılı olmayan disk ya da kopan ağ klasörü geri gelince izleme kendiliğinden sürer |
| FFmpeg kurulumu | FFmpeg yoksa **Ayarlar'dan tek tıkla indirilir**: dosya geçici klasöre iner, SHA-256'sı yayımlanan listeyle karşılaştırılır, `ffmpeg -version` ile denenir ve ancak ondan sonra yerine konur. Yönetici izni ve `PATH` değişikliği gerekmez |
| Kendini güncelleme | Yeni sürüm açılışta (ve açık kaldıkça günde bir kez) aranır, arka planda iner, SHA-256'sı yayımlanan listeyle karşılaştırılır ve uygulama bir sonraki açılışında yenilenir; “Şimdi yeniden başlat” ile beklemeden de kurulur. Süren dönüştürme kesilmez, ayarlar ve kuyruk yerinde kalır. Dosyalar yerine konamazsa eski sürüm açılmayı sürdürür. Ayarlar › Güncellemeler'den kapatılır |

## Kurulum ve çalıştırma

**Hazır sürüm.** [Releases sayfasında](https://github.com/MihrimatriX/ffmpeg-batch-gui/releases/latest) iki dosya bulunur; ikisi de .NET kurulumu gerektirmez (çalışma zamanı içindedir):

- `FFmpegBatchGui-<sürüm>-win-x64-setup.exe`: kurulum paketi. Yönetici izni istemez; program varsayılan olarak `C:\FFmpeg Batch GUI` klasörüne kurulur (kurulumda değiştirilebilir), istenirse Başlat menüsüne ve Dosya Gezgini'nin sağ tık menüsüne eklenir. Denetim Masası'ndan kaldırılır; kaldırınca klasör, içindeki ayarlar ve indirilen FFmpeg ile birlikte silinir. Klasöre yalnızca kuran kullanıcı ve yöneticiler yazabilir.
- `FFmpegBatchGui-<sürüm>-win-x64-portable.zip`: taşınabilir sürüm. İçinden `FFmpeg Batch GUI` klasörü çıkar; istediğiniz yere koyup `FFmpegBatchGui.exe`'yi çalıştırırsınız. Kayıt defterine, Başlat menüsüne ya da başka bir klasöre hiçbir şey yazmaz.

**Uygulama yalnızca kendi klasörüne yazar.** Ayarlar, ön ayarlar, kuyruk, geçmiş ve küçük resimler `data` klasöründe; kodlama sırasındaki geçici dosyalar `data\temp` içinde (açılışta ve kapanışta temizlenir); “FFmpeg'i indir” düğmesinin kurduğu kopya `ffmpeg` klasöründe durur. `%AppData%`, `%LocalAppData%` ve `%TEMP%` kullanılmaz: klasörü silmek uygulamayı iz bırakmadan kaldırır, başka bir diske ya da bilgisayara taşımak her şeyi onunla götürür. Eski sürümlerin `%AppData%\FFmpegBatchGui` ve `%LocalAppData%\FFmpegBatchGui` altında bıraktıkları ilk açılışta uygulamanın klasörüne taşınır ve eski klasörler silinir. Klasörün dışına yazılan şeyler yalnızca sizin açtığınız seçeneklerdir: sağ tık menüsü (kayıt defteri, yalnızca sizin kullanıcınız) ve kurulum paketinin eklediği kısayollar (Windows, Başlat menüsünü `%AppData%` altında saklar; taşınabilir sürümde ya da kurulumda kutuyu boşaltınca o da olmaz). Uygulama yazılamayan bir klasöre konmuşsa açılabilsin diye `%AppData%`'ya döner ve Ayarlar ekranı bunu söyler. FFmpeg ve ffprobe arka planda, penceresiz çalışır; ekranda konsol penceresi açılmaz.

**Güncelleme.** Kurulu kopya da taşınabilir kopya da kendini günceller. Uygulama son yayının `SHA256SUMS.txt` dosyasını okur; yeni sürüm varsa taşınabilir zip'i `data\update` içine indirip doğrular. Sonraki açılışta yeni exe oradan başlatılır, eski kopyanın kapanmasını bekler, dosyaları yerine koyar ve uygulamayı açar (`AppUpdater`). Bir dosya bile değiştirilemezse hepsi geri alınır. Bu özellik olmayan sürümler (0.1.73 ve öncesi) bir kez elle güncellenmelidir. Elle derlenen kopyalar (`0.1.0`) ve PR paketleri kendini güncellemez.

`SHA256SUMS.txt` indirilen dosyayı doğrulamak içindir (`Get-FileHash dosya -Algorithm SHA256`). Dosyalar imzalı değildir; Windows SmartScreen ilk çalıştırmada uyarabilir (“Ek bilgi → Yine de çalıştır”).

**Kaynaktan.** Gereken: Windows 10/11 ve [.NET 10 SDK](https://dotnet.microsoft.com/download). FFmpeg yoksa uygulama onu **Ayarlar → “FFmpeg'i indir ve kur”** ile kendisi indirir; aşağıdaki betik aynı derlemeyi komut satırından indirmek isteyenler içindir.

```powershell
git clone <repo> FFmpegBatchGui
cd FFmpegBatchGui
dotnet build
# İsteğe bağlı: FFmpeg'i uygulamanın yanına indir (BtbN GPL derlemesi: zimg, libvmaf, SVT-AV1, NVENC/QSV/AMF dahil)
powershell -ExecutionPolicy Bypass -File tools\get-ffmpeg.ps1
dotnet run --project src/FFmpegBatchGui.App
```

FFmpeg şu sırayla aranır: Ayarlar'da seçilen klasör → uygulama klasörü (`ffmpeg\bin`; “FFmpeg'i indir” düğmesi de buraya kurar) → `PATH`.

Yayın ve kurulum paketi (program tek bir exe ile yanında duran beş yerel kitaplıktan oluşur; kitaplıklar exe'nin içine gömülmez, çünkü gömülselerdi her açılışta `%TEMP%` altına çıkarılırlardı) ([Inno Setup 6](https://jrsoftware.org/isinfo.php) gerekir):

```powershell
dotnet publish src/FFmpegBatchGui.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
pwsh tools\build-installer.ps1      # dist\ altına kurulum paketi, taşınabilir zip ve SHA256SUMS.txt
```

**Sürüm yayımlamak.** Ayrıca bir şey yapmak gerekmez: `main`'e giren her commit yayımlanır. `release.yml` derler, bütün testleri koşar, kurulum paketini derleme makinesinde gerçekten kurup kaldırarak dener; hepsi geçerse GitHub Release'i oluşturur ve [tanıtım sitesini](https://mihrimatrix.github.io/ffmpeg-batch-gui/) yeni sürümün indirme adresleri ve ekran görüntüleriyle yeniler. Derleme, bir test ya da kurulum denemesi düşerse hiçbir şey yayımlanmaz.

- Sürüm numarası kendiliğinden artar: ilk iki sayı `Directory.Build.props` içindeki `<Version>`'dan, sonuncusu commit sayısından gelir (`0.1.57`). Yeni bir hatta geçmek için oradaki sürüm değiştirilir (`0.2.0`).
- Birkaç commit tek seferde gönderilirse (ya da bir PR birleştirilirse) hepsi için tek sürüm çıkar.
- İletisinde `[skip ci]` yazan commit yayımlanmaz.
- PR'lar yayımlanmaz; paketleri ve sitenin önizlemesi o çalışmanın “Artifacts” bölümündedir.

## Proje yapısı

```
src/
  FFmpegBatchGui.Core/          # Arayüzden bağımsız, test edilebilir çekirdek (net10.0)
    Models/                     # EncodeSettings, Preset, BatchOptions, ConversionJob, MediaInfo
    Probing/                    # FFprobeParser (saf), MediaProbe (ffprobe, küçük resim, doğrulama),
                                # MediaDetails (analizi okunur satırlara çevirir)
    Transcoding/                # ArgumentBuilder, SettingsNormalizer, EncoderCatalog, ProgressParser,
                                # TargetSizeCalculator, Analyzers (loudnorm, cropdetect), ArgSplitter,
                                # TrackSelector (dile göre parça), PictureGeometry (kırpma/ölçek sonrası boyut),
                                # MergePlan (birleştirme: liste dosyası ya da concat filtresi),
                                # QualitySearch (hedef kalite: örnek planı, arama, ölçüm komutu),
                                # PreviewBuilder (önizleme: örnek kodlama, kaynak ve çıktı karesi),
                                # VideoComparison (eski / yeni videoyu tek süreçte eş zamanlı oynatma ve puanlama)
    Output/                     # OutputPathResolver (klasör modları, şablon, çakışma)
    Queue/                      # BatchEngine, ConcurrencyGate (öncelikli), ErrorExplainer, HistoryStore,
                                # ReportWriter, WatchFolderService, FolderScan (klasör ekleme),
                                # FileLedger (kendi dosyaları ve küçülmeyen kaynaklar, oturumlar arası)
    Processes/                  # ProcessRunner (iptal, takılma bekçisi), Job Object, duraklat/devam,
                                # FFmpegInstaller (indir, sağlama toplamını denetle, dene, yerine koy)
                                # AppUpdater (uygulamanın kendini yenilemesi)
                                # SingleInstance (tek kopya: sonraki kopyalar dosyalarını ilkine yollar)
    Presets/                    # Yerleşik ön ayarlar, JSON deposu
    Localization/               # Loc (arayüz dili: Türkçe metin anahtardır), Strings.en.resx (İngilizce karşılıklar)
    AppPaths.cs                 # Uygulamanın yazdığı her şeyin yeri: yalnızca kendi klasörü (data, data\temp, ffmpeg)
  FFmpegBatchGui.App/           # WPF arayüzü (net10.0-windows)
    Themes/Theme.xaml           # Tasarım sistemi: yazı ölçeği, yüzeyler, düğmeler, açılır liste, kaydırıcı, menü, ipucu;
                                # renkleri DynamicResource ile okur
    Themes/Colors.Dark.xaml     # Renk paletleri: aynı anahtarlar, iki ayrı dosya
    Themes/Colors.Light.xaml
    ViewModels/                 # Main, Queue, Settings (şemadan), Preview, Export, Presets, History, AppSettings
    Views/                      # XAML ekranları
    Infrastructure/             # WindowHelper (Mica, Snap Layouts), AppTheme (koyu/açık), TrayIcon (tepsi simgesi, bildirim),
                                # ExplorerMenu (sağ tık menüsü), Tr (XAML'deki metinlerin çevirisi), dönüştürücüler
    Assets/app.ico              # Uygulama simgesi (tools/make-icon.py ile üretilir)
tests/
  FFmpegBatchGui.Core.Tests/    # 399 test: birim + gerçek FFmpeg ile uçtan uca (kuyruk motoru dahil)
  FFmpegBatchGui.App.Tests/     # Arayüz duman testleri: pencere açılır, her sayfa gezilir (yalnızca Windows)
installer/FFmpegBatchGui.iss    # Kurulum paketi (Inno Setup); sağ tık menüsünü uygulamaya yazdırır
tools/build-installer.ps1       # Kurulum paketi + taşınabilir zip + SHA-256 listesi
tools/test-installer.ps1        # Paketi derleme makinesinde kurar, denetler, kaldırır
tools/get-ffmpeg.ps1            # FFmpeg'i komut satırından indirir (derleme makinesi de testler için bunu kullanır)
tools/make-icon.py              # Uygulama simgesini çizer (Python + Pillow)
tools/build-site.ps1            # Tanıtım sitesini üretir (sürüm, indirme adresleri, testlerin ekran görüntüleri)
site/                           # Tanıtım sitesinin şablonları: index.html (Türkçe), en.html (İngilizce), site.css
.github/workflows/build.yml     # PR'da ve yayından önce: derle, test et, paketle, kurulum paketini dene, siteyi hazırla
.github/workflows/release.yml   # main'e giren her commit'te: build.yml + GitHub Release + GitHub Pages
```

**Akış:** dosya eklenir → `MediaProbe` ffprobe JSON'unu `MediaInfo`'ya çevirir → kullanıcı ayarları `SettingsNormalizer` ile kapsayıcıya uygun hale getirilir (ör. WebM'de AAC → Opus, uyarıyla) → `EncoderCatalog` doğrulanmış en iyi kodlayıcıyı seçer → `BatchEngine` işi ekran kartı ya da işlemci kapısından geçirir (kapı, sıradaki işi listedeki yerine göre seçer; sıra çalışırken değişebilir) → ölçüm geçişleri (kırpma, loudnorm, hedef kalite araması) → `ArgumentBuilder` argüman listesini üretir (asla kabuk dizesi değil) → `ProcessRunner` FFmpeg'i `-progress pipe:1` ile çalıştırır → `ProgressParser` ilerlemeyi okur → `.part` dosyası doğrulanıp adlandırılır.

**Bağımlılıklar.** Uygulamanın tek NuGet paketi `CommunityToolkit.Mvvm`, testlerinki `xunit.v3`'tür. Doğrudan ya da dolaylı bir pakette bilinen bir güvenlik açığı varsa derleme durur (`NuGetAudit`, bkz. `Directory.Build.props`); Dependabot her hafta güncelleme önerir. İş akışlarındaki eylemler etikete değil commit'e sabitlenmiştir: her yayın kullanıcılara kendiliğinden ulaştığı için, etiketi değiştirilen bir eylem hepsine ulaşırdı. Açık bildirmek için: [SECURITY.md](SECURITY.md).

**Yeni ayar eklemek:** `EncodeSettings`'e alan → `ArgumentBuilder`'da karşılığı → `SettingsSchema.Build()`'e bir satır. “Tüm ayarlar” ekranı, arama ve Basit/Uzman ayrımı kendiliğinden gelir.

**Yeni ekran ya da denetim eklemek:** ölçüler ve renkler `Themes/Theme.xaml` ile iki palet dosyasındadır; ekranlarda elle renk, köşe ya da yükseklik yazılmaz. Kart için `Card` / `GroupCard`, kart içindeki ayar satırı için `Row`, düğmeler için `PrimaryButton` (sayfada bir tane), `SecondaryButton`, `GhostButton`, `IconButton`, `LinkButton`; metin için `TitleText`, `SectionTitleText`, `RowLabelText`, `BodyText`, `CaptionText`, `OverlineText` kullanılır. Yeni bir renk gerekiyorsa iki palete de eklenir; `ThemePaletteTests` eksik olanı ve karşıtlığı yetersiz çifti söyler.

**Yeni metin eklemek (iki dil):** kaynak koddaki Türkçe metin aynı zamanda anahtardır. Kodda `Loc.T("Kuyruk boş.")` ya da `Loc.T("{0} dosya eklendi.", sayi)`, XAML'de `Text="…"` yerine `l:Tr.Text="…"` (`Content`, `Header`, `ToolTip` ve ekran okuyucu adı için `l:Tr.Name` de var) yazılır. Sonra `dotnet test` çalıştırılır: `LocalizationTests` çevirisi eksik her metin için `Strings.en.resx` dosyasına yapıştırılacak kaydı hazır verir, geriye `<value>` içine İngilizcesini yazmak kalır. Çeviride sözcük sırası değişebilir (`{1} free on drive {0}`) ve sayıya göre tekil ya da çoğul seçilebilir (`{0} {0|file|files}`). Aynı Türkçe sözcüğün iki ayrı İngilizce karşılığı gerekiyorsa bağlam verilir: `Loc.C("tema", "Açık")` → *Light*, `Loc.T("Açık")` → *On*. Aynı testler yer tutucusu eksik çeviriyi, artık kullanılmayan kaydı ve XAML'de çeviriden kaçan düz metni de yakalar.

## Testler

```powershell
dotnet test
dotnet test --project tests/FFmpegBatchGui.Core.Tests --filter-class "*WatchFolderTests"   # tek sınıf
```

Testler Microsoft Testing Platform üzerinde çalışır (`global.json`); eski `--filter` yerine `--filter-class`, `--filter-method` kullanılır.

GitHub'daki derleme testleri, uygulamanın kullanıcıya indirdiği FFmpeg derlemesiyle (BtbN, günlük) koşar. Aynısını yerelde kullanmak için `tools\get-ffmpeg.ps1 -Target <klasör>` ile indirip `<klasör>\bin`'i `PATH`'e ekleyin.

**Çekirdek (399 test, her platformda).** `IntegrationTests`, PATH'te FFmpeg varsa gerçek dosyalar üretip 9 ön ayarla kuyruğu çalıştırır (iki geçişli loudnorm, altyazı yakma, yanındaki .srt'yi MKV'ye ekleme, klasör yapısını koruma + Türkçe karakter çevirisi, CSV rapor, VP9 iki geçişli hedef boyut, otomatik kırpma, iptal). `QueueEngineTests` kuyruk motorunu yine gerçek FFmpeg ile sınar: çalışırken ekleme, sıra değiştirme, tek işi durdurma, duraklatma, bekleyen işin ayarını değiştirme. `FeatureIntegrationTests` iki dilli bir kaynak üretip dile göre parça seçimini, kırpma + hız + karartma + filigranı, GIF'i ve ek codec'leri (DNxHR, AC-3, ALAC, Vorbis) çalıştırır ve çıktıyı ffprobe ile ölçer. FFmpeg yoksa bu testler atlanır. `MergeIntegrationTests` aynı biçimli iki kaydı kopyalayarak, yatay MP4 + dikey WebM + sessiz 720p'yi ortak tuvalde ve MP3 + FLAC'ı ses olarak birleştirip sonucu ölçer. `QualityIntegrationTests` hedef kalite akışını çalıştırır: örnekler dokuz ayrı filtre zinciriyle (kırpma, filigran + hız + döndürme, yakılan altyazı, 10-bit HEVC, birleştirilmiş dosyalar…) kodlanıp puanlanır, kuyruk bulduğu değerle kodlar, ölçüm yapılamadığında sabit kaliteye döner. Ayrı bir test her karenin kendi karşılığıyla karşılaştırıldığını doğrular (MKV ↔ MP4, 29,97 fps, görüntüsü geç başlayan dosya, kare arasından kesim, hız ve kare hızı değişikliği: 30 durum); kapsayıcılar zaman damgasını farklı yuvarladığı için kareler kayarsa puan çöker. `libvmaf` her FFmpeg derlemesinde bulunmadığı için akış SSIM ile sınanır (aynı filtre zinciri, yalnızca son filtre farklı); gerçek VMAF testi `libvmaf` varsa çalışır, yoksa atlanır. `PreviewTests` önizlemenin iki karesini gerçek FFmpeg ile üretir ve aynı anı gösterdiklerini ölçer: kaynak karesi kodlanmış kareyle ve bir sonraki kareyle karşılaştırılır, doğru kare belirgin biçimde daha yakın çıkmalıdır (kırpma + ölçek + döndürme, hız, kare hızı sınırı, kesim, 29,97 fps, MKV ↔ MP4); otomatik kırpmanın bulduğu kadraj ve birleştirilmiş dosyalar (ek yeri dahil) ayrıca sınanır. `VideoComparisonTests` gerçek çıktılarda oynatılan karelerin iki yanda aynı anı gösterdiğini ölçer (kesim, 1,25× ve 2× hız, yarıya inen kare hızı, döndürme, 29,97 fps, MKV ↔ MP4) ve kaynağın yerini çıktı aldıktan sonra eski videonun bulunduğunu doğrular. `FFmpegInstallerTests` indirmeyi sahte bir sunucuya karşı sınar: tutmayan sağlama toplamı, çalışmayan dosya, eksik arşiv ve iptal durumlarında çalışan kurulumun yerinde kaldığını doğrular. `ArchiveTests` arşiv küçültmeyi sınar: hangi kaynağın atlanacağı (aynı ya da daha yeni codec; görüntüyü değiştiren işte atlanmaz), çıktının hangi oranda tutulacağı ve “orijinalin yerine” düzeninde çıktı yolunun nasıl çıkacağı saf birim testleridir; gerçek FFmpeg ile de küçülmeyen çıktının silinip kaynağın yerinde kaldığı, ölçümün kazanç göstermediği dosyada asıl kodlamanın hiç başlamadığı, yerine yazarken orijinalin `ad.orijinal` adıyla ya da arşiv klasöründe (var olan dosyanın üzerine yazmadan) saklandığı ve çıktı reddedilince ya da kodlama bozulunca klasörde hiçbir şeyin değişmediği doğrulanır. `AppPathsTests` uygulamanın yalnızca kendi klasörüne yazdığını korur: veri, geçici dosya ve FFmpeg yollarının hepsi uygulama klasörünün altındadır, kaynak kodda `%TEMP%` ya da `%AppData%`'ya uzanan tek bir satır testi düşürür, eski sürümlerin verileri taşınır (var olan verinin üzerine yazılmadan) ve eski klasörler silinir. `ThemePaletteTests` iki renk paletini düz metin olarak okur: aynı anahtarları tanımlamalı, ekranların istediği her renk palette bulunmalı (eksik renk çalışırken hata vermez, yalnızca boş kalır) ve yazı ile zemin çiftleri WCAG AA karşıtlığını tutmalıdır. `SingleInstanceTests` tek kopya çalışmayı sınar: yalnızca ilk kopya sahip olur, sonrakiler dosyalarını ona yollar, aynı anda başlayan 20 kopyanın hiçbiri dosyasını kaybetmez, bozuk bir ileti dinlemeyi durdurmaz. `LocalizationTests` İngilizce arayüzü korur: kaynak kodu ve ekranları düz metin olarak tarar, çevirisi olmayan tek bir metinde düşer ve eksik kaydı yapıştırmaya hazır biçimde yazar; çevirilerdeki yer tutucuları, baştaki ve sondaki boşlukları, başka bir yazıyı anan iletilerin o yazının çevirisini kullandığını, kullanılmayan kayıt kalmadığını ve XAML'de çeviriden kaçan düz metin olmadığını da denetler.

**Arayüz (yalnızca Windows).** `FFmpegBatchGui.App.Tests` ana pencereyi ekran dışında gerçekten açar, her sayfayı örnek veriyle gezer ve tek bir bağlama hatasında ya da istisnada düşer. XAML'deki eksik kaynak ya da adı değişmiş komut derlemede yakalanmadığı için vardır. Önizleme testi FFmpeg ile kısa bir klip üretir, onu kuyruğa gerçek yoldan ekler ve önizleme sayfasını uçtan uca çalıştırır: iki kare gelir, çizgi ve gerçek boyut görünümü denenir, kaydırıcı başka bir ana çekilir, sayfadan çıkınca süren kodlama bırakılır. Tepsi testleri simgeyi gerçekten kurar; pencerenin küçültülünce ve kapatılınca gizlendiğini, simge kapalıyken ise asla gizlenmediğini (geri getirilemezdi) doğrular. Ön ayar kutusu testi, başka sayfalara gidip dönünce ve yeni ön ayar eklenince kutunun seçili ön ayarı göstermeyi sürdürdüğünü doğrular (liste boşaltılıp yeniden doldurulduğunda kutu boş kalıyordu). Tema testi açık pencerede temayı Ayarlar'daki seçiciden değiştirir: pencere yeniden açılmadan renk değiştirmeli, açık temada her sayfa hatasız açılmalı, koyuya dönünce her şey eski haline gelmelidir. `ExplorerMenuTests` sağ tık menüsünü geçici bir kayıt defteri anahtarında dener (makinenin menüsüne dokunmaz): her uzantıya ve klasörlere yazılır, silinince geride boş anahtar kalmaz, başkasının satırına dokunulmaz, taşınan kopya kaydını onarır, satırın yazısı arayüz diline uyar. İngilizce arayüz testi uygulamayı İngilizce kurar, bütün sayfaları gezer ve ekrandaki her yazıyı (görünen metin, ipucu, ekran okuyucu adı, sağ tık menüsü, açılır liste seçenekleri, tepsi menüsü) toplar: Türkçe kalan tek bir yazıda düşer ve onu adıyla söyler. Kurulum denetimi de sağ tık menüsündeki yazının dilini okur; böylece çevirilerin tek dosyalık pakete girdiği görülür. Linux/macOS'ta proje derlenir, `dotnet test` onu atlar.

## Yol haritası

- [x] Çalışan kuyruğa canlı ekleme, sıra değiştirme, tek dosyayı başlat/durdur
- [x] Kalıcı geçmiş, kapatırken onay
- [x] Ses ve altyazı parçalarını dile göre seçme; orana göre ve elle kırpma, çevirme, hız, karartma, ses düzeyi, filigran
- [x] GIF ve ek codec'ler (AC-3, E-AC-3, ALAC, Vorbis, DNxHR)
- [x] Uygulama içinden FFmpeg indirme (sağlama toplamı denetimiyle)
- [x] Dosyaları birleştirme (aynı biçimde kopyalayarak, farklı biçimde ortak tuvale getirerek)
- [x] VMAF hedefli kalite (ab-av1 benzeri örnek kodlamayla CRF arama)
- [x] Dosya bilgisi sekmesi (her ses ve altyazı parçası ayrı satırda)
- [x] Yan yana önizleme (kaynak / çıktı karesi, kaydırıcıyla)
- [x] Eski ve yeni videoyu yan yana, eş zamanlı oynatma; bölüm bölüm canlı VMAF puanı
- [x] Kuyrukta sürükleyerek sıralama
- [x] Windows bildirimleri ve sistem tepsisi
- [x] Açık tema (koyu, açık ya da Windows ile aynı)
- [x] Tek kopya çalışma, Explorer sağ tık menüsü (“FFmpeg Batch GUI ile dönüştür”)
- [x] Kurulum paketi ve GitHub Release akışı
- [x] Arşiv küçültme: küçülmeyen çıktıyı atma, verimli kaynağı atlama, orijinalin yerine yazma, ölçerek kalite bulan AV1 / HEVC ön ayarları
- [x] Kuyruğu sıralama, çıktının yerini önceden gösterme, kesim anını dk:sn olarak yazma
- [x] Yalnızca kendi klasörüne yazma (taşınabilir): veriler, geçici dosyalar ve indirilen FFmpeg uygulamanın klasöründe
- [x] İngilizce arayüz (Türkçe metin anahtar, karşılıklar `Strings.en.resx` içinde; dil Ayarlar'dan seçilir)
- [x] Kendini güncelleme (kurulu ve taşınabilir kopya)
- [ ] Kod imzalama (SmartScreen uyarısı kalksın; sertifika gerekir)
- [ ] winget paketi

## Lisans

Kaynak kodu [MIT lisansı](LICENSE) ile yayımlanır: telif ve lisans metni korunarak serbestçe kullanılabilir, değiştirilebilir ve dağıtılabilir. Metin, kurulum paketinde ve taşınabilir zip'te de `LICENSE.txt` adıyla bulunur. Pakete giren .NET bileşenlerinin bildirimleri yanındaki `THIRD-PARTY-NOTICES.txt` dosyasındadır.

MIT lisansı FFmpeg'i kapsamaz. Uygulama FFmpeg'i ayrı bir program olarak çağırır, FFmpeg kodunu içermez. GPL FFmpeg derlemesini uygulamayla birlikte dağıtacaksanız FFmpeg lisansına uyun (kaynak kodu bağlantısı vb.).
