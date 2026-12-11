using System.Text;

namespace PostcodeKern;

/// <summary>
/// Een adres in een ander land dan Nederland, zoals de lader het opslaat. Huisnummer is het numerieke deel; de rest
/// (huisletter, "bis", busnummer) staat in Toevoeging. NummerTekst is de schrijfwijze van het land ("1234/12a", "12 bis").
/// </summary>
public sealed record LandAdres
{
    public required string Postcode { get; init; }
    public required string Straat { get; init; }
    /// <summary>De straatnaam in een tweede taal (België: Nederlands/Frans/Duits), anders null.</summary>
    public string? StraatAlt { get; init; }
    public required int Huisnummer { get; init; }
    public string Toevoeging { get; init; } = "";
    /// <summary>Tweede nummer om op te zoeken (Tsjechië: het číslo popisné naast het číslo orientační), anders null.</summary>
    public int? Nummer2 { get; init; }
    public required string NummerTekst { get; init; }
    public required string Plaats { get; init; }
    public string? PlaatsAlt { get; init; }
    public string? Gemeente { get; init; }
    public string? Regio { get; init; }
    public double? Lat { get; init; }
    public double? Lon { get; init; }
}

/// <summary>Huisnummers uit tekst: "12a" → (12, "a"), "12 bis" → (12, "bis"), "12-14" → (12, "-14").</summary>
public static class HuisnummerTekst
{
    public static (int Nummer, string Achter)? Splits(string? tekst)
    {
        if (string.IsNullOrWhiteSpace(tekst)) return null;
        var s = tekst.Trim();
        var i = 0;
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        if (i == 0 || i > 6) return null;
        var nr = int.Parse(s.AsSpan(0, i));
        return nr is < 1 or > 999_999 ? null : (nr, s[i..].Trim());
    }

    /// <summary>Vergelijkingsvorm van een toevoeging: alleen letters en cijfers, hoofdletters ("bus 3" → "BUS3").</summary>
    public static string Vergelijk(string? toevoeging) => Sleutels.Vergelijk(toevoeging);

    /// <summary>Delen samenvoegen met één spatie, lege delen overslaan.</summary>
    public static string Samen(params string?[] delen)
    {
        var sb = new StringBuilder();
        foreach (var d in delen)
        {
            var t = d?.Trim();
            if (string.IsNullOrEmpty(t)) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(t);
        }
        return sb.ToString();
    }
}
