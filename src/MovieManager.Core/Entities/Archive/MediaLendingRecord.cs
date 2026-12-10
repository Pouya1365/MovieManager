namespace MovieManager.Core.Entities;
public sealed class MediaLendingRecord
{
    public long Id { get; set; }
    public int ProfileId { get; set; }
    public int? MovieFileId { get; set; }
    public int? EpisodeFileId { get; set; }
    public string BorrowerName { get; set; } = "";
    public string? ContactNote { get; set; }
    public DateTime LentUtc { get; set; } = DateTime.UtcNow;
    public DateTime? DueUtc { get; set; }
    public DateTime? ReturnedUtc { get; set; }
    public string Status { get; set; } = "OnLoan";
    public string? Notes { get; set; }
}
