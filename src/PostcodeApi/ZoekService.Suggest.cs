using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using PostcodeKern;

namespace PostcodeApi;

/// <summary>
/// Zoeken in één veld (GET /suggest?q=…): de gebruiker typt een adres zoals hij het kent, in willekeurige volgorde.
///
///   "binnenhof 1 den haag", "den haag binnenhof 1", "2513aa 1", "bergum hoofdstr 12", "kerkstraat", "den ha"
///
/// Herkenning:
///   1. een postcode (2513AA of 2513 AA)                → opzoeken op postcode (+ huisnummer)
///   2. het laatste losse nummer, met toevoeging (12, 12a, 12-2) → huisnummer
///   3. de overige woorden: een plaatsnaam aan het begin of eind (ook Den Haag, Bergum/Burgum; aan het eind ook
///      half getypt) en de rest als straatnaam binnen die plaats. Zonder plaats: straten in heel Nederland waarvan de
///      naam met de tekst begint (grootste plaats eerst).
/// Met huisnummer: alleen straten waar dat nummer bestaat, als adres. Zonder: straten (en plaatsen) als suggestie.
/// </summary>
public sealed partial class ZoekService
{
    private const int MaxLandelijk = 200;

    private sealed record Treffer(PlaatsInfo Plaats, string Sleutel, string Naam, int Rang, int PlaatsScore);

    public async Task<IReadOnlyList<SuggestieAntwoord>> SuggestAsync(string? q, string? aantal, CancellationToken ct)
    {
        var max = Aantal(aantal);
        var tekst = Plat(q);
        if (tekst.Trim().Length == 0 || tekst.Length > 120) throw new ValidatieException("Invalid search text");

        string? postcode = null;
        var pc = PostcodeInTekst().Match(tekst);
        if (pc.Success)
        {
            postcode = (pc.Groups[1].Value + pc.Groups[2].Value).ToUpperInvariant();
            tekst = tekst.Remove(pc.Index, pc.Length);
        }

        int? nr = null;
        string? toevoeging = null;
        var nummers = NummerInTekst().Matches(tekst);
        if (nummers.Count > 0)
        {
            var m = nummers[^1];
            if (int.TryParse(m.Groups[1].Value, out var n) && n is >= 1 and <= 99999)
            {
                nr = n;
                var delen = new[] { m.Groups[2].Value, m.Groups[3].Value }.Where(d => d.Length > 0).ToArray();
                toevoeging = delen.Length == 0 ? null : string.Join(' ', delen).ToUpperInvariant();
                tekst = tekst.Remove(m.Index, m.Length);
            }
        }

        if (postcode is not null) return await OpPostcode(postcode, nr, toevoeging, ct);

        var woorden = Zoeken.Sleutel(tekst).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (woorden.Length == 0) return [];
        var plaatsen = await Plaatsen(ct);
        var geheel = string.Join(' ', woorden);
        var treffers = await StraatTreffers(woorden, plaatsen, ct);

        if (nr is not null)
        {
            var adressen = new List<SuggestieAntwoord>();
            foreach (var t in treffers.Take(max * 3))
            {
                var straat = await StraatIn(t.Plaats.Bag.Code, t.Sleutel, ct);
                if (straat?.PostcodeVoor(nr.Value) is not { } gevonden) continue;
                adressen.Add(Suggestie("address", t.Plaats, t.Naam, nr, toevoeging, gevonden));
                if (adressen.Count >= max) break;
            }
            if (adressen.Count > 0) return adressen;
        }

        var lijst = new List<SuggestieAntwoord>();
        if (nr is null)
            lijst.AddRange(plaatsen
                .Select(p => (p, rang: Beste(Zoeken.Rang(geheel, p.SleutelNaam), p.SleutelAlternatief is null ? -1 : Zoeken.Rang(geheel, p.SleutelAlternatief))))
                .Where(x => x.rang is 0 or 1)
                .OrderBy(x => x.rang).ThenByDescending(x => x.p.Bag.Adressen)
                .Take(3)
                .Select(x => Suggestie("city", x.p, null, null, null, null)));
        lijst.AddRange(treffers.Select(t => Suggestie("street", t.Plaats, t.Naam, null, null, null)));
        return lijst.Take(max).ToList();
    }

    private async Task<IReadOnlyList<SuggestieAntwoord>> OpPostcode(string postcode, int? nr, string? toevoeging, CancellationToken ct)
    {
        if (nr is not null)
        {
            var adres = await adressen.ZoekAsync(postcode, nr.Value.ToString(CultureInfo.InvariantCulture), toevoeging, ct);
            if (adres is null) return [];
            var toev = adres.HouseNumberAddition is { Length: > 0 } t ? " " + t : "";
            return [new SuggestieAntwoord
            {
                Type = "address", Label = $"{adres.Street} {adres.HouseNumber}{toev}, {adres.Postcode} {adres.City}",
                Street = adres.Street, HouseNumber = adres.HouseNumber, HouseNumberAddition = adres.HouseNumberAddition ?? toevoeging,
                Postcode = adres.Postcode, City = adres.City, CityAlternative = adres.CityAlternative,
                Municipality = adres.Municipality, Province = adres.Province,
            }];
        }
        var eerste = await bron.HaalEersteAsync((await bron.HaalMetaAsync(ct)).ActieveTabel, postcode, ct);
        if (eerste is null) return [];
        var (stad, alternatief) = Roepnamen.Plaats(eerste.Woonplaats);
        return [new SuggestieAntwoord
        {
            Type = "street", Label = $"{eerste.Straat}, {postcode} {stad}", Street = eerste.Straat, Postcode = postcode,
            City = stad, CityAlternative = alternatief, CityCode = eerste.WoonplaatsCode, Municipality = eerste.Gemeente,
            Province = Roepnamen.Provincie(eerste.Provincie).Naam,
        }];
    }

