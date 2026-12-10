using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using MovieManager.Modules.Media.Services;
using MovieManager.Modules.Media.ViewModels;

using MovieManager.Modules.Settings.Services;
namespace MovieManager.Modules.Media.Views;

public partial class SubtitleEditorWindow : Window
{
    private readonly SubtitleEditorService _service = new();
    private string _sourcePath;
    private SubtitleEditorDocument? _document;
    private readonly ObservableCollection<SubtitleEditorCue> _cues = [];
    private readonly Stack<List<SubtitleEditorCue>> _undo = new();
    private readonly Stack<List<SubtitleEditorCue>> _redo = new();
    private bool _loading;
    private bool _dirty;

    public string? SavedPath { get; private set; }

    public SubtitleEditorWindow(string sourcePath)
    {
        InitializeComponent();
        _sourcePath = sourcePath;
        CueGrid.ItemsSource = _cues;
        Loaded += async (_, _) =>
        {
            await ApplyDesignPresentationAsync();
            await LoadAsync();
        };
    }

    private async Task ApplyDesignPresentationAsync()
    {
        try
        {
            var settings = await new SettingsService().LoadAsync();
            var style = settings.DesignStyle ?? "CinemaPremium";
            var compact = style is "ProfessionalStudio" or "MonochromePro";
            var rowHeight = compact ? 27.0 : style == "AppleMinimal" ? 44.0 : 34.0;
            foreach (var grid in new[] { CueGrid, StyleGrid })
            {
                grid.RowHeight = rowHeight;
                grid.FontSize = compact ? 11 : 12;
                grid.GridLinesVisibility = compact ? DataGridGridLinesVisibility.Horizontal : DataGridGridLinesVisibility.None;
            }
            var root = Content as FrameworkElement;
            if (root is not null) root.Margin = compact ? new Thickness(12) : style == "AppleMinimal" ? new Thickness(28) : new Thickness(20);
        }
        catch { }
    }

