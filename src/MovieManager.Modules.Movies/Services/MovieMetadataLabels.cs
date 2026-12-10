using System.Globalization;
using System.Text.Json;
using MovieManager.Localization;

namespace MovieManager.Modules.Movies.Services;

/// <summary>Localized display labels; persisted genre names, ISO codes and status keys stay invariant.</summary>
public static class MovieMetadataLabels
{
    public static string Language => LocalizationService.Current.Language;
    public static bool IsPersian => Language.Equals("fa", StringComparison.OrdinalIgnoreCase);

    private static readonly (string Key, string Fa, string De, string Fr, string Es, string Ar)[] Genres =
    [
        ("Action", "اکشن", "Action", "Action", "Acción", "أكشن"),
        ("Adventure", "ماجراجویی", "Abenteuer", "Aventure", "Aventura", "مغامرة"),
        ("Animation", "انیمیشن", "Animation", "Animation", "Animación", "رسوم متحركة"),
        ("Comedy", "کمدی", "Komödie", "Comédie", "Comedia", "كوميديا"),
        ("Crime", "جنایی", "Krimi", "Policier", "Crimen", "جريمة"),
        ("Documentary", "مستند", "Dokumentarfilm", "Documentaire", "Documental", "وثائقي"),
        ("Drama", "درام", "Drama", "Drame", "Drama", "دراما"),
        ("Family", "خانوادگی", "Familie", "Familial", "Familiar", "عائلي"),
        ("Fantasy", "فانتزی", "Fantasy", "Fantastique", "Fantasía", "فانتازيا"),
        ("History", "تاریخی", "Historie", "Histoire", "Historia", "تاريخ"),
        ("Horror", "ترسناک", "Horror", "Horreur", "Terror", "رعب"),
        ("Music", "موسیقی", "Musik", "Musique", "Música", "موسيقى"),
        ("Mystery", "معمایی", "Mystery", "Mystère", "Misterio", "غموض"),
        ("Romance", "عاشقانه", "Romantik", "Romance", "Romance", "رومانسية"),
        ("Science Fiction", "علمی‌تخیلی", "Science-Fiction", "Science-fiction", "Ciencia ficción", "خيال علمي"),
        ("TV Movie", "فیلم تلویزیونی", "Fernsehfilm", "Téléfilm", "Película de TV", "فيلم تلفزيوني"),
        ("Thriller", "هیجان‌انگیز", "Thriller", "Thriller", "Suspense", "إثارة"),
        ("War", "جنگی", "Krieg", "Guerre", "Bélica", "حرب"),
        ("Western", "وسترن", "Western", "Western", "Wéstern", "غربي"),
        ("Biography", "زندگی‌نامه", "Biografie", "Biographie", "Biografía", "سيرة ذاتية"),
        ("Sport", "ورزشی", "Sport", "Sport", "Deportes", "رياضة"),
        ("Musical", "موزیکال", "Musical", "Comédie musicale", "Musical", "موسيقي"),
        ("Film-Noir", "نوآر", "Film noir", "Film noir", "Cine negro", "فيلم نوار"),
        ("Short", "کوتاه", "Kurzfilm", "Court métrage", "Cortometraje", "قصير"),
        ("Reality-TV", "واقع‌نما", "Reality-TV", "Téléréalité", "Telerrealidad", "تلفزيون الواقع")
    ];

    public static IReadOnlyList<string> AvailableGenres => Genres.Select(g => g.Key).ToArray();

    public static string CanonicalGenre(string value)
    {
        var term = value.Trim();
        foreach (var g in Genres)
            if (new[] { g.Key, g.Fa, g.De, g.Fr, g.Es, g.Ar }.Any(x => string.Equals(x, term, StringComparison.OrdinalIgnoreCase)))
                return g.Key;
        return term;
    }

    public static string Genre(string value)
    {
        var canonical = CanonicalGenre(value);
        foreach (var g in Genres)
            if (string.Equals(g.Key, canonical, StringComparison.OrdinalIgnoreCase))
                return Language switch { "fa" => g.Fa, "de" => g.De, "fr" => g.Fr, "es" => g.Es, "ar" => g.Ar, _ => g.Key };
        return value;
    }

