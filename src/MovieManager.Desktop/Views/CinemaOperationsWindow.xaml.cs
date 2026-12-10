using System.Windows;
using Microsoft.Win32;
using MovieManager.Desktop.Services;
using MovieManager.Modules.Profiles.Services;

namespace MovieManager.Desktop.Views;

public partial class CinemaOperationsWindow : Window
{
    private readonly CinemaOperationsService _service = new();
    private string? _importPath;
    private int ProfileId => ActiveProfileContext.Current?.Id ?? 0;

    public CinemaOperationsWindow()
    {
        InitializeComponent();
        MovieManager.Localization.LocalizationRuntime.Localize(this);
        Loaded += (_, _) => MovieManager.Localization.LocalizationRuntime.Localize(this);
        MovieManager.Localization.LocalizedChoiceLabels.Attach(CatalogRelationshipTypeBox);
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            if (ProfileId <= 0) throw new InvalidOperationException("Select an active profile first.");
            AcquisitionMovieBox.ItemsSource = await _service.GetMovieChoicesAsync();
            await LoadCatalogChoicesAsync();
            var collections = await _service.GetCollectionChoicesAsync(ProfileId);
            CollectionABox.ItemsSource = collections;
            CollectionBBox.ItemsSource = collections;
            if (collections.Count > 1) { CollectionABox.SelectedIndex = 0; CollectionBBox.SelectedIndex = 1; }
            LendingFileBox.ItemsSource = await _service.GetMovieFilesAsync();
            await RefreshAllAsync();
            UpcomingGrid.ItemsSource = await new UpcomingMovieTrackerService().GetUpcomingAsync();
            ArchiveMapGrid.ItemsSource = await _service.GetArchiveMapAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task RefreshAllAsync()
    {
        AcquisitionGrid.ItemsSource = await _service.GetAcquisitionQueueAsync(ProfileId);
        LendingGrid.ItemsSource = await _service.GetLendingAsync(ProfileId);
        await _service.RefreshDrivePresenceAsync();
        DriveGrid.ItemsSource = await _service.GetDriveInventoryAsync();
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Data refreshed.");
    }

    private async void CatalogType_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        try { await LoadCatalogChoicesAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task LoadCatalogChoicesAsync()
    {
        var sourceType = (SourceCatalogTypeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Movie";
        var targetType = (TargetCatalogTypeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Movie";
        SourceCatalogItemBox.ItemsSource = await _service.GetCatalogChoicesAsync(sourceType);
        TargetCatalogItemBox.ItemsSource = await _service.GetCatalogChoicesAsync(targetType);
        SourceCatalogItemBox.SelectedIndex = -1;
        TargetCatalogItemBox.SelectedIndex = -1;
    }

    private async void AddCatalogRelationship_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (SourceCatalogItemBox.SelectedValue is not int sourceId || TargetCatalogItemBox.SelectedValue is not int targetId)
                throw new InvalidOperationException("Select both source and target catalogue items.");
            var sourceType = (SourceCatalogTypeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Movie";
            var targetType = (TargetCatalogTypeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Movie";
            var relationshipType = MovieManager.Localization.LocalizedChoiceLabels.SelectedCode(CatalogRelationshipTypeBox, "Related");
            await _service.AddCatalogRelationshipAsync(sourceType, sourceId, targetType, targetId,
                relationshipType, CatalogRelationshipNotesBox.Text);
            CatalogRelationshipNotesBox.Clear();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Cross-catalogue relationship saved.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void CompareCollections_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (CollectionABox.SelectedValue is not int first || CollectionBBox.SelectedValue is not int second)
                throw new InvalidOperationException("Select two collections.");
            CollectionComparisonGrid.ItemsSource = await _service.CompareCollectionsAsync(ProfileId, first, second);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Collection comparison completed.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void GenerateCollectionPoster_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (CollectionABox.SelectedValue is not int collectionId)
                throw new InvalidOperationException("Select the first collection.");
            var dialog = new SaveFileDialog { Filter = "PNG poster|*.png", FileName = "MovieManager-Collection-Poster.png" };
            if (dialog.ShowDialog() != true) return;
            await new CollectionPosterGeneratorService().GenerateAsync(ProfileId, collectionId, dialog.FileName);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Collection poster generated.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddAcquisition_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AcquisitionMovieBox.SelectedValue is not int movieId)
                throw new InvalidOperationException("Select a movie.");
            var priority = (PriorityBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Normal";
            decimal? price = decimal.TryParse(TargetPriceBox.Text, out var value) ? value : null;
            if (!string.IsNullOrWhiteSpace(TargetPriceBox.Text) && price is null)
                throw new InvalidOperationException("Target price is not a valid number.");
            await _service.AddAcquisitionRequestAsync(ProfileId, movieId, priority, EditionBox.Text,
                price, CurrencyBox.Text, AcquisitionNotesBox.Text);
            TargetPriceBox.Clear(); EditionBox.Clear(); AcquisitionNotesBox.Clear();
            await RefreshAllAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Acquisition request added.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task SetAcquisitionStatusAsync(string status)
    {
        if (AcquisitionGrid.SelectedItem is not AcquisitionQueueRow row)
            throw new InvalidOperationException("Select an acquisition request.");
        await _service.UpdateAcquisitionStatusAsync(row.Id, ProfileId, status);
        await RefreshAllAsync();
    }

    private async void ResearchAcquisition_Click(object sender, RoutedEventArgs e) { try { await SetAcquisitionStatusAsync("Researching"); } catch (Exception ex) { ShowError(ex); } }
    private async void OrderAcquisition_Click(object sender, RoutedEventArgs e) { try { await SetAcquisitionStatusAsync("Ordered"); } catch (Exception ex) { ShowError(ex); } }
    private async void AcquireAcquisition_Click(object sender, RoutedEventArgs e) { try { await SetAcquisitionStatusAsync("Acquired"); } catch (Exception ex) { ShowError(ex); } }
    private async void CancelAcquisition_Click(object sender, RoutedEventArgs e) { try { await SetAcquisitionStatusAsync("Cancelled"); } catch (Exception ex) { ShowError(ex); } }

    private async void RegisterDrive_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var type = (DriveTypeBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "ExternalHdd";
            await _service.RegisterStorageUnitAsync(DriveCodeBox.Text, DriveNameBox.Text, type, DrivePathBox.Text);
            DriveCodeBox.Clear(); DriveNameBox.Clear(); DrivePathBox.Clear();
            await RefreshAllAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Drive registered.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void BrowseDrive_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select drive root", Multiselect = false };
        if (dialog.ShowDialog() == true) DrivePathBox.Text = dialog.FolderName;
    }

    private async void RefreshDrives_Click(object sender, RoutedEventArgs e)
    {
        try { await _service.RefreshDrivePresenceAsync(); DriveGrid.ItemsSource = await _service.GetDriveInventoryAsync(); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Drive presence refreshed."); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ChangeDriveRoot_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (DriveGrid.SelectedItem is not DriveInventoryRow row) throw new InvalidOperationException("Select a drive.");
            var dialog = new OpenFolderDialog { Title = "Select the current root path", Multiselect = false };
            if (dialog.ShowDialog() != true) return;
            await _service.UpdateStorageRootAsync(row.Id, dialog.FolderName);
            await RefreshDrives_ClickAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task RefreshDrives_ClickAsync()
    {
        await _service.RefreshDrivePresenceAsync();
        DriveGrid.ItemsSource = await _service.GetDriveInventoryAsync();
    }

    private async void ExportHtml_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "HTML catalog|*.html", FileName = "MovieManager-Offline-Catalog.html" };
        if (dialog.ShowDialog() != true) return;
        try { await _service.ExportOfflineCatalogAsync(dialog.FileName); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Offline HTML catalog exported."); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "CSV inventory|*.csv", FileName = "MovieManager-Drive-Inventory.csv" };
        if (dialog.ShowDialog() != true) return;
        try { await _service.ExportDriveInventoryCsvAsync(dialog.FileName); StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Drive inventory exported."); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void AddLending_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (LendingFileBox.SelectedValue is not int fileId) throw new InvalidOperationException("Select a movie file.");
            await _service.AddMovieLendingAsync(ProfileId, fileId, BorrowerBox.Text,
                DueDatePicker.SelectedDate?.ToUniversalTime(), BorrowerContactBox.Text, null);
            BorrowerBox.Clear(); BorrowerContactBox.Clear(); DueDatePicker.SelectedDate = null;
            LendingGrid.ItemsSource = await _service.GetLendingAsync(ProfileId);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Loan recorded.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ReturnLending_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (LendingGrid.SelectedItem is not LendingRow row) throw new InvalidOperationException("Select a lending record.");
            await _service.ReturnLendingAsync(row.Id, ProfileId);
            LendingGrid.ItemsSource = await _service.GetLendingAsync(ProfileId);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Media marked as returned.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RefreshArchiveMap_Click(object sender, RoutedEventArgs e)
    {
        try { ArchiveMapGrid.ItemsSource = await _service.GetArchiveMapAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ExportArchiveInventory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "CSV inventory|*.csv", FileName = "MovieManager-Archive-Inventory.csv" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await _service.ExportArchiveInventoryCsvAsync(dialog.FileName);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Archive inventory report exported.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void RefreshUpcoming_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Refreshing upcoming releases from TMDB…");
            var count = await new UpcomingMovieTrackerService().RefreshFromTmdbAsync(UpcomingRegionBox.Text);
            UpcomingGrid.ItemsSource = await new UpcomingMovieTrackerService().GetUpcomingAsync();
            StatusText.Text = $"{count} upcoming movie records synchronized from TMDB.";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ReloadUpcoming_Click(object sender, RoutedEventArgs e)
    {
        try { UpcomingGrid.ItemsSource = await new UpcomingMovieTrackerService().GetUpcomingAsync(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void ChooseImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "CSV files|*.csv|All files|*.*", CheckFileExists = true };
        if (dialog.ShowDialog() == true) { _importPath = dialog.FileName; ImportPathBox.Text = _importPath; ImportResultText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText(""); }
    }

    private async void ExportDiary_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "CSV diary|*.csv", FileName = "MovieManager-Cinema-Diary.csv" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await _service.ExportCinemaDiaryCsvAsync(ProfileId, dialog.FileName);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Personal cinema diary exported.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void PreviewImport_Click(object sender, RoutedEventArgs e) => await RunImportAsync(false);
    private async void CommitImport_Click(object sender, RoutedEventArgs e) => await RunImportAsync(true);

    private async Task RunImportAsync(bool commit)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_importPath)) throw new InvalidOperationException("Choose a CSV file first.");
            var provider = (ImportProviderBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Letterboxd";
            var result = await _service.ImportWatchHistoryCsvAsync(_importPath, ProfileId, provider, commit);
            ImportResultText.Text = $"{(commit ? "Import completed" : "Preview ready")}: {result.RecordsRead} rows, {result.RecordsMatched} matched, {result.RecordsImported} imported, {result.RecordsSkipped} skipped."
                + (result.Messages.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, result.Messages));
            StatusText.Text = commit ? $"{provider} import completed." : $"{provider} import preview completed; no watch history was changed.";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private static void ShowError(Exception ex) =>
        MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Cinema Operations Center", MessageBoxButton.OK, MessageBoxImage.Warning);
}
