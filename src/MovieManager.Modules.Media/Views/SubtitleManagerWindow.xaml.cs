using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class SubtitleManagerWindow : Window
{
    private readonly SubtitleManagerService _service = new();
    private readonly OpenSubtitlesApiClient _openSubtitles = new();
    private readonly OpenSubtitlesMovieHashService _hashService = new();
    private readonly SubtitleMatchScoringService _matchScoring = new();
    private IReadOnlyList<SubtitleManagerRow> _rows = [];
    private IReadOnlyList<OnlineSubtitleResult> _onlineRows = [];
    private IReadOnlyList<SubtitleManagerTargetRow> _targets = [];
    private bool _loading;

    public SubtitleManagerWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            try
            {
                var settings = await new MovieManager.Modules.Settings.Services.SettingsService().LoadAsync();
                ApiKeyBox.Password = settings.OpenSubtitlesApiKey;
                OnlineUsernameBox.Text = settings.OpenSubtitlesUsername;
            }
            catch { /* Allow entering credentials manually. */ }
            await LoadAsync();
        };
        Closed += (_, _) =>
        {
            ApiKeyBox.Clear();
            OnlinePasswordBox.Clear();
            _openSubtitles.Dispose();
        };
    }

    private async Task LoadAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            IsEnabled = false;
            var previousTarget = (TargetBox.SelectedItem as SubtitleManagerTargetRow)?.TargetKey;
            _targets = await _service.GetTargetsAsync();
            TargetBox.ItemsSource = _targets;
            TargetBox.SelectedItem = _targets.FirstOrDefault(x => x.TargetKey == previousTarget)
                ?? _targets.FirstOrDefault();

            _rows = await _service.GetSubtitleRowsAsync();
            ApplyFilter();
            StatusText.Text = $"Loaded {_rows.Count:N0} subtitle record(s) for {_targets.Count:N0} media file version(s). " +
                              "Unlinking removes only the database record; the physical file is kept.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load subtitle library: ") + ex.Message;
        }
        finally
        {
            IsEnabled = true;
            _loading = false;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async void OnlineSearch_Click(object sender, RoutedEventArgs e)
    {
        if (TargetBox.SelectedItem is not SubtitleManagerTargetRow target)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie or episode file version first.", "Online subtitles",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Searching OpenSubtitles.com…");
            var language = SelectedLanguage();
            OpenSubtitlesMovieHash? movieHash = null;
            if (File.Exists(target.MediaPath))
            {
                StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Calculating OpenSubtitles movie hash…");
                movieHash = await _hashService.CalculateAsync(target.MediaPath);
            }

            _onlineRows = await _openSubtitles.SearchAsync(
                ApiKeyBox.Password, target.SearchTitle, language, target.MediaKind,
                target.SeasonNumber, target.EpisodeNumber, movieHash);
            _onlineRows = _matchScoring.Rank(_onlineRows, target, language);
            OnlineResultsGrid.ItemsSource = _onlineRows;
            StatusText.Text = _onlineRows.Count == 0
                ? "No online subtitles found. Try another language or verify the selected media title."
                : movieHash is null
                    ? $"Found {_onlineRows.Count:N0} result(s) using title matching. The media file was unavailable or smaller than 128 KiB, so hash matching was skipped."
                    : $"Found {_onlineRows.Count:N0} result(s) using title and video hash. Exact hash matches are ranked first; inspect release details before downloading.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Online subtitle search failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "OpenSubtitles search", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }

    private void SelectBestMatch_Click(object sender, RoutedEventArgs e)
    {
        if (_onlineRows.Count == 0)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Search online first.", "Subtitle matching",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var best = _onlineRows[0];
        OnlineResultsGrid.SelectedItem = best;
        OnlineResultsGrid.ScrollIntoView(best);
        StatusText.Text = best.MovieHashMatch
            ? $"Best candidate selected: exact video hash match · {best.MatchConfidence}. Review it before downloading."
            : $"Best candidate selected · confidence {best.MatchConfidence} · score {best.MatchScore}. " +
              (string.IsNullOrWhiteSpace(best.MatchWarnings) ? "Verify release and timing before downloading." : best.MatchWarnings);
    }

    private async void OnlineDownload_Click(object sender, RoutedEventArgs e)
    {
        if (TargetBox.SelectedItem is not SubtitleManagerTargetRow target ||
            OnlineResultsGrid.SelectedItem is not OnlineSubtitleResult selected)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a target media version and an online subtitle result first.",
                "Online subtitle download", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var matchWarning = string.IsNullOrWhiteSpace(selected.MatchWarnings)
            ? ""
            : $"\n\nMatching warnings: {selected.MatchWarnings}";
        var confidenceWarning = selected.MatchConfidence is "Low" or "Unverified"
            ? "\n\nThis candidate has low or unverified confidence. Preview and verify synchronization before use."
            : "";
        if (MovieManager.Localization.LocalizedMessageBox.Show(
            $"Download '{selected.FileName}' ({selected.LanguageCode}) from OpenSubtitles.com and attach it to:\n{target.DisplayName}?" +
            $"\n\nMatch confidence: {selected.MatchConfidence}{matchWarning}{confidenceWarning}",
            "Confirm subtitle download", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Signing in and requesting subtitle download…");
            var downloaded = await _openSubtitles.DownloadAsync(
                ApiKeyBox.Password, OnlineUsernameBox.Text, OnlinePasswordBox.Password, selected.FileId);

            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Saving subtitle and linking it to the selected media version…");
            var savedPath = await _service.SaveDownloadedAndAttachAsync(
                target.MediaKind, target.MediaFileId, downloaded.Content,
                downloaded.FileName, selected.LanguageCode);

            OnlinePasswordBox.Clear();
            await LoadAsync();
            StatusText.Text = $"Downloaded and attached '{Path.GetFileName(savedPath)}'. " +
                              $"OpenSubtitles remaining downloads reported: {downloaded.RemainingDownloads}.";
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Online subtitle download failed.");
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "OpenSubtitles download", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsEnabled = true; }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text?.Trim() ?? "";
        SubtitleGrid.ItemsSource = string.IsNullOrWhiteSpace(query)
            ? _rows.ToList()
            : _rows.Where(x =>
                x.Owner.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.LanguageCode.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.FilePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.Codec.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.Availability.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private async void Attach_Click(object sender, RoutedEventArgs e)
    {
        if (TargetBox.SelectedItem is not SubtitleManagerTargetRow target)
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select a movie or episode file version first.", "Subtitle Manager",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Select an external subtitle file",
            Filter = "Subtitle files|*.srt;*.vtt;*.ass;*.ssa;*.sub;*.txt|All files|*.*",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;

        var language = SelectedLanguage();
        var attached = 0;
        foreach (var file in dialog.FileNames)
        {
            try
            {
                await _service.AttachExternalSubtitleAsync(
                    target.MediaKind, target.MediaFileId, file, language,
                    Path.GetFileNameWithoutExtension(file), setAsDefault: false);
                attached++;
            }
            catch (Exception ex)
            {
                MovieManager.Localization.LocalizedMessageBox.Show($"Could not attach '{Path.GetFileName(file)}':\n{ex.Message}",
                    "Subtitle Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        await LoadAsync();
        StatusText.Text = $"Attached {attached:N0} subtitle file(s) to {target.DisplayName}. " +
                          "Select one and use Set as default if desired.";
    }

    private async void SetDefault_Click(object sender, RoutedEventArgs e)
    {
        if (SubtitleGrid.SelectedItem is not SubtitleManagerRow row)
        {
            ShowSelectRowMessage();
            return;
        }

        try
        {
            await _service.SetDefaultAsync(row.MediaKind, row.TrackId);
            await LoadAsync();
            StatusText.Text = $"Default subtitle updated for {row.Owner}.";
        }
        catch (Exception ex) { ShowError("Could not set default subtitle.", ex); }
    }

    private async void UpdateLanguage_Click(object sender, RoutedEventArgs e)
    {
        if (SubtitleGrid.SelectedItem is not SubtitleManagerRow row)
        {
            ShowSelectRowMessage();
            return;
        }

        try
        {
            await _service.UpdateLanguageAsync(row.MediaKind, row.TrackId, SelectedLanguage());
            await LoadAsync();
            StatusText.Text = $"Language updated to {SelectedLanguage()} for {row.FileName}.";
        }
        catch (Exception ex) { ShowError("Could not update subtitle language.", ex); }
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (SubtitleGrid.SelectedItem is not SubtitleManagerRow row)
        {
            ShowSelectRowMessage();
            return;
        }

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(
            $"Unlink '{row.FileName}' from {row.Owner}?\n\nThe database link will be removed. The actual subtitle file will NOT be deleted.",
            "Confirm unlink", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            await _service.RemoveLinkAsync(row.MediaKind, row.TrackId);
            await LoadAsync();
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Subtitle record unlinked. The physical file was left untouched.");
        }
        catch (Exception ex) { ShowError("Could not unlink subtitle record.", ex); }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (SubtitleGrid.SelectedItem is not SubtitleManagerRow row)
        {
            ShowSelectRowMessage();
            return;
        }
        if (!row.IsExternal || string.IsNullOrWhiteSpace(row.FilePath))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Embedded subtitle streams cannot be previewed as standalone files.",
                "Subtitle Preview", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var content = await _service.ReadPreviewAsync(row.FilePath);
            var preview = new SubtitlePreviewWindow(row.FileName, row.FilePath, content)
            {
                Owner = this
            };
            preview.ShowDialog();
        }
        catch (Exception ex) { ShowError("Could not preview subtitle.", ex); }
    }

    private async void EditSubtitle_Click(object sender, RoutedEventArgs e)
    {
        if (SubtitleGrid.SelectedItem is not SubtitleManagerRow row)
        {
            ShowSelectRowMessage();
            return;
        }
        if (!row.IsExternal || string.IsNullOrWhiteSpace(row.FilePath) || !File.Exists(row.FilePath))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select an available external subtitle file. Embedded streams and missing files cannot be edited as standalone files.",
                "Professional Subtitle Editor", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var extension = Path.GetExtension(row.FilePath);
        if (!extension.Equals(".srt", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".vtt", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".ass", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".ssa", StringComparison.OrdinalIgnoreCase))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("The Professional Subtitle Editor supports SRT, WebVTT, ASS and SSA.",
                "Professional Subtitle Editor", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var editor = new SubtitleEditorWindow(row.FilePath) { Owner = this };
        editor.ShowDialog();
        if (editor.SavedPath is not null)
        {
            await LoadAsync();
            StatusText.Text = $"Subtitle editor saved: {Path.GetFileName(editor.SavedPath)}";
        }
    }

    private async void Translate_Click(object sender, RoutedEventArgs e)
    {
        if (SubtitleGrid.SelectedItem is not SubtitleManagerRow row)
        {
            ShowSelectRowMessage();
            return;
        }
        if (!row.IsExternal || string.IsNullOrWhiteSpace(row.FilePath) || !File.Exists(row.FilePath))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("Select an available external SRT or WebVTT subtitle. Embedded tracks and missing files cannot be translated here.",
                "AI Subtitle Translation", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var extension = Path.GetExtension(row.FilePath);
        if (!extension.Equals(".srt", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".vtt", StringComparison.OrdinalIgnoreCase))
        {
            MovieManager.Localization.LocalizedMessageBox.Show("AI translation currently supports SRT and WebVTT. ASS/SSA styling is preserved in the source and is not rewritten.",
                "AI Subtitle Translation", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var identity = row.MediaKind == "Episode"
            ? row.Owner.Split(" · S", StringSplitOptions.None)[0]
            : row.Owner;
        var window = new SubtitleTranslationWindow(row.FilePath, identity, row.MediaKind, row.MediaFileId)
        {
            Owner = this
        };
        window.ShowDialog();
        if (window.SavedPath is not null)
        {
            await LoadAsync();
            StatusText.Text = $"Translated subtitle saved: {Path.GetFileName(window.SavedPath)}";
        }
    }

    private string SelectedLanguage() =>
        (LanguageBox.SelectedItem as ComboBoxItem)?.Content?.ToString()?.Split(' ')[0] ?? "und";

    private void ShowSelectRowMessage() =>
        MovieManager.Localization.LocalizedMessageBox.Show("Select a subtitle record first.", "Subtitle Manager",
            MessageBoxButton.OK, MessageBoxImage.Information);

    private void ShowError(string message, Exception ex) =>
        MovieManager.Localization.LocalizedMessageBox.Show(message + "\n\n" + ex.Message, "Subtitle Manager",
            MessageBoxButton.OK, MessageBoxImage.Error);
}
