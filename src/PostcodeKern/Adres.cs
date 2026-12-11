namespace PostcodeKern;

/// <summary>Eén adres uit de BAG zoals het in de database staat.</summary>
public sealed record Adres
{
    public required string Postcode { get; init; }
    public required int Huisnummer { get; init; }
    public string? Huisletter { get; init; }
    public string? Toevoeging { get; init; }
    public required string Straat { get; init; }
    public required string Woonplaats { get; init; }
    public string? WoonplaatsCode { get; init; }
    public string? GemeenteCode { get; init; }
    public string? Gemeente { get; init; }
    public string? Provincie { get; init; }
    /// <summary>BAG-id van de nummeraanduiding (16 cijfers).</summary>
    public string? NummeraanduidingId { get; init; }
    /// <summary>BAG-id van het verblijfsobject, de ligplaats of de standplaats.</summary>
    public string? ObjectId { get; init; }
    /// <summary>verblijfsobject, ligplaats of standplaats.</summary>
    public required string Soort { get; init; }
    /// <summary>Gebruiksdoel(en) van een verblijfsobject, komma-gescheiden zoals in de BAG.</summary>
    public string? Gebruiksdoel { get; init; }
    public int? Oppervlakte { get; init; }
    /// <summary>BAG-status van het object, bijv. "Verblijfsobject in gebruik".</summary>
    public string? Status { get; init; }

    /// <summary>Unieke sleutel binnen de postcode: "00001|A|".</summary>
    public string RowKey => Sleutels.RowKey(Huisnummer, Huisletter, Toevoeging);

    /// <summary>
    /// Voorkeur als hetzelfde adres bij meer objecten staat (bij een verbouwing of splitsing bestaan het oude object
    /// 'in gebruik' en het nieuwe 'gevormd' tijdelijk naast elkaar): lager = actueler en dus beter.
    /// </summary>
    public int StatusRang => (Status ?? "").ToLowerInvariant() switch
    {
        "verblijfsobject in gebruik" or "plaats aangewezen" => 0,
        "verblijfsobject in gebruik (niet ingemeten)" => 1,
        "verbouwing verblijfsobject" => 2,
        "verblijfsobject gevormd" => 3,
        "verblijfsobject buiten gebruik" => 4,
        _ => 5,
    };
}
