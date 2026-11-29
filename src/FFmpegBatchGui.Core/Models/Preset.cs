namespace FFmpegBatchGui.Core.Models;

public sealed class Preset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = Loc.T("Yeni ön ayar");
    public string Group { get; set; } = Loc.T("Benim ön ayarlarım");
    public string Description { get; set; } = "";
    /// <summary>Dosya adı şablonundaki {önayar} etiketi için kısa ad (ör. "youtube").</summary>
    public string Tag { get; set; } = "cikti";
    public bool BuiltIn { get; set; }
    public EncodeSettings Settings { get; set; } = new();

    public Preset Clone(string? newName = null) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Name = newName ?? Name,
        Group = BuiltIn ? Loc.T("Benim ön ayarlarım") : Group,
        Description = Description,
        Tag = Tag,
        BuiltIn = false,
        Settings = Settings.Clone()
    };

    public override string ToString() => Name;
}
