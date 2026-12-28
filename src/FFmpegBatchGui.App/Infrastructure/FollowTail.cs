using System.Windows;
using System.Windows.Controls;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// Canlı uzayan günlük kutusu: metin uzadıkça sonu görünür kalır, kullanıcı yukarı kaydırıp okuyorsa yerinde durur.
/// Kutuya başka bir dosyanın günlüğü gelince yeniden sondan izler.
/// </summary>
public static class FollowTail
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(FollowTail), new PropertyMetadata(false, OnChanged));

    public static bool GetIsEnabled(DependencyObject target) => (bool)target.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject target, bool value) => target.SetValue(IsEnabledProperty, value);

    private static void OnChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not TextBox box || e.NewValue is not true) return;
        var follow = true;
        box.DataContextChanged += (_, _) => follow = true;
        box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, s) =>
        {
            if (s.ExtentHeightChange == 0 && s.ViewportHeightChange == 0) follow = s.VerticalOffset >= s.ExtentHeight - s.ViewportHeight - 8;
            else if (follow) box.ScrollToEnd();
        }));
    }
}
