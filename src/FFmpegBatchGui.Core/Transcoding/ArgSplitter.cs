using System.Text;

namespace FFmpegBatchGui.Core.Transcoding;

/// <summary>"Özel argümanlar" metnini ve komut önizlemesini çevirir. Tırnaklar desteklenir, kabuk çalıştırılmaz.</summary>
public static class ArgSplitter
{
    public static List<string> Split(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (c == '\\' && i + 1 < text.Length && text[i + 1] == '"')
            {
                current.Append('"');
                i++;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasToken) { result.Add(current.ToString()); current.Clear(); hasToken = false; }
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }
        if (hasToken) result.Add(current.ToString());
        return result;
    }

    /// <summary>Kopyalanabilir komut satırı (yalnızca görüntüleme amaçlı).</summary>
    public static string ToCommandLine(string exe, IEnumerable<string> args)
    {
        var sb = new StringBuilder(Quote(exe));
        foreach (var a in args)
        {
            sb.Append(a.StartsWith('-') && a.Length > 1 && !char.IsDigit(a[1]) ? "\n  " : " ");
            sb.Append(Quote(a));
        }
        return sb.ToString();
    }

    public static string Quote(string a) =>
        a.Length == 0 ? "\"\"" : a.IndexOfAny([' ', '\t', '"', '&', '|', '<', '>', '^']) >= 0 ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;
}
