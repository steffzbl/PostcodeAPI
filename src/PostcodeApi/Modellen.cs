using System.Text.Json;
using System.Text.Json.Serialization;

namespace PostcodeApi;

/// <summary>
/// Antwoord van GET /postcode/{postcode}/{houseNumber}[/{houseNumberAddition}].
///
/// De eerste vijf velden zijn het vaste basiscontract en blijven
/// ongewijzigd: street, houseNumber, houseNumberAddition, city, province. Alle velden daarna zijn
/// aanvullingen met dezelfde namen als bij Postcode.nl; bestaande afnemers negeren ze.
/// </summary>
public sealed record AdresAntwoord
{
    public required string Street { get; init; }
    public required int HouseNumber { get; init; }
    /// <summary>Huisletter en toevoeging van het gevonden adres ("" = zonder toevoeging); null als de gevraagde toevoeging niet bestaat of er geen is gevraagd terwijl het kale huisnummer niet bestaat.</summary>
    public required string? HouseNumberAddition { get; init; }
    public required string City { get; init; }
    public required string? Province { get; init; }

    // ---- Aanvullingen (zelfde namen als Postcode.nl)
    public required string Postcode { get; init; }
    /// <summary>Alternatieve plaatsnaam: de Friese BAG-naam (Burgum bij city Bergum), de roepnaam (Den Haag) of de naam
    /// zonder achtervoegsel (Bergen bij Bergen (NH)); null als er geen is.</summary>
    public required string? CityAlternative { get; init; }
    /// <summary>Alternatieve provincienaam: Fryslân bij province Friesland; anders null.</summary>
    public required string? ProvinceAlternative { get; init; }
    public required string? Municipality { get; init; }
    /// <summary>Alle geldige toevoegingen bij dit huisnummer, "" = zonder toevoeging.</summary>
    public required IReadOnlyList<string> HouseNumberAdditions { get; init; }
    public required string? BagNumberDesignationId { get; init; }
    public required string? BagAddressableObjectId { get; init; }
    /// <summary>building, house boat of mobile home.</summary>
    public required string AddressType { get; init; }
    public required IReadOnlyList<string> Purposes { get; init; }
    public required int? SurfaceArea { get; init; }
}

/// <summary>Antwoord van GET /status: welke BAG-stand de API gebruikt.</summary>
/// <summary>Een woonplaats bij zoeken op plaatsnaam (GET /places).</summary>
public sealed record PlaatsAntwoord
{
    /// <summary>BAG-woonplaatscode, nodig voor /streets en /address.</summary>
    public required string CityCode { get; init; }
    public required string City { get; init; }
    public required string? CityAlternative { get; init; }
    public required string? Municipality { get; init; }
    public required string? Province { get; init; }
    public required string? ProvinceAlternative { get; init; }
}

/// <summary>Een straat bij zoeken binnen een woonplaats (GET /streets).</summary>
public sealed record StraatAntwoord
{
    public required string Street { get; init; }
    public required string CityCode { get; init; }
}

/// <summary>
/// Een suggestie bij zoeken in één veld (GET /suggest): een volledig adres ("address"), een straat zonder huisnummer
/// ("street") of een woonplaats ("city"). Bij een adres haalt de afnemer de details op met /postcode/….
/// </summary>
public sealed record SuggestieAntwoord
{
    public required string Type { get; init; }
    /// <summary>Tekst om te tonen, bijv. "Binnenhof 1, 2513AA 's-Gravenhage".</summary>
    public required string Label { get; init; }
    public string? Street { get; init; }
    public int? HouseNumber { get; init; }
    public string? HouseNumberAddition { get; init; }
    public string? Postcode { get; init; }
    public string? City { get; init; }
    public string? CityAlternative { get; init; }
    public string? CityCode { get; init; }
    public string? Municipality { get; init; }
    public string? Province { get; init; }
}

public sealed record StatusAntwoord(string ActiveTable, string? SourceDate, long Count, DateTimeOffset LoadedAt);

/// <summary>Foutmelding, in dezelfde vorm als de huidige postcodeapi: {"message": "..."}.</summary>
public sealed record Melding(string Message);

internal static class JsonOpties
{
    public static readonly JsonSerializerOptions Standaard = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };
}