    private async Task LoadAsync()
    {
        try
        {
            _loading = true;
            var loaded = await _service.LoadAsync(_sourcePath);
            _document = loaded.Document;
            _cues.Clear();
            foreach (var cue in loaded.Cues) _cues.Add(cue);
            StyleGrid.ItemsSource = _document.AssStyles;
            StylesTab.Visibility = _document.IsAss ? Visibility.Visible : Visibility.Collapsed;
            if (_document.IsAss)
            {
                CueGrid.Columns[3].Visibility = Visibility.Visible;
                CueGrid.Columns[4].Visibility = Visibility.Visible;
                CueGrid.Columns[5].Visibility = Visibility.Visible;
                CueGrid.Columns[6].Visibility = Visibility.Visible;
            }
            else
            {
                for (var i = 3; i <= 6; i++) CueGrid.Columns[i].Visibility = Visibility.Collapsed;
            }
            FormatInfoText.Text = $"{Path.GetFileName(_sourcePath)} · {_cues.Count:N0} cues · " +
                $"{(_document.IsAss ? Path.GetExtension(_sourcePath).TrimStart('.').ToUpperInvariant() : _document.IsWebVtt ? "WebVTT" : "SRT")} · {_sourcePath}";
            _dirty = false;
            RefreshValidation();
            if (_cues.Count > 0) CueGrid.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Subtitle editor", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
        finally { _loading = false; }
    }

    private void CueGrid_BeginningEdit(object sender, System.Windows.Controls.DataGridBeginningEditEventArgs e)
    {
        if (_loading) return;
        PushUndo();
        _dirty = true;
    }

    private void CueGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CueGrid.SelectedItem is SubtitleEditorCue cue)
        {
            PreviewText.Text = cue.Text.Replace("\\N", Environment.NewLine).Replace("\\n", Environment.NewLine);
            var style = _document?.AssStyles.FirstOrDefault(x =>
                string.Equals(x.Name, cue.AssStyle, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.OriginalName, cue.AssStyle, StringComparison.OrdinalIgnoreCase));
            ApplyStylePreview(style);
        }
        else
        {
            PreviewText.Text = MovieManager.Localization.LocalizationService.Current.TranslateText("Select a cue to preview its text.");
            ApplyStylePreview(null);
        }
    }

    private void StyleGrid_BeginningEdit(object sender, System.Windows.Controls.DataGridBeginningEditEventArgs e)
    {
        if (_loading || _document?.IsAss != true) return;
        _dirty = true;
    }

    private void StyleGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StyleGrid.SelectedItem is SubtitleAssStyle style)
            ApplyStylePreview(style);
    }

    private void ApplyStylePreview(SubtitleAssStyle? style)
    {
        if (style is null)
        {
            PreviewText.FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            PreviewText.FontSize = 14;
            PreviewText.FontWeight = FontWeights.Normal;
            PreviewText.FontStyle = FontStyles.Normal;
            PreviewText.ClearValue(System.Windows.Controls.TextBlock.ForegroundProperty);
            return;
        }

        try
        {
            PreviewText.FontFamily = new System.Windows.Media.FontFamily(string.IsNullOrWhiteSpace(style.FontName) ? "Arial" : style.FontName);
        }
        catch (ArgumentException)
        {
            PreviewText.FontFamily = new System.Windows.Media.FontFamily("Arial");
        }
        if (double.TryParse(style.FontSize, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var size))
            PreviewText.FontSize = Math.Clamp(size, 6, 160);
        PreviewText.FontWeight = style.Bold == "-1" || style.Bold == "1" ? FontWeights.Bold : FontWeights.Normal;
        PreviewText.FontStyle = style.Italic == "-1" || style.Italic == "1" ? FontStyles.Italic : FontStyles.Normal;
        var decorations = new TextDecorationCollection();
        if (style.Underline == "-1" || style.Underline == "1")
            foreach (var decoration in TextDecorations.Underline) decorations.Add(decoration);
        if (style.StrikeOut == "-1" || style.StrikeOut == "1")
            foreach (var decoration in TextDecorations.Strikethrough) decorations.Add(decoration);
        PreviewText.TextDecorations = decorations;
        PreviewText.TextAlignment = style.Alignment switch
        {
            "1" or "4" or "7" => TextAlignment.Left,
            "3" or "6" or "9" => TextAlignment.Right,
            _ => TextAlignment.Center
        };
        if (TryParseAssColour(style.PrimaryColour, out var colour))
            PreviewText.Foreground = new SolidColorBrush(colour);
    }

    private static bool TryParseAssColour(string value, out System.Windows.Media.Color colour)
    {
        colour = System.Windows.Media.Colors.White;
        var hex = (value ?? "").Trim().TrimStart('&', 'H', 'h');
        if (hex.Length == 6) hex = "00" + hex;
        if (hex.Length != 8 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out var ass)) return false;
        var alpha = (byte)(255 - ((ass >> 24) & 0xFF));
        var blue = (byte)((ass >> 16) & 0xFF);
        var green = (byte)((ass >> 8) & 0xFF);
        var red = (byte)(ass & 0xFF);
        colour = System.Windows.Media.Color.FromArgb(alpha, red, green, blue);
        return true;
    }

    private void AddStyle_Click(object sender, RoutedEventArgs e)
    {
        if (_document?.IsAss != true || _document.AssStyleFormat.Count == 0) return;
        var style = new SubtitleAssStyle
        {
            Name = "NewStyle" + (_document.AssStyles.Count + 1),
            FontName = "Arial",
            FontSize = "48",
            PrimaryColour = "&H00FFFFFF",
            SecondaryColour = "&H000000FF",
            OutlineColour = "&H00000000",
            TertiaryColour = "&H000000FF",
            AlphaLevel = "0",
            Kerning = "0",
            BackColour = "&H80000000",
            Bold = "0",
            Italic = "0",
            Underline = "0",
            StrikeOut = "0",
            ScaleX = "100",
            ScaleY = "100",
            Spacing = "0",
            Angle = "0",
            BorderStyle = "1",
            Outline = "2",
            Shadow = "2",
            Alignment = "2",
            MarginL = "10",
            MarginR = "10",
            MarginV = "10",
            Encoding = "1"
        };
        _document.AssStyles.Add(style);
        StyleGrid.Items.Refresh();
        StyleGrid.SelectedItem = style;
        _dirty = true;
    }

    private void DeleteStyle_Click(object sender, RoutedEventArgs e)
    {
        if (_document?.IsAss != true || StyleGrid.SelectedItem is not SubtitleAssStyle style) return;
        if (_cues.Any(x =>
            string.Equals(x.AssStyle, style.Name, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(style.OriginalName) &&
             string.Equals(x.AssStyle, style.OriginalName, StringComparison.OrdinalIgnoreCase))))
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this, "This style is used by one or more dialogue events. Assign another style before deleting it.",
                "ASS styles", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MovieManager.Localization.LocalizedMessageBox.Show(this, $"Delete style '{style.Name}'?", "ASS styles",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _document.AssStyles.Remove(style);
        StyleGrid.Items.Refresh();
        _dirty = true;
    }

    private void AddCue_Click(object sender, RoutedEventArgs e)
    {
        PushUndo();
        var selected = CueGrid.SelectedItem as SubtitleEditorCue;
        var index = selected is null ? _cues.Count : _cues.IndexOf(selected) + 1;
        var start = selected is not null && SubtitleEditorService.TryParseTimestamp(selected.EndTime, out var end)
            ? end : (_cues.Count > 0 && SubtitleEditorService.TryParseTimestamp(_cues[^1].EndTime, out var lastEnd) ? lastEnd : 0);
        var cue = new SubtitleEditorCue
        {
            Number = index + 1,
            StartTime = SubtitleEditorService.FormatTimestamp(start),
            EndTime = SubtitleEditorService.FormatTimestamp(start + 2),
            Text = "New subtitle",
            AssStyle = _document?.AssStyles.FirstOrDefault()?.Name ?? "Default"
        };
        _cues.Insert(index, cue);
        Renumber();
        CueGrid.SelectedItem = cue;
        CueGrid.ScrollIntoView(cue);
        MarkChanged();
    }

    private void DeleteCue_Click(object sender, RoutedEventArgs e)
    {
        var selected = CueGrid.SelectedItems.Cast<SubtitleEditorCue>().ToList();
        if (selected.Count == 0) return;
        if (MovieManager.Localization.LocalizedMessageBox.Show(this, $"Delete {selected.Count} selected cue(s)?", "Delete subtitles",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        PushUndo();
        foreach (var cue in selected) _cues.Remove(cue);
        Renumber();
        MarkChanged();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveSelected(int direction)
    {
        var selected = CueGrid.SelectedItems.Cast<SubtitleEditorCue>().ToList();
        if (selected.Count == 0) return;
        PushUndo();
        var indexes = selected.Select(_cues.IndexOf).Where(x => x >= 0).OrderBy(x => x).ToList();
        if (direction < 0)
        {
            foreach (var index in indexes)
                if (index > 0 && !selected.Contains(_cues[index - 1])) _cues.Move(index, index - 1);
        }
        else
        {
            foreach (var index in indexes.AsEnumerable().Reverse())
                if (index < _cues.Count - 1 && !selected.Contains(_cues[index + 1])) _cues.Move(index, index + 1);
        }
        Renumber();
        RestoreSelection(selected);
        MarkChanged();
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (_cues.Count < 2) return;
        PushUndo();
        var sorted = _cues.OrderBy(x => SubtitleEditorService.TryParseTimestamp(x.StartTime, out var value) ? value : double.MaxValue).ToList();
        _cues.Clear();
        foreach (var cue in sorted) _cues.Add(cue);
        Renumber();
        MarkChanged();
    }

    private void ShiftSelected_Click(object sender, RoutedEventArgs e) => ShiftTimes(true);
    private void ShiftAll_Click(object sender, RoutedEventArgs e) => ShiftTimes(false);

    private void ShiftTimes(bool selectedOnly)
    {
        if (!long.TryParse(ShiftMillisecondsBox.Text, out var milliseconds))
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this, "Enter a valid offset in milliseconds. Positive values move cues later; negative values move them earlier.",
                "Subtitle timing", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var targets = selectedOnly ? CueGrid.SelectedItems.Cast<SubtitleEditorCue>().ToList() : _cues.ToList();
        if (targets.Count == 0) return;
        PushUndo();
        foreach (var cue in targets)
        {
            if (!SubtitleEditorService.TryParseTimestamp(cue.StartTime, out var start) ||
                !SubtitleEditorService.TryParseTimestamp(cue.EndTime, out var end)) continue;
            var delta = milliseconds / 1000d;
            if (start + delta < 0 || end + delta <= 0) continue;
            cue.StartTime = SubtitleEditorService.FormatTimestamp(start + delta);
            cue.EndTime = SubtitleEditorService.FormatTimestamp(end + delta);
        }
        MarkChanged();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_undo.Count == 0) return;
        _redo.Push(CloneCues());
        RestoreSnapshot(_undo.Pop());
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (_redo.Count == 0) return;
        _undo.Push(CloneCues());
        RestoreSnapshot(_redo.Pop());
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null) return;
        CommitGridEdits();
        if (MovieManager.Localization.LocalizedMessageBox.Show(this,
            "Save changes to the original subtitle file? A .bak backup of the current file will be created first.",
            "Confirm overwrite", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await SaveToAsync(_sourcePath, true);
    }

    private async void SaveCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_document is null) return;
        CommitGridEdits();
        var extension = Path.GetExtension(_sourcePath);
        var dialog = new SaveFileDialog
        {
            Title = "Save edited subtitle copy",
            Filter = extension.ToLowerInvariant() switch
            {
                ".vtt" => "WebVTT files|*.vtt",
                ".ass" => "Advanced SubStation Alpha files|*.ass",
                ".ssa" => "SubStation Alpha files|*.ssa",
                _ => "SubRip files|*.srt"
            },
            FileName = Path.GetFileNameWithoutExtension(_sourcePath) + ".edited" + extension,
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) == true) await SaveToAsync(dialog.FileName, false);
    }

    private async Task SaveToAsync(string path, bool backup)
    {
        if (_document is null) return;
        var validation = _service.Validate(_cues);
        if (!validation.IsValid)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this,
                $"Resolve errors before saving:\nInvalid timestamps: {validation.InvalidTimestampCount}\nInvalid durations: {validation.InvalidDurationCount}\nEmpty cues: {validation.EmptyTextCount}\nOverlaps (warning): {validation.OverlapCount}",
                "Subtitle validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (validation.OverlapCount > 0 && MovieManager.Localization.LocalizedMessageBox.Show(this,
            $"Found {validation.OverlapCount} overlapping cue pair(s). Save anyway? Overlaps may be intentional in some subtitles.",
            "Timing overlap warning", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        try
        {
            var createBackup = backup || File.Exists(path);
            foreach (var style in _document.AssStyles)
            {
                if (!string.IsNullOrWhiteSpace(style.OriginalName) &&
                    !string.Equals(style.OriginalName, style.Name, StringComparison.Ordinal))
                {
                    foreach (var cue in _cues.Where(x =>
                        string.Equals(x.AssStyle, style.OriginalName, StringComparison.OrdinalIgnoreCase)))
                        cue.AssStyle = style.Name;
                }
            }
            await _service.SaveAsync(_document, _cues.ToList(), path, createBackup);
            _sourcePath = Path.GetFullPath(path);
            var refreshed = await _service.LoadAsync(_sourcePath);
            _document = refreshed.Document;
            StyleGrid.ItemsSource = _document.AssStyles;
            SavedPath = _sourcePath;
            _dirty = false;
            FileInfoText.Text = $"{Path.GetFileName(path)} · {_cues.Count:N0} cues · saved";
            MovieManager.Localization.LocalizedMessageBox.Show(this, createBackup ? $"Saved. Backup created at:\n{path}.bak" : "Edited subtitle copy saved successfully.",
                "Subtitle editor", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(this, ex.Message, "Could not save subtitle", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void PushUndo()
    {
        _undo.Push(CloneCues());
        _redo.Clear();
        UpdateHistoryButtons();
    }

    private List<SubtitleEditorCue> CloneCues() => _cues.Select(x => x.Clone()).ToList();

    private void RestoreSnapshot(List<SubtitleEditorCue> snapshot)
    {
        _cues.Clear();
        foreach (var cue in snapshot) _cues.Add(cue);
        Renumber();
        _dirty = true;
        RefreshValidation();
        UpdateHistoryButtons();
    }

    private void UpdateHistoryButtons()
    {
        UndoButton.IsEnabled = _undo.Count > 0;
        RedoButton.IsEnabled = _redo.Count > 0;
    }

    private void RestoreSelection(IEnumerable<SubtitleEditorCue> cues)
    {
        CueGrid.SelectedItems.Clear();
        foreach (var cue in cues)
            if (_cues.Contains(cue)) CueGrid.SelectedItems.Add(cue);
    }

    private void Renumber()
    {
        for (var i = 0; i < _cues.Count; i++) _cues[i].Number = i + 1;
    }

    private void MarkChanged()
    {
        _dirty = true;
        RefreshValidation();
        UpdateHistoryButtons();
    }

    private void RefreshValidation()
    {
        if (_document is null) return;
        var report = _service.Validate(_cues);
        ValidationText.Text = $"{_cues.Count:N0} cues · {report.InvalidTimestampCount} invalid timestamps · " +
            $"{report.InvalidDurationCount} invalid durations · {report.EmptyTextCount} empty · {report.OverlapCount} overlaps";
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_dirty) return;
        var answer = MovieManager.Localization.LocalizedMessageBox.Show(this,
            "There are unsaved subtitle changes. Close without saving?",
            "Unsaved subtitle changes", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) e.Cancel = true;
    }

    private void CommitGridEdits()
    {
        CueGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
        CueGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
        StyleGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
        StyleGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
        RefreshValidation();
    }
}
