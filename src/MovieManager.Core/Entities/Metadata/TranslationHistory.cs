namespace MovieManager.Core.Entities;

// Shared reference entities: one row per real-world concept, reused by every movie/series.
public sealed class TranslationHistory
{
    public int Id { get; set; }
    public string EntityType { get; set; } = "Movie";
    public int EntityId { get; set; }
    public string FieldName { get; set; } = "";
    public string SourceText { get; set; } = "";
    public string TranslatedText { get; set; } = "";
    public string SourceLanguage { get; set; } = "en";
    public string TargetLanguage { get; set; } = "fa";
    public string TranslationProvider { get; set; } = "Ollama";
    public string? ModelName { get; set; }
    public bool IsApproved { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
