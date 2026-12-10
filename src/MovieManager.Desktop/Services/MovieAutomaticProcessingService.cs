using Microsoft.EntityFrameworkCore;
using MovieManager.Infrastructure.Data;
using MovieManager.Localization;
using MovieManager.Modules.Movies.Services;
using MovieManager.Modules.Settings.Services;

namespace MovieManager.Desktop.Services;

/// <summary>Post-commit processing. Serialize automatic runs without blocking the UI dispatcher.</summary>
internal static class MovieAutomaticProcessingService
{
    private static readonly SemaphoreSlim AnalysisGate = new(1, 1);
    private static readonly SemaphoreSlim BaselineGate = new(1, 1);

    public static async Task AnalyzeAsync(int movieId, bool onlyIfMissing)
    {
        var language = LocalizationService.Current.Language;
        await AnalysisGate.WaitAsync();
        try
        {
            var service = new CinemaIntelligenceService();
            if (onlyIfMissing && await service.GetDnaAsync(movieId, language) is not null) return;
            var settings = await new SettingsService().LoadAsync();
            if (!settings.OllamaEnabled) return; // respect the existing opt-out
            await service.AnalyzeAndSaveDnaAsync(movieId, language);
        }
        finally { AnalysisGate.Release(); }
    }

    public static async Task CaptureBaselinesAsync(int movieId, IReadOnlyList<string> paths)
    {
        await BaselineGate.WaitAsync();
        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            var files = await db.MovieFiles.AsNoTracking().Where(x => x.MovieId == movieId).ToListAsync();
            var requested = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            var archive = new PersonalArchiveService();
            var failures = new List<string>();
            foreach (var file in files.Where(x => requested.Contains(x.FilePath)))
            {
                try { await archive.CapturePreservationSnapshotAsync(file.Id, onlyIfMissing: true); }
                catch (Exception ex) { failures.Add(file.FilePath + ": " + ex.Message); }
            }
            if (failures.Count > 0) throw new InvalidOperationException(string.Join("\n", failures));
        }
        finally { BaselineGate.Release(); }
    }
}
