using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Transcoding;

/// <summary>
/// Hangi ses ve altyazı parçalarının çıktıya gireceğine tek yerden karar verir. Argüman üretimi, hedef boyut
/// hesabı, ses ölçümü ve çıktı doğrulaması aynı listeyi kullanmak zorundadır; yoksa "3 ses bekleniyordu, 1 bulundu"
/// gibi tutarsızlıklar çıkar.
/// </summary>
public static class TrackSelector
{
    /// <summary>
    /// Dosyalar dili üç harfle (tur, eng), kullanıcılar çoğunlukla iki harfle ya da adıyla (tr, türkçe) yazar.
    /// Hepsi tek bir anahtara indirgenir. ISO 639-2'nin iki ayrı üç harfli biçimi de (ger/deu, fre/fra) kapsanır.
    /// </summary>
    private static readonly Dictionary<string, string> Canonical = BuildTable(
        "tr|tur|turkish|türkçe|turkce",
        "en|eng|english|ingilizce|İngilizce",
        "de|ger|deu|german|almanca|deutsch",
        "fr|fre|fra|french|fransızca|fransizca|français",
        "es|spa|spanish|ispanyolca|İspanyolca|español",
        "it|ita|italian|italyanca|İtalyanca|italiano",
        "pt|por|portuguese|portekizce",
        "ru|rus|russian|rusça|rusca",
        "ja|jpn|japanese|japonca",
        "ko|kor|korean|korece",
        "zh|chi|zho|chinese|çince|cince|cmn|yue",
        "ar|ara|arabic|arapça|arapca",
        "fa|per|fas|persian|farsça|farsca",
        "az|aze|azerbaijani|azerice|azerbaycanca",
        "ku|kur|kurdish|kürtçe|kurtce",
        "nl|dut|nld|dutch|felemenkçe|felemenkce|hollandaca",
        "pl|pol|polish|lehçe|lehce",
        "sv|swe|swedish|isveççe|isvecce",
        "no|nor|nob|nno|norwegian|norveççe|norvecce",
        "da|dan|danish|danca",
        "fi|fin|finnish|fince",
        "el|gre|ell|greek|yunanca",
        "he|heb|hebrew|ibranice|İbranice",
        "hi|hin|hindi|hintçe|hintce",
        "uk|ukr|ukrainian|ukraynaca",
        "cs|cze|ces|czech|çekçe|cekce",
        "hu|hun|hungarian|macarca",
        "ro|rum|ron|romanian|rumence",
        "bg|bul|bulgarian|bulgarca",
        "sr|srp|serbian|sırpça|sirpca",
        "hr|hrv|croatian|hırvatça|hirvatca",
        "id|ind|indonesian|endonezce",
        "th|tha|thai|tayca",
        "vi|vie|vietnamese|vietnamca",
        "und|undetermined|bilinmiyor|belirsiz");

