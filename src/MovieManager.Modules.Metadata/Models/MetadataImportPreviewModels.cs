namespace MovieManager.Modules.Metadata.Models;

/// <summary>A single provider's candidate value for one independently selectable metadata field.</summary>
public sealed record MetadataFieldCandidate(
    string Provider,
    string? Value,
    string? ProviderItemId = null,
    string? LanguageCode = null,
    bool IsMachineTranslated = false);

/// <summary>Preview row shown to the user before any catalog data is persisted.</summary>
public sealed class MetadataImportFieldPreview : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string FieldKey { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string? CurrentValue { get; init; }
    private string? _selectedProvider;
    public string? SelectedProvider
    {
        get => _selectedProvider;
        set { if (_selectedProvider == value) return; _selectedProvider = value; PropertyChanged?.Invoke(this, new(nameof(SelectedProvider))); }
    }
    private string? _selectedValue;
    public string? SelectedValue
    {
        get => _selectedValue;
        set { if (_selectedValue == value) return; _selectedValue = value; PropertyChanged?.Invoke(this, new(nameof(SelectedValue))); }
    }
    public bool SelectCandidate(MetadataFieldCandidate candidate)
    {
        if (!Candidates.Any(x => ReferenceEquals(x, candidate)) || string.IsNullOrWhiteSpace(candidate.Value)) return false;
        SelectedProvider = candidate.Provider;
        SelectedValue = candidate.Value;
        IsUserLocked = false;
        return true;
    }
    private int? _receivedAwardCount;
    public int? ReceivedAwardCount
    {
        get => _receivedAwardCount;
        set { if (_receivedAwardCount == value) return; _receivedAwardCount = value; PropertyChanged?.Invoke(this, new(nameof(ReceivedAwardCount))); }
    }
    public bool IsUserLocked { get; set; }
    public bool IsRequired { get; init; }
    public List<MetadataFieldCandidate> Candidates { get; init; } = [];
    public IReadOnlyList<string> ProviderOptions => Candidates.Where(x => !string.IsNullOrWhiteSpace(x.Value))
        .Select(x => x.Provider).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public IReadOnlyList<MetadataFieldCandidate> ImdbCandidates => Candidates.Where(x => string.Equals(x.Provider, "IMDb", StringComparison.OrdinalIgnoreCase)).ToArray();
    public IReadOnlyList<MetadataFieldCandidate> TmdbEnglishCandidates => Candidates.Where(x => string.Equals(x.Provider, "TMDB", StringComparison.OrdinalIgnoreCase) && string.Equals(string.IsNullOrWhiteSpace(x.LanguageCode) ? "en" : x.LanguageCode, "en", StringComparison.OrdinalIgnoreCase)).ToArray();
    public IReadOnlyList<MetadataFieldCandidate> TmdbPersianCandidates => Candidates.Where(x => string.Equals(x.Provider, "TMDB", StringComparison.OrdinalIgnoreCase) && string.Equals(x.LanguageCode, "fa", StringComparison.OrdinalIgnoreCase)).ToArray();
    public IReadOnlyList<MetadataFieldCandidate> RottenTomatoesCandidates => Candidates.Where(x => string.Equals(x.Provider, "RottenTomatoes", StringComparison.OrdinalIgnoreCase)).ToArray();
    public IReadOnlyList<MetadataFieldCandidate> OllamaCandidates => Candidates.Where(x => string.Equals(x.Provider, "Ollama", StringComparison.OrdinalIgnoreCase)).ToArray();
    public string CandidatesSummary => string.Join(" | ", Candidates
        .Where(x => !string.IsNullOrWhiteSpace(x.Value))
        .Select(x => $"{x.Provider}: {x.Value}"));
}

