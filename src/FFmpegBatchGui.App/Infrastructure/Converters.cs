using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FFmpegBatchGui.App.Infrastructure;

public static class Format
{
    public static string Bytes(long bytes)
    {
        if (bytes <= 0) return "—";
        double mb = bytes / 1048576.0;
        if (mb >= 1024) return (mb / 1024).ToString("0.0", Loc.Culture) + " GB";
        if (mb < 10) return mb.ToString("0.0", Loc.Culture) + " MB";
        return mb.ToString("0", Loc.Culture) + " MB";
    }

    public static string Duration(TimeSpan t)
    {
        if (t <= TimeSpan.Zero) return "—";
        if (t.TotalHours >= 1) return Loc.T("{0} sa {1} dk", (int)t.TotalHours, t.Minutes);
        if (t.TotalMinutes >= 1) return Loc.T("{0} dk {1} sn", t.Minutes, t.Seconds);
        return Loc.T("{0} sn", Math.Max(1, (int)Math.Round(t.TotalSeconds)));
    }

    public static string Number(double value, string format = "0.#") => value.ToString(format, Loc.Culture);
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var b = value is true;
        if (parameter is "invert") b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility.Visible ^ parameter is "invert";
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        var has = value is not null && !(value is string s && string.IsNullOrWhiteSpace(s));
        if (parameter is "invert") has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Enum ↔ RadioButton/ListBox: ConverterParameter ile eşitlik.</summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
        value?.ToString() == parameter?.ToString();
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true && parameter is string s ? Enum.Parse(targetType, s) : Binding.DoNothing;
}

public sealed class BytesConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is long l ? Format.Bytes(l) : "—";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Panel genişliği için: değer &lt; parametre ise true.</summary>
public sealed class LessThanConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double d && double.TryParse(parameter?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var limit) && d < limit;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}
