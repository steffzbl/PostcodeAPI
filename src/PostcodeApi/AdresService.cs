using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using PostcodeKern;

namespace PostcodeApi;

/// <summary>Ongeldige postcode, huisnummer of toevoeging.</summary>
public sealed class ValidatieException(string melding = "Invalid postcode or housenumber") : Exception(melding);

/// <summary>
/// Zoekt een adres op postcode + huisnummer (+ toevoeging), net als gangbare postcode-API's (bijv. Postcode.nl):
///   - postcode + huisnummer onbekend                → null (404)
///   - toevoeging gevraagd en gevonden               → dat adres, houseNumberAddition = die toevoeging
///   - geen toevoeging gevraagd, kaal nummer bestaat → dat adres, houseNumberAddition = ""
///   - anders (toevoeging bestaat niet, of alleen varianten met toevoeging)
///                                                   → straat/plaats van het eerste adres, houseNumberAddition = null
/// In alle gevallen geeft houseNumberAdditions de geldige toevoegingen.
/// </summary>
public sealed class AdresService(IAdresBron bron, IMemoryCache cache, IOptions<OpslagOptions> opties)
{
    private static readonly TimeSpan LeegDuur = TimeSpan.FromMinutes(5);

    public async Task<AdresAntwoord?> ZoekAsync(string? postcode, string? huisnummer, string? toevoeging, CancellationToken ct)
    {
        var pc = Sleutels.Postcode(postcode);
        var nr = Sleutels.Huisnummer(huisnummer);
        if (pc is null || nr is null || !Sleutels.IsGeldigeToevoeging(toevoeging))
            throw new ValidatieException();

        var meta = await bron.HaalMetaAsync(ct);
        var sleutel = $"{meta.ActieveTabel}|{pc}|{nr}";
        if (!cache.TryGetValue(sleutel, out IReadOnlyList<Adres>? adressen) || adressen is null)
        {
            // Kaal huisnummer eerst, dan op huisletter en toevoeging (in de RowKey komt '|' juist ná de letters)
            adressen = (await bron.HaalAsync(meta.ActieveTabel, pc, nr.Value, ct))
                .OrderBy(a => Sleutels.Vergelijk(a.Huisletter), StringComparer.Ordinal)
                .ThenBy(a => Sleutels.Vergelijk(a.Toevoeging), StringComparer.Ordinal)
                .ToList();
            cache.Set(sleutel, adressen, adressen.Count == 0 ? LeegDuur : TimeSpan.FromMinutes(Math.Max(1, opties.Value.CacheMinuten)));
        }
        if (adressen.Count == 0) return null;

        var gevraagd = Sleutels.Vergelijk(toevoeging);
        var gevonden = adressen.FirstOrDefault(a => Sleutels.Vergelijk(a.Huisletter, a.Toevoeging) == gevraagd);
        var basis = gevonden ?? adressen[0];
        var plaats = Roepnamen.Plaats(basis.Woonplaats);
        var provincie = Roepnamen.Provincie(basis.Provincie);

        return new AdresAntwoord
        {
            Street = basis.Straat,
            HouseNumber = basis.Huisnummer,
            HouseNumberAddition = gevonden is null ? null : Sleutels.Toevoeging(gevonden.Huisletter, gevonden.Toevoeging),
            City = plaats.Naam,
            Province = provincie.Naam,
            Postcode = basis.Postcode,
            CityAlternative = plaats.Alternatief,
            ProvinceAlternative = provincie.Alternatief,
            Municipality = basis.Gemeente,
            HouseNumberAdditions = adressen.Select(a => Sleutels.Toevoeging(a.Huisletter, a.Toevoeging)).ToList(),
            BagNumberDesignationId = gevonden?.NummeraanduidingId,
            BagAddressableObjectId = gevonden?.ObjectId,
            AddressType = basis.Soort switch
            {
                "ligplaats" => "house boat",
                "standplaats" => "mobile home",
                _ => "building"
            },
            Purposes = (gevonden?.Gebruiksdoel ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            SurfaceArea = gevonden?.Oppervlakte,
        };
    }

    public async Task<StatusAntwoord> StatusAsync(CancellationToken ct)
    {
        var meta = await bron.HaalMetaAsync(ct);
        return new StatusAntwoord(meta.ActieveTabel, meta.BronDatum, meta.Aantal, meta.GeladenOp);
    }
}
