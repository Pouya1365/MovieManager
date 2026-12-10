using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.EntityFrameworkCore;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class MovieComparisonWindow : Window
{
    private readonly int _firstId;
    private readonly int _secondId;

    public MovieComparisonWindow(int firstId, int secondId)
    {
        InitializeComponent();
        _firstId = firstId;
        _secondId = secondId;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            var ids = new[] { _firstId, _secondId };
            var movies = await db.Movies.AsNoTracking().Include(x => x.Versions).Where(x => ids.Contains(x.Id)).ToListAsync();
            var first = movies.FirstOrDefault(x => x.Id == _firstId);
            var second = movies.FirstOrDefault(x => x.Id == _secondId);
            if (first is null || second is null) throw new InvalidOperationException("One of the selected movies no longer exists.");
            Render(first, PosterA, TitleA, YearA, OverviewA, MetricsA);
            Render(second, PosterB, TitleB, YearB, OverviewB, MetricsB);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Comparison uses metadata stored in your local library.");
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Movie Comparison", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void Render(Movie movie, System.Windows.Controls.Image poster,
        System.Windows.Controls.TextBlock title, System.Windows.Controls.TextBlock year,
        System.Windows.Controls.TextBlock overview, System.Windows.Controls.TextBlock metrics)
    {
        title.Text = MovieMetadataLabels.IsPersian && !string.IsNullOrWhiteSpace(movie.TitleLocalized)
            ? movie.TitleLocalized : movie.TitleOriginal;
        year.Text = movie.ReleaseYear?.ToString() ?? "—";
        overview.Text = (MovieMetadataLabels.IsPersian ? movie.OverviewLocalized ?? movie.OverviewOriginal :
            movie.OverviewOriginal ?? movie.OverviewLocalized) ?? "—";
        string T(string label) => MovieManager.Localization.LocalizationService.Current.TranslateText(label);
        metrics.Text = string.Join(Environment.NewLine, new[]
        {
            $"IMDb: {Format(movie.ImdbRating)}",
            $"TMDB: {Format(movie.TmdbRating)}",
            $"{T("Rotten Tomatoes Critics")}: {Format(movie.RottenTomatoesCriticScore, "%")}",
            $"{T("Rotten Tomatoes Audience")}: {Format(movie.RottenTomatoesAudienceScore, "%")}",
            $"{T("Personal rating")}: {Format(movie.PersonalRating)}/10",
            $"{T("Runtime")}: {(movie.RuntimeMinutes?.ToString() ?? "—")} min",
            $"{T("Genres")}: {MovieMetadataLabels.GenresFromJson(movie.GenresJson)}",
            $"{T("Original language")}: {MovieMetadataLabels.LanguageName(movie.OriginalLanguage)}",
            $"{T("Country")}: {MovieMetadataLabels.Countries(movie.CountryCodes)}",
            $"{T("Age rating")}: {movie.AgeRating ?? "—"}",
            $"{T("Watch status")}: {MovieMetadataLabels.WatchStatus(movie.WatchStatus)}",
            $"{T("Versions")}: {movie.Versions.Count}"
        });
        if (!string.IsNullOrWhiteSpace(movie.PosterPath) && File.Exists(movie.PosterPath))
        {
            try { poster.Source = new BitmapImage(new Uri(Path.GetFullPath(movie.PosterPath))); }
            catch { poster.Source = null; }
        }
    }

    private static string Format(double? value, string suffix = "") => value.HasValue ? value.Value.ToString("0.0") + suffix : "—";

    private static string Genres(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "—";
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return string.Join(", ", doc.RootElement.EnumerateArray().Select(x =>
                x.ValueKind == System.Text.Json.JsonValueKind.String ? x.GetString() :
                x.ValueKind == System.Text.Json.JsonValueKind.Object && x.TryGetProperty("name", out var n) ? n.GetString() : null)
                .Where(x => !string.IsNullOrWhiteSpace(x)));
        }
        catch { return "—"; }
    }
}
