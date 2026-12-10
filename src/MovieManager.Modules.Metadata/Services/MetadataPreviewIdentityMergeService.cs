using System.ComponentModel;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>
/// Keeps person-level facts consistent among multiple credits of one person, while retaining
/// every cast/crew role. Companies are different: duplicate previews collapse to one company.
/// No database operation occurs until the user confirms the import.
/// </summary>
public sealed class MetadataPreviewIdentityMergeService
{
    private readonly MetadataImportPreview _preview;
    private bool _copying;
    private readonly HashSet<MetadataCreditPreview> _observed = [];

    public MetadataPreviewIdentityMergeService(MetadataImportPreview preview)
    {
        _preview = preview;
        foreach (var credit in preview.Credits) Observe(credit);
        // Restore draft links (group IDs) without changing individual film roles.
        RefreshLabels();
    }

    private void Observe(MetadataCreditPreview credit)
    {
        if (_observed.Add(credit)) credit.PropertyChanged += Credit_PropertyChanged;
    }

    private void Credit_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_copying || sender is not MetadataCreditPreview source ||
            string.IsNullOrWhiteSpace(source.SharedIdentityGroupId)) return;
        // Do not mirror role-specific fields, selection, featured star, credit type or order.
        if (args.PropertyName is not (nameof(MetadataCreditPreview.NameEnglish) or
            nameof(MetadataCreditPreview.NamePersian) or nameof(MetadataCreditPreview.SelectedProfileUrl) or
            nameof(MetadataCreditPreview.Biography) or nameof(MetadataCreditPreview.BiographyPersian) or
            nameof(MetadataCreditPreview.BirthDateText) or nameof(MetadataCreditPreview.DeathDateText) or
            nameof(MetadataCreditPreview.PlaceOfBirth) or nameof(MetadataCreditPreview.PlaceOfDeath) or
            nameof(MetadataCreditPreview.DeathCause) or nameof(MetadataCreditPreview.DeathCauseLocalized) or
            nameof(MetadataCreditPreview.Height) or nameof(MetadataCreditPreview.ImdbPersonId))) return;
        SynchronizeFrom(source);
    }

    public void SynchronizeFrom(MetadataCreditPreview source)
    {
        if (_copying || string.IsNullOrWhiteSpace(source.SharedIdentityGroupId)) return;
        _copying = true;
        try
        {
            foreach (var other in _preview.Credits.Where(x => !ReferenceEquals(x, source) &&
                         x.SharedIdentityGroupId == source.SharedIdentityGroupId))
                CopyPersonIdentity(source, other);
        }
        finally { _copying = false; }
    }

    // Strong provider IDs are safe for automatic matching. Similar names alone are not.
    public int AutoLinkPeople()
    {
        var count = 0;
        var credits = _preview.Credits;
        foreach (var source in credits)
        foreach (var target in credits)
        {
            if (ReferenceEquals(source, target) ||
                (!Same(source.ImdbPersonId, target.ImdbPersonId) &&
                 !(source.TmdbPersonId is > 0 && source.TmdbPersonId == target.TmdbPersonId) &&
                 !(source.ExistingPersonId is > 0 && source.ExistingPersonId == target.ExistingPersonId))) continue;
            if (!string.IsNullOrEmpty(source.SharedIdentityGroupId) &&
                source.SharedIdentityGroupId == target.SharedIdentityGroupId) continue;
            if (LinkPeople([source, target], out _)) count++;
        }
        RefreshLabels();
        return count;
    }

    public bool LinkPeople(IReadOnlyList<MetadataCreditPreview> chosen, out string error)
    {
        error = "";
        if (chosen.Count < 2) { error = "دست‌کم دو ردیف شخص را انتخاب کنید."; return false; }
        var involvedGroups = chosen.Select(x => x.SharedIdentityGroupId)
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToHashSet(StringComparer.Ordinal);
        var all = _preview.Credits.Where(x => chosen.Contains(x) ||
            (!string.IsNullOrWhiteSpace(x.SharedIdentityGroupId) && involvedGroups.Contains(x.SharedIdentityGroupId))).Distinct().ToArray();
        if (all.Select(x => x.ImdbPersonId?.Trim().ToLowerInvariant()).Where(x => !string.IsNullOrEmpty(x)).Distinct().Count() > 1 ||
            all.Select(x => x.TmdbPersonId).Where(x => x is > 0).Distinct().Count() > 1 ||
            all.Select(x => x.ExistingPersonId).Where(x => x is > 0).Distinct().Count() > 1)
        {
            error = "شناسه IMDb، TMDB یا شناسه داخلی این اشخاص متناقض است؛ ابتدا هویت را بررسی و اصلاح کنید. ادغام انجام نشد.";
            return false;
        }
        var primary = chosen[0];
        _copying = true;
        try
        {
            foreach (var other in all.Where(x => !ReferenceEquals(x, primary)))
                FillMissingPersonFacts(primary, other);
            var group = primary.SharedIdentityGroupId ?? Guid.NewGuid().ToString("N");
            foreach (var row in all)
            {
                row.SharedIdentityGroupId = group;
                if (!ReferenceEquals(row, primary)) CopyPersonIdentity(primary, row);
            }
            primary.NotifySharedIdentityChanged();
        }
        finally { _copying = false; }
        RefreshLabels();
        return true;
    }

    private void RefreshLabels()
    {
        var counts = _preview.Credits.Where(x => !string.IsNullOrWhiteSpace(x.SharedIdentityGroupId))
            .GroupBy(x => x.SharedIdentityGroupId).ToDictionary(x => x.Key!, x => x.Count());
        foreach (var row in _preview.Credits)
            row.SetSharedIdentityLabel(row.SharedIdentityGroupId is { Length: > 0 } key && counts.GetValueOrDefault(key) > 1
                ? $"هویت مشترک · {counts[key]} سمت" : "");
    }

    private static void FillMissingPersonFacts(MetadataCreditPreview to, MetadataCreditPreview from)
    {
        to.ImdbPersonId ??= from.ImdbPersonId;
        to.TmdbPersonId ??= from.TmdbPersonId;
        to.ExistingPersonId ??= from.ExistingPersonId;
        to.ExistingPersonUpdatedUtc ??= from.ExistingPersonUpdatedUtc;
        if (string.IsNullOrWhiteSpace(to.NameEnglish)) to.NameEnglish = from.NameEnglish;
        to.NamePersian = Nonempty(to.NamePersian, from.NamePersian);
        to.ImdbNameEnglish = Nonempty(to.ImdbNameEnglish, from.ImdbNameEnglish);
        to.TmdbNameEnglish = Nonempty(to.TmdbNameEnglish, from.TmdbNameEnglish);
        to.ImdbProfileUrl = Nonempty(to.ImdbProfileUrl, from.ImdbProfileUrl);
        to.TmdbProfileUrl = Nonempty(to.TmdbProfileUrl, from.TmdbProfileUrl);
        to.SelectedProfileUrl = Nonempty(to.SelectedProfileUrl, from.SelectedProfileUrl);
        to.BirthDateText = Nonempty(to.BirthDateText, from.BirthDateText);
        to.DeathDateText = Nonempty(to.DeathDateText, from.DeathDateText);
        to.PlaceOfBirth = Nonempty(to.PlaceOfBirth, from.PlaceOfBirth);
        to.PlaceOfDeath = Nonempty(to.PlaceOfDeath, from.PlaceOfDeath);
        to.DeathCause = Nonempty(to.DeathCause, from.DeathCause);
        to.DeathCauseLocalized = Nonempty(to.DeathCauseLocalized, from.DeathCauseLocalized);
        to.Height = Nonempty(to.Height, from.Height);
        to.ImdbBiography = Nonempty(to.ImdbBiography, from.ImdbBiography);
        to.TmdbBiography = Nonempty(to.TmdbBiography, from.TmdbBiography);
        to.TmdbBiographyPersian = Nonempty(to.TmdbBiographyPersian, from.TmdbBiographyPersian);
        to.Biography = Nonempty(to.Biography, from.Biography);
        to.BiographyPersian = Nonempty(to.BiographyPersian, from.BiographyPersian);
        to.DeathCauseEdited |= from.DeathCauseEdited;
        to.DeathCauseLocalizedEdited |= from.DeathCauseLocalizedEdited;
        to.ExistingBiographyUpdateRequested |= from.ExistingBiographyUpdateRequested;
        to.RefreshExistingPersonRequested |= from.RefreshExistingPersonRequested;
        to.PersonRefreshSucceeded |= from.PersonRefreshSucceeded;
    }

    private static string? Nonempty(string? primary, string? fallback) =>
        string.IsNullOrWhiteSpace(primary) ? fallback : primary;

    private static void CopyPersonIdentity(MetadataCreditPreview source, MetadataCreditPreview to)
    {
        to.ImdbPersonId = source.ImdbPersonId;
        to.TmdbPersonId = source.TmdbPersonId;
        to.ExistingPersonId = source.ExistingPersonId;
        to.ExistingPersonUpdatedUtc = source.ExistingPersonUpdatedUtc;
        to.NameEnglish = source.NameEnglish;
        to.NamePersian = source.NamePersian;
        to.ImdbNameEnglish = source.ImdbNameEnglish;
        to.TmdbNameEnglish = source.TmdbNameEnglish;
        to.ImdbProfileUrl = source.ImdbProfileUrl;
        to.TmdbProfileUrl = source.TmdbProfileUrl;
        to.SelectedNameSource = source.SelectedNameSource;
        to.SelectedImageSource = source.SelectedImageSource;
        to.SelectedProfileUrl = source.SelectedProfileUrl;
        to.BirthDateText = source.BirthDateText;
        to.DeathDateText = source.DeathDateText;
        to.PlaceOfBirth = source.PlaceOfBirth;
        to.PlaceOfDeath = source.PlaceOfDeath;
        to.DeathCause = source.DeathCause;
        to.DeathCauseLocalized = source.DeathCauseLocalized;
        to.DeathCauseEdited = source.DeathCauseEdited;
        to.DeathCauseLocalizedEdited = source.DeathCauseLocalizedEdited;
        to.Height = source.Height;
        to.ImdbBiography = source.ImdbBiography;
        to.TmdbBiography = source.TmdbBiography;
        to.TmdbBiographyPersian = source.TmdbBiographyPersian;
        to.SelectedBiographySource = source.SelectedBiographySource;
        to.Biography = source.Biography;
        to.SelectedPersianBiographySource = source.SelectedPersianBiographySource;
        to.BiographyPersian = source.BiographyPersian;
        to.ExistingBiographyUpdateRequested = source.ExistingBiographyUpdateRequested;
        to.RefreshExistingPersonRequested = source.RefreshExistingPersonRequested;
        to.PersonRefreshSucceeded = source.PersonRefreshSucceeded;
        to.NotifySharedIdentityChanged();
    }

    private static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    public int AutoMergeCompanies()
    {
        var count = 0;
        for (var i = 0; i < _preview.Companies.Count; i++)
        for (var j = _preview.Companies.Count - 1; j > i; j--)
        {
            var a = _preview.Companies[i];
            var b = _preview.Companies[j];
            if (!(a.TmdbId > 0 && a.TmdbId == b.TmdbId) && !Same(a.ImdbId, b.ImdbId)) continue;
            if (MergeCompanies([a, b], out _)) count++;
        }
        return count;
    }

    public bool MergeCompanies(IReadOnlyList<ProductionCompanyPreview> chosen, out string error)
    {
        error = "";
        if (chosen.Count < 2) { error = "دست‌کم دو شرکت را انتخاب کنید."; return false; }
        if (chosen.Select(x => x.TmdbId).Where(x => x > 0).Distinct().Count() > 1 ||
            chosen.Select(x => x.ImdbId?.Trim().ToLowerInvariant()).Where(x => !string.IsNullOrEmpty(x)).Distinct().Count() > 1)
        {
            error = "دو شرکت شناسه‌های IMDb یا TMDB متناقض دارند؛ برای جلوگیری از اتصال دو شرکت متفاوت، ادغام انجام نشد.";
            return false;
        }
        var primary = chosen[0];
        // Source-specific alternatives survive; the user can still independently choose
        // name/logo from IMDb or TMDB after the merge.
        foreach (var other in chosen.Skip(1))
        {
            primary.TmdbId = primary.TmdbId > 0 ? primary.TmdbId : other.TmdbId;
            primary.ImdbId = Nonempty(primary.ImdbId, other.ImdbId);
            primary.ImdbNameEnglish = Nonempty(primary.ImdbNameEnglish, other.ImdbNameEnglish);
            primary.TmdbNameEnglish = Nonempty(primary.TmdbNameEnglish, other.TmdbNameEnglish);
            primary.ImdbLogoUrl = Nonempty(primary.ImdbLogoUrl, other.ImdbLogoUrl);
            primary.TmdbLogoUrl = Nonempty(primary.TmdbLogoUrl, other.TmdbLogoUrl);
            primary.NamePersian = Nonempty(primary.NamePersian, other.NamePersian);
            primary.CountryCode = Nonempty(primary.CountryCode, other.CountryCode);
            primary.Homepage = Nonempty(primary.Homepage, other.Homepage);
            primary.LogoPath = Nonempty(primary.LogoPath, other.LogoPath);
            if (string.IsNullOrWhiteSpace(primary.NameEnglish)) primary.NameEnglish = other.NameEnglish;
            primary.IsSelected |= other.IsSelected;
            primary.AlreadyKnown |= other.AlreadyKnown;
            _preview.Companies.Remove(other);
        }
        primary.ApplySourceSelection();
        return true;
    }
}
