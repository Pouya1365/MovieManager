using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;

namespace MovieManager.Modules.Media.Views;

public partial class SceneImageSearchWindow : Window
{
    private readonly SceneImageSearchService _service = new();
    private CancellationTokenSource? _searchCts;

    public SceneImageSearchWindow(string? videoPath = null)
    {
        InitializeComponent();
        if (!string.IsNullOrWhiteSpace(videoPath)) VideoPathBox.Text = videoPath;
        Closed += (_, _) => { _searchCts?.Cancel(); _searchCts?.Dispose(); };
    }

    private void BrowseVideo_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Video files|*.mkv;*.mp4;*.avi;*.mov;*.wmv;*.webm|All files|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) VideoPathBox.Text = dialog.FileName;
    }

    private void BrowseImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.webp;*.bmp|All files|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) ReferencePathBox.Text = dialog.FileName;
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(IntervalBox.Text, out var interval) || interval is < 3 or > 600)
        {
            StatusText.Text = "Sample interval must be between 3 and 600 seconds.";
            return;
        }
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        SearchButton.IsEnabled = false;
        ResultsList.ItemsSource = null;
        StatusText.Text = "Extracting frames and comparing visual fingerprints…";
        try
        {
            var results = await _service.SearchAsync(VideoPathBox.Text.Trim(), ReferencePathBox.Text.Trim(),
                FfmpegPathBox.Text.Trim(), interval, 50, _searchCts.Token);
            ResultsList.ItemsSource = results;
            StatusText.Text = results.Count == 0 ? "No frames were extracted." : $"Found {results.Count} candidate scenes. Similarity is a visual fingerprint estimate.";
        }
        catch (OperationCanceledException) { StatusText.Text = "Search cancelled."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { SearchButton.IsEnabled = true; }
    }
}
