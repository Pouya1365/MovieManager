using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class LibraryManagerView : UserControl, IDisposable
{
    private readonly LibraryManagementService _service = new();
    private FileSystemWatcher? _watcher;
    private IReadOnlyList<LibraryRootRow> _roots = [];
    private bool _isRefreshing;

    public LibraryManagerView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshRootsAsync();
        Unloaded += (_, _) => StopWatcher();
    }

    private async Task RefreshRootsAsync()
    {
        try
        {
            _isRefreshing = true;
            _roots = await _service.GetRootsAsync();
            RootsGrid.ItemsSource = _roots;
            if (RootsGrid.SelectedItem is LibraryRootRow selected)
                RootsGrid.SelectedItem = _roots.FirstOrDefault(x => x.Id == selected.Id);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Library Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _isRefreshing = false; }
    }

    private async void AddRoot_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Add a movie library folder", Multiselect = false };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            await _service.AddRootAsync(dialog.FolderName);
            await RefreshRootsAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Library folder added. Run a scan to inspect its contents.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Add library folder", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RemoveRoot_Click(object sender, RoutedEventArgs e)
    {
        if (RootsGrid.SelectedItem is not LibraryRootRow selected) return;
        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Remove '{selected.DisplayName}' from managed folders? Files and movie records will not be deleted.",
            "Remove library folder", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        StopWatcher();
        await _service.RemoveRootAsync(selected.Id);
        await RefreshRootsAsync();
        StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Folder removed from monitoring. Media files were not changed.");
    }

    private async void ScanRoot_Click(object sender, RoutedEventArgs e)
    {
        if (RootsGrid.SelectedItem is not LibraryRootRow selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a library folder first.", "Library Manager",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            ScanProgress.Visibility = Visibility.Visible;
            ScanProgress.IsIndeterminate = true;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scanning library...");
            var progress = new Progress<string>(message => StatusText.Text = message);
            var result = await _service.ScanRootAsync(selected.Id, HashCheckBox.IsChecked == true, progress);
            ResultsGrid.ItemsSource = result;

            var found = result.Count(x => x.Status is "In library" or "New file" or "Duplicate");
            var newFiles = result.Count(x => x.Status == "New file");
            var missing = result.Count(x => x.Status == "Missing");
            var duplicateGroups = result.Where(x => x.Status == "Duplicate" && x.Sha256 is not null)
                .Select(x => x.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Count();

            FoundCount.Text = found.ToString();
            NewCount.Text = newFiles.ToString();
            MissingCount.Text = missing.ToString();
            DuplicateCount.Text = duplicateGroups.ToString();
            LastScanText.Text = $"Completed {DateTime.Now:g} · {selected.DisplayName}";
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scan completed. Review new, missing and duplicate entries.");
            await RefreshRootsAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Library scan", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scan failed.");
        }
        finally
        {
            ScanProgress.IsIndeterminate = false;
            ScanProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void Watch_Changed(object sender, RoutedEventArgs e)
    {
        if (_isRefreshing) return;
        if (WatchCheckBox.IsChecked == true) StartWatcher();
        else StopWatcher();
    }

    private void Roots_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WatchCheckBox.IsChecked == true) StartWatcher();
    }

    private void StartWatcher()
    {
        StopWatcher();
        if (RootsGrid.SelectedItem is not LibraryRootRow selected || !selected.IsEnabled ||
            !Directory.Exists(selected.Path))
        {
            WatchStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Select an enabled folder");
            return;
        }

        try
        {
            _watcher = new FileSystemWatcher(selected.Path)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                               NotifyFilters.Size | NotifyFilters.LastWrite,
                EnableRaisingEvents = true
            };
            _watcher.Created += Watcher_Changed;
            _watcher.Deleted += Watcher_Changed;
            _watcher.Changed += Watcher_Changed;
            _watcher.Renamed += Watcher_Renamed;
            _watcher.Error += Watcher_Error;
            WatchStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Watching selected folder");
        }
        catch (Exception ex)
        {
            StopWatcher();
            WatchStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Watcher unavailable");
            StatusText.Text = ex.Message;
        }
    }

    private void Watcher_Changed(object sender, FileSystemEventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            WatchStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Change detected · scan recommended");
            StatusText.Text = $"{e.ChangeType}: {e.Name}. Run Scan now to refresh the report.";
        }, DispatcherPriority.Background);

    private void Watcher_Renamed(object sender, RenamedEventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            WatchStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Rename detected · scan recommended");
            StatusText.Text = $"{e.OldName} → {e.Name}. Run Scan now to refresh the report.";
        }, DispatcherPriority.Background);

    private void Watcher_Error(object sender, ErrorEventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            WatchStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Watcher needs restart");
            StatusText.Text = e.GetException().Message;
        }, DispatcherPriority.Background);

    private void StopWatcher()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
        WatchStatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Watcher is off");
    }

    private async void RefreshRoots_Click(object sender, RoutedEventArgs e) =>
        await RefreshRootsAsync();

    public void Dispose() => StopWatcher();
}
