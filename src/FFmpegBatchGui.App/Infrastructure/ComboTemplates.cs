using System.Windows;
using System.Windows.Controls;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// Açılır liste için iki ayrı şablon: kapalı kutuda tek satırlık kısa yazım, açılan listede açıklamalı satır.
/// WPF ikisinde de aynı şablonu kullanır; dar bir çubukta açıklama kutuya sığmaz.
/// </summary>
public sealed class ComboTemplates : DataTemplateSelector
{
    public DataTemplate? Box { get; set; }
    public DataTemplate? Row { get; set; }

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container) => item switch
    {
        null or string => null,   // hiçbir şey seçili değilken kutuya boş metin gelir
        _ => container is FrameworkElement { TemplatedParent: ComboBoxItem } ? Row : Box
    };
}
