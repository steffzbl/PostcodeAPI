using System.Text.RegularExpressions;
using PostcodeKern;

namespace PostcodeApi;

/// <summary>
/// Antwoord van GET /{country}/postcode/{postcode}/{houseNumber}[/{houseNumberAddition}] voor andere landen dan
/// Nederland. De eerste vijf velden zijn dezelfde als bij Nederland; province is de regio (gewest, departement,
/// deelstaat, woiwodschap) als de bron die heeft.
/// </summary>
public sealed record LandAdresAntwoord
{
    public required string Street { get; init; }
    public required int HouseNumber { get; init; }
    public required string? HouseNumberAddition { get; init; }
    public required string City { get; init; }
    public required string? Province { get; init; }

    public required string Postcode { get; init; }
    public required string Country { get; init; }
    /// <summary>Het huisnummer zoals het land het schrijft: "12 bis", "1234/12a", "475 bte 3".</summary>
    public required string? HouseNumberText { get; init; }
    public required string? StreetAlternative { get; init; }
    public required string? CityAlternative { get; init; }
    public required string? Municipality { get; init; }
    public required IReadOnlyList<string> HouseNumberAdditions { get; init; }
    public required double? Latitude { get; init; }
    public required double? Longitude { get; init; }
}

public sealed record LandSuggestieAntwoord
{
    public required string Type { get; init; }
    public required string Label { get; init; }
    public required string Country { get; init; }
    public string? Street { get; init; }
    public int? HouseNumber { get; init; }
    public string? HouseNumberAddition { get; init; }
    public string? HouseNumberText { get; init; }
    public string? Postcode { get; init; }
    public string? City { get; init; }
    public string? CityAlternative { get; init; }
    public string? Municipality { get; init; }
    public string? Province { get; init; }
}

public sealed record LandPlaatsAntwoord(string City, string? CityAlternative, string? Municipality, string? Province, string Country);

public sealed record LandAntwoord(string Code, string Name, bool Loaded, long Count, string? SourceDate, DateTimeOffset? LoadedAt, string Source,
    string License, string? Example);

/// <summary>Het land bestaat niet in landen.json of is (nog) niet geladen.</summary>
public sealed class LandOnbekendException(string melding) : Exception(melding);

/// <summary>Opzoeken en zoeken in andere landen (en de lijst van landen, inclusief Nederland).</summary>
public sealed partial class LandService(ILandAdresBron bron, IAdresBron nl)
{
    [GeneratedRegex(@"^[\p{L}\p{N} ./-]{0,20}$")]
    private static partial Regex ToevoegingPatroon();

    public async Task<IReadOnlyList<LandAntwoord>> LandenAsync(string taal, CancellationToken ct)
    {
        var standen = await bron.StandenAsync(ct);
        Meta? nlMeta = null;
        try { nlMeta = await nl.HaalMetaAsync(ct); }
        catch (GeenDataException) { }
        return Landen.Alle.Select(l =>
        {
            if (l.Code == Landen.Nederland)
                return new LandAntwoord(l.Code, l.Naam(taal), nlMeta is not null, nlMeta?.Aantal ?? 0, nlMeta?.BronDatum, nlMeta?.GeladenOp, l.Bron, l.Licentie, l.Voorbeeld);
            var s = standen.FirstOrDefault(x => x.Land == l.Code);
            return new LandAntwoord(l.Code, l.Naam(taal), s is not null, s?.Aantal ?? 0, s?.BronDatum, s?.GeladenOp, l.Bron, l.Licentie, l.Voorbeeld);
        }).ToList();
    }

    private async Task<(Land Land, LandStand Stand)> StandAsync(string? code, CancellationToken ct)
    {
        var land = Landen.Zoek(code);
        if (land is null || land.Code == Landen.Nederland) throw new LandOnbekendException("Country not supported");
        var stand = (await bron.StandenAsync(ct)).FirstOrDefault(s => s.Land == land.Code) ?? throw new LandOnbekendException("Country not loaded");
        return (land, stand);
    }

    public async Task<StatusAntwoord> StatusAsync(string code, CancellationToken ct)
    {
        var (_, s) = await StandAsync(code, ct);
        return new StatusAntwoord(s.Stand, s.BronDatum, s.Aantal, s.GeladenOp);
    }

