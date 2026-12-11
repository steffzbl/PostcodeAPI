using Microsoft.Data.Sqlite;
using PostcodeKern;

namespace PostcodeLader;

/// <summary>Gemeente bij een gemeentecode (bronhouder in de BAG).</summary>
public sealed record Gemeente(string Code, string Naam, string Provincie);

/// <summary>
/// Leest alle adressen uit de BAG-GeoPackage van PDOK (bag-light.gpkg): verblijfsobjecten, ligplaatsen en
/// standplaatsen met hun hoofdadres, gesorteerd op postcode. Ingetrokken, ten onrechte opgevoerde en niet
/// gerealiseerde objecten worden overgeslagen.
/// </summary>
public sealed class GpkgLezer(string pad, IReadOnlyDictionary<string, Gemeente> gemeenten)
{
    private const string Kolommen =
        "postcode, huisnummer, huisletter, toevoeging, openbare_ruimte_naam, woonplaats_naam, woonplaats_identificatie, " +
        "bronhouder_identificatie, nummeraanduiding_hoofdadres_identificatie, identificatie, status";

    internal const string Query =
        $"SELECT 'verblijfsobject' AS soort, {Kolommen}, gebruiksdoel, oppervlakte FROM verblijfsobject WHERE postcode IS NOT NULL AND huisnummer IS NOT NULL " +
        $"UNION ALL SELECT 'ligplaats', {Kolommen}, NULL, NULL FROM ligplaats WHERE postcode IS NOT NULL AND huisnummer IS NOT NULL " +
        $"UNION ALL SELECT 'standplaats', {Kolommen}, NULL, NULL FROM standplaats WHERE postcode IS NOT NULL AND huisnummer IS NOT NULL " +
        "ORDER BY 2";

    public long Overgeslagen { get; private set; }
    public long OnbekendeGemeente { get; private set; }
    /// <summary>Woonplaatsnamen met een achtervoegsel die niet in de roepnamenlijst staan (lijst bijwerken).</summary>
    public SortedSet<string> NieuweAchtervoegsels { get; } = new(StringComparer.Ordinal);

    public static bool IsActief(string? status)
    {
        if (string.IsNullOrEmpty(status)) return true;
        var s = status.ToLowerInvariant();
        return !(s.Contains("ingetrokken") || s.Contains("ten onrechte") || s.Contains("niet gerealiseerd"));
    }

    public IEnumerable<Adres> Lees()
    {
        using var verbinding = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = pad,
            Mode = SqliteOpenMode.ReadOnly,
        }.ToString());
        verbinding.Open();

        using var cmd = verbinding.CreateCommand();
        cmd.CommandText = Query;
        cmd.CommandTimeout = 0;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var status = Tekst(r, 11);
            var postcode = Sleutels.Postcode(Tekst(r, 1));
            var huisnummer = r.IsDBNull(2) ? 0 : r.GetInt32(2);
            if (!IsActief(status) || postcode is null || huisnummer is < 1 or > Sleutels.MaxHuisnummer)
            {
                Overgeslagen++;
                continue;
            }
            var woonplaats = Tekst(r, 6) ?? "";
            if (Roepnamen.OntbreektInLijst(woonplaats)) NieuweAchtervoegsels.Add(woonplaats);
            var gemeenteCode = Tekst(r, 8);
            gemeenten.TryGetValue(gemeenteCode ?? "", out var gemeente);
            if (gemeente is null) OnbekendeGemeente++;

            yield return new Adres
            {
                Soort = r.GetString(0),
                Postcode = postcode,
                Huisnummer = huisnummer,
                Huisletter = Tekst(r, 3),
                Toevoeging = Tekst(r, 4),
                Straat = Tekst(r, 5) ?? "",
                Woonplaats = woonplaats,
                WoonplaatsCode = Tekst(r, 7),
                GemeenteCode = gemeenteCode,
                Gemeente = gemeente?.Naam,
                Provincie = gemeente?.Provincie,
                NummeraanduidingId = Tekst(r, 9),
                ObjectId = Tekst(r, 10),
                Gebruiksdoel = Tekst(r, 12),
                Oppervlakte = r.IsDBNull(13) ? null : r.GetInt32(13),
                Status = status,
            };
        }
    }

    private static string? Tekst(SqliteDataReader r, int i)
    {
        if (r.IsDBNull(i)) return null;
        var s = r.GetValue(i).ToString()?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }
}
