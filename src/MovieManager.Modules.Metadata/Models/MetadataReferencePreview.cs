namespace MovieManager.Modules.Metadata.Models;

/// <summary>Provider identity is kept separately from display text and database primary keys.</summary>
public sealed class MetadataReferencePreview
{
    public string Kind { get; init; } = "";
    public string Provider { get; init; } = "";
    public string? ExternalId { get; init; }
    public string Name { get; init; } = "";
    public string? SceneDescription { get; init; }
    public bool IsSelected { get; set; }
    public bool CanSelect => !string.IsNullOrWhiteSpace(ExternalId);
    public string IdentityStatus => CanSelect ? "آمادهٔ ذخیره" : "شناسه دریافت نشده";
    public string KindLabel => Kind switch
    {
        "Keyword" => "کلیدواژه", "Country" => "کشور تولید",
        "Language" => "زبان گفتگو", "Location" => "مکان فیلم‌برداری", _ => Kind
    };
}
