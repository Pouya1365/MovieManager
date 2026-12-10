using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Desktop.Services;

namespace MovieManager.Desktop.Views;

public partial class PersonalArchiveWindow : Window
{
    private readonly PersonalArchiveService _service = new();
    private List<ChoiceItem> _movies = [];
    private List<ChoiceItem> _profiles = [];
    private List<ChoiceItem> _movieFiles = [];
    private List<ChoiceItem> _people = [];

    public PersonalArchiveWindow()
    {
        InitializeComponent();
        MovieManager.Localization.LocalizationRuntime.Localize(this);
        Loaded += (_, _) => MovieManager.Localization.LocalizationRuntime.Localize(this);
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            IsEnabled = false;
            _movies = await _service.GetMoviesAsync();
            var allProfiles = await _service.GetProfilesAsync();
            var activeProfileId = MovieManager.Modules.Profiles.Services.ActiveProfileContext.Current?.Id;
            var canManageProfiles = await new GovernanceService().CanAsync(activeProfileId, "Profiles", "Edit");
            _profiles = canManageProfiles ? allProfiles : allProfiles.Where(x => x.Id == activeProfileId).ToList();
            _movieFiles = await _service.GetMovieFilesAsync(); _people = await _service.GetPeopleAsync();
            JournalMovieBox.ItemsSource = _movies; PlannerMovieBox.ItemsSource = _movies; CrewMovieBox.ItemsSource = _movies;
            ArchiveFileBox.ItemsSource = _movieFiles; PreservationFileBox.ItemsSource = _movieFiles; CrewPersonBox.ItemsSource = _people;
            JournalProfileBox.ItemsSource = _profiles; PlannerProfileBox.ItemsSource = _profiles;
            if (_movies.Count > 0) { JournalMovieBox.SelectedIndex = 0; PlannerMovieBox.SelectedIndex = 0; CrewMovieBox.SelectedIndex = 0; }
            if (_profiles.Count > 0) { JournalProfileBox.SelectedIndex = 0; PlannerProfileBox.SelectedIndex = 0; }
            if (_movieFiles.Count > 0) { ArchiveFileBox.SelectedIndex = 0; PreservationFileBox.SelectedIndex = 0; }
            if (_people.Count > 0) CrewPersonBox.SelectedIndex = 0;
            PlannerDateBox.SelectedDate = DateTime.Today;
            await RefreshAllAsync();
            StatusText.Text = $"Loaded {_movies.Count} movies, {_movieFiles.Count} movie files, {_people.Count} people and {_profiles.Count} profiles.";
        }
        catch (Exception ex) { ShowError(ex); }
        finally { IsEnabled = true; }
    }

    private async Task RefreshAllAsync()
    {
        var storage = await _service.GetStorageUnitsAsync();
        ArchiveStorageBox.ItemsSource = storage.Select(x => new ChoiceItem(x.Id, $"{x.Code} · {x.Name} ({x.ItemCount} items)")).ToList();
        if (ArchiveStorageBox.Items.Count > 0 && ArchiveStorageBox.SelectedIndex < 0) ArchiveStorageBox.SelectedIndex = 0;
        ArchiveGrid.ItemsSource = await _service.GetArchiveLocationsAsync();
        PreservationGrid.ItemsSource = await _service.GetPreservationRecordsAsync();
        if (CrewMovieBox.SelectedValue is int movieId) CrewGrid.ItemsSource = await _service.GetCrewAsync(movieId);
        if (JournalProfileBox.SelectedValue is int profileId) JournalGrid.ItemsSource = await _service.GetJournalAsync(profileId);
        if (PlannerProfileBox.SelectedValue is int plannerProfileId) PlannerGrid.ItemsSource = await _service.GetSchedulesAsync(plannerProfileId);
    }

    private async void AddStorage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var type = (StorageTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "ExternalHdd";
            await _service.AddStorageUnitAsync(StorageCodeBox.Text, StorageNameBox.Text, type, StoragePhysicalBox.Text, StorageSerialBox.Text, StorageNotesBox.Text);
            StorageCodeBox.Clear(); StorageNameBox.Clear(); StoragePhysicalBox.Clear(); StorageSerialBox.Clear(); StorageNotesBox.Clear();
            await RefreshAllAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Storage unit registered.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ArchiveStorage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || ArchiveStorageBox.SelectedValue is not int storageId) return;
        try { ArchiveContainerBox.ItemsSource = await _service.GetContainersAsync(storageId); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddContainer_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ArchiveStorageBox.SelectedValue is not int storageId) throw new InvalidOperationException("Register and select a storage unit first.");
            var type = (ContainerTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Box";
            await _service.AddContainerAsync(storageId, type, ContainerCodeBox.Text, ContainerLabelBox.Text);
            ContainerCodeBox.Clear(); ContainerLabelBox.Clear(); ArchiveContainerBox.ItemsSource = await _service.GetContainersAsync(storageId);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Container added.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AssignArchive_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ArchiveStorageBox.SelectedValue is not int storageId || ArchiveFileBox.SelectedValue is not int fileId) throw new InvalidOperationException("Select a storage unit and a movie file.");
            var inventory = await _service.AssignArchiveLocationAsync(fileId, false, storageId, (ArchiveContainerBox.SelectedValue is int selectedContainerId ? selectedContainerId : (int?)null), ArchiveSlotBox.Text, InventoryNumberBox.Text);
            InventoryNumberBox.Clear(); ArchiveSlotBox.Clear(); await RefreshAllAsync();
            ArchiveLabelText.Text = $"Inventory {inventory} assigned. Physical media was not moved."; StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Archive location saved.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void CopyArchiveLabel_Click(object sender, RoutedEventArgs e)
    {
        if (ArchiveGrid.SelectedItem is not ArchiveLocationRow row) { MovieManager.Localization.LocalizedMessageBox.Show("Select an archive row first."); return; }
        var label = $"MovieManager Inventory: {row.InventoryNumber}\nTitle: {row.Title}\nStorage: {row.StorageCode} - {row.StorageName}\nContainer: {row.Container ?? "—"}\nFolder: {row.FolderPath ?? "—"}\nSlot: {row.SlotLabel ?? "—"}\nPath: {row.MediaPath}";
        Clipboard.SetText(label); ArchiveLabelText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Label text copied to clipboard. Print it or attach it to the physical media.");
    }

    private async void CapturePreservation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PreservationFileBox.SelectedValue is not int fileId) throw new InvalidOperationException("Select a movie file.");
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Calculating SHA-256. Large files may take time…");
            var row = await _service.CapturePreservationSnapshotAsync(fileId);
            PreservationGrid.ItemsSource = await _service.GetPreservationRecordsAsync(); StatusText.Text = $"Preservation baseline captured for {row.FileName}.";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void VerifyPreservation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PreservationGrid.SelectedItem is not PreservationRow row) throw new InvalidOperationException("Select a preservation record first.");
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Verifying file hash…");
            var result = await _service.VerifyPreservationSnapshotAsync(row.Id);
            PreservationGrid.ItemsSource = await _service.GetPreservationRecordsAsync(); StatusText.Text = result;
            MovieManager.Localization.LocalizedMessageBox.Show(result, "Preservation verification", MessageBoxButton.OK, result.StartsWith("Integrity verified", StringComparison.Ordinal) ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void CrewMovie_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && CrewMovieBox.SelectedValue is int movieId)
            try { CrewGrid.ItemsSource = await _service.GetCrewAsync(movieId); } catch (Exception ex) { ShowError(ex); }
    }

    private async void AddCrew_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (CrewMovieBox.SelectedValue is not int movieId || CrewPersonBox.SelectedValue is not int personId) throw new InvalidOperationException("Select a movie and a person.");
            var type = (CrewTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Other";
            await _service.AddCrewCreditAsync(movieId, personId, type, CrewJobBox.Text, CrewDepartmentBox.Text, CrewCharacterBox.Text);
            CrewJobBox.Clear(); CrewDepartmentBox.Clear(); CrewCharacterBox.Clear(); CrewGrid.ItemsSource = await _service.GetCrewAsync(movieId); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Crew credit saved to the existing People / MovieCredits records.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void JournalProfile_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && JournalProfileBox.SelectedValue is int profileId)
            try { JournalGrid.ItemsSource = await _service.GetJournalAsync(profileId); } catch (Exception ex) { ShowError(ex); }
    }

    private async void SaveJournal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (JournalProfileBox.SelectedValue is not int profileId || JournalMovieBox.SelectedValue is not int movieId) throw new InvalidOperationException("Select a profile and movie.");
            double? rating = double.TryParse(JournalRatingBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : null;
            await _service.SaveJournalAsync(profileId, movieId, JournalHeadlineBox.Text, JournalReviewBox.Text, rating, DateTime.UtcNow, JournalTagsBox.Text, JournalSpoilerBox.IsChecked == true);
            JournalHeadlineBox.Clear(); JournalRatingBox.Clear(); JournalReviewBox.Clear(); JournalTagsBox.Clear(); JournalSpoilerBox.IsChecked = false;
            JournalGrid.ItemsSource = await _service.GetJournalAsync(profileId); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Personal journal entry saved for the selected profile.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void SuggestPlanner_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!int.TryParse(PlannerDurationBox.Text, out var available) || available < 1)
                throw new InvalidOperationException("Enter available time in minutes first.");
            var suggestions = await _service.GetSmartPlannerSuggestionsAsync(available);
            PlannerMovieBox.ItemsSource = suggestions;
            if (suggestions.Count > 0) PlannerMovieBox.SelectedIndex = 0;
            StatusText.Text = suggestions.Count == 0
                ? "No unwatched catalog movies fit the selected time."
                : $"Found {suggestions.Count} suggestions that fit within {available} minutes, ranked by your rating / external ratings and runtime.";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddPlanner_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PlannerProfileBox.SelectedValue is not int profileId) throw new InvalidOperationException("Select a profile.");
            var date = PlannerDateBox.SelectedDate ?? DateTime.Today;
            if (!TimeSpan.TryParseExact(PlannerTimeBox.Text, "hh\\:mm", CultureInfo.InvariantCulture, out var time)) throw new InvalidOperationException("Time must use HH:mm format.");
            if (!int.TryParse(PlannerDurationBox.Text, out var duration)) throw new InvalidOperationException("Enter a valid duration in minutes.");
            var title = string.IsNullOrWhiteSpace(PlannerTitleBox.Text) && PlannerMovieBox.SelectedItem is ChoiceItem movieChoice ? movieChoice.Label : PlannerTitleBox.Text;
            int? movieId = PlannerMovieBox.SelectedValue is int selectedMovieId ? selectedMovieId : null;
            var start = date.Date.Add(time);
            await _service.AddScheduleAsync(profileId, movieId, title, start, duration, PlannerNotesBox.Text);
            PlannerGrid.ItemsSource = await _service.GetSchedulesAsync(profileId); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Viewing session added to the existing Watch Scheduler.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "JSON catalog export (*.json)|*.json", FileName = "MovieManager-Catalog-Export.json", Title = "Export your MovieManager catalog" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await _service.ExportCatalogJsonAsync(dialog.FileName);
            BackupPathBox.Text = dialog.FileName; StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Catalog JSON exported.");
            MovieManager.Localization.LocalizedMessageBox.Show("Catalog data exported. For a complete restore including images and application settings, also create a portable ZIP backup.", "Export complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        try { StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Creating consistent database + assets backup…"); var path = await _service.CreateFullBackupAsync(); BackupPathBox.Text = path; StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Portable backup created."); MovieManager.Localization.LocalizedMessageBox.Show(path, "Backup created", MessageBoxButton.OK, MessageBoxImage.Information); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void VerifyBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = SelectBackup(); if (path is null) return;
            await _service.VerifyBackupAsync(path); BackupPathBox.Text = path; StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Backup verified: SQLite integrity check passed.");
            MovieManager.Localization.LocalizedMessageBox.Show("Backup is readable and its SQLite database passed integrity verification.", "Backup verified", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = SelectBackup(); if (path is null) return;
            if (MovieManager.Localization.LocalizedMessageBox.Show("Restore replaces the current database and managed assets. A safety backup will be created first. Continue?", "Confirm restore", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await _service.RestoreBackupAsync(path); BackupPathBox.Text = path; StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Restore completed. Restart MovieManager to reload all data.");
            MovieManager.Localization.LocalizedMessageBox.Show("Restore completed. Close and reopen MovieManager before continuing.", "Restore complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private static string? SelectBackup()
    {
        var dialog = new OpenFileDialog { Filter = "MovieManager backup (*.zip)|*.zip", Title = "Select a MovieManager portable backup" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) { await RefreshAllAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Workspace refreshed."); }
    private void ShowError(Exception ex) { StatusText.Text = ex.Message; MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "MovieManager", MessageBoxButton.OK, MessageBoxImage.Warning); }
}
