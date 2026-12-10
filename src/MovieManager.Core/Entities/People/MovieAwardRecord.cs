using System.ComponentModel.DataAnnotations.Schema;
namespace MovieManager.Core.Entities;
public sealed class MovieAwardRecord
{
    public int Id { get; set; }
    public int MovieId { get; set; }
    public string AwardText { get; set; } = "";
    private string? _stagedAwardOrganization;
    private bool _awardOrganizationTouched;
    [NotMapped] public bool AwardOrganizationTouched => _awardOrganizationTouched;
    [NotMapped]
    public string? AwardOrganization
    {
        get => _awardOrganizationTouched ? _stagedAwardOrganization :
            AwardBodyLinks.FirstOrDefault()?.AwardBody?.NameEnglish;
        set { _stagedAwardOrganization = value; _awardOrganizationTouched = true; }
    }
    public ICollection<MovieAwardBodyLink> AwardBodyLinks { get; set; } = new List<MovieAwardBodyLink>();
    public void ConfirmAwardOrganization() { _awardOrganizationTouched = false; }

    public string? Category { get; set; }
    public string? Year { get; set; }
    public string? Recipient { get; set; }
    public string? NominationDetail { get; set; }
    public string? SourceNominationId { get; set; }
    // Legacy storage only; never generated for new nominations.
    public int NominationOrdinal { get; set; }
    public int? Rank { get; set; }
    public bool? IsWinner { get; set; }
    public string Provider { get; set; } = "IMDb";
    public string? SourceUrl { get; set; }
    public DateTime RetrievedUtc { get; set; } = DateTime.UtcNow;
}