    public async Task<LandAdresAntwoord?> ZoekAsync(string code, string? postcode, string? huisnummer, string? toevoeging, CancellationToken ct)
    {
        var (land, stand) = await StandAsync(code, ct);
        var pc = land.NormaliseerPostcode(postcode);
        var nr = HuisnummerTekst.Splits(huisnummer);
        if (pc is null || nr is null || !ToevoegingPatroon().IsMatch(toevoeging ?? "")) throw new ValidatieException();
        // "12a" als huisnummer mag ook: dan is "a" de toevoeging
        var gevraagd = HuisnummerTekst.Vergelijk(HuisnummerTekst.Samen(nr.Value.Achter, toevoeging));

        var rijen = (await bron.HaalAsync(stand.Stand, pc, nr.Value.Nummer, ct))
            .OrderBy(a => a.Huisnummer == nr.Value.Nummer ? 0 : 1)                          // het hoofdnummer vóór het tweede nummer
            .ThenBy(a => HuisnummerTekst.Vergelijk(a.Toevoeging), StringComparer.Ordinal)
            .ToList();
        if (rijen.Count == 0) return null;
        var gevonden = rijen.FirstOrDefault(a => HuisnummerTekst.Vergelijk(a.Toevoeging) == gevraagd);
        var basis = gevonden ?? rijen[0];
        return new LandAdresAntwoord
        {
            Street = basis.Straat,
            HouseNumber = basis.Huisnummer,
            HouseNumberAddition = gevonden?.Toevoeging,
            City = basis.Plaats,
            Province = basis.Regio,
            Postcode = basis.Postcode,
            Country = land.Code.ToUpperInvariant(),
            HouseNumberText = gevonden?.NummerTekst,
            StreetAlternative = basis.StraatAlt,
            CityAlternative = basis.PlaatsAlt,
            Municipality = basis.Gemeente,
            HouseNumberAdditions = rijen.Where(a => a.Huisnummer == basis.Huisnummer).Select(a => a.Toevoeging).Distinct().ToList(),
            Latitude = gevonden?.Lat ?? basis.Lat,
            Longitude = gevonden?.Lon ?? basis.Lon,
        };
    }

    public async Task<IReadOnlyList<LandPlaatsAntwoord>> PlaatsenAsync(string code, string? q, string? aantal, CancellationToken ct)
    {
        var (land, stand) = await StandAsync(code, ct);
        var zoek = Zoeken.Sleutel(q);
        if (zoek.Length == 0 || q!.Length > 100) throw new ValidatieException("Invalid search text");
        return (await ZoekPlaatsen(stand, zoek, Limiet(aantal), ct)).Select(p => Plaats(p, land)).ToList();
    }

    private async Task<IEnumerable<LandPlaats>> ZoekPlaatsen(LandStand stand, string zoek, int max, CancellationToken ct) =>
        (await bron.PlaatsenAsync(stand.Stand, ct))
            .Select(p => (p, Rang: Beste(Zoeken.Rang(zoek, p.Sleutel), p.Alt is null ? -1 : Zoeken.Rang(zoek, Zoeken.Sleutel(p.Alt)))))
            .Where(x => x.Rang >= 0)
            .OrderBy(x => x.Rang).ThenByDescending(x => x.p.Adressen).ThenBy(x => x.p.Naam, StringComparer.Ordinal)
            .Take(max)
            .Select(x => x.p);

    private static int Beste(int a, int b) => a < 0 ? b : b < 0 ? a : Math.Min(a, b);

