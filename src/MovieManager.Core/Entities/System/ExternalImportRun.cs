namespace MovieManager.Core.Entities;
public sealed class ExternalImportRun
{
    public long Id { get; set; }
    public int? ProfileId { get; set; }
    public string Provider { get; set; } = "";
    public string Operation { get; set; } = "Import";
    public string SourceFile { get; set; } = "";
    public int RecordsRead { get; set; }
    public int RecordsMatched { get; set; }
    public int RecordsImported { get; set; }
    public int RecordsSkipped { get; set; }
    public string Status { get; set; } = "Previewed";
    public string? DetailsJson { get; set; }
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
}
