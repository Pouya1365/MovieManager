using System.ComponentModel.DataAnnotations.Schema;
namespace MovieManager.Core.Entities;

public sealed class Person
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? NameLocalized { get; set; }
    public string? Biography { get; set; }
    public string? BiographyLocalized { get; set; }
    public DateTime? BirthDate { get; set; }
    public DateTime? DeathDate { get; set; }
    public string? PlaceOfBirth { get; set; }
    public string? PlaceOfDeath { get; set; }
    // Compatibility properties for the UI, import and sync layers. These are NOT database
    // columns: a person links to a shared, bilingual cause-of-death definition.
    private string? _deathCause;
    private string? _deathCauseLocalized;
    private bool _deathCauseCached;
    [NotMapped] public bool DeathCauseEnglishTouched { get; private set; }
    [NotMapped] public bool DeathCausePersianTouched { get; private set; }
    [NotMapped] public string? DeathCause
    {
        get => (DeathCauseEnglishTouched || _deathCauseCached) ? _deathCause : DeathCauseLink?.Definition?.TitleEnglish;
        set { _deathCause = value; DeathCauseEnglishTouched = true; }
    }
    [NotMapped] public string? DeathCauseLocalized
    {
        get => (DeathCausePersianTouched || _deathCauseCached) ? _deathCauseLocalized : DeathCauseLink?.Definition?.TitlePersian;
        set { _deathCauseLocalized = value; DeathCausePersianTouched = true; }
    }
    public PersonDeathCauseLink? DeathCauseLink { get; set; }
    public void ClearDeathCauseEdits()
    {
        // Newly saved Person objects have no loaded navigation until the next query.
        // Keep their current display values without marking them as unsaved edits.
        var english = DeathCause;
        var persian = DeathCauseLocalized;
        _deathCause = english;
        _deathCauseLocalized = persian;
        _deathCauseCached = true;
        DeathCauseEnglishTouched = false;
        DeathCausePersianTouched = false;
    }
    public string? Height { get; set; }
    public string? ProfilePath { get; set; }
    public string? ImdbId { get; set; }
    public int? TmdbId { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public ICollection<MovieCredit> MovieCredits { get; set; } = new List<MovieCredit>();
}
