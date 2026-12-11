using System.Globalization;
using System.Text;

namespace PostcodeKern;

/// <summary>Zoeken op plaats- en straatnaam zonder postcode (plaats → straat → huisnummer).</summary>
public static class Zoeken
{
    // Tabellen binnen het schema van een BAG-stand (bag_JJJJMMDDUUMM.adressen, .plaatsen, .straten)
    public const string AdressenTabel = "adressen";
    public const string PlaatsenVoorvoegsel = "plaatsen";
    public const string StratenVoorvoegsel = "straten";
    /// <summary>
    /// De landelijke straatnamenlijst (/suggest zonder plaats) is in PostgreSQL geen aparte tabel: het is de
    /// stratentabel, met een index op de zoeksleutel.
    /// </summary>
    public const string StraatnamenVoorvoegsel = "straten";

    /// <summary>Tabel binnen de stand: "bag_202612101530" + "plaatsen" → "bag_202612101530.plaatsen".</summary>
    public static string Tabel(string stand, string tabel) => $"{stand}.{tabel}";

    /// <summary>"bag_202612101530.plaatsen" → ("bag_202612101530", "plaatsen"); null als het geen geldige naam is.</summary>
    public static (string Stand, string Tabel)? Splits(string naam)
    {
        var punt = naam.IndexOf('.');
        if (punt < 0) return null;
        var (stand, tabel) = (naam[..punt], naam[(punt + 1)..]);
        return Meta.IsStand(stand) && tabel is AdressenTabel or PlaatsenVoorvoegsel or StratenVoorvoegsel ? (stand, tabel) : null;
    }

    /// <summary>
    /// Zoeksleutel: kleine letters, zonder accenten, alleen letters en cijfers met enkele spaties.
    /// "'s-Gravenhage" → "s gravenhage", "Damwâld" → "damwald", "St.-Jansstraat" → "st jansstraat".
    /// </summary>
    public static string Sleutel(string? tekst)
    {
        if (string.IsNullOrWhiteSpace(tekst)) return "";
        var sb = new StringBuilder(tekst.Length);
        var spatie = false;
        foreach (var c in tekst.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            var k = char.ToLowerInvariant(c);
            if (k is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (spatie && sb.Length > 0) sb.Append(' ');
                sb.Append(k);
                spatie = false;
            }
            else spatie = true;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Hoe goed een naam bij de zoektekst past (beide als zoeksleutel): 0 = gelijk, 1 = begint ermee,
    /// 2 = een woord begint ermee ("smeets" in "burgemeester smeetsweg"), 3 = komt erin voor, -1 = geen treffer.
    /// </summary>
    public static int Rang(string zoek, string naam)
    {
        if (zoek.Length == 0) return 1;
        if (naam == zoek) return 0;
        if (naam.StartsWith(zoek, StringComparison.Ordinal)) return 1;
        if ((" " + naam).Contains(" " + zoek, StringComparison.Ordinal)) return 2;
        return naam.Contains(zoek, StringComparison.Ordinal) ? 3 : -1;
    }
}

/// <summary>
/// Huisnummers compact als tekst: "1-23/2,25,4-10" = 1,3,…,23 en 25 en 4 t/m 10.
/// Een reeks "a-b" loopt per 1, "a-b/2" per 2 (één kant van de straat).
/// </summary>
public static class Nummers
{
    public static string Codeer(IEnumerable<int> nummers)
    {
        var n = nummers.Distinct().Order().ToArray();
        var delen = new List<string>();
        for (var i = 0; i < n.Length;)
        {
            var j = i;
            while (j + 1 < n.Length && n[j + 1] == n[j] + 1) j++;
            if (j > i) { delen.Add($"{n[i]}-{n[j]}"); i = j + 1; continue; }
            j = i;
            while (j + 1 < n.Length && n[j + 1] == n[j] + 2) j++;
            if (j >= i + 2) { delen.Add($"{n[i]}-{n[j]}/2"); i = j + 1; continue; }
            delen.Add(n[i].ToString(CultureInfo.InvariantCulture));
            i++;
        }
        return string.Join(',', delen);
    }

    public static bool Bevat(string reeks, int nummer)
    {
        foreach (var deel in reeks.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var stap = 1;
            var d = deel;
            var schuin = d.IndexOf('/');
            if (schuin > 0) { stap = int.Parse(d[(schuin + 1)..], CultureInfo.InvariantCulture); d = d[..schuin]; }
            var streep = d.IndexOf('-');
            if (streep < 0)
            {
                if (int.Parse(d, CultureInfo.InvariantCulture) == nummer) return true;
                continue;
            }
            var van = int.Parse(d[..streep], CultureInfo.InvariantCulture);
            var tot = int.Parse(d[(streep + 1)..], CultureInfo.InvariantCulture);
            if (nummer >= van && nummer <= tot && (nummer - van) % stap == 0) return true;
        }
        return false;
    }

    /// <summary>Laagste en hoogste nummer in een reeks.</summary>
    public static (int Van, int Tot) Bereik(string reeks)
    {
        int van = int.MaxValue, tot = int.MinValue;
        foreach (var deel in reeks.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var d = deel.Split('/')[0].Split('-');
            van = Math.Min(van, int.Parse(d[0], CultureInfo.InvariantCulture));
            tot = Math.Max(tot, int.Parse(d[^1], CultureInfo.InvariantCulture));
        }
        return (van, tot);
    }
}

/// <summary>Een woonplaats in de plaatsentabel (sleutel = woonplaatscode).</summary>
public sealed record Plaats
{
    public required string Code { get; init; }
    /// <summary>BAG-naam.</summary>
    public required string Naam { get; init; }
    public string? Gemeente { get; init; }
    public string? GemeenteCode { get; init; }
    public string? Provincie { get; init; }
    public long Adressen { get; init; }
    public long Straten { get; init; }

}

/// <summary>
/// Een straat in de stratentabel (sleutel = woonplaatscode + zoeksleutel van de straatnaam), met per postcode de
/// huisnummers: "2513AA=1-23/2,25;2513AB=2-30/2".
/// </summary>
public sealed record Straat
{
    public required string PlaatsCode { get; init; }
    public required string Naam { get; init; }
    /// <summary>Postcode → huisnummerreeks.</summary>
    public required IReadOnlyDictionary<string, string> Postcodes { get; init; }

    public string Sleutel => Zoeken.Sleutel(Naam) is { Length: > 0 } s ? s : "_";

    public string? PostcodeVoor(int huisnummer) =>
        Postcodes.Where(p => Nummers.Bevat(p.Value, huisnummer)).Select(p => p.Key).Order(StringComparer.Ordinal).FirstOrDefault();

    public (int Van, int Tot) Bereik()
    {
        var b = Postcodes.Values.Select(Nummers.Bereik).ToList();
        return b.Count == 0 ? (0, 0) : (b.Min(x => x.Van), b.Max(x => x.Tot));
    }

    /// <summary>Alle postcodes met hun huisnummerreeks als één tekst: "2513AA=1-23/2,25;2513AB=2-30/2".</summary>
    public string NummersTekst() =>
        string.Join(';', Postcodes.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));

    public static IReadOnlyDictionary<string, string> LeesNummers(string? tekst)
    {
        var postcodes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in (tekst ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var is_ = p.IndexOf('=');
            if (is_ > 0) postcodes[p[..is_]] = p[(is_ + 1)..];
        }
        return postcodes;
    }
}
