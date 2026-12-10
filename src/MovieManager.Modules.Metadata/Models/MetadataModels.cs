namespace MovieManager.Modules.Metadata.Models;

public sealed class MovieSearchCandidate
{
    public string Provider { get; init; } = "";
    public string ProviderId { get; init; } = "";
    public string? ImdbId { get; init; }
    public int? TmdbId { get; init; }
    public string Title { get; init; } = "";
    public string? OriginalTitle { get; init; }
    public string? Overview { get; init; }
    public string? ReleaseDate { get; init; }
    public string? PosterPath { get; init; }
    public double? Rating { get; init; }
    public string? OriginalLanguage { get; init; }
    public int MatchConfidence { get; set; }
    public string MatchReason { get; set; } = "";
    public string MatchedLanguage { get; set; } = "";
}

public sealed record ExternalPersonCredit(
    string Name,
    string? ProviderPersonId,
    string CreditType,
    string? CharacterName,
    int BillingOrder,
    string? ProfileUrl,
    string Provider);

public sealed class MovieMetadata
{
    public string Provider { get; init; } = "";
    public string ProviderItemId { get; init; } = "";
    public string? ImdbId { get; set; }
    public int? TmdbId { get; set; }
    public string? Title { get; set; }
    public string? OriginalTitle { get; set; }
    public string? Overview { get; set; }
    public string? ReleaseDate { get; set; }
    public int? RuntimeMinutes { get; set; }
    public string? OriginalLanguage { get; set; }
    public string? CountryCodes { get; set; }
    public string? Genres { get; set; }
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
    public double? Rating { get; set; }
    public int? RatingVoteCount { get; set; }
    public List<ExternalPersonCredit> Credits { get; init; } = [];
    public string? AgeRating { get; set; }
    public string? SourceUrl { get; set; }
    public Dictionary<string, string?> RawFields { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class MetadataProviderResult
{
    public string Provider { get; init; } = "";
    public bool Success { get; init; }
    public string? Message { get; init; }
    public MovieMetadata? Metadata { get; init; }
}

public sealed class MetadataSearchResponse
{
    public IReadOnlyList<MovieSearchCandidate> Results { get; init; } = [];
    public string Provider { get; init; } = "";
}

public sealed record TmdbCredit(int TmdbPersonId, string Name, string? OriginalName,
    string CreditType, string? CharacterName, string? Job, int SortOrder, string? ProfileUrl);


public sealed class MetadataProviderSearchReport
{
    public IReadOnlyList<MovieSearchCandidate> Results { get; init; } = [];
    public string TmdbStatus { get; init; } = "";
    public string ImdbStatus { get; init; } = "";
    public string RottenTomatoesStatus { get; init; } = "";
    public MovieMetadata? ImdbMetadata { get; init; }
    public MovieMetadata? RottenTomatoesMetadata { get; init; }
    public bool FromCache { get; init; }
}
