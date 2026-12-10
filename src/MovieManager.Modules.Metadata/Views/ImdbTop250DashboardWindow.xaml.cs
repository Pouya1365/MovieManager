using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using MovieManager.Core.Entities;
using MovieManager.Infrastructure.Data;

namespace MovieManager.Modules.Metadata.Views;

public partial class ImdbTop250DashboardWindow : Window
{
    private readonly ObservableCollection<TitleChangeRow> _rows = [];
    private List<ImdbTop250RankSnapshot> _allSnapshots = [];
    private List<TitleChangeRow> _visibleChanges = [];
    private List<ExitedTitleRow> _visibleExited = [];
    private List<ReturnedTitleRow> _visibleReturned = [];

    public ImdbTop250DashboardWindow()
    {
        InitializeComponent();
        ChangesGrid.ItemsSource = _rows;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            await using var db = DatabaseBootstrapper.CreateContext();
            _allSnapshots = await db.ImdbTop250RankSnapshots.AsNoTracking()
                .OrderBy(x => x.CapturedUtc).ThenBy(x => x.Rank).ToListAsync();
            if (_allSnapshots.Count == 0)
            {
                CaptureLabel.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("No rank history has been recorded yet.");
                CapturesValue.Text = EntriesValue.Text = ExitedValue.Text = NewValue.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("0");
                ClimbValue.Text = DropValue.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("—");
                return;
            }

            var captureDates = GetCaptures(_allSnapshots);
            FromDatePicker.SelectedDate = captureDates.First().Key.ToLocalTime().Date;
            ToDatePicker.SelectedDate = captureDates.Last().Key.ToLocalTime().Date;
            ApplySelectedRange();
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load IMDb Top 250 analytics.\n\n") + ex.Message,
                "IMDb Top 250 Analytics", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static List<IGrouping<DateTime, ImdbTop250RankSnapshot>> GetCaptures(IEnumerable<ImdbTop250RankSnapshot> snapshots) =>
        snapshots.GroupBy(x => x.CapturedUtc).OrderBy(x => x.Key).ToList();

    private void ApplyRange_Click(object sender, RoutedEventArgs e) => ApplySelectedRange();

    private void ClearRange_Click(object sender, RoutedEventArgs e)
    {
        if (_allSnapshots.Count == 0) return;
        var dates = GetCaptures(_allSnapshots);
        FromDatePicker.SelectedDate = dates.First().Key.ToLocalTime().Date;
        ToDatePicker.SelectedDate = dates.Last().Key.ToLocalTime().Date;
        ApplySelectedRange();
    }

    private void ApplySelectedRange()
    {
        if (_allSnapshots.Count == 0) return;
        var from = FromDatePicker.SelectedDate?.Date;
        var to = ToDatePicker.SelectedDate?.Date;
        if (from.HasValue && to.HasValue && from > to)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("The start date must be earlier than or equal to the end date.",
                "Invalid date range", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var filtered = _allSnapshots.Where(x =>
        {
            var localDate = x.CapturedUtc.ToLocalTime().Date;
            return (!from.HasValue || localDate >= from.Value) && (!to.HasValue || localDate <= to.Value);
        }).ToList();
        var captures = GetCaptures(filtered);
        _rows.Clear();
        if (captures.Count == 0)
        {
            CaptureLabel.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("No captures exist in the selected date range.");
            CapturesValue.Text = EntriesValue.Text = ExitedValue.Text = NewValue.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("0");
            ClimbValue.Text = DropValue.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("—");
            ExitedGrid.ItemsSource = ReturnedGrid.ItemsSource = Array.Empty<object>();
            _visibleChanges.Clear(); _visibleExited.Clear(); _visibleReturned.Clear();
            RatingChart.Children.Clear();
            return;
        }

        var first = captures.First();
        var latest = captures.Last();
        var previous = captures.Count > 1 ? captures[^2] : null;
        var firstIds = first.Select(x => x.ImdbId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var latestById = latest.ToDictionary(x => x.ImdbId, StringComparer.OrdinalIgnoreCase);
        var previousById = previous?.ToDictionary(x => x.ImdbId, StringComparer.OrdinalIgnoreCase)
                           ?? new Dictionary<string, ImdbTop250RankSnapshot>(StringComparer.OrdinalIgnoreCase);

        _visibleExited = previousById.Values.Where(x => !latestById.ContainsKey(x.ImdbId))
            .OrderBy(x => x.Rank)
            .Select(x => new ExitedTitleRow(x.ImdbId, x.Title, x.Rank, x.CapturedUtc.ToLocalTime())).ToList();

        var allBeforeLatest = _allSnapshots.Where(x => x.CapturedUtc < latest.Key)
            .Select(x => x.ImdbId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _visibleReturned = latestById.Values
            .Where(x => previous is not null && !previousById.ContainsKey(x.ImdbId) && allBeforeLatest.Contains(x.ImdbId))
            .OrderBy(x => x.Rank)
            .Select(x => new ReturnedTitleRow(x.ImdbId, x.Title, x.Rank,
                _allSnapshots.Where(s => string.Equals(s.ImdbId, x.ImdbId, StringComparison.OrdinalIgnoreCase) && s.CapturedUtc < latest.Key)
                    .Max(s => s.CapturedUtc).ToLocalTime())).ToList();

        _visibleChanges = latestById.Values.Select(current =>
        {
            previousById.TryGetValue(current.ImdbId, out var old);
            var movement = old is null ? (int?)null : old.Rank - current.Rank;
            var historyCount = _allSnapshots.Count(x => string.Equals(x.ImdbId, current.ImdbId, StringComparison.OrdinalIgnoreCase)
                                                        && x.CapturedUtc >= first.Key && x.CapturedUtc <= latest.Key);
            var ratingChange = old?.Rating is double oldRating && current.Rating is double currentRating
                ? currentRating - oldRating : (double?)null;
            var wasEverSeen = _allSnapshots.Any(x => string.Equals(x.ImdbId, current.ImdbId, StringComparison.OrdinalIgnoreCase)
                                                     && x.CapturedUtc < first.Key);
            return new TitleChangeRow(current.ImdbId, current.Title, old?.Rank, current.Rank, movement,
                ratingChange, historyCount, !firstIds.Contains(current.ImdbId) && !wasEverSeen,
                previous is not null && old is null && wasEverSeen);
        }).OrderByDescending(x => x.Movement ?? int.MinValue).ToList();

        var biggestClimb = _visibleChanges.Where(x => x.Movement > 0).OrderByDescending(x => x.Movement).FirstOrDefault();
        var biggestDrop = _visibleChanges.Where(x => x.Movement < 0).OrderBy(x => x.Movement).FirstOrDefault();
        CapturesValue.Text = captures.Count.ToString("N0");
        EntriesValue.Text = latest.Count().ToString("N0");
        ExitedValue.Text = _visibleExited.Count.ToString("N0");
        NewValue.Text = _visibleChanges.Count(x => x.IsNewInRange).ToString("N0");
        ClimbValue.Text = biggestClimb is null ? "—" : $"↑ {biggestClimb.Movement} · {biggestClimb.Title}";
        DropValue.Text = biggestDrop is null ? "—" : $"↓ {Math.Abs(biggestDrop.Movement!.Value)} · {biggestDrop.Title}";
        CaptureLabel.Text = $"Comparing {first.Key.ToLocalTime():g} → {latest.Key.ToLocalTime():g} · {captures.Count} captures";
        foreach (var row in _visibleChanges) _rows.Add(row);
        ExitedGrid.ItemsSource = _visibleExited;
        ReturnedGrid.ItemsSource = _visibleReturned;
        ChangesGrid.SelectedIndex = _rows.Count > 0 ? 0 : -1;
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_visibleChanges.Count == 0 && _visibleExited.Count == 0 && _visibleReturned.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("There is no data to export for the selected range.", "Export CSV", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export IMDb Top 250 history",
            Filter = "CSV file (*.csv)|*.csv",
            FileName = $"IMDb-Top250-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            AddExtension = true,
            DefaultExt = ".csv"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("Section,IMDb ID,Title,Previous Rank,Current Rank,Movement,Rating Change,Captures,Date");
            foreach (var x in _visibleChanges)
                sb.AppendLine(Csv("Comparison", x.ImdbId, x.Title, x.PreviousRank?.ToString(CultureInfo.InvariantCulture),
                    x.LatestRank.ToString(CultureInfo.InvariantCulture), x.Movement?.ToString(CultureInfo.InvariantCulture),
                    x.RatingChange?.ToString("0.00", CultureInfo.InvariantCulture), x.CaptureCount.ToString(CultureInfo.InvariantCulture), ""));
            foreach (var x in _visibleExited)
                sb.AppendLine(Csv("Exited", x.ImdbId, x.Title, x.Rank.ToString(CultureInfo.InvariantCulture), "", "", "", "", x.LastSeen.ToString("O", CultureInfo.InvariantCulture)));
            foreach (var x in _visibleReturned)
                sb.AppendLine(Csv("Returned", x.ImdbId, x.Title, "", x.Rank.ToString(CultureInfo.InvariantCulture), "", "", "", x.LastSeen.ToString("O", CultureInfo.InvariantCulture)));
            File.WriteAllText(dialog.FileName, "\uFEFF" + sb, new UTF8Encoding(true));
            MovieManager.Localization.LocalizedMessageBox.Show("CSV export completed.", "Export CSV", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(MovieManager.Localization.LocalizationService.Current.TranslateText("Could not export CSV.\n\n") + ex.Message, "Export CSV", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string Csv(params string?[] values) => string.Join(",", values.Select(value =>
    {
        var safe = value ?? "";
        return "\"" + safe.Replace("\"", "\"\"") + "\"";
    }));

    private void ChangesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ChangesGrid.SelectedItem is TitleChangeRow row) DrawRatingHistory(row.ImdbId);
    }

    private void RatingChart_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ChangesGrid.SelectedItem is TitleChangeRow row) DrawRatingHistory(row.ImdbId);
    }

    private void DrawRatingHistory(string imdbId)
    {
        RatingChart.Children.Clear();
        var selected = _allSnapshots.Where(x => string.Equals(x.ImdbId, imdbId, StringComparison.OrdinalIgnoreCase)
            && x.Rating.HasValue).OrderBy(x => x.CapturedUtc).ToArray();
        if (selected.Length == 0 || RatingChart.ActualWidth < 80 || RatingChart.ActualHeight < 40)
        {
            RatingChart.Children.Add(new TextBlock { Text = MovieManager.Localization.LocalizationService.Current.TranslateText("No rating history available yet. Refresh the chart on different dates to build a trend."), Foreground = Brushes.Gray, Margin = new Thickness(8) });
            return;
        }
        const double left = 34, right = 16, top = 12, bottom = 24;
        var width = RatingChart.ActualWidth - left - right;
        var height = RatingChart.ActualHeight - top - bottom;
        var min = Math.Max(0, selected.Min(x => x.Rating!.Value) - .2);
        var max = Math.Min(10, selected.Max(x => x.Rating!.Value) + .2);
        if (max - min < .1) { min = Math.Max(0, min - .5); max = Math.Min(10, max + .5); }
        var line = new Polyline { Stroke = new SolidColorBrush(Color.FromRgb(65, 145, 220)), StrokeThickness = 2.5 };
        for (var i = 0; i < selected.Length; i++)
        {
            var x = left + (selected.Length == 1 ? width / 2 : i * width / (selected.Length - 1));
            var y = top + (max - selected[i].Rating!.Value) / (max - min) * height;
            line.Points.Add(new Point(x, y));
            var dot = new Ellipse { Width = 7, Height = 7, Fill = line.Stroke };
            Canvas.SetLeft(dot, x - 3.5); Canvas.SetTop(dot, y - 3.5); RatingChart.Children.Add(dot);
        }
        RatingChart.Children.Add(line);
        RatingChart.Children.Add(new TextBlock { Text = max.ToString("0.0"), Foreground = Brushes.Gray, FontSize = 10 });
        var last = selected[^1];
        RatingChart.Children.Add(new TextBlock { Text = $"{last.Rating:0.0} · {last.CapturedUtc.ToLocalTime():d}", Foreground = Brushes.Gray, FontSize = 11, Margin = new Thickness(left, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom });
    }

    private sealed record ExitedTitleRow(string ImdbId, string Title, int Rank, DateTime LastSeen)
    {
        public string LastSeenText => LastSeen.ToString("g");
    }

    private sealed record ReturnedTitleRow(string ImdbId, string Title, int Rank, DateTime LastSeen)
    {
        public string LastSeenText => LastSeen.ToString("g");
    }

    private sealed record TitleChangeRow(string ImdbId, string Title, int? PreviousRank, int LatestRank,
        int? Movement, double? RatingChange, int CaptureCount, bool IsNewInRange, bool IsReturned)
    {
        public string MovementText => Movement.HasValue ? Movement.Value > 0 ? $"↑ {Movement}" : Movement.Value < 0 ? $"↓ {Math.Abs(Movement.Value)}" : "—" : IsReturned ? "Returned" : "New";
        public string RatingChangeText => RatingChange.HasValue ? (RatingChange.Value > 0 ? "+" : "") + RatingChange.Value.ToString("0.0") : "—";
    }
}
