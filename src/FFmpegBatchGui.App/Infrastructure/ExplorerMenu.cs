using System.IO;
using System.Runtime.InteropServices;
using FFmpegBatchGui.Core.Probing;
using Microsoft.Win32;

namespace FFmpegBatchGui.App.Infrastructure;

public enum ExplorerMenuState
{
    /// <summary>Menüde satır yok.</summary>
    Off,
    /// <summary>Satır var ve bu kopyayı açıyor.</summary>
    On,
    /// <summary>Satır var ama başka bir konumu gösteriyor, eksik ya da yazısı başka dilde (uygulama taşınmış, başka bir kopya kaydolmuş, yeni bir uzantı eklenmiş, arayüz dili değişmiş).</summary>
    Stale
}

/// <summary>
/// Dosya Gezgini'nin sağ tık menüsündeki "FFmpeg Batch GUI ile dönüştür" satırı: uygulamanın tanıdığı video ve ses
/// uzantılarına ve klasörlere eklenir. Yalnızca geçerli kullanıcıya yazılır (HKCU\Software\Classes), yani yönetici
/// izni gerekmez ve öteki kullanıcıları etkilemez. Birkaç dosya seçilince Windows her biri için ayrı bir süreç
/// başlatır; tek kopya çalışma (<see cref="Core.Processes.SingleInstance"/>) hepsini aynı kuyrukta toplar.
/// Windows 11'de klasik menü satırları "Daha fazla seçenek göster" altında durur.
/// </summary>
public sealed class ExplorerMenu
{
    public const string Verb = "FFmpegBatchGui";
    /// <summary>Menüde görünen yazı; arayüz dilindedir.</summary>
    public static string Label => Loc.T("FFmpeg Batch GUI ile dönüştür");
    public const string CommandSwitch = "--explorer-menu";

    private readonly string _root;
    private readonly string _exe;
    private readonly bool _notifyShell;

    /// <param name="root">HKCU altındaki kök. Testler kendi alt anahtarını verir; varsayılan gerçek yerdir.</param>
    /// <param name="exe">Menünün açacağı program; varsayılan çalışan kopyanın kendisidir.</param>
    public ExplorerMenu(string? root = null, string? exe = null)
    {
        _notifyShell = root is null;
        _root = root ?? @"Software\Classes";
        _exe = exe ?? Environment.ProcessPath ?? "";
    }

    /// <summary>Menü satırının çalıştırdığı komut. Seçilen dosya ya da klasör %1 yerine gelir.</summary>
    public string Command => $"\"{_exe}\" \"%1\"";

    /// <summary>Satırın yazıldığı anahtarlar: her uzantı için bir tane, bir de klasörler için.</summary>
    public IReadOnlyList<string> Keys =>
    [
        .. MediaProbe.MediaExtensions.Order(StringComparer.Ordinal).Select(ext => $@"{_root}\SystemFileAssociations\{ext}\shell\{Verb}"),
        $@"{_root}\Directory\shell\{Verb}"
    ];

    public ExplorerMenuState State
    {
        get
        {
            var commands = Keys.Select(ReadCommand).ToList();
            if (commands.All(c => c is null)) return ExplorerMenuState.Off;
            return commands.All(c => string.Equals(c, Command, StringComparison.OrdinalIgnoreCase)) && Keys.All(k => ReadLabel(k) == Label)
                ? ExplorerMenuState.On
                : ExplorerMenuState.Stale;
        }
    }

    /// <summary>Kayıtlı satırın açtığı program (bu kopya olmayabilir); kayıt yoksa null.</summary>
    public string? RegisteredExe
    {
        get
        {
            var command = Keys.Select(ReadCommand).FirstOrDefault(c => c is not null);
            if (command is null) return null;
            // "C:\...\FFmpegBatchGui.exe" "%1"
            var end = command.StartsWith('"') ? command.IndexOf('"', 1) : -1;
            return end > 1 ? command[1..end] : command;
        }
    }

    public void Register()
    {
        foreach (var path in Keys)
        {
            using var key = Registry.CurrentUser.CreateSubKey(path);
            key.SetValue("", Label);
            key.SetValue("Icon", $"\"{_exe}\",0");
            // Seçilen dosya sayısına sınır koymaz (varsayılan modelde 15'ten fazlası için satır hiç görünmez).
            key.SetValue("MultiSelectModel", "Player");
            using var command = key.CreateSubKey("command");
            command.SetValue("", Command);
        }
        NotifyShell();
    }

    public void Unregister()
    {
        foreach (var path in Keys)
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            // Geride boş "shell" ve uzantı anahtarları kalmasın; başkasının yazdığı bir şey varsa dokunulmaz.
            for (var parent = Parent(path); parent.Length > _root.Length && IsEmpty(parent); parent = Parent(parent))
                Registry.CurrentUser.DeleteSubKey(parent, throwOnMissingSubKey: false);
        }
        NotifyShell();
    }

    /// <summary>
    /// Açılışta çağrılır. Kayıt artık olmayan bir dosyayı gösteriyorsa (uygulama taşınmış ya da güncellenmiş) ya da
    /// bu kopyaya ait ama eksikse (ya da yazısı eski dildeyse) yeniden yazar. Diskte duran başka bir kopyaya aitse dokunmaz. Onardıysa true.
    /// </summary>
    public bool RepairIfMoved()
    {
        if (State != ExplorerMenuState.Stale) return false;
        var other = RegisteredExe;
        if (other is not null && !string.Equals(other, _exe, StringComparison.OrdinalIgnoreCase) && File.Exists(other)) return false;
        Register();
        return true;
    }

    /// <summary>
    /// Kurulum paketinin çağırdığı, pencere açmayan komut: "--explorer-menu on" ya da "off". Komut bu değilse null,
    /// yoksa sürecin çıkış kodu (0: oldu).
    /// </summary>
    public static int? TryRunCommand(IReadOnlyList<string> args, ExplorerMenu? menu = null)
    {
        if (args.Count == 0 || !string.Equals(args[0], CommandSwitch, StringComparison.OrdinalIgnoreCase)) return null;
        if (args.Count != 2) return 2;
        menu ??= new ExplorerMenu();
        try
        {
            switch (args[1].ToLowerInvariant())
            {
                case "on": menu.Register(); return 0;
                case "off": menu.Unregister(); return 0;
                default: return 2;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return 1;
        }
    }

    private static string? ReadCommand(string path)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path + @"\command");
        return key?.GetValue("") as string;
    }

    private static string? ReadLabel(string path)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key?.GetValue("") as string;
    }

    private static string Parent(string path) => path[..path.LastIndexOf('\\')];

    private static bool IsEmpty(string path)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key is { SubKeyCount: 0, ValueCount: 0 };
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

    /// <summary>Gezgin değişikliği hemen görsün (yoksa bir sonraki oturuma kadar eski menüyü gösterebilir).</summary>
    private void NotifyShell()
    {
        if (!_notifyShell) return;
        const int SHCNE_ASSOCCHANGED = 0x08000000;
        SHChangeNotify(SHCNE_ASSOCCHANGED, 0 /* SHCNF_IDLIST */, 0, 0);
    }
}
