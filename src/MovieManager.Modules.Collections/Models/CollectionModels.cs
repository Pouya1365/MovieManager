namespace MovieManager.Modules.Collections.Models;

public sealed class CollectionMovieItem
{
    public int MovieId { get; init; }
    public string Title { get; init; } = "";
    public int? Year { get; init; }
    public string? PosterPath { get; init; }
    public int SortOrder { get; init; }
    public string? Genres { get; init; }
    public double? Rating { get; init; }
}

public sealed class CollectionExport
{
    public int FormatVersion { get; set; } = 1;
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? CoverPath { get; set; }
    public string FilterType { get; set; } = "Manual";
    public string? FilterValue { get; set; }
    public List<CollectionExportMovie> Movies { get; set; } = [];
}

public sealed class CollectionExportMovie
{
    public int MovieId { get; set; }
    public int SortOrder { get; set; }
}
