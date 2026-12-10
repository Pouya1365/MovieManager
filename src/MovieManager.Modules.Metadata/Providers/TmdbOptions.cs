namespace MovieManager.Modules.Metadata.Providers;

public sealed class TmdbOptions
{
    public string? ApiKey { get; init; }
    public string Language { get; init; } = "fa-IR";
    public string ImageBaseUrl { get; init; } = "https://image.tmdb.org/t/p/";
}
