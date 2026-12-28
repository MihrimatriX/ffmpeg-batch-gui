using System.Windows;
using System.Windows.Controls;

namespace FFmpegBatchGui.App.Infrastructure;

/// <summary>
/// İçeriğini kendisine verilen genişliğe yayar ama kendisi genişlik istemez.
/// <para>
/// Sanallaştırılan liste, bütün satırları en geniş satırın istediği ölçüde dizer ve bu hesaba ekran dışında kalıp
/// yeniden ölçülmemiş satırları da katar. Pencere daralınca o satırın eski, geniş ölçüsü (uzun bir ad, dolu bir
/// ilerleme çubuğu) görünen satırları listenin sağından taşırıyordu. Genişlik istemeyen satırda eskiyecek ölçü de olmaz.
/// </para>
/// </summary>
public sealed class FitWidth : Decorator
{
    protected override Size MeasureOverride(Size constraint)
    {
        var size = base.MeasureOverride(constraint);
        return double.IsInfinity(constraint.Width) ? size : new Size(0, size.Height);
    }
}
