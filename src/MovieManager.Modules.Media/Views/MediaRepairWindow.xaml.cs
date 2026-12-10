using System.IO;
using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class MediaRepairWindow : Window
{
    private readonly MediaRepairService _service = new();
    private IReadOnlyList<MediaRepairRow> _rows = [];
    private bool _busy;

    public MediaRepairWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Checking movie files, artwork and subtitle paths...");
            _rows = await _service.FindMissingAsync();
            MissingGrid.ItemsSource = _rows;
            SummaryText.Text = $"{_rows.Count} missing item(s) found.";
            StatusText.Text = _rows.Count == 0
                ? "No missing media or artwork paths were found."
                : "Choose an existing replacement file. Nothing is changed until Relink selected is confirmed.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Scan failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Repair", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _busy = false; }
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private void ChooseReplacement_Click(object sender, RoutedEventArgs e)
    {
        if (MissingGrid.SelectedItem is not MediaRepairRow row)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a missing item first.", "Media Repair",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var video = row.Kind == "Movie file";
        var dialog = new OpenFileDialog
        {
            Title = "Choose replacement file",
            Filter = video
                ? "Video files|*.mkv;*.mp4;*.avi;*.mov;*.wmv;*.m4v;*.ts;*.webm|All files|*.*"
                : "Image files|*.jpg;*.jpeg;*.png;*.webp;*.bmp|All files|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        row.SuggestedPath = dialog.FileName;
        MissingGrid.Items.Refresh();
        StatusText.Text = $"Replacement selected for {row.Owner}.";
    }

    private async void Relink_Click(object sender, RoutedEventArgs e)
    {
        if (MissingGrid.SelectedItem is not MediaRepairRow row ||
            string.IsNullOrWhiteSpace(row.SuggestedPath))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a missing item and choose its replacement file first.",
                "Media Repair", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MovieManager.Localization.LocalizedMessageBox.Show(
            $"Relink '{row.Owner}' to this file?\n\n{row.SuggestedPath}\n\nThe file will not be copied, moved or deleted.",
            "Confirm relink", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            IsEnabled = false;
            await _service.RelinkAsync(row, row.SuggestedPath);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Path updated successfully.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Media Repair", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }
}
