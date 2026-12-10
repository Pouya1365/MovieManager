namespace MovieManager.Modules.Movies.Models;

public sealed record CinemaMovieOption(int Id, string Title, int? Year, string? ImdbId)
{
    // WPF may fall back to ToString() when a localized ComboBox template replaces
    // DisplayMemberPath. Never display the record's internal property dump to users.
    public override string ToString() => Year is > 0 ? $"{Title} ({Year})" : Title;
}
public sealed record UniverseLinkRow(int RelatedMovieId, string RelatedTitle, int? RelatedYear, string RelationshipType, string Source, string? CollectionName, double Confidence);
