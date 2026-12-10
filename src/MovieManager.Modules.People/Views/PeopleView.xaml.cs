using System.Windows;
using System.Windows.Controls;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Repositories;
using MovieManager.Modules.People.ViewModels;

using MovieManager.Modules.Settings.Services;
namespace MovieManager.Modules.People.Views;

public partial class PeopleView : UserControl
{
    private readonly PeopleRepository _repository = new();
    private bool _loading;
    private MovieManager.Modules.Settings.Models.AppSettings _appearance = new();

    public PeopleView()
    {
        InitializeComponent();
        Gallery3D.Bind(PeopleCards, item => (item as PersonRow)?.ProfilePath, item => (item as PersonRow)?.DisplayName ?? "");
        Loaded += async (_, _) =>
        {
            await ApplyDesignPresentationAsync();
            await ReloadAsync();
        };
    }

    private async Task ApplyDesignPresentationAsync()
    {
        try
        {
            _appearance = await new SettingsService().LoadAsync();
            var table = _appearance.PeopleLayout == "Table";
            Gallery3D.Visibility = _appearance.PeopleLayout == "PortraitCoverFlow" ? Visibility.Visible : Visibility.Collapsed;
            PeopleGrid.Visibility = table ? Visibility.Visible : Visibility.Collapsed;
            PeopleCards.Visibility = table ? Visibility.Collapsed : Visibility.Visible;
            if (MovieManager.Themes.AdvancedAppearance.Get("Tables") == 0)
            {
                PeopleGrid.RowHeight = 46 * LibraryLayouts.Size(_appearance.PosterSize);
                PeopleGrid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
            }
            else PeopleGrid.RowHeight = double.NaN;
            LibraryLayouts.Apply(PeopleCards, LibraryLayouts.Get(true, _appearance.PeopleLayout), _appearance, true);
        }
        catch
        {
            // Retain the default People table appearance.
        }
    }

    private async Task ReloadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            MissingImdbOnlyBox.Content = MovieManager.Localization.LocalizationService.Current.TranslateText("Only people without IMDb ID");
            var people = await _repository.SearchAsync(SearchBox.Text);
            var role = (RoleFilterBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All roles";
            var rows = people.Where(person => role switch
            {
                "All roles" => true,
                "Crew" => person.MovieCredits.Any(x => x.CreditType != "Cast"),
                _ => person.MovieCredits.Any(x => x.CreditType.Equals(role, StringComparison.OrdinalIgnoreCase))
            }).Select(PersonRow.From).OrderBy(x => x.DisplayName).ToList();
            var missingCount = rows.Count(x => x.MissingImdbId);
            MissingImdbCountText.Text = $"{MovieManager.Localization.LocalizationService.Current.TranslateText("Missing IMDb IDs")}: {missingCount}";
            if (MissingImdbOnlyBox.IsChecked == true)
                rows = rows.Where(x => x.MissingImdbId).ToList();
            PeopleGrid.ItemsSource = rows;
            PeopleCards.ItemsSource = rows;
            LibraryLayouts.Apply(PeopleCards, LibraryLayouts.Get(true, _appearance.PeopleLayout), _appearance, true);
            EmptyStateControl.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Gallery3D.Refresh();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "People", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _loading = false; }
    }

    private async void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) await ReloadAsync();
    }

    private async void RoleFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) await ReloadAsync();
    }

    private async void MissingImdbFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) await ReloadAsync();
    }

    private async void Duplicates_Click(object sender, RoutedEventArgs e)
    {
        var window = new DuplicatePeopleWindow { Owner = Window.GetWindow(this) };
        window.ShowDialog();
        await ReloadAsync();
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PersonEditorWindow { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.Person is not null)
        {
            try { await _repository.SaveAsync(dialog.Person); await ReloadAsync(); }
            catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "People", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if ((PeopleCards.Visibility == Visibility.Visible ? PeopleCards.SelectedItem : PeopleGrid.SelectedItem) is not PersonRow row)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a person first.", "People", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var person = await _repository.GetAsync(row.Id);
        if (person is null) { await ReloadAsync(); return; }
        var dialog = new PersonEditorWindow(person) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.Person is not null)
        {
            try { await _repository.SaveAsync(dialog.Person); await ReloadAsync(); }
            catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "People", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if ((PeopleCards.Visibility == Visibility.Visible ? PeopleCards.SelectedItem : PeopleGrid.SelectedItem) is not PersonRow row)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a person first.", "People", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Delete '{row.DisplayName}'? Their movie credits will also be removed.",
            "Confirm delete", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        try { await _repository.DeleteAsync(row.Id); await ReloadAsync(); }
        catch (Exception ex) { MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "People", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void PeopleGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((PeopleCards.Visibility == Visibility.Visible ? PeopleCards.SelectedItem : PeopleGrid.SelectedItem) is not PersonRow row) return;
        var window = new PersonDetailsWindow(row.Id) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
        _ = ReloadAsync();
    }
}
