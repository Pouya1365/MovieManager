using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
namespace MovieManager.Core.Entities;
public sealed class CinemaRecommendationEdge
{
    public long Id { get; set; }
    public int ProfileId { get; set; }
    public int SourceMovieId { get; set; }
    public int TargetMovieId { get; set; }
    public double Score { get; set; }
    private string? _stagedReasons;
    private string? _cachedReasons;
    [NotMapped] public bool ReasonsTouched => _stagedReasons is not null;
    [NotMapped] public string ReasonsJson
    {
        get => _stagedReasons ?? _cachedReasons ?? JsonSerializer.Serialize(ReasonLinks
            .Where(x => x.Reason is not null).OrderBy(x => x.SortOrder).Select(x => x.Reason!.Text));
        set => _stagedReasons = value ?? "[]";
    }
    public ICollection<CinemaRecommendationReasonLink> ReasonLinks { get; set; } = new List<CinemaRecommendationReasonLink>();
    public void ConfirmReasons() { if (_stagedReasons is not null) _cachedReasons = _stagedReasons; _stagedReasons = null; }
    public string AlgorithmVersion { get; set; } = "graph-v1";
    public DateTime GeneratedUtc { get; set; } = DateTime.UtcNow;
}
