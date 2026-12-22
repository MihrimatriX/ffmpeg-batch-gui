using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// XAML'deki sabit metinlerin çevirisi. <c>Text="Kuyruk"</c> yerine <c>l:Tr.Text="Kuyruk"</c> yazılır: öğe kurulurken
/// metin <see cref="Loc.T(string)"/> ile geçerli dile çevrilir ve asıl özelliğe (Text, Content, Header, ToolTip,
/// AutomationProperties.Name) yazılır. Türkçe metin XAML'de olduğu gibi durur; anahtar odur ve kaçış gerektirmez.
/// Bağlamayla (Binding) gelen metinler buraya girmez, onları görünüm modelleri çevirir.
/// </summary>
public static class Tr
{
    public static readonly DependencyProperty TextProperty = Register("Text", static (target, text) =>
    {
        switch (target)
        {
            case TextBlock block: block.Text = text; break;
            case Run run: run.Text = text; break;
            case TextBox box: box.Text = text; break;
        }
    });

    public static readonly DependencyProperty ContentProperty = Register("Content", static (target, text) =>
    {
        if (target is ContentControl control) control.Content = text;
    });

    public static readonly DependencyProperty HeaderProperty = Register("Header", static (target, text) =>
    {
        switch (target)
        {
            case HeaderedItemsControl items: items.Header = text; break;        // MenuItem
            case HeaderedContentControl content: content.Header = text; break;  // Expander, GroupBox
        }
    });

    public static readonly DependencyProperty ToolTipProperty = Register("ToolTip", static (target, text) =>
    {
        switch (target)
        {
            case FrameworkElement element: element.ToolTip = text; break;
            case FrameworkContentElement content: content.ToolTip = text; break;
        }
    });

    /// <summary>Ekran okuyucunun okuduğu ad (AutomationProperties.Name).</summary>
    public static readonly DependencyProperty NameProperty = Register("Name", static (target, text) => AutomationProperties.SetName(target, text));

    /// <summary>Yer tutucu metin (FieldBox ve SearchBox bunu Tag özelliğinden okur).</summary>
    public static readonly DependencyProperty TagProperty = Register("Tag", static (target, text) =>
    {
        if (target is FrameworkElement element) element.Tag = text;
    });

    public static string? GetText(DependencyObject target) => (string?)target.GetValue(TextProperty);
    public static void SetText(DependencyObject target, string? value) => target.SetValue(TextProperty, value);
    public static string? GetContent(DependencyObject target) => (string?)target.GetValue(ContentProperty);
    public static void SetContent(DependencyObject target, string? value) => target.SetValue(ContentProperty, value);
    public static string? GetHeader(DependencyObject target) => (string?)target.GetValue(HeaderProperty);
    public static void SetHeader(DependencyObject target, string? value) => target.SetValue(HeaderProperty, value);
    public static string? GetToolTip(DependencyObject target) => (string?)target.GetValue(ToolTipProperty);
    public static void SetToolTip(DependencyObject target, string? value) => target.SetValue(ToolTipProperty, value);
    public static string? GetName(DependencyObject target) => (string?)target.GetValue(NameProperty);
    public static void SetName(DependencyObject target, string? value) => target.SetValue(NameProperty, value);
    public static string? GetTag(DependencyObject target) => (string?)target.GetValue(TagProperty);
    public static void SetTag(DependencyObject target, string? value) => target.SetValue(TagProperty, value);

    private static DependencyProperty Register(string name, Action<DependencyObject, string> apply) =>
        DependencyProperty.RegisterAttached(name, typeof(string), typeof(Tr), new PropertyMetadata(null, (target, e) =>
        {
            if (e.NewValue is string text) apply(target, Loc.T(text));
        }));
}
