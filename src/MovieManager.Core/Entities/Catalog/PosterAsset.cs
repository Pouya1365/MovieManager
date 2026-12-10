using System.IO;
namespace MovieManager.Core.Entities;

public sealed class PosterAsset
{
    public int Id { get; set; }
    public string CatalogType { get; set; } = "Movie";
    public int CatalogItemId { get; set; }
    public string AssetType { get; set; } = "Poster";
    public string LocalPath { get; set; } = "";
    public string? SourceUrl { get; set; }
    public string? SourceProvider { get; set; }
    public string? LanguageCode { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string? Sha256 { get; set; }
    public DateTime DownloadedUtc { get; set; } = DateTime.UtcNow;
}
