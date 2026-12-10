using System.IO;
using System.ComponentModel.DataAnnotations.Schema;
namespace MovieManager.Core.Entities;

public abstract class CatalogItem
{
    public int Id { get; set; }
    public string TitleOriginal { get; set; } = "";
    public string? TitleLocalized { get; set; }
    public string? OverviewOriginal { get; set; }
    public string? OverviewLocalized { get; set; }
    public int? ReleaseYear { get; set; }
    // These presentation/import properties are NOT columns. The database stores IDs
    // in genre, country, language, rating and status relationship tables instead.
    // Imported/manual values are staged here until SaveChanges commits the links.
    private readonly Dictionary<string, string?> _attributeEdits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _attributeCached = new(StringComparer.Ordinal);
    [NotMapped] public bool HasAttributeEdits => _attributeEdits.Count != 0;
    public bool AttributeTouched(string key) => _attributeEdits.ContainsKey(key);
    protected virtual string? ReadAttribute(string key) => null;
    private string? ReadOrStage(string key) => _attributeEdits.TryGetValue(key, out var value) ? value :
        _attributeCached.TryGetValue(key, out var cached) ? cached : ReadAttribute(key);
    private void Stage(string key, string? value) => _attributeEdits[key] = value;
    [NotMapped] public string? OriginalLanguage { get => ReadOrStage(nameof(OriginalLanguage)); set => Stage(nameof(OriginalLanguage), value); }
    [NotMapped] public string? CountryCodes { get => ReadOrStage(nameof(CountryCodes)); set => Stage(nameof(CountryCodes), value); }
    [NotMapped] public string? GenresJson { get => ReadOrStage(nameof(GenresJson)); set => Stage(nameof(GenresJson), value); }
    [NotMapped] public string? AgeRating { get => ReadOrStage(nameof(AgeRating)); set => Stage(nameof(AgeRating), value); }
    public void ClearAttributeEdits()
    {
        foreach (var pair in _attributeEdits) _attributeCached[pair.Key] = pair.Value;
        _attributeEdits.Clear();
    }
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
