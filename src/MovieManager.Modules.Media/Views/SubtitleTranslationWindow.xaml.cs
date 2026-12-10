using System.Windows.Controls;
using System;
using System.IO;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

namespace MovieManager.Modules.Media.Views;

public partial class SubtitleTranslationWindow : Window
{
    private readonly SubtitleTranslationService _service = new();
    private readonly string _sourcePath;
    private readonly string _mediaIdentity;
    private readonly string _mediaKind;
    private readonly int _mediaFileId;
    private readonly SubtitleManagerService _managerService = new();
    private readonly SubtitleQualityAssuranceService _qaService = new();
    private readonly ObservableCollection<SubtitleQualityFinding> _qualityFindings = [];
    private SubtitleTranslationDocument? _document;
    public string? SavedPath { get; private set; }
    private CancellationTokenSource? _translationCancellation;
    private CancellationTokenSource? _qaCancellation;

    public SubtitleTranslationWindow(string sourcePath, string mediaIdentity, string mediaKind, int mediaFileId)
    {
        InitializeComponent();
        _sourcePath = sourcePath;
        _mediaIdentity = mediaIdentity;
        _mediaKind = mediaKind;
        _mediaFileId = mediaFileId;
        Loaded += async (_, _) => await LoadAsync();
        QaGrid.ItemsSource = _qualityFindings;
        Closed += (_, _) =>
        {
            _translationCancellation?.Cancel();
            _qaCancellation?.Cancel();
        };
    }

    private async Task LoadAsync()
    {
        try
        {
            _document = await _service.LoadAsync(_sourcePath);
            CueGrid.ItemsSource = _document.Cues;
            SourceText.Text = $"{Path.GetFileName(_sourcePath)} · {_document.Cues.Count:N0} cues · {(_document.IsWebVtt ? "WebVTT" : "SRT")}";
            GlossaryBox.Text = await _service.LoadGlossaryAsync(_mediaIdentity);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Subtitle loaded. Start local translation or edit translated cues manually.");
            ProgressBar.Value = 0;
        }
        catch (Exception ex)
        {
            TranslateButton.IsEnabled = false;
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Could not load subtitle: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Subtitle translation", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Translate_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || _translationCancellation is not null || _qaCancellation is not null) return;
        var targetLanguage = (LanguageBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString();
        if (string.IsNullOrWhiteSpace(targetLanguage))
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Select a target language.");
            return;
        }

        _translationCancellation = new CancellationTokenSource();
        TranslateButton.IsEnabled = false;
        RunQaButton.IsEnabled = false;
        TranslateButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ProgressBar.Value = 0;
        try
        {
            var progress = new Progress<string>(message =>
            {
                StatusText.Text = message;
                var match = System.Text.RegularExpressions.Regex.Match(message, @"batch\s+(\d+)/(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var current) &&
                    int.TryParse(match.Groups[2].Value, out var total) && total > 0)
                    ProgressBar.Value = current * 100d / total;
            });

            await _service.TranslateAsync(_document, EndpointBox.Text, ModelBox.Text,
                targetLanguage, GlossaryBox.Text, progress, _translationCancellation.Token);
            CueGrid.Items.Refresh();
            ProgressBar.Value = 100;
            StatusText.Text = $"Translated {_document.Cues.Count:N0} cues to {targetLanguage}. Review and edit before saving.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Translation cancelled. The source file remains unchanged.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Translation failed: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Local subtitle translation", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _translationCancellation.Dispose();
            _translationCancellation = null;
            TranslateButton.IsEnabled = true;
            RunQaButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _translationCancellation?.Cancel();
        _qaCancellation?.Cancel();
    }

    private async void RunQa_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || _qaCancellation is not null || _translationCancellation is not null) return;
        CueGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
        CueGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);