    private static Dictionary<string, string> BuildTable(params string[] rows)
    {
        var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var names = row.Split('|');
            foreach (var name in names) table[name] = names[0];
        }
        return table;
    }

    /// <summary>"TUR", "tr", "tr-TR", "Türkçe" → "tr". Tanınmayan kod küçük harfle aynen döner.</summary>
    public static string Normalize(string? language)
    {
        var key = (language ?? "").Trim();
        if (key.Length == 0) return "";
        if (Canonical.TryGetValue(key, out var direct)) return direct;
        // "pt-BR", "en_US": bölge eki atılır
        var cut = key.IndexOfAny(['-', '_']);
        if (cut > 0 && Canonical.TryGetValue(key[..cut], out var region)) return region;
        return key.ToLowerInvariant();
    }

    private static readonly Localized<Dictionary<string, string>> LanguageNames = new(() => new()
    {
        ["tr"] = Loc.T("Türkçe"), ["en"] = Loc.T("İngilizce"), ["de"] = Loc.T("Almanca"), ["fr"] = Loc.T("Fransızca"), ["es"] = Loc.T("İspanyolca"), ["it"] = Loc.T("İtalyanca"),
        ["pt"] = Loc.T("Portekizce"), ["ru"] = Loc.T("Rusça"), ["ja"] = Loc.T("Japonca"), ["ko"] = Loc.T("Korece"), ["zh"] = Loc.T("Çince"), ["ar"] = Loc.T("Arapça"),
        ["fa"] = Loc.T("Farsça"), ["az"] = Loc.T("Azerice"), ["ku"] = Loc.T("Kürtçe"), ["nl"] = Loc.T("Felemenkçe"), ["pl"] = Loc.T("Lehçe"), ["sv"] = Loc.T("İsveççe"),
        ["no"] = Loc.T("Norveççe"), ["da"] = Loc.T("Danca"), ["fi"] = Loc.T("Fince"), ["el"] = Loc.T("Yunanca"), ["he"] = Loc.T("İbranice"), ["hi"] = Loc.T("Hintçe"),
        ["uk"] = Loc.T("Ukraynaca"), ["cs"] = Loc.T("Çekçe"), ["hu"] = Loc.T("Macarca"), ["ro"] = Loc.T("Rumence"), ["bg"] = Loc.T("Bulgarca"), ["sr"] = Loc.T("Sırpça"),
        ["hr"] = Loc.T("Hırvatça"), ["id"] = Loc.T("Endonezce"), ["th"] = Loc.T("Tayca"), ["vi"] = Loc.T("Vietnamca")
    });

    /// <summary>Arayüzde gösterilecek dil adı: "tur" → "Türkçe (tr)". Dili yazılmamış parça için "dili belirtilmemiş".</summary>
    public static string DisplayName(string? language)
    {
        var code = Normalize(language);
        if (code is "" or "und") return Loc.T("dili belirtilmemiş");
        return LanguageNames.Value.TryGetValue(code, out var name) ? $"{name} ({code})" : code;
    }

    /// <summary>"tr, en" → ["tr", "en"]. Sıra korunur: ilk yazılan dil önceliklidir.</summary>
    public static IReadOnlyList<string> ParseLanguages(string? text) =>
        (text ?? "").Split([',', ';', '/', '|', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Normalize).Where(x => x.Length > 0).Distinct().ToList();

    /// <summary>Çıktıya girecek ses parçaları, çıktıdaki sırasıyla.</summary>
    public static List<AudioStreamInfo> Audio(EncodeSettings s, MediaInfo m)
    {
        if (s.Audio.Codec == AudioCodec.None || m.Audio.Count == 0 || s.Container == Container.Gif) return [];
        switch (s.Audio.Tracks)
        {
            case AudioTrackSelection.FirstOnly:
                return [m.Audio[0]];
            case AudioTrackSelection.ByLanguage:
                var picked = InLanguageOrder(m.Audio, ParseLanguages(s.Audio.Languages), a => a.Language);
                // İstenen dil yoksa dosya sessiz kalmasın: ilk parça alınır (normalleştirici bunu uyarı olarak bildirir).
                return picked.Count > 0 ? picked : [m.Audio[0]];
            default:
                return m.Audio.ToList();
        }
    }

    /// <summary>
    /// Bir dosyadan tek ses parçası gerektiğinde (farklı biçimli dosyalar birleştirilirken her parçadan biri)
    /// hangisi alınır? Dile göre seçimde istenen dildeki, yoksa ilk parça. Dosyada ses yoksa null.
    /// </summary>
    public static AudioStreamInfo? PrimaryAudio(EncodeSettings s, MediaInfo m)
    {
        if (m.Audio.Count == 0) return null;
        if (s.Audio.Tracks == AudioTrackSelection.ByLanguage
            && InLanguageOrder(m.Audio, ParseLanguages(s.Audio.Languages), a => a.Language).FirstOrDefault() is { } wanted)
            return wanted;
        return m.Audio[0];
    }

    /// <summary>İstenen dillerden hiçbiri kaynakta yok mu? (Uyarı metni için.)</summary>
    public static bool AudioLanguageMissing(EncodeSettings s, MediaInfo m)
    {
        if (s.Audio.Tracks != AudioTrackSelection.ByLanguage || m.Audio.Count == 0) return false;
        return InLanguageOrder(m.Audio, ParseLanguages(s.Audio.Languages), a => a.Language).Count == 0;
    }

    /// <summary>"Koru" kipinde çıktıya kopyalanacak gömülü altyazılar. Kapsayıcının taşıyamadıkları elenir.</summary>
    public static List<SubtitleStreamInfo> Subtitles(EncodeSettings s, MediaInfo m)
    {
        if (s.Subtitles.Mode != SubtitleMode.Keep) return [];
        List<SubtitleStreamInfo> carried = s.Container switch
        {
            Container.Mkv => m.Subtitles.ToList(),
            // MP4/MOV/WebM resim tabanlı (PGS, DVD) altyazı taşıyamaz
            Container.Mp4 or Container.Mov or Container.WebM => m.Subtitles.Where(x => x.IsText).ToList(),
            _ => []
        };
        var wanted = ParseLanguages(s.Subtitles.Languages);
        return wanted.Count == 0 ? carried : InLanguageOrder(carried, wanted, x => x.Language);
    }

    /// <summary>
    /// Gömülü ek dosyalar (altyazı yazı tipleri, belgeler) çıktıya taşınır mı? Yalnızca MKV ek taşır. Altyazı yoksa ekler
    /// yalnızca meta veri korunurken alınır: ekin adı ve türü etiketlerinde durur, onlar olmadan MKV yazılamaz.
    /// </summary>
    public static bool KeepsAttachments(EncodeSettings s, MediaInfo m) =>
        m.AttachmentCount > 0 && s.Container == Container.Mkv && s.Subtitles.Mode == SubtitleMode.Keep
        && (Subtitles(s, m).Count > 0 || (s.Metadata.KeepMetadata && !m.IsMerged));

    /// <summary>
    /// Videoya yakılacak gömülü altyazı ve "subtitles" filtresinin beklediği sıra numarası (dosyadaki tüm altyazı
    /// akışları arasındaki konumu). Yalnızca metin tabanlı altyazı yakılabilir; istenen dil yoksa ilk metin altyazı alınır.
    /// </summary>
    public static (SubtitleStreamInfo Stream, int FilterIndex)? BurnIn(EncodeSettings s, MediaInfo m)
    {
        var text = m.Subtitles.Where(x => x.IsText).ToList();
        if (text.Count == 0) return null;
        var wanted = ParseLanguages(s.Subtitles.Languages);
        var chosen = InLanguageOrder(text, wanted, x => x.Language).FirstOrDefault() ?? text[0];
        var index = 0;
        foreach (var sub in m.Subtitles)
        {
            if (ReferenceEquals(sub, chosen) || sub.Index == chosen.Index) break;
            index++;
        }
        return (chosen, index);
    }

    private static List<T> InLanguageOrder<T>(IReadOnlyList<T> tracks, IReadOnlyList<string> wanted, Func<T, string?> language)
    {
        var result = new List<T>();
        foreach (var lang in wanted)
            foreach (var t in tracks)
                if (Normalize(language(t)) == lang && !result.Contains(t))
                    result.Add(t);
        return result;
    }
}
