namespace MovieManager.Modules.Media.ViewModels;

public sealed class MediaQualityComparisonItem
{
    public string Attribute { get; init; } = "";
    public string FirstValue { get; init; } = "—";
    public string SecondValue { get; init; } = "—";
    public string Note { get; init; } = "";
}
