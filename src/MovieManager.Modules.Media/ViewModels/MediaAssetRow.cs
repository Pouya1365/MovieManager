using MovieManager.Core.Entities;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaAssetRow
{
    public int Id { get; init; }
    public string AssetType { get; init; } = "";
    public string LocalPath { get; init; } = "";
    public string Language { get; init; } = "—";
    public string Dimensions { get; init; } = "—";
    public string Source { get; init; } = "Local";
    public string Downloaded { get; init; } = "";

    public static MediaAssetRow From(PosterAsset asset) => new()
    {
        Id = asset.Id,
        AssetType = asset.AssetType,
        LocalPath = asset.LocalPath,
        Language = asset.LanguageCode ?? "—",
        Dimensions = asset.Width.HasValue && asset.Height.HasValue
            ? $"{asset.Width} × {asset.Height}" : "—",
        Source = asset.SourceProvider ?? "Local import",
        Downloaded = asset.DownloadedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
    };
}
