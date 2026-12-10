using System.IO;
using System.ComponentModel.DataAnnotations.Schema;
namespace MovieManager.Core.Entities;

public sealed class MovieFile
{
    public int Id { get; set; }
    public int MovieId { get; set; }
    public Movie? Movie { get; set; }
    public int? MovieVersionId { get; set; }
    public string FilePath { get; set; } = "";
    public long? SizeBytes { get; set; }
    public string? Container { get; set; }
    public string? Resolution { get; set; }
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    // Per-file release metadata (not shared across different versions of the movie).
    [NotMapped] public string? ReleaseGroupName { get => ReadCategory(nameof(ReleaseGroupName)); set => WriteCategory(nameof(ReleaseGroupName), value); }
    [NotMapped] public string? ReleaseSource { get => ReadCategory(nameof(ReleaseSource)); set => WriteCategory(nameof(ReleaseSource), value); }
    [NotMapped] public string? ReleaseEdition { get => ReadCategory(nameof(ReleaseEdition)); set => WriteCategory(nameof(ReleaseEdition), value); }
    [NotMapped] public string? ReleaseQuality { get => ReadCategory(nameof(ReleaseQuality)); set => WriteCategory(nameof(ReleaseQuality), value); }
    public string? ReleaseNotes { get; set; }
    // Optional advanced MediaInfo results are stored per physical file, not per movie.
    [NotMapped] public string? VideoFormat { get => ReadCategory(nameof(VideoFormat)); set => WriteCategory(nameof(VideoFormat), value); }
    [NotMapped] public string? ContainerFormat { get => ReadCategory(nameof(ContainerFormat)); set => WriteCategory(nameof(ContainerFormat), value); }
    [NotMapped] public string? ColorRange { get => ReadCategory(nameof(ColorRange)); set => WriteCategory(nameof(ColorRange), value); }
    [NotMapped] public string? AudioProfile { get => ReadCategory(nameof(AudioProfile)); set => WriteCategory(nameof(AudioProfile), value); }
    [NotMapped] public string? AudioSampleRate { get => ReadCategory(nameof(AudioSampleRate)); set => WriteCategory(nameof(AudioSampleRate), value); }
    [NotMapped] public string? SubtitleLanguage { get => ReadCategory(nameof(SubtitleLanguage)); set => WriteCategory(nameof(SubtitleLanguage), value); }
    [NotMapped] public string? HdrFormat { get => ReadCategory(nameof(HdrFormat)); set => WriteCategory(nameof(HdrFormat), value); }
    [NotMapped] public string? DolbyVisionProfile { get => ReadCategory(nameof(DolbyVisionProfile)); set => WriteCategory(nameof(DolbyVisionProfile), value); }
    [NotMapped] public string? VideoProfile { get => ReadCategory(nameof(VideoProfile)); set => WriteCategory(nameof(VideoProfile), value); }
    [NotMapped] public string? BitDepth { get => ReadCategory(nameof(BitDepth)); set => WriteCategory(nameof(BitDepth), value); }
    [NotMapped] public string? ChromaSubsampling { get => ReadCategory(nameof(ChromaSubsampling)); set => WriteCategory(nameof(ChromaSubsampling), value); }
    [NotMapped] public string? ColorPrimaries { get => ReadCategory(nameof(ColorPrimaries)); set => WriteCategory(nameof(ColorPrimaries), value); }
    [NotMapped] public string? TransferCharacteristics { get => ReadCategory(nameof(TransferCharacteristics)); set => WriteCategory(nameof(TransferCharacteristics), value); }
    [NotMapped] public string? FrameRate { get => ReadCategory(nameof(FrameRate)); set => WriteCategory(nameof(FrameRate), value); }
    public string? VideoBitrate { get; set; }
    public string? OverallBitrate { get; set; }
    [NotMapped] public string? AudioFormat { get => ReadCategory(nameof(AudioFormat)); set => WriteCategory(nameof(AudioFormat), value); }
    [NotMapped] public string? AudioChannels { get => ReadCategory(nameof(AudioChannels)); set => WriteCategory(nameof(AudioChannels), value); }
    public string? AudioBitrate { get; set; }
    [NotMapped] public string? SubtitleFormat { get => ReadCategory(nameof(SubtitleFormat)); set => WriteCategory(nameof(SubtitleFormat), value); }
    public string? ChapterCount { get; set; }
    public string? MaxCll { get; set; }
    public string? MaxFall { get; set; }
    public string? EncoderLibrary { get; set; }
    public string? MediaInfoReportJson { get; set; }
    public DateTime? MediaInfoScannedUtc { get; set; }
    public DateTime? LastScannedUtc { get; set; }
    public ICollection<MovieFileAttributeLink> Attributes { get; set; } = new List<MovieFileAttributeLink>();
    private readonly Dictionary<string, string?> _categoryEdits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _categoryCache = new(StringComparer.Ordinal);
    [NotMapped] public bool HasCategoryEdits => _categoryEdits.Count > 0;
    [NotMapped] public IEnumerable<KeyValuePair<string, string?>> ChangedCategories => _categoryEdits.ToArray();
    private string? ReadCategory(string key) => _categoryEdits.TryGetValue(key, out var staged) ? staged :
        _categoryCache.TryGetValue(key, out var cached) ? cached :
        Attributes.FirstOrDefault(a => a.Definition?.Category == key)?.Definition?.Code;
    private void WriteCategory(string key, string? value) => _categoryEdits[key] = value;
    public void ConfirmCategoryEdits()
    {
        foreach (var edit in _categoryEdits) _categoryCache[edit.Key] = edit.Value;
        _categoryEdits.Clear();
    }
}
