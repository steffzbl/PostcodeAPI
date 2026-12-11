using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PostcodeKern;

/// <summary>Een te downloaden bestand: een vaste url (met eventueel {peildatum:…}), of de nieuwste resource van een dataset.</summary>
public sealed record BronBestandConfig
{
    public string? Url { get; init; }
    /// <summary>udata-dataset (data.public.lu, data.gouv.fr): de nieuwste resource waarvan de url eindigt op EindigtOp.</summary>
    public string? Zoek { get; init; }
    public string? EindigtOp { get; init; }
    public required string Naam { get; init; }
}

/// <summary>Een land met een officiële, gratis en landelijk volledige adressenbron (uit config/landen.json).</summary>
public sealed record Land
{
    /// <summary>ISO 3166-1 alpha-2, kleine letters (nl, be, …): ook het voorvoegsel van de schema's.</summary>
    public required string Code { get; init; }
    /// <summary>Naam per taalcode (nl, en, …).</summary>
    public required IReadOnlyDictionary<string, string> Namen { get; init; }
    public required string Bron { get; init; }
    public required string BronUrl { get; init; }
    public required string Licentie { get; init; }
    /// <summary>Welke lezer de bestanden inleest (nl-bag, be-openaddress, fr-ban, …).</summary>
    public required string Lezer { get; init; }
    /// <summary>Postcodeformaat: "4" of "5" cijfers, "nl" (1234AB) of "pl" (00-950).</summary>
    public required string Postcode { get; init; }
    public string? PostcodeVoorvoegsel { get; init; }
    public required IReadOnlyList<BronBestandConfig> Bestanden { get; init; }
    /// <summary>Indicatie voor het beheer (download en database), in bytes.</summary>
    public long DownloadGrootte { get; init; }
    public long DatabaseGrootte { get; init; }
    /// <summary>Minder adressen dan dit na het laden = verdacht: de nieuwe stand wordt niet actief.</summary>
    public long MinAantal { get; init; }
    public string? Voorbeeld { get; init; }

    /// <summary>Naam in de gevraagde taal; anders Engels, Nederlands of de code.</summary>
    public string Naam(string? taal) =>
        taal is not null && Namen.TryGetValue(taal, out var n) ? n
        : Namen.TryGetValue("en", out var en) ? en : Namen.TryGetValue("nl", out var nl) ? nl : Code.ToUpperInvariant();

    /// <summary>Postcode in de vorm waarin hij is opgeslagen, of null als hij niet geldig is.</summary>
    public string? NormaliseerPostcode(string? invoer)
    {
        if (string.IsNullOrWhiteSpace(invoer) || invoer.Length > 16) return null;
        var s = invoer.Trim();
        return Postcode switch
        {
            "nl" => Sleutels.Postcode(s),
            "pl" => Landen.PoolsePostcode(s),
            "4" => Landen.Cijfers(s, 4, PostcodeVoorvoegsel),
            "5" => Landen.Cijfers(s, 5, PostcodeVoorvoegsel),
            _ => null,
        };
    }
}

/// <summary>
/// De ondersteunde landen, uit config/landen.json naast de app, of uit een eigen versie in de map POSTCODEAPI_CONFIG
/// (standaard /config). Nederland gebruikt de eigen BAG-opbouw (schema's bag_…); de andere landen de algemene (xx_…).
/// </summary>
public static partial class Landen
{
    public const string Nederland = "nl";
    public const string Bestand = "landen.json";

    private static readonly Lazy<IReadOnlyList<Land>> Geladen = new(() => Lees(Pad()));

    public static IReadOnlyList<Land> Alle => Geladen.Value;

    /// <summary>Map met eigen configuratie (landen.json, talen/*.json); standaard /config.</summary>
    public static string ConfigMap() =>
        Environment.GetEnvironmentVariable("POSTCODEAPI_CONFIG") is { Length: > 0 } m ? m : "/config";

    private static string Pad()
    {
        var eigen = Path.Combine(ConfigMap(), Bestand);
        return File.Exists(eigen) ? eigen : Path.Combine(AppContext.BaseDirectory, "config", Bestand);
    }

    private static readonly JsonSerializerOptions Opties = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private sealed record Bestandsinhoud([property: JsonPropertyName("landen")] List<Land> Landen);

