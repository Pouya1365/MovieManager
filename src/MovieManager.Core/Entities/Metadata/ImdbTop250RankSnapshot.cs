namespace MovieManager.Core.Entities;
public sealed class ImdbTop250RankSnapshot
{
    public long Id { get; set; }
    public string ImdbId { get; set; } = string.Empty;
    public int Rank { get; set; }
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; }
    public double? Rating { get; set; }
    public int? VoteCount { get; set; }
    public DateTime CapturedUtc { get; set; }
    public string SourceUrl { get; set; } = "https://www.imdb.com/chart/top/";
}
