using MovieManager.Core.Entities;

namespace MovieManager.Modules.People.ViewModels;

public sealed class PersonRow
{
    public string? ProfilePath { get; init; }
    public int Id { get; init; }
    public DateTime Added { get; init; }
    public DateTime? Born { get; init; }
    public DateTime? Died { get; init; }
    public string Birthplace { get; init; } = "—";
    public string AddedMonth => Added.ToString("yyyy-MM");
    public string BirthMonth => Born?.ToString("MM") ?? "—";
    public string BirthYear => Born?.ToString("yyyy") ?? "—";
    public string AgeBand { get { if (Born is not DateTime b) return "—"; var end = Died ?? DateTime.Today; int age = end.Year-b.Year; if (end.Date < b.Date.AddYears(Math.Max(0,age))) age--; return age < 0 ? "—" : $"{age/10*10}–{age/10*10+9}"; } }
    public string ImdbGroup => MovieManager.Localization.LocalizationService.Current.TranslateText(MissingImdbId ? "Missing IMDb ID" : "Valid IMDb ID");
    public string? Biography { get; init; }
    public string Initial => string.IsNullOrWhiteSpace(DisplayName) ? "—" : DisplayName.Trim()[0].ToString().ToUpperInvariant();
    public string PrimaryRole => Roles.Split(',')[0].Trim();
    public bool Featured => Id % 3 == 0;
    public string DisplayName { get; init; } = "";
    public string OriginalName { get; init; } = "";
    public string BirthDate { get; init; } = "—";
    public string KnownFor { get; init; } = "—";
    public int? TmdbId { get; init; }
    public string ImdbId { get; init; } = "";
    public bool MissingImdbId { get; init; }
    public string ImdbStatus => MissingImdbId ? "⚠ " + MovieManager.Localization.LocalizationService.Current.TranslateText("Missing IMDb ID") : ImdbId;

    public static bool HasValidImdbId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && System.Text.RegularExpressions.Regex.IsMatch(id.Trim(), @"^nm[0-9]{7,}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    public int CreditCount { get; init; }
    public int MovieCount { get; init; }
    public string Roles { get; init; } = "—";

    public static PersonRow From(Person person) => new()
    {
        Id = person.Id,
        Added = person.CreatedUtc, Born = person.BirthDate, Died = person.DeathDate, Birthplace = person.PlaceOfBirth ?? "—",
        ProfilePath = person.ProfilePath,
        Biography = MovieManager.Localization.LocalizationService.Current.Language == "fa" && !string.IsNullOrWhiteSpace(person.BiographyLocalized) ? person.BiographyLocalized : person.Biography,
        DisplayName = string.IsNullOrWhiteSpace(person.NameLocalized) ? person.Name : person.NameLocalized,
        OriginalName = person.Name,
        BirthDate = person.BirthDate?.ToString("yyyy-MM-dd") ?? "—",
        KnownFor = string.Join(", ", person.MovieCredits.Select(x => x.CreditType)
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x => x)),
        TmdbId = person.TmdbId,
        ImdbId = person.ImdbId?.Trim() ?? "",
        MissingImdbId = !HasValidImdbId(person.ImdbId),
        CreditCount = person.MovieCredits.Count,
        MovieCount = person.MovieCredits.Select(x => x.MovieId).Distinct().Count(),
        Roles = person.MovieCredits.Count == 0 ? "—" :
            string.Join(", ", person.MovieCredits.Select(x => x.CreditType).Distinct().OrderBy(x => x))
    };
}
