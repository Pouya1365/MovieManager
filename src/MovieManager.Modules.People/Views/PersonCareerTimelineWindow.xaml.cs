using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.People.Services;

namespace MovieManager.Modules.People.Views;

public partial class PersonCareerTimelineWindow : Window
{
    private readonly int _personId;
    private readonly PersonCareerTimelineService _service = new();
    private PersonCareerTimeline? _timeline;

    public PersonCareerTimelineWindow(int personId)
    {
        InitializeComponent();
        _personId = personId;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            _timeline = await _service.GetAsync(_personId);
            var collaborators = await new PersonDiscoveryService().GetCollaboratorsAsync(_personId);
            Heading.Text = $"{_timeline.PersonName} · Career Timeline";
            Subheading.Text = string.Join("  •  ", new[]
            {
                _timeline.BirthDate is { } birth ? $"Born {birth:yyyy}" : null,
                _timeline.DeathDate is { } death ? $"Died {death:yyyy}" : null,
                $"{_timeline.DistinctRoles} credit type(s)"
            }.Where(x => !string.IsNullOrWhiteSpace(x)));
            MoviesValue.Text = _timeline.DistinctMovies.ToString("N0");
            CreditsValue.Text = _timeline.TotalCredits.ToString("N0");
            AwardsValue.Text = _timeline.AwardRecords.ToString("N0");
            WinsValue.Text = _timeline.Wins.ToString("N0");
            NominationsValue.Text = _timeline.Nominations.ToString("N0");
            OverviewText.Text = _timeline.TotalCredits == 0
                ? "No local film credits are available yet. Use Sync TMDB filmography from the person profile, or add verified credits manually."
                : $"This profile has {_timeline.TotalCredits} local credit(s) across {_timeline.DistinctMovies} distinct movie(s). Credits are grouped by release decade. Award counts include only records whose recipient matches this person's stored name; movie-level awards are not automatically attributed to cast members.";
            CollaboratorsText.Text = collaborators.Count == 0
                ? "No shared local credits yet."
                : string.Join("  •  ", collaborators.Take(8).Select(x => $"{x.Name} ({x.SharedMovieCount})"));
            var max = Math.Max(1, _timeline.Decades.Select(x => x.MovieCount).DefaultIfEmpty(1).Max());
            DecadesList.ItemsSource = _timeline.Decades.Select(x => new DecadeDisplay
            {
                Decade = x.Decade,
                MovieCount = x.MovieCount,
                BarValue = Math.Round(x.MovieCount * 100d / max)
            }).ToList();
            CareerGrid.ItemsSource = _timeline.Credits;
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Career timeline", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_timeline is null) return;
        var dialog = new SaveFileDialog
        {
            Title = "Export career timeline",
            FileName = $"{SafeFileName(_timeline.PersonName)}-career.csv",
            Filter = "CSV files (*.csv)|*.csv",
            DefaultExt = ".csv"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var builder = new StringBuilder();
            builder.AppendLine("Year,Movie,OriginalTitle,CreditType,Character,Department,Job,AwardCount,AwardDetails");
            foreach (var row in _timeline.Credits)
                builder.AppendLine(string.Join(",", new[]
                {
                    row.ReleaseYear?.ToString() ?? "", row.MovieTitle, row.OriginalTitle, row.CreditType,
                    row.CharacterName ?? "", row.Department ?? "", row.Job ?? "",
                    row.AwardCount.ToString(), row.AwardSummary
                }.Select(Csv)));
            File.WriteAllText(dialog.FileName, "\uFEFF" + builder, new UTF8Encoding(true));
            MovieManager.Localization.LocalizedMessageBox.Show("Career timeline exported.", "Export", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Export", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ")}\"";
    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(value.Select(c => invalid.Contains(c) ? '_' : c));
    }

    private sealed class DecadeDisplay
    {
        public string Decade { get; init; } = "";
        public int MovieCount { get; init; }
        public double BarValue { get; init; }
    }
}
