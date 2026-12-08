using System.Collections.Concurrent;
using System.Globalization;
using System.Resources;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core;

/// <summary>
/// Arayüz dili. Kaynak koddaki Türkçe metin aynı zamanda anahtardır (gettext düzeni): <c>Loc.T("Kuyruk")</c> Türkçe
/// çalışırken metnin kendisini, İngilizce çalışırken <c>Localization/Strings.en.resx</c> içindeki karşılığını verir.
/// Karşılığı olmayan metin Türkçe kalır: eksik bir çeviri uygulamayı bozmaz, <c>LocalizationTests</c> onu yakalar.
/// Dil açılışta bir kez seçilir (<see cref="Use"/>); listeler ve ekranlar o dille kurulduğu için sonradan
/// değiştirmek uygulamanın yeniden açılmasını gerektirir.
/// </summary>
public static partial class Loc
{
    private static readonly ResourceManager Resources = new("FFmpegBatchGui.Core.Localization.Strings", typeof(Loc).Assembly);
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo EnglishResources = CultureInfo.GetCultureInfo("en");
    private static readonly ConcurrentDictionary<string, string> English = new(StringComparer.Ordinal);
    private static readonly AsyncLocal<StrongBox?> Scoped = new();
    // Uygulama kendi dilini seçmeden önceki Windows ayarı. Görüntü dili İngilizce, bölge biçimi Türkçe olan bilgisayar
    // Türkiye'de yaygındır: ikisinden biri Türkçeyse kullanıcı Türkçe okur.
    private static readonly bool SystemIsTurkish =
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" || CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "tr";
    private static volatile bool _turkish = true;

    private sealed record StrongBox(bool Turkish);

    /// <summary>Geçerli dil Türkçe mi (kaynak metinler olduğu gibi mi gösteriliyor).</summary>
    public static bool IsTurkish => Scoped.Value?.Turkish ?? _turkish;

    /// <summary>Geçerli dil; "Windows ile aynı" seçimi çözülmüş haliyle.</summary>
    public static AppLanguage Language => IsTurkish ? AppLanguage.Turkish : AppLanguage.English;

    /// <summary>Sayı ve tarihlerin yazılacağı biçim: Türkçe arayüzde 1,5 GB, İngilizce arayüzde 1.5 GB.</summary>
    public static CultureInfo Culture => IsTurkish ? TurkishCulture : EnglishCulture;

    /// <summary>Uygulamanın dilini seçer. Açılışta, ekranlar ve listeler kurulmadan önce çağrılır.</summary>
    public static void Use(AppLanguage language) => _turkish = Resolve(language) == AppLanguage.Turkish;

    /// <summary>"Windows ile aynı" seçimini çözer: Windows'un görüntü dili ya da bölge biçimi Türkçe ise Türkçe, değilse İngilizce.</summary>
    public static AppLanguage Resolve(AppLanguage language, CultureInfo? system = null) => language switch
    {
        AppLanguage.Turkish => AppLanguage.Turkish,
        AppLanguage.English => AppLanguage.English,
        _ => (system is null ? SystemIsTurkish : system.TwoLetterISOLanguageName == "tr") ? AppLanguage.Turkish : AppLanguage.English
    };

    /// <summary>
    /// Yalnızca çağıran akışta (ve ondan başlayan işlerde) geçerli bir dil seçer; dönen nesne bırakılınca eski dile
    /// dönülür. Testler içindir: aynı anda koşan öteki testlerin dili değişmez.
    /// </summary>
    public static IDisposable Scope(AppLanguage language)
    {
        var previous = Scoped.Value;
        Scoped.Value = new StrongBox(Resolve(language) == AppLanguage.Turkish);
        return new Restore(previous);
    }

    private sealed class Restore(StrongBox? previous) : IDisposable
    {
        public void Dispose() => Scoped.Value = previous;
    }

    /// <summary>Metnin geçerli dildeki karşılığı.</summary>
    public static string T(string text) => IsTurkish ? text : Translate(text);

    /// <summary>
    /// Yer tutuculu metin: <c>Loc.T("{0} dosya eklendi.", sayi)</c>. Çeviride sıra değişebilir ve sayıya göre
    /// tekil ya da çoğul sözcük seçilebilir: <c>{0} {0|file|files} added.</c>
    /// </summary>
    public static string T(string format, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, IsTurkish ? format : Plural(Translate(format), args), args);

    /// <summary>
    /// Aynı Türkçe sözcüğün İngilizcede iki ayrı karşılığı olduğunda kullanılır: “Açık” bir anahtar için “On”, tema
    /// için “Light” demektir. Türkçede metin olduğu gibi döner; çeviri resx'te “[bağlam] metin” kaydından okunur
    /// (<c>Loc.C("tema", "Açık")</c> → “[tema] Açık”). Bağlamlı kayıt yoksa metnin olağan çevirisi kullanılır.
    /// </summary>
    public static string C(string context, string text)
    {
        if (IsTurkish) return text;
        var key = ContextKey(context, text);
        var english = Translate(key);
        return english == key ? Translate(text) : english;
    }

    /// <summary>Bağlamlı bir metnin resx'teki açıklaması: “[bağlam] metin”.</summary>
    public static string ContextKey(string context, string text) => $"[{context}] {text}";

    /// <summary>Metnin İngilizce karşılığı; yoksa metnin kendisi.</summary>
    public static string Translate(string text) => English.GetOrAdd(text, static key => Resources.GetString(KeyOf(key), EnglishResources) ?? key);

    /// <summary>İngilizce karşılığı var mı (testler eksik çeviriyi bununla bulur).</summary>
    public static bool HasTranslation(string text) => Resources.GetString(KeyOf(text), EnglishResources) is not null;

    /// <summary>
    /// Metnin resx dosyasındaki adı. Metnin kendisi ad olamıyor: kaynak dosyaları büyük-küçük harf ayırmadan
    /// karşılaştırılır ve "Sırada" ile "sırada" aynı sayılır. Ad, metnin SHA-256 özetinin başıdır; metnin kendisi
    /// resx'te açıklama (comment) olarak durur.
    /// </summary>
    public static string KeyOf(string text) => "s" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 8);

    [GeneratedRegex(@"\{(\d+)\|([^|{}]*)\|([^{}]*)\}")]
    private static partial Regex PluralRegex();

    private static string Plural(string format, object?[] args) => format.Contains('|')
        ? PluralRegex().Replace(format, m =>
        {
            var index = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return index < args.Length && IsOne(args[index]) ? m.Groups[2].Value : m.Groups[3].Value;
        })
        : format;

    private static bool IsOne(object? value) => value switch
    {
        int i => i == 1,
        long l => l == 1,
        double d => d == 1,
        _ => false
    };
}

/// <summary>
/// Dile bağlı, bir kez kurulan tablo (ön ayar listesi, hata kuralları, dil adları…). Her dil için ayrı kurulur ve
/// saklanır; böylece statik bir tablo, uygulama hangi dille açıldıysa o dildeki metinleri taşır.
/// </summary>
public sealed class Localized<T>(Func<T> build) where T : class
{
    private readonly object _gate = new();
    private T? _turkish;
    private T? _english;

    public T Value
    {
        get
        {
            var turkish = Loc.IsTurkish;
            if ((turkish ? _turkish : _english) is { } ready) return ready;
            lock (_gate)
            {
                if (turkish) return _turkish ??= build();
                return _english ??= build();
            }
        }
    }
}
