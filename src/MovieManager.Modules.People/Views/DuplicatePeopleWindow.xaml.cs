using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.People.Services;

using MovieManager.Modules.Settings.Services;
namespace MovieManager.Modules.People.Views;

public partial class DuplicatePeopleWindow : Window
{
    private async Task ApplyDesignPresentationAsync()
    {
        try
        {
            var settings = await new SettingsService().LoadAsync();
            var style = settings.DesignStyle ?? "CinemaPremium";
            var compact = style is "ProfessionalStudio" or "MonochromePro" or "CyberpunkNeon";
            var spacious = style is "AppleMinimal" or "OceanGlass" or "NordicLight";
            var rowHeight = compact ? 30.0 : spacious ? 48.0 : 38.0;
            var gridFont = compact ? 11.0 : 12.0;
            var root = Content as FrameworkElement;
            if (root is not null)
                root.Margin = compact ? new Thickness(16) : spacious ? new Thickness(30) : new Thickness(22);
        }
        catch
        {
            // Keep the dialog's default visual settings if preferences are unavailable.
        }
    }

    private readonly DuplicatePeopleService _service = new();
    private IReadOnlyList<DuplicatePersonCandidate> _candidates = [];

    public DuplicatePeopleWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await ApplyDesignPresentationAsync();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scanning people and external IDs...");
            CandidatesList.ItemsSource = null;
            KeepPersonBox.ItemsSource = null;
            _candidates = await _service.FindCandidatesAsync();
            CandidatesList.ItemsSource = _candidates.Select(x => new CandidateRow(x)).ToList();
            StatusText.Text = $"{_candidates.Count} possible duplicate pair(s). Review before merging.";
            if (_candidates.Count == 0)
                SelectionInfo.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("No likely duplicates were found.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Duplicate scan failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Duplicate people", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Candidates_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CandidatesList.SelectedItem is not CandidateRow row)
        {
            KeepPersonBox.ItemsSource = null;
            return;
        }

        var candidate = row.Candidate;
        var options = new[]
        {
            new PersonOption(candidate.FirstId, candidate.FirstName, candidate.FirstCredits),
            new PersonOption(candidate.SecondId, candidate.SecondName, candidate.SecondCredits)
        };
        KeepPersonBox.ItemsSource = options;
        KeepPersonBox.SelectedIndex = candidate.FirstCredits >= candidate.SecondCredits ? 0 : 1;
        SelectionInfo.Text = $"{candidate.Reason}\n\n" +
            $"{candidate.FirstName}: {candidate.FirstCredits} credit(s)\n" +
            $"{candidate.SecondName}: {candidate.SecondCredits} credit(s)\n\n" +
            "Choose the profile whose ID and identity should remain.";
    }

    private async void Merge_Click(object sender, RoutedEventArgs e)
    {
        if (CandidatesList.SelectedItem is not CandidateRow row ||
            KeepPersonBox.SelectedItem is not PersonOption keep)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a duplicate pair and choose the profile to keep.",
                "Duplicate people", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var candidate = row.Candidate;
        var mergeId = keep.Id == candidate.FirstId ? candidate.SecondId : candidate.FirstId;
        var mergeName = keep.Id == candidate.FirstId ? candidate.SecondName : candidate.FirstName;
        if (MovieManager.Localization.LocalizedMessageBox.Show(
            $"Keep '{keep.Label}' and merge '{mergeName}' into it? This action cannot be automatically undone.",
            "Confirm profile merge", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            IsEnabled = false;
            await _service.MergeAsync(keep.Id, mergeId);
            MovieManager.Localization.LocalizedMessageBox.Show("Profiles merged. Credits and non-duplicate image records were transferred.",
                "Duplicate people", MessageBoxButton.OK, MessageBoxImage.Information);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Merge profiles", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; }
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private sealed class CandidateRow
    {
        public DuplicatePersonCandidate Candidate { get; }
        public string Names => $"{Candidate.FirstName}  ↔  {Candidate.SecondName}";
        public string Reason => $"Match score: {Candidate.Score} · {Candidate.Reason}";
        public string Summary => $"{Candidate.FirstCredits} + {Candidate.SecondCredits} credits";

        public CandidateRow(DuplicatePersonCandidate candidate) => Candidate = candidate;
    }

    private sealed record PersonOption(int Id, string Name, int Credits)
    {
        public string Label => $"{Name} · {Credits} credits";
    }
}
