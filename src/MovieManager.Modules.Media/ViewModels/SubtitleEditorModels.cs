using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MovieManager.Modules.Media.ViewModels;

public sealed class SubtitleEditorCue : INotifyPropertyChanged
{
    private int _number;
    private string _startTime = "00:00:00.000";
    private string _endTime = "00:00:02.000";
    private string _text = "";

    public int Number { get => _number; set => SetField(ref _number, value); }
    public string StartTime { get => _startTime; set => SetField(ref _startTime, value ?? ""); }
    public string EndTime { get => _endTime; set => SetField(ref _endTime, value ?? ""); }
    public string Text { get => _text; set => SetField(ref _text, value ?? ""); }
    public string Identifier { get; set; } = "";
    public string TimingSettings { get; set; } = "";
    public string AssLayer { get; set; } = "0";
    public string AssStyle { get; set; } = "Default";
    public string AssActor { get; set; } = "";
    public string AssEffect { get; set; } = "";
    public int AssOriginalLineIndex { get; set; } = -1;
    public List<string> AssFields { get; set; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public SubtitleEditorCue Clone() => new()
    {
        Number = Number,
        StartTime = StartTime,
        EndTime = EndTime,
        Text = Text,
        Identifier = Identifier,
        TimingSettings = TimingSettings,
        AssLayer = AssLayer,
        AssStyle = AssStyle,
        AssActor = AssActor,
        AssEffect = AssEffect,
        AssOriginalLineIndex = AssOriginalLineIndex,
        AssFields = AssFields.ToList()
    };
}

public sealed class SubtitleEditorDocument
{
    public string SourcePath { get; init; } = "";
    public string Header { get; init; } = "";
    public bool IsWebVtt { get; init; }
    public bool IsAss { get; init; }
    public List<string> AssLines { get; init; } = [];
    public List<string> AssEventFormat { get; init; } = [];
    public List<string> AssStyleFormat { get; init; } = [];
    public List<SubtitleAssStyle> AssStyles { get; init; } = [];
    public string NewLine { get; init; } = "\n";
}

public sealed class SubtitleEditorValidation
{
    public int InvalidTimestampCount { get; init; }
    public int InvalidDurationCount { get; init; }
    public int OverlapCount { get; init; }
    public int EmptyTextCount { get; init; }
    public bool IsValid => InvalidTimestampCount == 0 && InvalidDurationCount == 0 && EmptyTextCount == 0;
}


public sealed class SubtitleAssStyle : INotifyPropertyChanged
{
    private string _name = "Default";
    private string _fontName = "Arial";
    private string _fontSize = "48";
    private string _primaryColour = "&H00FFFFFF";
    private string _secondaryColour = "&H000000FF";
    private string _outlineColour = "&H00000000";
    private string _tertiaryColour = "&H000000FF";
    private string _alphaLevel = "0";
    private string _kerning = "0";
    private string _backColour = "&H80000000";
    private string _bold = "0";
    private string _italic = "0";
    private string _underline = "0";
    private string _strikeOut = "0";
    private string _scaleX = "100";
    private string _scaleY = "100";
    private string _spacing = "0";
    private string _angle = "0";
    private string _borderStyle = "1";
    private string _outline = "2";
    private string _shadow = "2";
    private string _alignment = "2";
    private string _marginL = "10";
    private string _marginR = "10";
    private string _marginV = "10";
    private string _encoding = "1";
    public string Name { get => _name; set => Set(ref _name, value); }
    public string FontName { get => _fontName; set => Set(ref _fontName, value); }
    public string FontSize { get => _fontSize; set => Set(ref _fontSize, value); }
    public string PrimaryColour { get => _primaryColour; set => Set(ref _primaryColour, value); }
    public string SecondaryColour { get => _secondaryColour; set => Set(ref _secondaryColour, value); }
    public string OutlineColour { get => _outlineColour; set => Set(ref _outlineColour, value); }
    public string TertiaryColour { get => _tertiaryColour; set => Set(ref _tertiaryColour, value); }
    public string AlphaLevel { get => _alphaLevel; set => Set(ref _alphaLevel, value); }
    public string Kerning { get => _kerning; set => Set(ref _kerning, value); }
    public string BackColour { get => _backColour; set => Set(ref _backColour, value); }
    public string Bold { get => _bold; set => Set(ref _bold, value); }
    public string Italic { get => _italic; set => Set(ref _italic, value); }
    public string Underline { get => _underline; set => Set(ref _underline, value); }
    public string StrikeOut { get => _strikeOut; set => Set(ref _strikeOut, value); }
    public string ScaleX { get => _scaleX; set => Set(ref _scaleX, value); }
    public string ScaleY { get => _scaleY; set => Set(ref _scaleY, value); }
    public string Spacing { get => _spacing; set => Set(ref _spacing, value); }
    public string Angle { get => _angle; set => Set(ref _angle, value); }
    public string BorderStyle { get => _borderStyle; set => Set(ref _borderStyle, value); }
    public string Outline { get => _outline; set => Set(ref _outline, value); }
    public string Shadow { get => _shadow; set => Set(ref _shadow, value); }
    public string Alignment { get => _alignment; set => Set(ref _alignment, value); }
    public string MarginL { get => _marginL; set => Set(ref _marginL, value); }
    public string MarginR { get => _marginR; set => Set(ref _marginR, value); }
    public string MarginV { get => _marginV; set => Set(ref _marginV, value); }
    public string Encoding { get => _encoding; set => Set(ref _encoding, value); }
    public int OriginalLineIndex { get; set; } = -1;
    public string OriginalName { get; set; } = "";
    public List<string> Fields { get; set; } = [];
    public string RawFormat { get; set; } = "";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set(ref string field, string value, [CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value ?? "";
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
    public SubtitleAssStyle Clone()
    {
        var clone = (SubtitleAssStyle)MemberwiseClone();
        clone.Fields = Fields.ToList();
        return clone;
    }
}
