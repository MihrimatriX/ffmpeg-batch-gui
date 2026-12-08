using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// XAML'deki sabit metinlerin çevirisi. <c>Text="Kuyruk"</c> yerine <c>l:Tr.Text="Kuyruk"</c> yazılır: öğe kurulurken
/// metin <see cref="Loc.T(string)"/> ile geçerli dile çevrilir ve asıl özelliğe (Text, Content, Header, ToolTip,
/// AutomationProperties.Name) yazılır. Türkçe metin XAML'de olduğu gibi durur; anahtar odur ve kaçış gerektirmez.
/// Bağlamayla (Binding) gelen metinler buraya girmez, onları görünüm modelleri çevirir.
/// </summary>
public sealed class Tr
{
    private Tr() { }

    public static readonly AttachedProperty<string?> TextProperty = AvaloniaProperty.RegisterAttached<Tr, AvaloniaObject, string?>("Text");
    public static readonly AttachedProperty<string?> ContentProperty = AvaloniaProperty.RegisterAttached<Tr, AvaloniaObject, string?>("Content");
    public static readonly AttachedProperty<string?> HeaderProperty = AvaloniaProperty.RegisterAttached<Tr, AvaloniaObject, string?>("Header");
    public static readonly AttachedProperty<string?> ToolTipProperty = AvaloniaProperty.RegisterAttached<Tr, AvaloniaObject, string?>("ToolTip");
    /// <summary>Ekran okuyucunun okuduğu ad (AutomationProperties.Name).</summary>
    public static readonly AttachedProperty<string?> NameProperty = AvaloniaProperty.RegisterAttached<Tr, AvaloniaObject, string?>("Name");
    /// <summary>Boş kutudaki soluk ipucu (TextBox.PlaceholderText).</summary>
    public static readonly AttachedProperty<string?> PlaceholderProperty = AvaloniaProperty.RegisterAttached<Tr, AvaloniaObject, string?>("Placeholder");

    static Tr()
    {
        // Simge + yazı içeren düğmelerin ekran okuyucudaki adı içerikteki yazıdır (yoksa "StackPanel" okunurdu).
        // Bağlanır: "Duraklat" → "Devam et" gibi değişen yazılarda ad da değişir.
        Control.LoadedEvent.AddClassHandler<Button>((button, _) =>
        {
            if (button.Content is not Panel panel || button.IsSet(AutomationProperties.NameProperty)) return;
            if (panel.Children.OfType<TextBlock>().FirstOrDefault(t => !t.Classes.Contains("icon")) is { } label)
                button.Bind(AutomationProperties.NameProperty, label.GetObservable(TextBlock.TextProperty));
        });
        On(TextProperty, (target, text) =>
        {
            switch (target)
            {
                case TextBlock block: block.Text = text; break;
                case Run run: run.Text = text; break;
                case TextBox box: box.Text = text; break;
            }
        });
        On(ContentProperty, (target, text) => { if (target is ContentControl control) control.Content = text; });
        On(HeaderProperty, (target, text) =>
        {
            switch (target)
            {
                case HeaderedSelectingItemsControl items: items.Header = text; break;   // MenuItem
                case HeaderedContentControl content: content.Header = text; break;      // Expander
            }
        });
        On(ToolTipProperty, (target, text) => { if (target is Control control) ToolTip.SetTip(control, text); });
        On(NameProperty, (target, text) => { if (target is Control control) AutomationProperties.SetName(control, text); });
        On(PlaceholderProperty, (target, text) =>
        {
            if (target is TextBox box) box.PlaceholderText = text;
            else if (target is ComboBox combo) combo.PlaceholderText = text;
        });
    }

    private static void On(AttachedProperty<string?> property, Action<AvaloniaObject, string> apply) =>
        property.Changed.AddClassHandler<AvaloniaObject>((target, e) =>
        {
            if (e.NewValue is string text) apply(target, Loc.T(text));
        });
    public static string? GetText(AvaloniaObject target) => target.GetValue(TextProperty);
    public static void SetText(AvaloniaObject target, string? value) => target.SetValue(TextProperty, value);
    public static string? GetContent(AvaloniaObject target) => target.GetValue(ContentProperty);
    public static void SetContent(AvaloniaObject target, string? value) => target.SetValue(ContentProperty, value);
    public static string? GetHeader(AvaloniaObject target) => target.GetValue(HeaderProperty);
    public static void SetHeader(AvaloniaObject target, string? value) => target.SetValue(HeaderProperty, value);
    public static string? GetToolTip(AvaloniaObject target) => target.GetValue(ToolTipProperty);
    public static void SetToolTip(AvaloniaObject target, string? value) => target.SetValue(ToolTipProperty, value);
    public static string? GetName(AvaloniaObject target) => target.GetValue(NameProperty);
    public static void SetName(AvaloniaObject target, string? value) => target.SetValue(NameProperty, value);
    public static string? GetPlaceholder(AvaloniaObject target) => target.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(AvaloniaObject target, string? value) => target.SetValue(PlaceholderProperty, value);
}
