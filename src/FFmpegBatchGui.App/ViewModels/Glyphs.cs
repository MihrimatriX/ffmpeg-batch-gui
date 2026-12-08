using Avalonia.Data.Converters;

namespace FFmpegBatchGui.App.ViewModels;

/// <summary>XAML'den {x:Static} ile kullanılan küçük bool → metin dönüştürücüleri.</summary>
public static class Glyphs
{
    /// <summary>Duraklatılmışsa "oynat", değilse "duraklat" simgesi (Segoe Fluent Icons).</summary>
    public static IValueConverter PauseResume { get; } = BoolText(() => "", () => "");
    // Metin her dönüşümde sorulur: dönüştürücü bir kez kurulur ama yazı geçerli dilde gelmelidir.
    public static IValueConverter PauseResumeLabel { get; } = BoolText(() => Loc.T("Devam et"), () => Loc.T("Duraklat"));

    /// <summary>İş durumunun (<see cref="JobViewModel.StatusKind"/>) simgesi.</summary>
    public static IValueConverter Status { get; } = new FuncValueConverter<string?, string>(kind => kind switch
    {
        "run" => "",
        "done" => "",
        "err" => "",
        "pause" => "",
        "analyze" => "",
        "skip" => "",
        _ => ""
    });

    private static IValueConverter BoolText(Func<string> whenTrue, Func<string> whenFalse) =>
        new FuncValueConverter<bool, string>(value => value ? whenTrue() : whenFalse());
}
