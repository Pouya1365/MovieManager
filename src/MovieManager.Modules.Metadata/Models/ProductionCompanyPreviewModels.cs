namespace MovieManager.Modules.Metadata.Models;

/// <summary>Read-only company candidate collected from TMDB for the import review screen.</summary>
public sealed class ProductionCompanyPreview : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private string _nameEnglish = "";
    private string? _logoUrl;

    public int TmdbId { get; set; }
    public string? ImdbId { get; set; }
    public string? ImdbNameEnglish { get; set; }
    public string? TmdbNameEnglish { get; set; }
    public string? ImdbLogoUrl { get; set; }
    public string? TmdbLogoUrl { get; set; }
    public string SelectedNameSource { get; set; } = "TMDB";
    public string SelectedLogoSource { get; set; } = "TMDB";
    public IReadOnlyList<string> SourceOptions => new[] { "IMDb", "TMDB", "Manual" };
    public IReadOnlyList<string> ImageSourceOptions => new[] { "IMDb", "TMDB" };
    public void ApplySourceSelection()
    {
        if (!string.Equals(SelectedNameSource, "Manual", StringComparison.OrdinalIgnoreCase))
        {
            var name = string.Equals(SelectedNameSource, "IMDb", StringComparison.OrdinalIgnoreCase)
                ? ImdbNameEnglish : TmdbNameEnglish;
            if (!string.IsNullOrWhiteSpace(name)) NameEnglish = name;
        }
        LogoUrl = string.Equals(SelectedLogoSource, "IMDb", StringComparison.OrdinalIgnoreCase)
            ? ImdbLogoUrl : TmdbLogoUrl;
    }

    public string NameEnglish
    {
        get => _nameEnglish;
        set { _nameEnglish = value; PropertyChanged?.Invoke(this, new(nameof(NameEnglish))); }
    }
    public string? NamePersian { get; set; }
    public string? CountryCode { get; set; }
    public string? Homepage { get; set; }
    public string? LogoPath { get; set; }
    public string? LogoUrl
    {
        get => _logoUrl;
        set { _logoUrl = value; PropertyChanged?.Invoke(this, new(nameof(LogoUrl))); }
    }
    public string SourceProvider { get; set; } = "TMDB";
    public int SortOrder { get; init; }
    public bool IsSelected { get; set; } = true;
    public bool AlreadyKnown { get; set; }
}

public sealed record ProductionCompanyPreviewResult(
    int MovieTmdbId,
    IReadOnlyList<ProductionCompanyPreview> Companies,
    IReadOnlyList<string> Warnings,
    DateTime FetchedUtc);