    /// <summary>Straten die bij de woorden passen, de beste eerst.</summary>
    private async Task<List<Treffer>> StraatTreffers(string[] woorden, IReadOnlyList<PlaatsInfo> plaatsen, CancellationToken ct)
    {
        var n = woorden.Length;
        string Deel(int van, int tot) => string.Join(' ', woorden[van..tot]);

        // Kandidaten: plaatsnaam aan het eind of begin (exact), of half getypt aan het eind
        var kandidaten = new List<(IReadOnlyList<PlaatsInfo> Plaatsen, string Straatdeel, int Score)>();
        for (var len = 1; len <= Math.Min(4, n - 1); len++)
        {
            foreach (var (deel, rest) in new[] { (Deel(n - len, n), Deel(0, n - len)), (Deel(0, len), Deel(len, n)) })
            {
                var exact = plaatsen.Where(p => p.SleutelNaam == deel || p.SleutelAlternatief == deel).ToList();
                if (exact.Count > 0) kandidaten.Add((exact, rest, 0));
            }
            var eind = Deel(n - len, n);
            if (eind.Length >= 3)
            {
                var half = plaatsen
                    .Where(p => Zoeken.Rang(eind, p.SleutelNaam) == 1 || (p.SleutelAlternatief is not null && Zoeken.Rang(eind, p.SleutelAlternatief) == 1))
                    .OrderByDescending(p => p.Bag.Adressen).Take(3).ToList();
                if (half.Count > 0) kandidaten.Add((half, Deel(0, n - len), 1));
            }
        }

        var treffers = new Dictionary<(string, string), Treffer>();
        void Voeg(Treffer t)
        {
            var sleutel = (t.Plaats.Bag.Code, t.Sleutel);
            if (!treffers.TryGetValue(sleutel, out var oud) || (t.Rang, t.PlaatsScore).CompareTo((oud.Rang, oud.PlaatsScore)) < 0)
                treffers[sleutel] = t;
        }

        foreach (var (kandidaatPlaatsen, rest, score) in kandidaten)
            foreach (var p in kandidaatPlaatsen)
                foreach (var (sleutel, naam) in await StraatnamenIn(p.Bag.Code, ct))
                    if (Zoeken.Rang(rest, sleutel) is >= 0 and var rang)
                        Voeg(new Treffer(p, sleutel, naam, rang, score));

        // Zonder plaats: straten in heel Nederland die met de hele tekst beginnen
        var geheel = Deel(0, n);
        if (geheel.Length >= 3)
        {
            var perCode = plaatsen.ToDictionary(p => p.Bag.Code);
            foreach (var (sleutel, naam, code) in await LandelijkeStraatnamen(geheel, ct))
                if (perCode.TryGetValue(code, out var p))
                    Voeg(new Treffer(p, sleutel, naam, Zoeken.Rang(geheel, sleutel), 2));
        }

        return treffers.Values
            .OrderBy(t => t.Rang).ThenBy(t => t.PlaatsScore).ThenByDescending(t => t.Plaats.Bag.Adressen).ThenBy(t => t.Naam, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<IReadOnlyList<(string Sleutel, string Naam, string PlaatsCode)>> LandelijkeStraatnamen(string begin, CancellationToken ct)
    {
        var tabel = Zoeken.Tabel((await bron.HaalMetaAsync(ct)).ActieveTabel, Zoeken.StraatnamenVoorvoegsel);
        return await cache.GetOrCreateAsync($"straatnamen|{tabel}|{begin}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = CacheDuur;
            return await bron.HaalStraatnamenLandelijkAsync(tabel, begin, MaxLandelijk, ct);
        }) ?? [];
    }

    private static SuggestieAntwoord Suggestie(string type, PlaatsInfo p, string? straat, int? nr, string? toevoeging, string? postcode)
    {
        var label = type switch
        {
            "address" => $"{straat} {nr}{(toevoeging is null ? "" : " " + toevoeging)}, {postcode} {p.Naam}",
            "street" => $"{straat}, {p.Naam}",
            _ => $"{p.Naam}{(p.Alternatief is null ? "" : $" ({p.Alternatief})")}, gemeente {p.Bag.Gemeente}",
        };
        return new SuggestieAntwoord
        {
            Type = type, Label = label, Street = straat, HouseNumber = nr, HouseNumberAddition = toevoeging, Postcode = postcode,
            City = p.Naam, CityAlternative = p.Alternatief, CityCode = p.Bag.Code, Municipality = p.Bag.Gemeente,
            Province = Roepnamen.Provincie(p.Bag.Provincie).Naam,
        };
    }

    /// <summary>Kleine letters zonder accenten; leestekens blijven staan (nodig voor "12-2").</summary>
    private static string Plat(string? tekst)
    {
        if (string.IsNullOrEmpty(tekst)) return "";
        var sb = new StringBuilder(tekst.Length);
        foreach (var c in tekst.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    [GeneratedRegex(@"(?<![a-z0-9])([1-9][0-9]{3}) ?([a-z]{2})(?![a-z0-9])")]
    private static partial Regex PostcodeInTekst();

    [GeneratedRegex(@"(?<![a-z0-9])([0-9]{1,5})([a-z]{1,2})?(?:\s*-\s*([a-z0-9]{1,4}))?(?![a-z0-9])")]
    private static partial Regex NummerInTekst();
}
