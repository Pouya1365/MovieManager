using System.Windows.Controls;
using System.Windows;
using MovieManager.Modules.Metadata.Models;
using MovieManager.Modules.Metadata.Services;

namespace MovieManager.Modules.Metadata.Views;

public partial class MetadataRepairWindow : Window
{
    private readonly MetadataRepairService _service = new();
    private IReadOnlyList<MetadataRepairProposal> _proposals = [];
    private bool _busy;

    public MetadataRepairWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadPlanAsync();
    }

    private async Task LoadPlanAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Reading saved provider metadata and checking manual overrides...");
            _proposals = await _service.BuildPlanAsync();
            ProposalsGrid.ItemsSource = _proposals;
            SummaryText.Text = $"{_proposals.Count} safe proposal(s) · missing fields only · manually protected fields excluded.";
            StatusText.Text = _proposals.Count == 0
                ? "No safe metadata repairs are available from the data already stored."
                : "Review each proposed value. Uncheck any change you do not want.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not prepare repair plan.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Smart Metadata Repair", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _busy = false; }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _proposals) item.IsSelected = true;
        ProposalsGrid.Items.Refresh();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _proposals) item.IsSelected = false;
        ProposalsGrid.Items.Refresh();
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        ProposalsGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
        ProposalsGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
        var selected = _proposals.Where(x => x.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select at least one proposed repair.", "Smart Metadata Repair",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var preview = string.Join("\n", selected.Take(8)
            .Select(x => $"• {x.MovieTitle} — {x.DisplayName}: {x.ProposedValue}"));
        var suffix = selected.Count > 8 ? $"\n...and {selected.Count - 8} more." : "";
        if (MovieManager.Localization.LocalizedMessageBox.Show(
            $"Apply {selected.Count} selected repair(s)?\n\n{preview}{suffix}\n\nExisting values and manually protected fields will not be overwritten.",
            "Confirm metadata repairs", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            IsEnabled = false;
            var result = await _service.ApplySelectedAsync(selected);
            StatusText.Text = $"Applied {result.Applied}; skipped {result.Skipped}.";
            MovieManager.Localization.LocalizedMessageBox.Show($"Applied: {result.Applied}\nSkipped: {result.Skipped}\n\nEvery applied field was recorded in metadata history.",
                "Repair complete", MessageBoxButton.OK, MessageBoxImage.Information);
            await LoadPlanAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Repair operation failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Smart Metadata Repair", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }
}
