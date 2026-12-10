using System.Windows;
using System.Windows.Controls;
using MovieManager.Modules.Movies.Models;
using MovieManager.Modules.Movies.Services;

namespace MovieManager.Modules.Movies.Views;

public partial class CinemaUniverseExplorerWindow : Window
{
    private readonly CinemaIntelligenceService _service = new();
    private IReadOnlyList<CinemaMovieOption> _movies = [];
    private UniverseExplorerSnapshot? _snapshot;
    private bool _loading;

    public CinemaUniverseExplorerWindow()
    {
        InitializeComponent();
        MovieManager.Localization.LocalizationRuntime.Localize(this);
        Loaded += (_, _) => MovieManager.Localization.LocalizationRuntime.Localize(this);
        MovieManager.Localization.LocalizedChoiceLabels.Attach(RelationshipFilterBox);
        MovieManager.Localization.LocalizedChoiceLabels.Attach(SortBox);
        Loaded += async (_, _) => await LoadMoviesAsync();
    }

    private async Task LoadMoviesAsync()
    {
        try
        {
            _loading = true;
            _movies = await _service.GetMoviesAsync();
            RootMovieBox.ItemsSource = _movies;
            RootMovieBox.SelectedIndex = _movies.Count > 0 ? 0 : -1;
            StatusText.Text = $"{_movies.Count} فیلم در کتابخانه موجود است.";
        }
        catch (Exception ex) { ShowError(ex); }
        finally { _loading = false; }
        if (RootMovieBox.SelectedItem is CinemaMovieOption movie) await LoadUniverseAsync(movie.Id);
    }

    private async void Explore_Click(object sender, RoutedEventArgs e)
    {
        if (RootMovieBox.SelectedItem is not CinemaMovieOption movie) return;
        await LoadUniverseAsync(movie.Id);
    }

    private async Task LoadUniverseAsync(int movieId)
    {
        try
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("در حال ساخت مؤلفه متصل جهان سینمایی…");
            _snapshot = await _service.GetUniverseExplorerAsync(movieId);
            ApplyFilters();
            SummaryText.Text = $"{_snapshot.Nodes.Count} فیلم · {_snapshot.Edges.Count} ارتباط · ریشه: {_movies.FirstOrDefault(x => x.Id == movieId)?.Title}";
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("نقشه ارتباطات و ترتیب کالکشن‌ها بارگذاری شد.");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Filter_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilters();
    private void Sort_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilters();

    private void ApplyFilters()
    {
        if (_snapshot is null) return;
        var relationship = MovieManager.Localization.LocalizedChoiceLabels.SelectedCode(RelationshipFilterBox, "All relationships");
        var edges = string.Equals(relationship, "All relationships", StringComparison.Ordinal)
            ? _snapshot.Edges
            : _snapshot.Edges.Where(x => string.Equals(x.RelationshipType, relationship, StringComparison.Ordinal)).ToArray();
        EdgesGrid.ItemsSource = edges.OrderBy(x => x.SourceTitle).ThenBy(x => x.RelationshipType).ThenBy(x => x.TargetTitle).ToArray();

        var sort = MovieManager.Localization.LocalizedChoiceLabels.SelectedCode(SortBox, "Release year");
        IEnumerable<UniverseExplorerNode> nodes = _snapshot.Nodes;
        nodes = sort switch
        {
            "Official collection order" => nodes.OrderBy(x => x.OfficialCollectionOrder ?? int.MaxValue).ThenBy(x => x.ReleaseYear ?? int.MaxValue).ThenBy(x => x.Title),
            "Title" => nodes.OrderBy(x => x.Title),
            _ => nodes.OrderBy(x => x.ReleaseYear ?? int.MaxValue).ThenBy(x => x.Title)
        };
        NodesGrid.ItemsSource = nodes.ToArray();
    }

    private void ShowError(Exception ex) => MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Cinema Universe Explorer", MessageBoxButton.OK, MessageBoxImage.Error);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
