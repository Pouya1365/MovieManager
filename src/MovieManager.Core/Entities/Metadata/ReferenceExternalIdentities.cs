namespace MovieManager.Core.Entities;

public sealed class KeywordExternalIdentity
{
    public string Provider { get; set; } = "";
    public string ExternalId { get; set; } = "";
    public int MetadataKeywordId { get; set; }
    public MetadataKeyword? Keyword { get; set; }
}

public sealed class LocationExternalIdentity
{
    public string Provider { get; set; } = "";
    public string ExternalId { get; set; } = "";
    public int FilmingLocationId { get; set; }
    public FilmingLocation? Location { get; set; }
}
