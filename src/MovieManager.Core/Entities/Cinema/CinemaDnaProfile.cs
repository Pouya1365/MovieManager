using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
namespace MovieManager.Core.Entities;
public sealed class CinemaDnaProfile
{
    public int Id { get; set; }
    public int MovieId { get; set; }
    public string Model { get; set; } = "";
    public string Tone { get; set; } = "";
    [NotMapped] public string ThemesJson { get => ReadTags("Theme"); set => StageTags("Theme",value); }
    public string NarrativeStyle { get; set; } = "";
    public string VisualStyle { get; set; } = "";
    public string Pacing { get; set; } = "";
    public string EmotionalProfile { get; set; } = "";
    public string EndingType { get; set; } = "Unknown";
    [NotMapped] public string SimilarityTagsJson { get => ReadTags("SimilarityTag"); set => StageTags("SimilarityTag",value); }
    public string SpoilerPolicy { get; set; } = "Spoiler-light";
    public string RawJson { get; set; } = "{}";
    public DateTime GeneratedUtc { get; set; } = DateTime.UtcNow;
    public Movie? Movie { get; set; }
    public ICollection<CinemaDnaTagLink> TagLinks { get; set; } = new List<CinemaDnaTagLink>();
    private readonly Dictionary<string, string> _stagedTags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _cachedTags = new(StringComparer.Ordinal);
    [NotMapped] public IReadOnlyDictionary<string, string> StagedTags => _stagedTags;
    private string ReadTags(string category) => _stagedTags.TryGetValue(category, out var value) ? value :
        _cachedTags.TryGetValue(category, out var cached) ? cached :
        JsonSerializer.Serialize(TagLinks.Where(x => x.Tag?.Category == category).Select(x => x.Tag!.Text));
    private void StageTags(string category, string? value) => _stagedTags[category] = value ?? "[]";
    public void ConfirmTags()
    {
        foreach (var pair in _stagedTags) _cachedTags[pair.Key] = pair.Value;
        _stagedTags.Clear();
    }
}
