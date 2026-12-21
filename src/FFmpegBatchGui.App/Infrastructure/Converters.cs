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

    /// <summary>
    /// Kesim anı gibi süre alanlarının yazımı: bir dakikadan kısaysa saniye (12,5), uzunsa dk:sn ya da sa:dk:sn (1:02:03).
    /// </summary>
    public static string Time(double seconds)
    {
        if (seconds < 60) return seconds.ToString("0.###", Loc.Culture);
        var whole = Math.Floor(seconds);
        var fraction = seconds - whole;
        var (h, m, sec) = ((int)(whole / 3600), (int)(whole % 3600 / 60), (int)(whole % 60));
        var tail = fraction > 0.0005 ? fraction.ToString(".###", CultureInfo.InvariantCulture) : "";
        return (h > 0 ? $"{h}:{m:00}:{sec:00}" : $"{m}:{sec:00}") + tail;
    }

    /// <summary>
    /// Süreyi okur: yalnızca saniye (90 ya da 90,5) ya da iki nokta üst üsteyle dk:sn / sa:dk:sn (1:30, 1:02:03.5).
    /// Uzun videoda kesim anını saniyeye çevirmek için hesap yapmak gerekmesin diye.
    /// </summary>
    public static bool TryParseTime(string? text, out double seconds)
    {
        seconds = 0;
        var parts = (text ?? "").Trim().Replace(',', '.').Split(':');
        if (parts.Length is < 1 or > 3) return false;
        for (var i = 0; i < parts.Length; i++)
        {
            var last = i == parts.Length - 1;
            // Yalnızca son bölüm kesirli olabilir; dakika ve saniye bölümleri 60'ı geçemez (1:75 bir yazım hatasıdır).
            if (!double.TryParse(parts[i], last ? NumberStyles.AllowDecimalPoint : NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 0) return false;
            if (parts.Length > 1 && i > 0 && value >= 60) return false;
            seconds = seconds * 60 + value;
        }
        return true;
    }
}

/// <summary>
/// Dosya adlarını Dosya Gezgini gibi sıralar: içlerindeki sayılar sayı olarak karşılaştırılır ("Bölüm 2", "Bölüm 10"dan öncedir).
/// </summary>
public sealed class NaturalComparer : IComparer<string?>
{
    public static NaturalComparer Instance { get; } = new();

    public int Compare(string? a, string? b)
    {
        if (a is null || b is null) return a is null ? (b is null ? 0 : -1) : 1;
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var x = a.AsSpan(si, i - si).TrimStart('0');
                var y = b.AsSpan(sj, j - sj).TrimStart('0');
                if (x.Length != y.Length) return x.Length.CompareTo(y.Length);
                var digits = x.SequenceCompareTo(y);
                if (digits != 0) return digits;
                continue;
            }
            var letters = string.Compare(a, i, b, j, 1, Loc.Culture, System.Globalization.CompareOptions.IgnoreCase);
            if (letters != 0) return letters;
            i++; j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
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

/// <summary>İki değerin eşitliğini kontrol eder (ör. listede varsayılan ön ayarı işaretlemek için).</summary>
public sealed class EqualsMultiConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var equal = values.Length >= 2 && Equals(values[0], values[1]);
        if (parameter is "vis") return equal ? Visibility.Visible : Visibility.Collapsed;
        if (parameter is "invert") return equal ? Visibility.Collapsed : Visibility.Visible;
        return equal;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Metin kutusu ergonomi yardımcıları: arama kutusunda tek tıkla temizleme (×), Escape ile temizleme,
/// Enter ile LostFocus beklemeden anında onaylama.
/// </summary>
public static class TextBoxHelper
{
    public static readonly DependencyProperty ClearOnClickProperty = DependencyProperty.RegisterAttached(
        "ClearOnClick", typeof(bool), typeof(TextBoxHelper), new PropertyMetadata(false, OnClearOnClickChanged));

    public static bool GetClearOnClick(DependencyObject target) => (bool)target.GetValue(ClearOnClickProperty);
    public static void SetClearOnClick(DependencyObject target, bool value) => target.SetValue(ClearOnClickProperty, value);

    private static void OnClearOnClickChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.Primitives.ButtonBase btn) return;
        btn.Click -= OnClearClick;
        if (e.NewValue is true) btn.Click += OnClearClick;
    }

    private static void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { TemplatedParent: System.Windows.Controls.TextBox box }) return;
        box.Clear();
        box.Focus();
    }

    public static readonly DependencyProperty CommitOnEnterProperty = DependencyProperty.RegisterAttached(
        "CommitOnEnter", typeof(bool), typeof(TextBoxHelper), new PropertyMetadata(false, OnCommitOnEnterChanged));

    public static bool GetCommitOnEnter(DependencyObject target) => (bool)target.GetValue(CommitOnEnterProperty);
    public static void SetCommitOnEnter(DependencyObject target, bool value) => target.SetValue(CommitOnEnterProperty, value);

    private static void OnCommitOnEnterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.TextBox box) return;
        box.KeyDown -= OnEnterKeyDown;
        if (e.NewValue is true) box.KeyDown += OnEnterKeyDown;
    }

    private static void OnEnterKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter || sender is not System.Windows.Controls.TextBox box || box.AcceptsReturn) return;
        box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
    }

    public static readonly DependencyProperty ClearOnEscapeProperty = DependencyProperty.RegisterAttached(
        "ClearOnEscape", typeof(bool), typeof(TextBoxHelper), new PropertyMetadata(false, OnClearOnEscapeChanged));

    public static bool GetClearOnEscape(DependencyObject target) => (bool)target.GetValue(ClearOnEscapeProperty);
    public static void SetClearOnEscape(DependencyObject target, bool value) => target.SetValue(ClearOnEscapeProperty, value);

    private static void OnClearOnEscapeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.TextBox box) return;
        box.PreviewKeyDown -= OnEscapeKeyDown;
        if (e.NewValue is true) box.PreviewKeyDown += OnEscapeKeyDown;
    }

    private static void OnEscapeKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape || sender is not System.Windows.Controls.TextBox box) return;
        if (box.Text.Length > 0)
        {
            box.Clear();
            e.Handled = true;
        }
        else
        {
            System.Windows.Input.Keyboard.ClearFocus();
            e.Handled = true;
        }
    }
}
