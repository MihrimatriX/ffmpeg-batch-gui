using FFmpegBatchGui.App.Infrastructure;
using FFmpegBatchGui.Core;
using FFmpegBatchGui.Core.Models;
using FFmpegBatchGui.Core.Probing;
using Microsoft.Win32;

namespace FFmpegBatchGui.App.Tests;

/// <summary>
/// Dosya Gezgini'ndeki sağ tık satırı. Gerçek yer (HKCU\Software\Classes) yerine her test kendi geçici
/// anahtarına yazar ve bitince onu siler; makinenin menüsüne dokunulmaz.
/// </summary>
public sealed class ExplorerMenuTests : IDisposable
{
    private const string Exe = @"C:\Program Files\FFmpeg Batch GUI\FFmpegBatchGui.exe";
    private readonly string _root = @"Software\FFmpegBatchGui.Tests\" + Guid.NewGuid().ToString("N");

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);

    private string? Value(string path, string name = "")
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{_root}\{path}");
        return key?.GetValue(name) as string;
    }

    private bool Exists(string path)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{_root}\{path}");
        return key is not null;
    }

    [Fact]
    public void Registering_adds_the_row_for_every_media_type_and_for_folders()
    {
        var menu = new ExplorerMenu(_root, Exe);
        Assert.Equal(ExplorerMenuState.Off, menu.State);
        Assert.Null(menu.RegisteredExe);
        Assert.Equal(MediaProbe.MediaExtensions.Count + 1, menu.Keys.Count);

        menu.Register();

        Assert.Equal(ExplorerMenuState.On, menu.State);
        Assert.Equal(Exe, menu.RegisteredExe);
        foreach (var where in new[] { @"SystemFileAssociations\.mkv", @"SystemFileAssociations\.mp3", "Directory" })
        {
            var verb = $@"{where}\shell\{ExplorerMenu.Verb}";
            Assert.Equal("FFmpeg Batch GUI ile dönüştür", Value(verb));
            Assert.Equal($"\"{Exe}\",0", Value(verb, "Icon"));
            Assert.Equal("Player", Value(verb, "MultiSelectModel"));      // 15'ten fazla dosya seçilince de görünsün
            // Yol tırnak içindedir: boşluklu klasör ve dosya adları tek argüman olarak gelir
            Assert.Equal($"\"{Exe}\" \"%1\"", Value(verb + @"\command"));
        }
        foreach (var extension in MediaProbe.MediaExtensions)
            Assert.True(Exists($@"SystemFileAssociations\{extension}\shell\{ExplorerMenu.Verb}\command"), extension);

        // İkinci kez yazmak bir şey bozmaz
        menu.Register();
        Assert.Equal(ExplorerMenuState.On, menu.State);
    }

    [Fact]
    public void Unregistering_leaves_nothing_behind_but_keeps_what_others_wrote()
    {
        // Başka bir programın aynı uzantıdaki satırı
        using (var other = Registry.CurrentUser.CreateSubKey($@"{_root}\SystemFileAssociations\.mp4\shell\BaskaProgram\command"))
            other.SetValue("", "\"C:\\baska.exe\" \"%1\"");

        var menu = new ExplorerMenu(_root, Exe);
        menu.Register();
        menu.Unregister();

        Assert.Equal(ExplorerMenuState.Off, menu.State);
        Assert.False(Exists($@"SystemFileAssociations\.mp4\shell\{ExplorerMenu.Verb}"));
        Assert.Equal("\"C:\\baska.exe\" \"%1\"", Value(@"SystemFileAssociations\.mp4\shell\BaskaProgram\command"));
        // Yalnızca bizim yazdığımız anahtarlar boş kabuklarıyla birlikte gider
        Assert.False(Exists(@"SystemFileAssociations\.mkv"));
        Assert.False(Exists("Directory"));

        // Kayıt yokken silmek hata vermez
        menu.Unregister();
        Assert.Equal(ExplorerMenuState.Off, menu.State);
    }

    [Fact]
    public void A_copy_that_moved_repairs_the_menu_but_leaves_another_living_copy_alone()
    {
        var current = new ExplorerMenu(_root, Exe);
        Assert.False(current.RepairIfMoved());      // kayıt yokken kendiliğinden eklenmez

        // Uygulama taşınmış: kayıt artık olmayan bir dosyayı gösteriyor
        var gone = @"C:\Eski Yer\FFmpegBatchGui.exe";
        new ExplorerMenu(_root, gone).Register();
        Assert.Equal(ExplorerMenuState.Stale, current.State);
        Assert.Equal(gone, current.RegisteredExe);
        Assert.True(current.RepairIfMoved());
        Assert.Equal(ExplorerMenuState.On, current.State);
        Assert.Equal(Exe, current.RegisteredExe);

        // Kayıt bu kopyanın ama eksik (yeni sürüm yeni bir uzantı tanıyor): tamamlanır
        Registry.CurrentUser.DeleteSubKeyTree($@"{_root}\SystemFileAssociations\.webm\shell\{ExplorerMenu.Verb}");
        Assert.Equal(ExplorerMenuState.Stale, current.State);
        Assert.True(current.RepairIfMoved());
        Assert.Equal(ExplorerMenuState.On, current.State);

        // Diskte duran başka bir kopyaya ait kayıt: dokunulmaz (hangisinin açılacağına kullanıcı karar verir)
        var living = Environment.ProcessPath!;
        new ExplorerMenu(_root, living).Register();
        Assert.Equal(ExplorerMenuState.Stale, current.State);
        Assert.False(current.RepairIfMoved());
        Assert.Equal(living, current.RegisteredExe);
        // Anahtarı elle açmak ise bu kopyaya bağlar
        current.Register();
        Assert.Equal(ExplorerMenuState.On, current.State);
    }

    [Fact]
    public void Row_text_follows_the_interface_language()
    {
        var label = $@"Directory\shell\{ExplorerMenu.Verb}";
        var menu = new ExplorerMenu(_root, Exe);
        menu.Register();
        Assert.Equal("FFmpeg Batch GUI ile dönüştür", Value(label));

        // Arayüz İngilizceye alınıp uygulama yeniden açılmış: satır eski dilde kalmıştır, açılışta yeniden yazılır
        using (Loc.Scope(AppLanguage.English))
        {
            Assert.Equal(ExplorerMenuState.Stale, menu.State);
            Assert.True(menu.RepairIfMoved());
            Assert.Equal(ExplorerMenuState.On, menu.State);
            Assert.Equal("Convert with FFmpeg Batch GUI", Value(label));
            Assert.Equal("Convert with FFmpeg Batch GUI", Value($@"SystemFileAssociations\.mkv\shell\{ExplorerMenu.Verb}"));
            Assert.Equal($"\"{Exe}\" \"%1\"", Value(label + @"\command"));
            Assert.False(menu.RepairIfMoved());     // dil de konum da yerinde: dokunulmaz
        }
        Assert.Equal(ExplorerMenuState.Stale, menu.State);
    }

    [Fact]
    public void Installer_command_switches_the_menu_without_opening_a_window()
    {
        var menu = new ExplorerMenu(_root, Exe);

        Assert.Equal(0, ExplorerMenu.TryRunCommand(["--explorer-menu", "on"], menu));
        Assert.Equal(ExplorerMenuState.On, menu.State);
        Assert.Equal(0, ExplorerMenu.TryRunCommand(["--EXPLORER-MENU", "OFF"], menu));
        Assert.Equal(ExplorerMenuState.Off, menu.State);

        // Tanınmayan ya da eksik seçenek: bir şey yapılmaz, hata kodu döner
        Assert.Equal(2, ExplorerMenu.TryRunCommand(["--explorer-menu"], menu));
        Assert.Equal(2, ExplorerMenu.TryRunCommand(["--explorer-menu", "belki"], menu));
        Assert.Equal(ExplorerMenuState.Off, menu.State);

        // Olağan açılış (dosyalı ya da dosyasız) bu komut değildir
        Assert.Null(ExplorerMenu.TryRunCommand([], menu));
        Assert.Null(ExplorerMenu.TryRunCommand([@"C:\Videolar\film.mp4"], menu));
    }
}
