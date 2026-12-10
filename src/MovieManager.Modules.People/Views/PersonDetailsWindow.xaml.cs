using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Repositories;
using MovieManager.Modules.People.Services;

using MovieManager.Modules.Settings.Services;
namespace MovieManager.Modules.People.Views;

public partial class PersonDetailsWindow : Window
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
            CreditsGrid.RowHeight = rowHeight;
            CreditsGrid.FontSize = gridFont;
            CreditsGrid.GridLinesVisibility = compact ? DataGridGridLinesVisibility.Horizontal : DataGridGridLinesVisibility.None;
            CreditsGrid.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderColor");
            var root = Content as FrameworkElement;
            if (root is not null)
                root.Margin = compact ? new Thickness(16) : spacious ? new Thickness(30) : new Thickness(22);
        }
        catch
        {
            // Keep the dialog's default visual settings if preferences are unavailable.
        }
    }

    private readonly int _personId;
    private readonly PeopleRepository _repository = new();
    private readonly PersonDiscoveryService _discovery = new();

    public PersonDetailsWindow(int personId)
    {
        InitializeComponent();
        Loaded += async (_, _) => await ApplyDesignPresentationAsync();
        _personId = personId;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var person = await _repository.GetAsync(_personId);
            if (person is null) { Close(); return; }

            PersonName.Text = person.Name;
            LocalizedName.Text = person.NameLocalized ?? "";
            PersonMeta.Text = string.Join("  •  ", new[]
            {
                person.BirthDate?.ToString("yyyy-MM-dd") is { } birth ? $"Born: {birth}" : null,
                person.DeathDate?.ToString("yyyy-MM-dd") is { } death ? $"Died: {death}" : null,
                person.PlaceOfBirth
            }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var language = MovieManager.Localization.LocalizationService.Current;
            var deathCauseDisplay = language.Language == "fa"
                ? (!string.IsNullOrWhiteSpace(person.DeathCauseLocalized) ? person.DeathCauseLocalized : person.DeathCause)
                : (!string.IsNullOrWhiteSpace(person.DeathCause) ? person.DeathCause : person.DeathCauseLocalized);
            PersonDeathCause.Visibility = string.IsNullOrWhiteSpace(deathCauseDisplay) ? Visibility.Collapsed : Visibility.Visible;
            PersonDeathCause.Text = string.IsNullOrWhiteSpace(deathCauseDisplay) ? ""
                : $"{language.TranslateText("Cause of death")}: {deathCauseDisplay}";
            PersonIds.Text = $"IMDb: {person.ImdbId ?? "—"}   •   TMDB: {person.TmdbId?.ToString() ?? "—"}";
            BiographyText.Text = !string.IsNullOrWhiteSpace(person.BiographyLocalized)
                ? person.BiographyLocalized : person.Biography ?? "No biography has been added.";
            CreditsGrid.ItemsSource = person.MovieCredits
                .OrderBy(x => x.SortOrder)
                .ThenBy(x => x.Movie?.TitleOriginal)
                .Select(x => new CreditRow
                {
                    Id = x.Id,
                    MovieTitle = x.Movie?.TitleLocalized ?? x.Movie?.TitleOriginal ?? "Unknown movie",
                    CreditType = x.CreditType,
                    CharacterName = x.CharacterName,
                    Department = x.Department,
                    Job = x.Job
                }).ToList();

            SetProfileImage(person.ProfilePath);
            var collaborators = await _discovery.GetCollaboratorsAsync(_personId);
            CollaborationText.Text = collaborators.Count == 0
                ? "No shared movie credits yet."
                : string.Join("  •  ", collaborators.Take(8)
                    .Select(x => $"{x.Name} ({x.SharedMovieCount})"));
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Person details", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ManageGallery_Click(object sender, RoutedEventArgs e)
    {
        var title = string.IsNullOrWhiteSpace(PersonName.Text) ? "Person" : PersonName.Text;
        var gallery = new PersonArtworkGalleryWindow(_personId, title) { Owner = this };
        gallery.ShowDialog();
        _ = LoadAsync();
    }

    private async void RefreshBiography_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await new PersonMetadataService().RefreshBiographyAsync(_personId);
            await LoadAsync();
            MovieManager.Localization.LocalizedMessageBox.Show("Persian and English biography fields were refreshed where TMDB provided data.",
                "People metadata", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "People metadata", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void SyncFilmography_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var count = await _discovery.SyncKnownFilmographyAsync(_personId);
            await LoadAsync();
            MovieManager.Localization.LocalizedMessageBox.Show(
                $"{count} new local movie credit(s) were added. Existing credits were preserved.",
                "TMDB filmography", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "TMDB filmography", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CollaborationMap_Click(object sender, RoutedEventArgs e)
    {
        new PersonCollaborationMapWindow(_personId, PersonName.Text) { Owner=this }.ShowDialog();
    }

    private void CareerTimeline_Click(object sender, RoutedEventArgs e)
    {
        var window = new PersonCareerTimelineWindow(_personId) { Owner = this };
        window.ShowDialog();
    }

    private async void AddCredit_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AddCreditWindow(_personId) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Credit is not null)
        {
            try { await _repository.AddCreditAsync(dialog.Credit); await LoadAsync(); }
            catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "People", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
    }

    private async void RemoveCredit_Click(object sender, RoutedEventArgs e)
    {
        if (CreditsGrid.SelectedItem is not CreditRow row)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a credit first.", "People", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MovieManager.Localization.LocalizedMessageBox.Show("Remove this movie credit?", "Confirm", MessageBoxButton.YesNo,
            MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        try { await _repository.DeleteCreditAsync(row.Id); await LoadAsync(); }
        catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "People", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void SetProfileImage(string? path)
    {
        ProfileImage.Source = null;
        ProfileFallback.Visibility = Visibility.Visible;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            ProfileImage.Source = bitmap;
            ProfileFallback.Visibility = Visibility.Collapsed;
        }
        catch { }
    }

    private sealed class CreditRow
    {
        public int Id { get; init; }
        public string MovieTitle { get; init; } = "";
        public string CreditType { get; init; } = "";
        public string? CharacterName { get; init; }
        public string? Department { get; init; }
        public string? Job { get; init; }
    }
}
