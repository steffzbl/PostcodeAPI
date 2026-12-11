using System.Text.RegularExpressions;

namespace PostcodeKern;

/// <summary>
/// Welke BAG-stand actief is. Elke laadrun schrijft naar een nieuw databaseschema (bag_JJJJMMDDUUMM) met de tabellen
/// adressen, plaatsen en straten, en zet pas na controle deze verwijzing (tabel public.meta) om: de API leest dus
/// nooit een half geladen stand, en terugdraaien is de verwijzing terugzetten naar 'Vorige'.
/// </summary>
public sealed partial record Meta
{
    public const string TabelVoorvoegsel = "bag_";

    /// <summary>Schema van de actieve stand, bijv. bag_202612101530.</summary>
    public required string ActieveTabel { get; init; }
    public string? VorigeTabel { get; init; }
    /// <summary>Last-Modified van het BAG-bestand waaruit geladen is (ISO 8601).</summary>
    public string? BronDatum { get; init; }
    public long Aantal { get; init; }
    public DateTimeOffset GeladenOp { get; init; }

    public static string NieuweTabelnaam(DateTimeOffset tijd) => $"{TabelVoorvoegsel}{tijd.UtcDateTime:yyyyMMddHHmm}";

    /// <summary>Alleen schemanamen van de vorm bag_JJJJMMDDUUMM komen in SQL terecht.</summary>
    public static bool IsStand(string? naam) => naam is not null && StandPatroon().IsMatch(naam);

    [GeneratedRegex("^bag_[0-9]{12}$")]
    private static partial Regex StandPatroon();
}
