using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Services;

/// <summary>Applies stored per-field provider preferences to the in-memory preview only.</summary>
public sealed class MetadataFieldPolicyService
{
    public async Task ApplyPreferencesAsync(MetadataImportPreview preview, CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var preferences = await db.MetadataFieldPreferences.AsNoTracking()
            .Where(x => x.CatalogType == "Movie").ToListAsync(ct);
        foreach (var preference in preferences)
        {
            var field = preview.Fields.FirstOrDefault(x => string.Equals(x.FieldKey, preference.FieldKey, StringComparison.OrdinalIgnoreCase));
            if (field is null) continue;
            var candidate = field.Candidates.FirstOrDefault(x =>
                string.Equals(x.Provider, preference.PreferredProvider, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(x.Value));
            if (candidate is null) continue;
            // A preference affects the proposed selection, never bypasses the review/commit workflow.
            field.SelectedProvider = candidate.Provider;
            field.SelectedValue = candidate.Value;
            field.IsUserLocked = false;
        }
    }

    public async Task<IReadOnlySet<string>> GetOllamaFallbackFieldsAsync(CancellationToken ct = default)
    {
        var defaults = new HashSet<string>(["TitlePersian", "OverviewPersian", "TaglinePersian"], StringComparer.OrdinalIgnoreCase);
        await using var db = DatabaseBootstrapper.CreateContext();
        var preferences = await db.MetadataFieldPreferences.AsNoTracking().Where(x => x.CatalogType == "Movie").ToListAsync(ct);
        foreach (var preference in preferences)
        {
            if (preference.AllowOllamaFallback) defaults.Add(preference.FieldKey);
            else defaults.Remove(preference.FieldKey);
        }
        return defaults;
    }
}
