using System.Globalization;
using System.Text.RegularExpressions;
using MovieManager.Modules.Metadata.Models;

namespace MovieManager.Modules.Metadata.Services;

public static class AwardPreviewSummary
{
    public static bool IsOscar(MovieAwardItemPreview item) => Regex.IsMatch(
        (item.AwardText ?? "") + " " + (item.AwardOrganization ?? ""),
        @"\b(?:oscars?|academy awards?)\b", RegexOptions.IgnoreCase);

    public static void Apply(MetadataImportPreview preview, MovieAwardsPreview awards)
    {
        int? Read(string key) => int.TryParse(preview.Fields.FirstOrDefault(x => x.FieldKey == key)?.SelectedValue,
            NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : null;
        int? Sum(int? a, int? b) => a.HasValue && b.HasValue && (long)a.Value + b.Value <= int.MaxValue ? a.Value + b.Value : null;
        int? Difference(int? total, int? oscar) => total.HasValue && oscar.HasValue && total.Value >= oscar.Value ? total.Value - oscar.Value : null;
        void Update(string key, int? count, int? received = null)
        {
            var field = preview.Fields.FirstOrDefault(x => x.FieldKey == key);
            if (field is null) return;
            field.ReceivedAwardCount = received;
            if (!count.HasValue || field.IsUserLocked) return;
            var value = count.Value.ToString(CultureInfo.InvariantCulture);
            field.Candidates.RemoveAll(x => x.Provider == "IMDb");
            field.Candidates.Add(new MetadataFieldCandidate("IMDb", value, awards.ImdbId));
            field.SelectedProvider = "IMDb";
            field.SelectedValue = value;
        }
        var wins = awards.Wins ?? Read("TotalWins") ?? Sum(Read("OscarWins"), Read("OtherAwardWins"));
        var nominations = awards.Nominations ?? Read("TotalNominations") ?? Sum(Read("OscarNominations"), Read("OtherAwardNominations"));
        var winRows = awards.Items.Where(x => x.IsWinner == true).ToArray();
        var nominationRows = awards.Items.Where(x => x.IsWinner == false).ToArray();
        var oscarWinRows = winRows.Count(IsOscar);
        var oscarNominationRows = nominationRows.Count(IsOscar);
        // Only infer the split if the corresponding published total matches the fetched distinct rows.
        // A partial list must never turn an unknown global count into zero.
        var oscarWins = awards.OscarWins ?? Read("OscarWins");
        var oscarNominations = awards.OscarNominations ?? Read("OscarNominations");
        if (oscarWins is null && wins == winRows.Length && winRows.All(x => !string.IsNullOrWhiteSpace(x.AwardOrganization)))
            oscarWins = oscarWinRows;
        if (oscarNominations is null && nominations == nominationRows.Length && nominationRows.All(x => !string.IsNullOrWhiteSpace(x.AwardOrganization)))
            oscarNominations = oscarNominationRows;
        Update("TotalWins", wins);
        Update("TotalNominations", nominations);
        Update("OscarWins", oscarWins, oscarWinRows);
        Update("OscarNominations", oscarNominations, oscarNominationRows);
        Update("OtherAwardWins", Difference(wins, oscarWins), winRows.Length - oscarWinRows);
        Update("OtherAwardNominations", Difference(nominations, oscarNominations), nominationRows.Length - oscarNominationRows);
    }
}