        _document.TargetLanguage =
            (LanguageBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "";
        _qaCancellation = new CancellationTokenSource();
        RunQaButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ApplySuggestionButton.IsEnabled = false;
        _qualityFindings.Clear();
        QaSummaryText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Running deterministic subtitle checks…");
        try
        {
            var deterministic = _qaService.AnalyzeDeterministic(_document, GlossaryBox.Text);
            foreach (var finding in deterministic.Findings)
                _qualityFindings.Add(finding);

            QaSummaryText.Text =
                $"Rule checks · {deterministic.CheckedCueCount}/{deterministic.CueCount} cues checked · " +
                $"{deterministic.ErrorCount} errors · {deterministic.WarningCount} warnings · " +
                $"{deterministic.InfoCount} info · average {deterministic.AverageCharactersPerSecond:F1} CPS · " +
                $"quality score {deterministic.QualityScore:F0}/100";

            var progress = new Progress<string>(message => StatusText.Text = message);
            try
            {
                var aiFindings = await _qaService.ReviewWithLocalModelAsync(
                    _document, EndpointBox.Text, ModelBox.Text, GlossaryBox.Text,
                    progress, _qaCancellation.Token);
                foreach (var finding in aiFindings)
                    _qualityFindings.Add(finding);

                var aiErrors = aiFindings.Count(x => x.Severity == "Error");
                var aiWarnings = aiFindings.Count(x => x.Severity == "Warning");
                var combinedScore = SubtitleQualityAssuranceService.CalculateQualityScore(
                    _document.Cues.Count, _qualityFindings);
                QaSummaryText.Text +=
                    $" · Local AI review · {aiFindings.Count} findings ({aiErrors} errors, {aiWarnings} warnings)" +
                    $" · combined score {combinedScore:F0}/100";
                StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Quality assurance complete. Review findings; suggestions are never applied automatically.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Rule-based QA completed; local AI review was unavailable: ") + ex.Message;
                QaSummaryText.Text += " · Local AI review unavailable; deterministic checks are shown.";
            }

            ApplySuggestionButton.IsEnabled = false;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Quality assurance cancelled. Existing subtitle text was not changed.");
        }
        catch (Exception ex)
        {
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Quality assurance failed: ") + ex.Message;
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Subtitle quality assurance", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _qaCancellation.Dispose();
            _qaCancellation = null;
            RunQaButton.IsEnabled = true;
            TranslateButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }

    private void QaGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        ApplySuggestionButton.IsEnabled =
            QaGrid.SelectedItem is SubtitleQualityFinding finding &&
            finding.Source == "Local AI" &&
            !string.IsNullOrWhiteSpace(finding.SuggestedText);
    }

    private void ApplyQaSuggestion_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null || QaGrid.SelectedItem is not SubtitleQualityFinding finding ||
            finding.Source != "Local AI" || string.IsNullOrWhiteSpace(finding.SuggestedText))
            return;

        var cue = _document.Cues.FirstOrDefault(x => x.Number == finding.CueNumber);
        if (cue is null) return;

        var answer = MovieManager.Localization.LocalizedMessageBox.Show(this,
            $"Replace the translation of cue {cue.Number} with the local model's suggestion?\n\nCurrent:\n{cue.TranslatedText}\n\nSuggested:\n{finding.SuggestedText}",
            "Apply QA suggestion", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        cue.TranslatedText = finding.SuggestedText;
        CueGrid.Items.Refresh();
        var index = _qualityFindings.IndexOf(finding);
        if (index >= 0)
            _qualityFindings[index] = new SubtitleQualityFinding
            {
                CueNumber = finding.CueNumber,
                Severity = "Info",
                Category = finding.Category,
                Message = "Suggestion applied. Run quality check again to verify the updated cue.",
                CurrentText = cue.TranslatedText,
                Source = "Applied"
            };
        ApplySuggestionButton.IsEnabled = false;
        StatusText.Text = $"Applied the suggestion to cue {cue.Number}. Review it and run QA again.";
    }

    private async void SaveGlossary_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _service.SaveGlossaryAsync(_mediaIdentity, GlossaryBox.Text);
            StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Glossary saved locally for this movie / series.");
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Save glossary", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string TargetLanguageCode() =>
        (LanguageBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() switch
        {
            "Persian (Farsi)" => "fa",
            "English" => "en",
            "Arabic" => "ar",
            "German" => "de",
            "French" => "fr",
            "Spanish" => "es",
            "Turkish" => "tr",
            "Russian" => "ru",
            _ => "und"
        };

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null) return;
        CueGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
        CueGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);

        if (_document.Cues.Any(x => string.IsNullOrWhiteSpace(x.TranslatedText)))
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this, "Translate or manually fill every cue before saving.",
                "Incomplete translation", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var extension = Path.GetExtension(_sourcePath);
        var dialog = new SaveFileDialog
        {
            Title = "Save translated subtitle copy",
            Filter = extension.Equals(".vtt", StringComparison.OrdinalIgnoreCase)
                ? "WebVTT files|*.vtt" : "SubRip subtitle files|*.srt",
            FileName = Path.GetFileNameWithoutExtension(_sourcePath) + "." +
                TargetLanguageCode() + extension,
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            await _service.SaveAsync(_document, dialog.FileName);
            await _service.SaveGlossaryAsync(_mediaIdentity, GlossaryBox.Text);
            SavedPath = dialog.FileName;
            var attach = MovieManager.Localization.LocalizedMessageBox.Show(this,
                "The translated copy was saved. Attach it as an additional subtitle track to this media version now?",
                "Attach translated subtitle", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (attach == MessageBoxResult.Yes)
            {
                try
                {
                    await _managerService.AttachExternalSubtitleAsync(
                        _mediaKind, _mediaFileId, dialog.FileName, TargetLanguageCode(),
                        Path.GetFileNameWithoutExtension(dialog.FileName), setAsDefault: false);
                    StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Translated copy saved and attached as an additional subtitle track.");
                }
                catch (Exception ex)
                {
                    StatusText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Translated copy saved, but it could not be attached: ") + ex.Message;
                    MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Attach translated subtitle", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            else
            {
                StatusText.Text = $"Translated copy saved: {dialog.FileName}";
            }
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Save translated subtitle", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