/// <summary>In-memory import preview. Creating or editing this object does not write to the database.</summary>
public sealed class MetadataImportPreview
{
    public Guid SessionId { get; init; } = Guid.NewGuid();
    public string EntityType { get; init; } = "Movie";
    public string Query { get; init; } = "";
    public string? ImdbId { get; set; }
    public int? TmdbId { get; init; }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime ExpiresUtc { get; init; } = DateTime.UtcNow.AddHours(24);
    public List<MetadataImportFieldPreview> Fields { get; init; } = [];
    public List<MetadataCreditPreview> Credits { get; init; } = [];
    public Dictionary<string, string?> ImdbKeywordDiagnostics { get; init; } = [];
    public int ReferenceDataVersion { get; init; }
    public List<MetadataReferencePreview> References { get; init; } = [];
    public List<ProductionCompanyPreview> Companies { get; init; } = [];
    public MovieCollectionPreview? Collection { get; set; }
    public List<string> Warnings { get; init; } = [];
    public MovieAwardsPreview? DetailedAwards { get; set; }

    public bool CanImport => Fields.Any(x => x.IsRequired && !string.IsNullOrWhiteSpace(x.SelectedValue))
        && Fields.All(x => !x.IsRequired || !string.IsNullOrWhiteSpace(x.SelectedValue));
}

public sealed record MetadataFieldSelectionRequest(string FieldKey, string Provider, string? ManualValue = null);