    public static string GenresFromJson(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        try
        {
            using var doc = JsonDocument.Parse(value);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                return string.Join(IsPersian ? "، " : ", ", doc.RootElement.EnumerateArray()
                    .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() :
                        x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out var n) ? n.GetString() : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => Genre(x!)));
        }
        catch (JsonException) { }
        return string.Join(IsPersian ? "، " : ", ", value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Genre));
    }

    public static string WatchStatus(string? value) => (Language, value) switch
    {
        ("fa", "PlanToWatch") => "برای تماشا", ("fa", "Watching") => "در حال تماشا", ("fa", "Watched") => "تماشا شده", ("fa", "Dropped") => "کنار گذاشته شده",
        ("de", "PlanToWatch") => "Merkliste", ("de", "Watching") => "Wird angesehen", ("de", "Watched") => "Angesehen", ("de", "Dropped") => "Abgebrochen",
        ("fr", "PlanToWatch") => "À voir", ("fr", "Watching") => "En cours", ("fr", "Watched") => "Vu", ("fr", "Dropped") => "Abandonné",
        ("es", "PlanToWatch") => "Por ver", ("es", "Watching") => "Viendo", ("es", "Watched") => "Visto", ("es", "Dropped") => "Abandonado",
        ("ar", "PlanToWatch") => "للمشاهدة", ("ar", "Watching") => "قيد المشاهدة", ("ar", "Watched") => "تمت المشاهدة", ("ar", "Dropped") => "متروك",
        ("fa","ForDownloading")=>"برای دانلود",        
        (_, "PlanToWatch") => "Plan to watch", (_, "Watching") => "Watching", (_, "Watched") => "Watched", (_, "Dropped") => "Dropped",

        _ => value ?? "—"
    };

    public static string Country(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "—";
        var key = code.Trim().ToUpperInvariant();
        if (IsPersian && PersianCountries.TryGetValue(key, out var fa)) return fa;
        try
        {
            var region = new RegionInfo(key);
            return Language == "en" ? region.EnglishName : region.DisplayName;
        }
        catch { return key; }
    }

    public static string Countries(string? codes) => string.IsNullOrWhiteSpace(codes) ? "—" :
        string.Join(IsPersian ? "، " : ", ", codes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Country));

    private static readonly Dictionary<string, string> PersianCountries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["US"]="ایالات متحده", ["GB"]="بریتانیا", ["IR"]="ایران", ["FR"]="فرانسه", ["DE"]="آلمان", ["IT"]="ایتالیا", ["ES"]="اسپانیا",
        ["CA"]="کانادا", ["AU"]="استرالیا", ["JP"]="ژاپن", ["KR"]="کره جنوبی", ["CN"]="چین", ["IN"]="هند", ["RU"]="روسیه",
        ["BR"]="برزیل", ["MX"]="مکزیک", ["TR"]="ترکیه", ["SE"]="سوئد", ["NO"]="نروژ", ["DK"]="دانمارک", ["NL"]="هلند",
        ["BE"]="بلژیک", ["CH"]="سوئیس", ["AT"]="اتریش", ["NZ"]="نیوزیلند", ["IE"]="ایرلند", ["PL"]="لهستان", ["RO"]="رومانی", ["AR"]="آرژانتین", ["EG"]="مصر", ["ZA"]="آفریقای جنوبی"
    };

    public static string LanguageName(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "—";
        var key = code.Trim().ToLowerInvariant();
        if (IsPersian && PersianLanguages.TryGetValue(key, out var persian)) return persian;
        try { return CultureInfo.GetCultureInfo(key).NativeName; }
        catch { return key; }
    }

    private static readonly Dictionary<string, string> PersianLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"]="انگلیسی", ["fa"]="فارسی", ["fr"]="فرانسوی", ["de"]="آلمانی", ["es"]="اسپانیایی", ["it"]="ایتالیایی", ["ja"]="ژاپنی", ["ko"]="کره‌ای", ["zh"]="چینی", ["ar"]="عربی", ["hi"]="هندی", ["ru"]="روسی", ["pt"]="پرتغالی", ["tr"]="ترکی", ["nl"]="هلندی", ["sv"]="سوئدی", ["he"]="عبری", ["la"]="لاتین", ["pl"]="لهستانی"
    };
}
