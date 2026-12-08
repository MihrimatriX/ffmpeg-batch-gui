using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// Görünüm modellerinin pencereye ihtiyaç duyduğu birkaç iş: dosya ve klasör seçmek, panoya yazmak, arayüz iş
/// parçacığına geçmek. Avalonia'da bunlar ana pencere üzerinden yapılır; görünüm modeli pencereyi tanımaz.
/// </summary>
public static class Ui
{
    public static Window? MainWindow => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <summary>Başka bir iş parçacığından gelen olayı arayüz iş parçacığında çalıştırır.</summary>
    public static void Post(Action action) => Dispatcher.UIThread.Post(action);

    /// <summary>
    /// WPF biçimli süzgeç ("Video ve ses|*.mp4;*.mkv|Tüm dosyalar|*.*") → Avalonia dosya türleri. Süzgeç metinleri
    /// çevrildiği için bu biçimde kalır: ad ve desen tek bir çevrilebilir metindedir.
    /// </summary>
    public static List<FilePickerFileType>? Filters(string? filter)
    {
        if (string.IsNullOrEmpty(filter)) return null;
        var parts = filter.Split('|');
        var types = new List<FilePickerFileType>();
        for (var i = 0; i + 1 < parts.Length; i += 2)
            types.Add(new FilePickerFileType(parts[i]) { Patterns = parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries) });
        return types;
    }

    public static async Task<IReadOnlyList<string>> OpenFilesAsync(string? title, string? filter, bool multiple = true, string? startFolder = null)
    {
        if (MainWindow?.StorageProvider is not { CanOpen: true } storage) return [];
        var options = new FilePickerOpenOptions { Title = title, AllowMultiple = multiple, FileTypeFilter = Filters(filter) };
        if (startFolder is not null) options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(startFolder);
        var files = await storage.OpenFilePickerAsync(options);
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public static async Task<IReadOnlyList<string>> OpenFoldersAsync(string? title, bool multiple = false)
    {
        if (MainWindow?.StorageProvider is not { CanPickFolder: true } storage) return [];
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = multiple });
        return folders.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public static async Task<string?> OpenFolderAsync(string? title) => (await OpenFoldersAsync(title)).FirstOrDefault();

    public static async Task<string?> SaveFileAsync(string? title, string suggestedName, string? filter)
    {
        if (MainWindow?.StorageProvider is not { CanSave: true } storage) return null;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = title, SuggestedFileName = suggestedName, FileTypeChoices = Filters(filter) });
        return file?.TryGetLocalPath();
    }

    /// <summary>Panoya yazar. Pano o anda başka bir uygulamada açıksa Windows reddeder; o zaman false.</summary>
    public static async Task<bool> CopyAsync(string text)
    {
        if (MainWindow?.Clipboard is not { } clipboard) return false;
        try
        {
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (COMException) { return false; }
    }

    /// <summary>Evet / hayır sorusu. Varsayılan (Esc, Enter) "hayır"dır: yıkıcı seçenek yanlışlıkla seçilmesin.</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string yes, string no)
    {
        var answer = false;
        var dialog = new Window
        {
            Title = title,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog[!Window.BackgroundProperty] = new DynamicResourceExtension("ContentBrush");
        var yesButton = new Button { Content = yes, Classes = { "primary" } };
        var noButton = new Button { Content = no, IsDefault = true, IsCancel = true };
        yesButton.Click += (_, _) => { answer = true; dialog.Close(); };
        noButton.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(26, 22),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = title, Classes = { "section" } },
                new TextBlock { Text = message, Classes = { "body" } },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { noButton, yesButton } }
            }
        };
        dialog.Opened += (_, _) => noButton.Focus();
        await dialog.ShowDialog(owner);
        return answer;
    }
}