/// <summary>Cast/crew candidate shown in preview and committed only after user confirmation.</summary>
public sealed class MetadataCreditPreview : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private string _nameEnglish = "";
    private string? _selectedProfileUrl;

    public string NameEnglish
    {
        get => _nameEnglish;
        set { _nameEnglish = value; PropertyChanged?.Invoke(this, new(nameof(NameEnglish)));
              PropertyChanged?.Invoke(this, new(nameof(DisplayName))); PropertyChanged?.Invoke(this, new(nameof(NameSelectionStatus))); }
    }
    private string? _namePersian;
    public string? NamePersian { get => _namePersian; set { _namePersian = value; PropertyChanged?.Invoke(this, new(nameof(NamePersian))); PropertyChanged?.Invoke(this, new(nameof(DisplayName))); } }
    // Provider-side alternatives kept for independently reviewed name / photo selection.
    public string? ImdbNameEnglish { get; set; }
    public string? TmdbNameEnglish { get; set; }
    public string? ImdbProfileUrl { get; set; }
    public string? TmdbProfileUrl { get; set; }
    public string? SelectedProfileUrl
    {
        get => _selectedProfileUrl;
        set { _selectedProfileUrl = value; PropertyChanged?.Invoke(this, new(nameof(SelectedProfileUrl))); }
    }
    public string SelectedNameSource { get; set; } = "IMDb";
    public string SelectedImageSource { get; set; } = "IMDb";
    // IMDb stays selected even when its response has no asset. TMDB is opt-in.
    public IReadOnlyList<string> NameSources => new[] { "IMDb" }
        .Concat(string.IsNullOrWhiteSpace(TmdbNameEnglish) ? Array.Empty<string>() : new[] { "TMDB" }).ToArray();
    public IReadOnlyList<string> ImageSources => new[] { "IMDb" }
        .Concat(string.IsNullOrWhiteSpace(TmdbProfileUrl) ? Array.Empty<string>() : new[] { "TMDB" }).ToArray();
    public string NameSelectionStatus => string.IsNullOrWhiteSpace(NameEnglish)
        ? "نام منبع انتخابی دریافت نشده؛ دریافت مجدد را بزنید یا خودتان TMDB را انتخاب کنید." : "";
    public void ApplySourceSelection()
    {
        var name = string.Equals(SelectedNameSource, "IMDb", StringComparison.OrdinalIgnoreCase)
            ? ImdbNameEnglish : TmdbNameEnglish;
        NameEnglish = name ?? "";
        PropertyChanged?.Invoke(this, new(nameof(NameSelectionStatus)));
        SelectedProfileUrl = string.Equals(SelectedImageSource, "IMDb", StringComparison.OrdinalIgnoreCase)
            ? ImdbProfileUrl : TmdbProfileUrl;
        // Absence of an IMDb profile must remain visible, not be silently substituted with TMDB.

    }

    // Editable person details backed by existing Person database columns.
    // Blank means no provider value has been retrieved; never synthesize dates.
    private string? _birthDateText;
    public string? BirthDateText { get => _birthDateText; set { _birthDateText = value; PropertyChanged?.Invoke(this, new(nameof(BirthDateText))); NotifyPersonDetailsChanged(); } }
    private string? _deathDateText;
    public string? DeathDateText { get => _deathDateText; set { _deathDateText = value; PropertyChanged?.Invoke(this, new(nameof(DeathDateText))); NotifyPersonDetailsChanged(); } }
    private string? _placeOfBirth;
    public string? PlaceOfBirth { get => _placeOfBirth; set { _placeOfBirth = value; PropertyChanged?.Invoke(this, new(nameof(PlaceOfBirth))); NotifyPersonDetailsChanged(); } }
    private string? _placeOfDeath;
    public string? PlaceOfDeath { get => _placeOfDeath; set { _placeOfDeath = value; PropertyChanged?.Invoke(this, new(nameof(PlaceOfDeath))); NotifyPersonDetailsChanged(); } }
    private string? _deathCause;
    public string? DeathCause { get => _deathCause; set { _deathCause = value; PropertyChanged?.Invoke(this, new(nameof(DeathCause))); NotifyPersonDetailsChanged(); } }
    private string? _deathCauseLocalized;
    public string? DeathCauseLocalized { get => _deathCauseLocalized; set { _deathCauseLocalized = value; PropertyChanged?.Invoke(this, new(nameof(DeathCauseLocalized))); NotifyPersonDetailsChanged(); } }
    // Only explicit user edits in the preview may update these basic fields for an existing person.
    public bool DeathCauseEdited { get; set; }
    public bool DeathCauseLocalizedEdited { get; set; }
    private string? _height;
    public string? Height { get => _height; set { _height = value; PropertyChanged?.Invoke(this, new(nameof(Height))); NotifyPersonDetailsChanged(); } }
    // Shared identity across separate roles of the SAME person. Each role remains a separate
    // credit; only person-level details are mirrored. Persisted with metadata drafts.
    public string? SharedIdentityGroupId { get; set; }
    public string SharedIdentityLabel { get; private set; } = "";
    public void SetSharedIdentityLabel(string label)
    {
        SharedIdentityLabel = label;
        PropertyChanged?.Invoke(this, new(nameof(SharedIdentityLabel)));
    }
    public void NotifySharedIdentityChanged() => NotifyPersonDetailsChanged();
    public int? ExistingPersonId { get; set; }
    public DateTime? ExistingPersonUpdatedUtc { get; set; }
    public bool IsExistingPerson => ExistingPersonId.HasValue;
    // Automatic bulk enrichment may fill ONLY empty fields of existing people;
    // manual edits and populated stored data are never overwritten.
    public bool AutomaticMissingDetailsFillRequested { get; set; }
    public bool ExistingPersonHasImage { get; set; }
    public bool RefreshExistingPersonRequested { get; set; }
    public bool PersonRefreshSucceeded { get; set; }
    public bool ExistingBiographyUpdateRequested { get; set; }
    public string ExistingPersonStatus => !IsExistingPerson ? "شخص جدید — اطلاعات پس از تأیید ذخیره می‌شود" :
        ExistingPersonUpdatedUtc is DateTime updated && updated <= DateTime.UtcNow.AddYears(-1)
        ? $"در دیتابیس موجود است (#{ExistingPersonId})؛ آخرین به‌روزرسانی: {updated:yyyy-MM-dd}. بیش از یک سال گذشته؛ در صورت نیاز مشخصات را جداگانه به‌روزرسانی کنید."
        : $"در دیتابیس موجود است (#{ExistingPersonId})؛ اسکرپ و ذخیره دوباره مشخصات انجام نمی‌شود.";
    // Missing and malformed IDs are highlighted directly in the metadata people preview.
    public string ImdbIdStatus => string.IsNullOrWhiteSpace(ImdbPersonId) ? "Missing" :
        System.Text.RegularExpressions.Regex.IsMatch(ImdbPersonId.Trim(), @"^nm\d{7,}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            ? "Valid" : "Invalid";
    public string? ImdbPersonId { get; set; }
    public int? TmdbPersonId { get; set; }
    public string CreditType { get; init; } = "Cast";
    public bool IsCast => CreditType == "Cast";
    public string CreditTypeLabel => IsCast ? "بازیگر" : "عوامل";
    public string RoleDisplay => (IsCast ? CharacterName : Job) is { Length: > 0 } role ? role : "—";
    private string? _characterNamePersian;
    public string? CharacterNamePersian
    {
        get => _characterNamePersian;
        set
        {
            if (_characterNamePersian == value) return;
            _characterNamePersian = value;
            IsCharacterNamePersianEdited = true;
            PropertyChanged?.Invoke(this, new(nameof(CharacterNamePersian)));
        }
    }
    public bool IsCharacterNamePersianEdited { get; set; }
    private string? _characterName;
    public string? CharacterName
    {
        get => _characterName;
        set { _characterName = value; PropertyChanged?.Invoke(this, new(nameof(CharacterName))); PropertyChanged?.Invoke(this, new(nameof(RoleDisplay))); }
    }
    private string? _job;
    public string? Job
    {
        get => _job;
        set { _job = value; PropertyChanged?.Invoke(this, new(nameof(Job))); PropertyChanged?.Invoke(this, new(nameof(RoleDisplay))); }
    }
    public string? Department { get; set; }
    public int SortOrder { get; init; }
    public string SourceProvider { get; init; } = "IMDb";
    // Biographies are person-level values, independently chosen from the name and portrait.
    // Provider values are never invented: unavailable sources are not offered for selection.
    public string? ImdbBiography { get; set; }
    public string? TmdbBiography { get; set; }
    public string? TmdbBiographyPersian { get; set; }
    private string? _biography;
    public string? Biography
    {
        get => _biography;
        set { _biography = value; PropertyChanged?.Invoke(this, new(nameof(Biography))); }
    }
    // Source availability is displayed separately; never hide IMDb/TMDB from the chooser.
    public string SelectedBiographySource { get; set; } = "IMDb";
    public IReadOnlyList<string> BiographySources { get; } = new[] { "IMDb", "TMDB", "دستی" };
    public string BiographySourceStatus => SelectedBiographySource switch
    {
        "IMDb" when string.IsNullOrWhiteSpace(ImdbBiography) => "بیوگرافی IMDb دریافت نشده؛ برای تلاش مجدد دکمه دریافت بیوگرافی IMDb را بزنید.",
        "IMDb" => "بیوگرافی انگلیسی از IMDb آماده است.",
        "TMDB" when string.IsNullOrWhiteSpace(TmdbBiography) => "بیوگرافی انگلیسی TMDB موجود نیست؛ این انتخاب متن خالی دارد.",
        "TMDB" => "بیوگرافی انگلیسی از TMDB انتخاب شده است.",
        _ => "متن دستی انتخاب شده است."
    };
    public void ApplyBiographySourceSelection()
    {
        if (SelectedBiographySource == "IMDb") Biography = ImdbBiography;
        else if (SelectedBiographySource == "TMDB") Biography = TmdbBiography;
        // Switching to manual keeps the current text so the user can edit it.
        PropertyChanged?.Invoke(this, new(nameof(BiographySourceStatus)));
        PropertyChanged?.Invoke(this, new(nameof(MissingFieldsSummary)));
    }
    // A separate Persian biography: never overwrite English Biography with localization.
    private string? _biographyPersian;
    public string? BiographyPersian
    {
        get => _biographyPersian;
        set { _biographyPersian = value; PropertyChanged?.Invoke(this, new(nameof(BiographyPersian))); }
    }
    public string SelectedPersianBiographySource { get; set; } = "دستی";
    public IReadOnlyList<string> PersianBiographySources =>
        (string.IsNullOrWhiteSpace(TmdbBiographyPersian) ? Array.Empty<string>() : new[] { "TMDB فارسی" })
        .Concat(new[] { "دستی" }).ToArray();
    public void ApplyPersianBiographySourceSelection()
    {
        if (SelectedPersianBiographySource == "TMDB فارسی") BiographyPersian = TmdbBiographyPersian;
    }
    // The preview distinguishes absent provider data from persisted person facts.
    // These values are only an import preview, not a database read.
    public string MissingFieldsSummary
    {
        get
        {
            if (IsExistingPerson) return "مشخصات این فرد از دیتابیس استفاده می‌شود؛ فیلدهای خالی پیش‌نمایش به معنای حذف اطلاعات ذخیره‌شده نیستند.";
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(BirthDateText)) missing.Add("تاریخ تولد");
            if (string.IsNullOrWhiteSpace(PlaceOfBirth)) missing.Add("محل تولد");
            if (string.IsNullOrWhiteSpace(DeathDateText)) missing.Add("تاریخ فوت");
            if (!string.IsNullOrWhiteSpace(DeathDateText) && string.IsNullOrWhiteSpace(DeathCause)) missing.Add("دلیل فوت");
            if (string.IsNullOrWhiteSpace(PlaceOfDeath)) missing.Add("محل فوت");
            if (string.IsNullOrWhiteSpace(Height)) missing.Add("قد");
            if (string.IsNullOrWhiteSpace(Biography)) missing.Add("بیوگرافی انگلیسی");
            if (string.IsNullOrWhiteSpace(BiographyPersian)) missing.Add("بیوگرافی فارسی");
            return missing.Count == 0 ? "همه مشخصات این کارت تکمیل شده‌اند." :
                "خالی در پیش‌نمایش (پس از ذخیره خودکار دریافت نمی‌شود): " + string.Join("، ", missing);
        }
    }
    private string _personRefreshStatus = "";
    public string PersonRefreshStatus
    {
        get => _personRefreshStatus;
        set { _personRefreshStatus = value; PropertyChanged?.Invoke(this, new(nameof(PersonRefreshStatus))); }
    }
    public void NotifyPersonDetailsChanged()
    {
        PropertyChanged?.Invoke(this, new(nameof(ImdbPersonId)));
        PropertyChanged?.Invoke(this, new(nameof(ImdbIdStatus)));
        PropertyChanged?.Invoke(this, new(nameof(ImdbNameEnglish)));
        PropertyChanged?.Invoke(this, new(nameof(NameSources)));
        PropertyChanged?.Invoke(this, new(nameof(ImdbProfileUrl)));
        PropertyChanged?.Invoke(this, new(nameof(ImageSources)));
        PropertyChanged?.Invoke(this, new(nameof(MissingFieldsSummary)));
        PropertyChanged?.Invoke(this, new(nameof(BirthDateText)));
        PropertyChanged?.Invoke(this, new(nameof(DeathDateText)));
        PropertyChanged?.Invoke(this, new(nameof(PlaceOfBirth)));
        PropertyChanged?.Invoke(this, new(nameof(PlaceOfDeath)));
        PropertyChanged?.Invoke(this, new(nameof(DeathCause)));
        PropertyChanged?.Invoke(this, new(nameof(DeathCauseLocalized)));
        PropertyChanged?.Invoke(this, new(nameof(Height)));
        PropertyChanged?.Invoke(this, new(nameof(Biography)));
        PropertyChanged?.Invoke(this, new(nameof(BiographyPersian)));
        PropertyChanged?.Invoke(this, new(nameof(BiographySources)));
        PropertyChanged?.Invoke(this, new(nameof(BiographySourceStatus)));
        PropertyChanged?.Invoke(this, new(nameof(PersianBiographySources)));
    }

    private bool _isTopStar;
    // Star is a film-specific credit attribute, not a Person property.
    public bool IsTopStar
    {
        get => _isTopStar;
        set { _isTopStar = value; PropertyChanged?.Invoke(this, new(nameof(IsTopStar))); }
    }
    private bool _isSelected = true;
    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); }
    }
    public string DisplayName => string.IsNullOrWhiteSpace(NameEnglish)
        ? $"{TmdbNameEnglish ?? ImdbPersonId ?? "شخص"} — نام انتخاب نشده"
        : string.IsNullOrWhiteSpace(NamePersian) ? NameEnglish : $"{NameEnglish} / {NamePersian}";
}

/// <summary>Official TMDB collection data shown before import confirmation.</summary>
public sealed class MovieCollectionPreview
{
    public int TmdbId { get; init; }
    public string NameEnglish { get; set; } = "";
    public string? NamePersian { get; set; }
    public string? OverviewEnglish { get; init; }
    public string? OverviewPersian { get; init; }
    public string? PosterPath { get; init; }
    public string? BackdropPath { get; init; }
    public string? PosterUrl { get; init; }
    public string? BackdropUrl { get; init; }
    public int SortOrder { get; init; }
    public bool IsSelected { get; set; } = true;
    public string SourceProvider { get; init; } = "TMDB";
}
