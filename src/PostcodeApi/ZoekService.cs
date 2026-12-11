using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using PostcodeKern;

namespace PostcodeApi;

/// <summary>
/// Zoeken zonder postcode: plaats → straat → huisnummer. Voor wie wel de plaats en straat van een adres
/// weet, maar niet de postcode. Het adres komt uiteindelijk uit dezelfde opzoeking als bij postcode +
/// huisnummer, dus het antwoord is gelijk aan GET /postcode/….
///
///   GET /places?q=berg                                  → woonplaatsen (Nederlandse naam én alternatief doorzocht)
///   GET /streets?cityCode=3594&amp;q=binn                    → straten in die woonplaats
///   GET /address?cityCode=3594&amp;street=Binnenhof&amp;houseNumber=1[&amp;houseNumberAddition=A]
///
/// Volgorde van de treffers: gelijk, begint ermee, een woord begint ermee, komt erin voor; bij plaatsen daarna de
/// grootste plaats eerst.
/// </summary>
public sealed partial class ZoekService(IAdresBron bron, AdresService adressen, IMemoryCache cache, IOptions<OpslagOptions> opties)
{
    public const int StandaardAantal = 10;
    public const int MaxAantal = 25;

    private sealed record PlaatsInfo(Plaats Bag, string Naam, string? Alternatief, string SleutelNaam, string? SleutelAlternatief);

    public async Task<IReadOnlyList<PlaatsAntwoord>> PlaatsenAsync(string? q, string? aantal, CancellationToken ct)
    {
        var zoek = Zoeken.Sleutel(q);
        if (zoek.Length == 0 || zoek.Length > 60) throw new ValidatieException("Invalid search text");
        var max = Aantal(aantal);

        return (await Plaatsen(ct))
            .Select(p => (p, rang: Beste(Zoeken.Rang(zoek, p.SleutelNaam), p.SleutelAlternatief is null ? -1 : Zoeken.Rang(zoek, p.SleutelAlternatief))))
            .Where(x => x.rang >= 0)
            .OrderBy(x => x.rang).ThenByDescending(x => x.p.Bag.Adressen).ThenBy(x => x.p.Naam, StringComparer.Ordinal)
            .Take(max)
            .Select(x => NaarAntwoord(x.p))
            .ToList();
    }

    public async Task<IReadOnlyList<StraatAntwoord>?> StratenAsync(string? cityCode, string? q, string? aantal, CancellationToken ct)
    {
        var code = PlaatsCode(cityCode);
        var zoek = Zoeken.Sleutel(q);
        if (zoek.Length > 80) throw new ValidatieException("Invalid search text");
        var max = Aantal(aantal);
        if ((await Plaatsen(ct)).All(p => p.Bag.Code != code)) return null;

        var namen = await StraatnamenIn(code, ct);

        return namen
            .Select(n => (n, rang: Zoeken.Rang(zoek, n.Sleutel)))
            .Where(x => x.rang >= 0)
            .OrderBy(x => x.rang).ThenBy(x => x.n.Naam, StringComparer.Ordinal)
            .Take(max)
            .Select(x => new StraatAntwoord { Street = x.n.Naam, CityCode = code })
            .ToList();
    }

    public async Task<AdresAntwoord?> AdresAsync(string? cityCode, string? street, string? houseNumber, string? addition, CancellationToken ct)
    {
        var code = PlaatsCode(cityCode);
        var sleutel = Zoeken.Sleutel(street);
        var nr = Sleutels.Huisnummer(houseNumber);
        if (sleutel.Length == 0 || sleutel.Length > 80 || nr is null || !Sleutels.IsGeldigeToevoeging(addition))
            throw new ValidatieException("Invalid street or housenumber");

        var straat = await StraatIn(code, sleutel, ct);
        var postcode = straat?.PostcodeVoor(nr.Value);
        return postcode is null ? null : await adressen.ZoekAsync(postcode, nr.Value.ToString(), addition, ct);
    }

    private async Task<IReadOnlyList<(string Sleutel, string Naam)>> StraatnamenIn(string code, CancellationToken ct)
    {
        var tabel = Zoeken.Tabel((await bron.HaalMetaAsync(ct)).ActieveTabel, Zoeken.StratenVoorvoegsel);
        return await cache.GetOrCreateAsync($"straten|{tabel}|{code}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = CacheDuur;
            return await bron.HaalStraatnamenAsync(tabel, code, ct);
        }) ?? [];
    }

    private async Task<Straat?> StraatIn(string code, string sleutel, CancellationToken ct)
    {
        var tabel = Zoeken.Tabel((await bron.HaalMetaAsync(ct)).ActieveTabel, Zoeken.StratenVoorvoegsel);
        return await cache.GetOrCreateAsync($"straat|{tabel}|{code}|{sleutel}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = CacheDuur;
            return await bron.HaalStraatAsync(tabel, code, sleutel, ct);
        });
    }

    private TimeSpan CacheDuur => TimeSpan.FromMinutes(Math.Max(1, opties.Value.CacheMinuten));

    private async Task<IReadOnlyList<PlaatsInfo>> Plaatsen(CancellationToken ct)
    {
        var tabel = Zoeken.Tabel((await bron.HaalMetaAsync(ct)).ActieveTabel, Zoeken.PlaatsenVoorvoegsel);
        return await cache.GetOrCreateAsync($"plaatsen|{tabel}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = CacheDuur;
            return (IReadOnlyList<PlaatsInfo>)(await bron.HaalPlaatsenAsync(tabel, ct)).Select(p =>
            {
                var (naam, alternatief) = Roepnamen.Plaats(p.Naam);
                return new PlaatsInfo(p, naam, alternatief, Zoeken.Sleutel(naam), alternatief is null ? null : Zoeken.Sleutel(alternatief));
            }).ToList();
        }) ?? [];
    }

    private static PlaatsAntwoord NaarAntwoord(PlaatsInfo p)
    {
        var (provincie, provincieAlternatief) = Roepnamen.Provincie(p.Bag.Provincie);
        return new PlaatsAntwoord
        {
            CityCode = p.Bag.Code, City = p.Naam, CityAlternative = p.Alternatief,
            Municipality = p.Bag.Gemeente, Province = provincie, ProvinceAlternative = provincieAlternatief,
        };
    }

    private static int Beste(int a, int b) => a < 0 ? b : b < 0 ? a : Math.Min(a, b);

    private static int Aantal(string? aantal)
    {
        if (string.IsNullOrEmpty(aantal)) return StandaardAantal;
        return int.TryParse(aantal, out var n) && n is >= 1 and <= MaxAantal ? n : throw new ValidatieException("Invalid limit (1-25)");
    }

    private static string PlaatsCode(string? cityCode) =>
        cityCode is not null && CodePatroon().IsMatch(cityCode) ? cityCode : throw new ValidatieException("Invalid cityCode");

    [GeneratedRegex("^[0-9]{4}$")]
    private static partial Regex CodePatroon();
}