    /// <summary>Leest en controleert een landenbestand; een fout geeft een duidelijke melding bij de start.</summary>
    public static IReadOnlyList<Land> Lees(string pad)
    {
        var inhoud = JsonSerializer.Deserialize<Bestandsinhoud>(File.ReadAllText(pad), Opties)
                     ?? throw new InvalidDataException($"{pad} is leeg.");
        var codes = new HashSet<string>();
        foreach (var l in inhoud.Landen)
        {
            if (!CodePatroon().IsMatch(l.Code)) throw new InvalidDataException($"{pad}: ongeldige landcode '{l.Code}' (twee kleine letters).");
            if (!codes.Add(l.Code)) throw new InvalidDataException($"{pad}: land '{l.Code}' staat er twee keer in.");
            if (l.Postcode is not ("4" or "5" or "nl" or "pl")) throw new InvalidDataException($"{pad}: land '{l.Code}': postcode moet 4, 5, nl of pl zijn.");
            if (l.Bestanden.Count == 0 || l.Bestanden.Any(b => (b.Url is null) == (b.Zoek is null) || !VeiligeNaam(b.Naam)))
                throw new InvalidDataException($"{pad}: land '{l.Code}': elk bestand heeft een naam en óf een url óf zoek.");
            if (l.Bestanden.Any(b => !(b.Url ?? b.Zoek)!.StartsWith("https://", StringComparison.Ordinal)))
                throw new InvalidDataException($"{pad}: land '{l.Code}': alleen https-adressen.");
        }
        return inhoud.Landen;
    }

    private static bool VeiligeNaam(string naam) =>
        naam.Length is > 0 and <= 100 && naam.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') && !naam.StartsWith('.');

    public static Land? Zoek(string? code) =>
        code is null ? null : Alle.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

    public static bool IsLand(string? code) => Zoek(code) is not null;

    public static bool IsAnderLand(string? code) => code != Nederland && Alle.Any(l => l.Code == code);

    /// <summary>Schema van een stand van een ander land dan Nederland: be_202612111530.</summary>
    public static string NieuweStand(string land, DateTimeOffset tijd) =>
        IsAnderLand(land) ? $"{land}_{tijd.UtcDateTime:yyyyMMddHHmm}" : throw new ArgumentException($"Onbekend land '{land}'.");

    /// <summary>Alleen schemanamen xx_JJJJMMDDUUMM (niet nl: dat is bag_…) komen in SQL terecht.</summary>
    public static bool IsStand(string? naam) => naam is not null && StandPatroon().IsMatch(naam) && naam[..2] != Nederland;

    [GeneratedRegex("^[a-z]{2}_[0-9]{12}$")]
    private static partial Regex StandPatroon();

    [GeneratedRegex("^[a-z]{2}$")]
    private static partial Regex CodePatroon();

    // ---- Postcodes: alleen cijfers (met optioneel landvoorvoegsel zoals L-1234, F-75001, CZ-110 00)

    internal static string? Cijfers(string s, int aantal, string? voorvoegsel)
    {
        s = s.ToUpperInvariant();
        if (voorvoegsel is { Length: > 0 })
        {
            if (s.StartsWith(voorvoegsel + "-", StringComparison.Ordinal)) s = s[(voorvoegsel.Length + 1)..];
            else if (s.StartsWith(voorvoegsel, StringComparison.Ordinal) && s.Length > voorvoegsel.Length && char.IsAsciiDigit(s[voorvoegsel.Length]))
                s = s[voorvoegsel.Length..];
        }
        s = s.Replace(" ", "");
        return s.Length == aantal && s.All(char.IsAsciiDigit) ? s : null;
    }

    /// <summary>Poolse postcode: "00-950" (ook "00950" of "PL-00-950").</summary>
    internal static string? PoolsePostcode(string s)
    {
        s = s.ToUpperInvariant().Replace(" ", "");
        if (s.StartsWith("PL-", StringComparison.Ordinal)) s = s[3..];
        if (s.Length == 5 && s.All(char.IsAsciiDigit)) s = s[..2] + "-" + s[2..];
        return s.Length == 6 && s[2] == '-' && s.Remove(2, 1).All(char.IsAsciiDigit) ? s : null;
    }
}
