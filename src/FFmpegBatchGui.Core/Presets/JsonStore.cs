using System.Text.Json;
using FFmpegBatchGui.Core.Models;

namespace FFmpegBatchGui.Core.Presets;

/// <summary>%AppData%\FFmpegBatchGui altında JSON dosyaları. Yazma atomiktir (geçici dosya + değiştir).</summary>
public sealed class JsonStore
{
    public string Folder { get; }

    public JsonStore(string? folder = null)
    {
        Folder = folder ?? DefaultFolder;
        Directory.CreateDirectory(Folder);
    }

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FFmpegBatchGui");

    /// <summary>
    /// Kayıtlı arayüz dili. Ayarların tamamı yüklenmeden önce okunur, çünkü varsayılan metinler (klasör adı, ad
    /// şablonu) ve listeler bu dille kurulur. Klasör oluşturulmaz; dosya yoksa ya da okunamıyorsa "Windows ile aynı".
    /// </summary>
    public static AppLanguage ReadLanguage(string? folder = null)
    {
        try
        {
            var path = Path.Combine(folder ?? DefaultFolder, "settings.json");
            if (!File.Exists(path)) return AppLanguage.System;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("language", out var value) && value.ValueKind == JsonValueKind.String
                   && Enum.TryParse<AppLanguage>(value.GetString(), ignoreCase: true, out var language) && Enum.IsDefined(language)
                ? language
                : AppLanguage.System;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return AppLanguage.System;
        }
    }

    public string ThumbnailCache => Path.Combine(Folder, "thumbs");

    public T Load<T>(string name, Func<T> fallback)
    {
        var path = Path.Combine(Folder, name);
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json.Options) ?? fallback();
        }
        catch (JsonException)
        {
            // Bozuk dosyayı kenara al, varsayılanla devam et
            try { File.Copy(path, path + ".bozuk", overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dosya kilitli ya da okunamıyor: uygulama açılabilsin diye varsayılanla devam et
        }
        return fallback();
    }

    public void Save<T>(string name, T value)
    {
        var path = Path.Combine(Folder, name);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json.Options));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Yerleşik ön ayarlar + kullanıcı ön ayarları. Yerleşikler salt okunurdur; düzenlenirse kopyası oluşur.</summary>
public sealed class PresetLibrary
{
    private const string FileName = "presets.json";
    private readonly JsonStore _store;
    private readonly List<Preset> _user;

    public PresetLibrary(JsonStore store)
    {
        _store = store;
        _user = store.Load(FileName, () => new List<Preset>());
    }

    public IReadOnlyList<Preset> All => [.. BuiltInPresets.All, .. _user];
    public IReadOnlyList<Preset> User => _user;

    public Preset? Find(string id) => All.FirstOrDefault(p => p.Id == id);
    public Preset Default(string? id) => (id is null ? null : Find(id)) ?? BuiltInPresets.All[0];

    public Preset Add(Preset p)
    {
        p.BuiltIn = false;
        _user.Add(p);
        Save();
        return p;
    }

    public void Update(Preset p)
    {
        if (p.BuiltIn) throw new InvalidOperationException(Loc.T("Yerleşik ön ayar değiştirilemez; önce çoğaltın."));
        Save();
    }

    public void Remove(Preset p)
    {
        if (_user.Remove(p)) Save();
    }

    public void Save() => _store.Save(FileName, _user);
}