    /// <summary>
    /// Eén zoekveld: herkent een postcode, een huisnummer (met toevoeging) en een plaatsnaam aan het begin of eind; de
    /// rest is de straat. Geeft adressen (met huisnummer), straten (zonder) of plaatsen (alleen een plaatsnaam).
    /// </summary>
    public async Task<IReadOnlyList<LandSuggestieAntwoord>> SuggestAsync(string code, string? q, string? aantal, CancellationToken ct)
    {
        var (land, stand) = await StandAsync(code, ct);
        if (string.IsNullOrWhiteSpace(q) || q.Length > 200) throw new ValidatieException("Invalid search text");
        var max = Limiet(aantal);
        var woorden = q.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        // Postcode (ook in twee delen: "110 00", "00 950")
        string? postcode = null;
        for (var i = 0; i < woorden.Count && postcode is null; i++)
        {
            if (i + 1 < woorden.Count && land.NormaliseerPostcode(woorden[i] + woorden[i + 1]) is { } twee && !land.Postcode.StartsWith('4'))
            {
                postcode = twee;
                woorden.RemoveRange(i, 2);
            }
            else if (land.NormaliseerPostcode(woorden[i]) is { } pc && (i == 0 || woorden.Count(IsNummer) > 1 || !IsNummer(woorden[i])))
            {
                postcode = pc;
                woorden.RemoveAt(i);
            }
        }
        // Huisnummer: het laatste woord dat met een cijfer begint
        (int Nummer, string Achter)? nummer = null;
        var n = woorden.FindLastIndex(IsNummer);
        if (n >= 0)
        {
            nummer = HuisnummerTekst.Splits(woorden[n]);
            woorden.RemoveAt(n);
        }

        // Plaats aan het eind of het begin (langste eerst)
        var plaatsen = await bron.PlaatsenAsync(stand.Stand, ct);
        LandPlaats? plaats = null;
        for (var lengte = Math.Min(4, woorden.Count); lengte >= 1 && plaats is null; lengte--)
        {
            foreach (var (van, eind) in new[] { (woorden.Count - lengte, true), (0, false) })
            {
                var sleutel = Zoeken.Sleutel(string.Join(' ', woorden.Skip(van).Take(lengte)));
                plaats = plaatsen.Where(p => p.Sleutel == sleutel || (p.Alt is not null && Zoeken.Sleutel(p.Alt) == sleutel))
                    .OrderByDescending(p => p.Adressen).FirstOrDefault();
                // Een plaats is alleen het hele zoekveld als er geen huisnummer of postcode bij staat
                if (plaats is not null && (woorden.Count > lengte || nummer is null && postcode is null || lengte == woorden.Count))
                {
                    woorden.RemoveRange(van, lengte);
                    break;
                }
                plaats = null;
                if (!eind) break;
            }
        }
        var straat = Zoeken.Sleutel(string.Join(' ', woorden));

        IReadOnlyList<LandAdres> adressen;
        if (straat.Length > 0)
            adressen = await bron.ZoekAsync(stand.Stand, straat, plaats?.Sleutel, postcode, nummer?.Nummer, max * 3, ct);
        else if (postcode is not null && nummer is not null)
            adressen = await bron.HaalAsync(stand.Stand, postcode, nummer.Value.Nummer, ct);
        else if (plaats is not null || postcode is null)
        {
            // Alleen een plaatsnaam (of iets dat erop lijkt)
            var zoek = plaats?.Sleutel ?? Zoeken.Sleutel(q);
            return (await ZoekPlaatsen(stand, zoek, max, ct)).Select(p => new LandSuggestieAntwoord
            {
                Type = "city", Label = p.Naam + (p.Regio is null ? "" : $" ({p.Regio})"), Country = land.Code.ToUpperInvariant(),
                City = p.Naam, CityAlternative = p.Alt, Municipality = p.Gemeente, Province = p.Regio,
            }).ToList();
        }
        else adressen = [];

        if (nummer is { } nr)
        {
            var gevraagd = HuisnummerTekst.Vergelijk(nr.Achter);
            return adressen
                .OrderBy(a => gevraagd.Length > 0 && HuisnummerTekst.Vergelijk(a.Toevoeging) != gevraagd ? 1 : 0)
                .ThenBy(a => a.Huisnummer == nr.Nummer ? 0 : 1)
                .Take(max)
                .Select(a => new LandSuggestieAntwoord
                {
                    Type = "address", Label = $"{a.Straat} {a.NummerTekst}, {a.Postcode} {a.Plaats}", Country = land.Code.ToUpperInvariant(),
                    Street = a.Straat, HouseNumber = a.Huisnummer, HouseNumberAddition = a.Toevoeging, HouseNumberText = a.NummerTekst,
                    Postcode = a.Postcode, City = a.Plaats, CityAlternative = a.PlaatsAlt, Municipality = a.Gemeente, Province = a.Regio,
                }).ToList();
        }
        return adressen.Take(max).Select(a => new LandSuggestieAntwoord
        {
            Type = "street", Label = $"{a.Straat}, {a.Postcode} {a.Plaats}", Country = land.Code.ToUpperInvariant(),
            Street = a.Straat, Postcode = a.Postcode, City = a.Plaats, CityAlternative = a.PlaatsAlt, Municipality = a.Gemeente, Province = a.Regio,
        }).ToList();
    }

    private static bool IsNummer(string w) => w.Length > 0 && char.IsAsciiDigit(w[0]);

    private static LandPlaatsAntwoord Plaats(LandPlaats p, Land land) => new(p.Naam, p.Alt, p.Gemeente, p.Regio, land.Code.ToUpperInvariant());

    private static int Limiet(string? aantal) =>
        aantal is null ? 10 : int.TryParse(aantal, out var n) && n is >= 1 and <= 25 ? n : throw new ValidatieException("Invalid limit");
}
