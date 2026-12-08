using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Output;
using FFmpegBatchGui.Core.Presets;
using FFmpegBatchGui.Core.Queue;
using FFmpegBatchGui.Core.Transcoding;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// İngilizce arayüz. Koddaki Türkçe metin anahtardır; karşılıkları <c>Strings.en.resx</c> içindedir. Buradaki testler
/// kaynak kodu düz metin olarak okur: çevirisi unutulmuş bir metin, yer tutucusu eksik bir çeviri ya da artık
/// kullanılmayan bir kayıt derlemede değil burada yakalanır.
/// </summary>
public partial class LocalizationTests
{
    private static readonly string Root = RepoRoot();
    private static readonly string ResxPath = Path.Combine(Root, "src", "FFmpegBatchGui.Core", "Localization", "Strings.en.resx");

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "FFmpegBatchGui.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Depo kökü bulunamadı (FFmpegBatchGui.slnx).");
    }

    private static IEnumerable<string> SourceFiles(string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Root, "src"), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));

    [GeneratedRegex("""Loc\.T\(\s*"((?:[^"\\]|\\.)*)"(\s*\))?""")]
    private static partial Regex CodeCall();

    [GeneratedRegex("l:Tr\\.(?:Text|Content|Header|ToolTip|Name|Placeholder)(?:=\"|\" Value=\")([^\"]*)\"")]
    private static partial Regex XamlText();

    [GeneratedRegex("""Loc\.C\(\s*"((?:[^"\\]|\\.)*)"\s*,\s*"((?:[^"\\]|\\.)*)"\s*\)""")]
    private static partial Regex ContextCall();

    [GeneratedRegex("""Loc\.T\(\s*(?!")|Loc\.C\((?!\s*"(?:[^"\\]|\\.)*"\s*,\s*"(?:[^"\\]|\\.)*"\s*\))""")]
    private static partial Regex CallWithoutConstant();

    [GeneratedRegex(@"\{(\d+)")]
    private static partial Regex Placeholder();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex XamlComment();

    [GeneratedRegex("(?<!l:Tr\\.)\\b(Text|Content|Header|ToolTip\\.Tip|PlaceholderText|Title|AutomationProperties\\.Name)=\"([^\"{][^\"]*)\"")]
    private static partial Regex XamlLiteral();

    [GeneratedRegex(@"<([\w:.]+)[^<>]*>([^<>]+)<")]
    private static partial Regex XamlTextNode();

    private static string Unescape(string literal)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < literal.Length; i++)
        {
            if (literal[i] != '\\') { sb.Append(literal[i]); continue; }
            var next = literal[++i];
            switch (next)
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case '0': sb.Append('\0'); break;
                case 'u':
                    sb.Append((char)int.Parse(literal.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default: sb.Append(next); break;      // \" \\ \'
            }
        }
        return sb.ToString();
    }

    /// <summary>Kaynaktaki çevrilecek metinler: metin → (ilk geçtiği yer, yer tutuculu çağrıda mı kullanılıyor).</summary>
    private static Dictionary<string, (string Where, bool Formatted)> SourceTexts()
    {
        var texts = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
        void Add(string text, string file, bool formatted)
        {
            var where = Path.GetRelativePath(Root, file);
            if (texts.TryGetValue(text, out var known)) texts[text] = (known.Item1, known.Item2 || formatted);
            else texts[text] = (where, formatted);
        }
        // Loc.cs yalnızca açıklamalarında örnek çağrılar taşır
        foreach (var file in SourceFiles("*.cs").Where(f => Path.GetFileName(f) != "Loc.cs"))
        {
            var code = File.ReadAllText(file);
            foreach (Match m in CodeCall().Matches(code))
                Add(Unescape(m.Groups[1].Value), file, formatted: !m.Groups[2].Success);
            foreach (Match m in ContextCall().Matches(code))
                Add(Loc.ContextKey(Unescape(m.Groups[1].Value), Unescape(m.Groups[2].Value)), file, formatted: false);
        }
        foreach (var file in SourceFiles("*.axaml"))
            foreach (Match m in XamlText().Matches(File.ReadAllText(file)))
                Add(WebUtility.HtmlDecode(m.Groups[1].Value), file, formatted: false);
        return texts;
    }

    private static List<(string Name, string Turkish, string English)> ResourceEntries() =>
        XDocument.Load(ResxPath).Root!.Elements("data")
            .Select(d => ((string)d.Attribute("name")!, (string?)d.Element("comment") ?? "", (string?)d.Element("value") ?? ""))
            .ToList();

    private static string Paste(string turkish) =>
        $"  <data name=\"{Loc.KeyOf(turkish)}\" xml:space=\"preserve\">\n    <value>…</value>\n    <comment>{new XText(turkish)}</comment>\n  </data>";

    [Fact]
    public void Turkish_is_the_source_text_and_the_default()
    {
        Assert.True(Loc.IsTurkish);
        Assert.Equal(AppLanguage.Turkish, Loc.Language);
        Assert.Equal("Kuyruk", Loc.T("Kuyruk"));
        Assert.Equal("3 dosya", Loc.T("{0} dosya", 3));
        Assert.Equal("tr-TR", Loc.Culture.Name);
    }

    [Fact]
    public void English_translates_reorders_and_picks_singular_or_plural()
    {
        using (Loc.Scope(AppLanguage.English))
        {
            Assert.False(Loc.IsTurkish);
            Assert.Equal("en-US", Loc.Culture.Name);
            Assert.Equal("Queue", Loc.T("Kuyruk"));
            Assert.Equal("1 file", Loc.T("{0} dosya", 1));
            Assert.Equal("3 files", Loc.T("{0} dosya", 3));
            // Sözcük sırası çeviride değişebilir
            Assert.Equal("12 GB free on drive C:", Loc.T("{0} sürücüsünde {1} boş", "C:", "12 GB"));
            Assert.Equal("took 5 min 2 s", Loc.T("{0} sürdü", Loc.T("{0} dk {1} sn", 5, 2)));
            // Büyük-küçük harf ayrı metinlerdir
            Assert.Equal("Queued", Loc.T("Sırada"));
            Assert.Equal("queued", Loc.T("sırada"));
            // Karşılığı olmayan metin olduğu gibi kalır; uygulama bozulmaz
            Assert.Equal("Çevirisi olmayan bir metin", Loc.T("Çevirisi olmayan bir metin"));
            Assert.Equal("yok 7", Loc.T("yok {0}", 7));
        }
        Assert.True(Loc.IsTurkish);
        Assert.Equal("Kuyruk", Loc.T("Kuyruk"));
    }

    [Fact]
    public async Task A_scoped_language_does_not_leak_into_work_running_beside_it()
    {
        // Testler aynı anda koşar; İngilizce deneyen bir test, Türkçe metin bekleyen ötekileri etkilememeli.
        using var ready = new ManualResetEventSlim();
        using var asked = new ManualResetEventSlim();
        string? seenBeside = null;
        var beside = new Thread(() =>
        {
            ready.Wait();
            seenBeside = Loc.T("Kuyruk");
            asked.Set();
        });
        beside.Start();

        using (Loc.Scope(AppLanguage.English))
        {
            ready.Set();
            Assert.True(asked.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal("Queue", Loc.T("Kuyruk"));
            // Kapsamın içinden başlatılan iş ise aynı dili görür
            Assert.Equal("Queue", await Task.Run(() => Loc.T("Kuyruk")));
            Assert.Equal("Queue", Loc.T("Kuyruk"));
        }
        beside.Join();
        Assert.Equal("Kuyruk", seenBeside);
    }

    [Fact]
    public void One_turkish_word_can_have_two_english_meanings()
    {
        // “Açık”: anahtar açık (On) ve açık tema (Light). “Orta”: orta düzey (Medium) ve ortada (Center).
        Assert.Equal("Açık", Loc.C("tema", "Açık"));
        Assert.Equal("Orta", Loc.C("konum", "Orta"));
        using (Loc.Scope(AppLanguage.English))
        {
            Assert.Equal("On", Loc.T("Açık"));
            Assert.Equal("Light", Loc.C("tema", "Açık"));
            Assert.Equal("Off", Loc.T("Kapalı"));
            Assert.Equal("Medium", Loc.T("Orta"));
            Assert.Equal("Center", Loc.C("konum", "Orta"));
            // Bağlamlı kaydı olmayan metin olağan çevirisine düşer
            Assert.Equal("Queue", Loc.C("başka bir yer", "Kuyruk"));
            Assert.Equal("Çevirisi olmayan", Loc.C("tema", "Çevirisi olmayan"));
        }
    }

    [Theory]
    [InlineData(AppLanguage.System, "tr-TR", AppLanguage.Turkish)]
    [InlineData(AppLanguage.System, "tr", AppLanguage.Turkish)]
    [InlineData(AppLanguage.System, "en-US", AppLanguage.English)]
    [InlineData(AppLanguage.System, "de-DE", AppLanguage.English)]
    [InlineData(AppLanguage.Turkish, "en-US", AppLanguage.Turkish)]
    [InlineData(AppLanguage.English, "tr-TR", AppLanguage.English)]
    public void Windows_language_decides_only_when_nothing_was_chosen(AppLanguage chosen, string windows, AppLanguage expected) =>
        Assert.Equal(expected, Loc.Resolve(chosen, CultureInfo.GetCultureInfo(windows)));

    [Fact]
    public void Saved_language_is_read_before_the_rest_of_the_settings()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ffbg-dil-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Dosya da klasör de yok: Windows'a bakılır ve klasör oluşturulmaz
            Assert.Equal(AppLanguage.System, JsonStore.ReadLanguage(folder));
            Assert.False(Directory.Exists(folder));

            var store = new JsonStore(folder);
            store.Save("settings.json", new AppSettings { Language = AppLanguage.English });
            Assert.Equal(AppLanguage.English, JsonStore.ReadLanguage(folder));
            Assert.Equal(AppLanguage.English, store.Load("settings.json", () => new AppSettings()).Language);

            store.Save("settings.json", new AppSettings { Language = AppLanguage.Turkish });
            Assert.Equal(AppLanguage.Turkish, JsonStore.ReadLanguage(folder));

            // Eski sürümün dosyası (dil yok), tanınmayan değer ve bozuk dosya
            foreach (var content in new[] { "{ \"theme\": \"Light\" }", "{ \"language\": \"Klingonca\" }", "{ \"language\": 7 }", "[1, 2]", "bu json değil" })
            {
                File.WriteAllText(Path.Combine(folder, "settings.json"), content);
                Assert.Equal(AppLanguage.System, JsonStore.ReadLanguage(folder));
            }
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Tables_built_once_carry_the_language_they_are_asked_in()
    {
        var turkish = BuiltInPresets.All;
        Assert.Equal("Arşiv · HEVC 10-bit", turkish.First(p => p.Id == "archive-hevc-10").Name);
        Assert.Equal("Türkçe (tr)", TrackSelector.DisplayName("tur"));
        Assert.Equal("Diskte yer kalmadı.", ErrorExplainer.Explain(["av_interleaved_write_frame(): No space left on device"]).Message);

        using (Loc.Scope(AppLanguage.English))
        {
            var english = BuiltInPresets.All;
            Assert.NotSame(turkish, english);
            Assert.Equal("Archive · HEVC 10-bit", english.First(p => p.Id == "archive-hevc-10").Name);
            Assert.Equal("Archive", english.First(p => p.Id == "archive-hevc-10").Group);
            // Kimlikler dilden bağımsızdır: kayıtlı kuyruk ve varsayılan ön ayar iki dilde de bulunur
            Assert.Equal(turkish.Select(p => p.Id), english.Select(p => p.Id));
            // Dosya adına giren etiket dile uyar ve iki dilde de dosya adında sorun çıkarmayan harflerle yazılır
            Assert.Equal("arsiv", turkish.First(p => p.Id == "archive-hevc-10").Tag);
            Assert.Equal("archive", english.First(p => p.Id == "archive-hevc-10").Tag);
            Assert.Equal(["vertical", "quality", "lossless", "audio"],
                new[] { "dikey-9-16", "hedef-kalite-hevc", "lossless-ffv1", "audio-mp3" }.Select(id => english.First(p => p.Id == id).Tag));
            Assert.All(turkish.Concat(english), p => Assert.Matches("^[a-z0-9]+$", p.Tag));
            Assert.Same(english, BuiltInPresets.All);

            Assert.Equal("Turkish (tr)", TrackSelector.DisplayName("tur"));
            Assert.Equal("language not specified", TrackSelector.DisplayName(null));
            var error = ErrorExplainer.Explain(["av_interleaved_write_frame(): No space left on device"]);
            Assert.Equal("The disk is full.", error.Message);
            Assert.Equal("Choose another destination folder or free up space.", error.Fix);
        }
        Assert.Same(turkish, BuiltInPresets.All);
    }

    [Fact]
    public void Output_names_follow_the_language_and_accept_tags_in_both()
    {
        var web = BuiltInPresets.All.First(p => p.Id == "web-vp9");
        var folder = Path.Combine(Path.GetTempPath(), "Videolar");
        OutputRequest Request() => new() { SourcePath = Path.Combine(folder, "Klip.mp4"), Preset = web, Settings = web.Settings, Media = TestData.Sdr() };

        using (Loc.Scope(AppLanguage.English))
        {
            var options = new BatchOptions();
            Assert.Equal("{name}_{preset}", options.NameTemplate);
            Assert.Equal(Path.Combine(folder, "Converted", "Klip_web.webm"), OutputPathResolver.Resolve(Request(), options, _ => false));
            Assert.Equal("_merged", OutputPathResolver.MergedSuffix);
            // Türkçe arayüzle kaydedilmiş şablon İngilizce arayüzde de çalışır
            Assert.Equal("Klip_web_vp9", OutputPathResolver.RenderName("{ad}_{önayar}_{codec}", Request(), options));
        }
        var turkish = new BatchOptions();
        Assert.Equal("{ad}_{önayar}", turkish.NameTemplate);
        Assert.Equal("Klip_web_vp9", OutputPathResolver.RenderName("{name}_{preset}_{codec}", Request(), turkish));
    }

    [Fact]
    public void Every_text_in_the_source_has_an_english_translation()
    {
        var texts = SourceTexts();
        Assert.True(texts.Count > 800, $"Kaynakta yalnızca {texts.Count} metin bulundu; tarama bozulmuş olabilir.");

        var missing = texts.Where(t => !Loc.HasTranslation(t.Key)).OrderBy(t => t.Value.Where, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0,
            $"{missing.Count} metnin İngilizcesi yok. Aşağıdaki kayıtları Strings.en.resx dosyasına ekleyip <value> içine çeviriyi yazın:\n\n"
            + string.Join("\n", missing.Select(m => $"<!-- {m.Value.Where} -->\n{Paste(m.Key)}")));
    }

    [Fact]
    public void Screens_have_no_text_that_bypasses_translation()
    {
        // Text="Kuyruk" yazılmış bir öğe derlenir ve Türkçe arayüzde doğru görünür; eksik ancak İngilizce açılınca
        // fark edilir. İki dilde aynı kalan adlar (marka, program, kısayol) ve simge yazı tipi kodları serbesttir.
        string[] sameInBothLanguages = ["FFmpeg", "ffmpeg", "ffprobe", "FFmpeg Batch GUI", "gyan.dev (full)", "BtbN (GitHub)", " · side project GAMES", "Ctrl+O", "Ctrl K"];
        var literals = new List<string>();
        var screens = 0;
        foreach (var file in SourceFiles("*.axaml"))
        {
            var xaml = XamlComment().Replace(File.ReadAllText(file), "");
            var where = Path.GetRelativePath(Root, file);
            if (xaml.Contains("l:Tr.", StringComparison.Ordinal)) screens++;

            void Check(string raw, string property)
            {
                var text = WebUtility.HtmlDecode(raw);
                if (text.Count(char.IsLetter) < 2 || sameInBothLanguages.Contains(text)) return;
                literals.Add($"{where}: {property}\"{text}\"");
            }
            foreach (Match m in XamlLiteral().Matches(xaml)) Check(m.Groups[2].Value, m.Groups[1].Value + "=");
            foreach (Match m in XamlTextNode().Matches(xaml))
                if (m.Groups[1].Value != "FontFamily") Check(m.Groups[2].Value.Trim(), "");
        }
        Assert.True(screens >= 8, $"Çevrilen metin taşıyan yalnızca {screens} ekran bulundu; tarama bozulmuş olabilir.");
        Assert.True(literals.Count == 0,
            "Bu yazılar çevrilmeden ekrana gider. Text=\"…\" yerine l:Tr.Text=\"…\" yazın (Content, Header, ToolTip ve ekran okuyucu adı için de l:Tr vardır):\n"
            + string.Join("\n", literals));
    }

    [Fact]
    public void Text_passed_to_loc_is_always_a_constant()
    {
        // Sabit olmayan metnin çevirisi denetlenemez (yukarıdaki test onu göremez). Tek istisna, XAML'den gelen
        // metni çeviren Tr sınıfıdır; onun metinleri XAML'den ayrıca okunur.
        var offenders = SourceFiles("*.cs")
            .Where(f => Path.GetFileName(f) is not ("Loc.cs" or "Tr.cs"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetRelativePath(Root, f), Line: i + 1, Text: line)))
            .Where(l => CallWithoutConstant().IsMatch(l.Text))
            .Select(l => $"{l.File}:{l.Line}: {l.Text.Trim()}")
            .ToList();
        Assert.True(offenders.Count == 0, "Loc.T sabit bir metinle çağrılmalı:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Translations_keep_placeholders_and_surrounding_spaces()
    {
        var problems = new List<string>();
        using (Loc.Scope(AppLanguage.English))
        {
            foreach (var (turkish, info) in SourceTexts())
            {
                var english = Loc.Translate(turkish);
                if (string.IsNullOrWhiteSpace(english)) problems.Add($"boş çeviri: “{turkish}”");

                // Parça olarak birleştirilen metinlerde baştaki ve sondaki boşluk anlam taşır
                if (char.IsWhiteSpace(turkish[0]) != char.IsWhiteSpace(english[0]) || char.IsWhiteSpace(turkish[^1]) != char.IsWhiteSpace(english[^1]))
                    problems.Add($"baştaki ya da sondaki boşluk farklı: “{turkish}” → “{english}”");

                if (!info.Formatted) continue;
                static SortedSet<int> Holes(string format) =>
                    [.. Placeholder().Matches(format.Replace("{{", "").Replace("}}", "")).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
                var expected = Holes(turkish);
                if (!expected.SetEquals(Holes(english)))
                {
                    problems.Add($"yer tutucular farklı: “{turkish}” → “{english}”");
                    continue;
                }
                try
                {
                    var args = Enumerable.Repeat<object?>(1, expected.Count == 0 ? 0 : expected.Max + 1).ToArray();
                    _ = Loc.T(turkish, args);
                }
                catch (FormatException ex)
                {
                    problems.Add($"biçim hatası ({ex.Message}): “{turkish}” → “{english}”");
                }
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Resource_file_has_no_broken_or_unused_entries()
    {
        var texts = SourceTexts();
        var entries = ResourceEntries();
        var problems = new List<string>();

        foreach (var group in entries.GroupBy(e => e.Name).Where(g => g.Count() > 1))
            problems.Add($"aynı kayıt {group.Count()} kez var: “{group.First().Turkish}”");
        foreach (var e in entries)
        {
            // Ad, açıklamadaki Türkçe metnin özetidir; açıklama elle düzeltildiyse ad eski metne ait kalır
            if (e.Name != Loc.KeyOf(e.Turkish)) problems.Add($"kaydın adı metniyle uyuşmuyor (olması gereken {Loc.KeyOf(e.Turkish)}): “{e.Turkish}”");
            else if (!texts.ContainsKey(e.Turkish)) problems.Add($"artık kullanılmıyor, silinmeli: “{e.Turkish}”");
            if (e.English.Length == 0) problems.Add($"çevirisi boş: “{e.Turkish}”");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.Equal(texts.Count, entries.Count);
    }

    [Fact]
    public void Texts_that_quote_another_text_use_its_translation()
    {
        // “Kalite seviyesi”ndeki değer… gibi iletiler arayüzdeki bir yazıyı anar; İngilizcede de ekrandaki adıyla anmalı.
        var texts = SourceTexts();
        var problems = new List<string>();
        foreach (var turkish in texts.Keys)
        {
            foreach (Match quote in Regex.Matches(turkish, "“([^”{}]+)”"))
            {
                var quoted = quote.Groups[1].Value;
                if (!texts.ContainsKey(quoted)) continue;
                var english = Loc.Translate(turkish);
                var expected = $"“{Loc.Translate(quoted)}”";
                if (!english.Contains(expected, StringComparison.Ordinal))
                    problems.Add($"“{turkish}” → “{english}” içinde {expected} geçmeli");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));

        // Kod, kuyruk özetinin içinde bu parçayı arar (MainViewModel.RemainingPart): iki çeviri aynı başlamalı
        Assert.StartsWith(Loc.Translate(" · yaklaşık "), Loc.Translate(" · yaklaşık {0} kaldı"));
        // İletilerde adı geçen ön ayar, listedeki adıyla anılır
        Assert.StartsWith("Change container only", Loc.Translate("Yalnızca kapsayıcı değiştir (MKV → MP4)"));
    }
}
