using System.Windows.Media.Imaging;

namespace MovieManager.Modules.Movies.Models;

public sealed class PosterGalleryItem
{
    public int Id { get; init; }
    public string AssetType { get; init; } = "Poster";
    public string LocalPath { get; init; } = "";
    public string? SourceUrl { get; init; }
    public string? SourceProvider { get; init; }
    public string? LanguageCode { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? Sha256 { get; init; }
    public string? PersonName { get; init; }
    public bool IsPrimary { get; init; }
    public BitmapImage? Thumbnail { get; init; }
    public string Dimensions => Width.HasValue && Height.HasValue ? $"{Width} × {Height}" : "—";
    public string PrimaryLabel => IsPrimary ? "PRIMARY" : "";
    public string SourceLabel => $"{(string.IsNullOrWhiteSpace(PersonName) ? AssetType : PersonName)} · {SourceProvider ?? "Local"} · {LanguageCode ?? "—"} · {Dimensions}";
}
